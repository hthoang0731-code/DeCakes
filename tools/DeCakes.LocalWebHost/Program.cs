using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeCakes.Api.Controllers;
using DeCakes.Application.Accounts;
using DeCakes.Infrastructure.Persistence;
using DeCakes.Infrastructure.Tests.MySql;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MySqlConnector;

// Công cụ phát triển riêng, không nằm trong solution hoặc entry point của API triển khai.
Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false); // Launcher đọc qua pipe dạng UTF-8.
var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root is not null && !File.Exists(Path.Combine(root.FullName, "DeCakes.slnx"))) root = root.Parent;
var repository = root?.FullName ?? throw new InvalidOperationException("Không tìm thấy repository backend.");
if (args.Length is not (2 or 3) || !int.TryParse(args[1], out var parentPid)
    || (args.Length == 3 && args[2] is not ("--sample-catalog" or "--keep")))
    throw new InvalidOperationException("Công cụ này được khởi chạy bằng npm run dev:local trong FE.");
var outputRoot = Path.GetFullPath(Path.Combine(repository, "TestResults", "local-web"));
var outputDirectory = Path.GetFullPath(args[0]);
if (!outputDirectory.StartsWith(outputRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
    || !Guid.TryParseExact(Path.GetFileName(outputDirectory), "N", out _))
    throw new InvalidOperationException("Thư mục chạy local không hợp lệ.");
Directory.CreateDirectory(outputDirectory);
using var parent = Process.GetProcessById(parentPid);
var sampleCatalog = args.Length == 3 && args[2] == "--sample-catalog";
var keep = args.Length == 3 && args[2] == "--keep";
var harnessBakeries = new Dictionary<long, (string Name, long OwnerId)>();
var mysqlRoot = Path.GetFullPath(Path.Combine(repository, "..", ".local", "mysql84"));
var mysqlDirectory = Directory.GetDirectories(mysqlRoot, "mysql-8.4.*-winx64")
    .OrderByDescending(path => Version.Parse(Path.GetFileName(path)[6..^7])).FirstOrDefault()
    ?? throw new InvalidOperationException("Cần MySQL 8.4 ZIP tại .local/mysql84/mysql-8.4.x-winx64; xem FE/README.md.");
var tlsDirectory = Path.Combine(mysqlRoot, "tls");
var temporaryDirectory = Path.GetFullPath(Path.Combine(outputDirectory, "mysql-disposable-" + Guid.NewGuid().ToString("N")));
var dataDirectory = Path.Combine(temporaryDirectory, "data");
KeptData? kept = null;
var stopFile = Path.Combine(outputDirectory, "stop.request");
var exitCode = 1;
Process? server = null;
MySqlConnectionStringBuilder? administrator = null;
MySqlTestDatabase? fixture = null;
LocalApiFactory? api = null;
WebApplication? mailboxServer = null;
using var cancelled = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancelled.Cancel(); };

ProcessStartInfo Command(string file, params string[] arguments)
{
    var info = new ProcessStartInfo(file)
    {
        WorkingDirectory = repository, UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardError = true, RedirectStandardOutput = true,
    };
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    return info;
}
int FreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

try
{
    if (File.Exists(stopFile) || Directory.Exists(temporaryDirectory)
        || !temporaryDirectory.StartsWith(Path.GetFullPath(outputDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Temporary path guard failed.");
    Directory.CreateDirectory(temporaryDirectory);
    if (keep)
    {
        kept = KeptData.Open(Path.GetFullPath(Path.Combine(mysqlRoot, "..", "dev-data")));
        dataDirectory = kept.DataDirectory;
    }
    if (kept is null || kept.IsNew) Directory.CreateDirectory(dataDirectory);
    var mysqld = Path.Combine(mysqlDirectory, "bin", "mysqld.exe");
    if (kept is null || kept.IsNew) using (var init = Process.Start(Command(mysqld, "--no-defaults", "--initialize-insecure",
        "--basedir=" + mysqlDirectory, "--datadir=" + dataDirectory,
        "--log-error=" + Path.Combine(temporaryDirectory, "initialize.log")))!)
    {
        var output = init.StandardOutput.ReadToEndAsync();
        var error = init.StandardError.ReadToEndAsync();
        await init.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        await Task.WhenAll(output, error);
        if (init.ExitCode != 0) throw new InvalidOperationException("MySQL initialization failed.");
    }
    if (keep) KeptData.EnsurePortIsFree();
    var mysqlPort = keep ? KeptData.Port : FreePort();
    // Mật khẩu root mới cho mỗi lượt. Dữ liệu giữ lại đã có mật khẩu cũ (không lưu ở đâu) nên MySQL tự đặt lại lúc khởi động
    // bằng init-file trong thư mục tạm của lượt chạy; file bị xóa ngay khi MySQL sẵn sàng.
    var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    var initFile = Path.Combine(temporaryDirectory, "root.sql");
    if (keep) await File.WriteAllTextAsync(initFile, $"ALTER USER 'root'@'localhost' IDENTIFIED BY '{password}';\n");
    var serverCommand = Command(mysqld, "--no-defaults", "--no-monitor", "--basedir=" + mysqlDirectory,
        "--datadir=" + dataDirectory, "--port=" + mysqlPort, "--bind-address=127.0.0.1", "--mysqlx=OFF",
        "--require-secure-transport=ON", "--ssl-ca=" + Path.Combine(tlsDirectory, "ca.pem"),
        "--ssl-cert=" + Path.Combine(tlsDirectory, "server-cert.pem"),
        "--ssl-key=" + Path.Combine(tlsDirectory, "server-key.pem"),
        "--log-error=" + Path.Combine(temporaryDirectory, "server.log"));
    if (keep) serverCommand.ArgumentList.Add("--init-file=" + initFile);
    server = Process.Start(serverCommand)!;
    kept?.Track(server);
    _ = server.StandardOutput.ReadToEndAsync();
    _ = server.StandardError.ReadToEndAsync();
    administrator = new MySqlConnectionStringBuilder
    {
        Server = "127.0.0.1", Port = (uint)mysqlPort, UserID = "root", Pooling = false,
        SslMode = MySqlSslMode.VerifyFull, SslCa = Path.Combine(tlsDirectory, "ca.pem"), ConnectionTimeout = 2,
        Password = keep ? password : "",
    };
    var ready = false;
    for (var attempt = 0; attempt < 120 && !server.HasExited; attempt++)
    {
        try
        {
            await using var connection = new MySqlConnection(administrator.ConnectionString);
            await connection.OpenAsync();
            await using (var check = new MySqlCommand("SELECT VERSION(), @@datadir, @@bind_address, @@port", connection))
            await using (var reader = await check.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync() || !reader.GetString(0).StartsWith("8.4.", StringComparison.Ordinal)
                    || !Path.GetFullPath(reader.GetString(1)).TrimEnd('\\', '/').Equals(dataDirectory, StringComparison.OrdinalIgnoreCase)
                    || reader.GetString(2) != "127.0.0.1" || reader.GetInt32(3) != mysqlPort)
                    throw new InvalidOperationException("Local server identity guard failed.");
                Console.WriteLine("Local MySQL " + reader.GetString(0) + ": loopback/datadir/port verified, VerifyFull.");
            }
            if (!keep)
            {
                await using var change = new MySqlCommand("ALTER USER 'root'@'localhost' IDENTIFIED BY @password", connection);
                change.Parameters.AddWithValue("@password", password);
                await change.ExecuteNonQueryAsync();
                administrator.Password = password;
            }
            ready = true;
            break;
        }
        catch (MySqlException) { await Task.Delay(250); }
    }
    File.Delete(initFile);
    if (!ready) throw new InvalidOperationException("MySQL readiness failed.");
    fixture = keep
        ? new MySqlTestDatabase { KeepData = true, DatabaseName = "decakes_test_local", UserName = "dc_test_local" }
        : new MySqlTestDatabase();
    var previous = Environment.GetEnvironmentVariable(MySqlTestSettings.AdminConnectionVariable);
    try
    {
        Environment.SetEnvironmentVariable(MySqlTestSettings.AdminConnectionVariable, administrator.ConnectionString);
        await fixture.InitializeAsync();
    }
    finally { Environment.SetEnvironmentVariable(MySqlTestSettings.AdminConnectionVariable, previous); }
    if (!fixture.Available) throw new InvalidOperationException("Fixture is unavailable.");

    // Tùy chọn rõ ràng, chỉ sau khi fixture xác minh MySQL/database disposable của lượt này.
    // is_demo=false để đi qua đúng bộ lọc Catalog thật; tên luôn có [LOCAL TEST].
    if (sampleCatalog)
    {
        var firstBakery = await fixture.SeedBakeryAsync("[LOCAL TEST] Tiệm Hoa", city: "TP. Hồ Chí Minh");
        var secondBakery = await fixture.SeedBakeryAsync("[LOCAL TEST] Tiệm Mây", city: "Hà Nội");
        var trialStart = DateTime.UtcNow.AddMinutes(-1);
        await fixture.GrantAccessAsync(firstBakery, trialStart, trialStart.AddDays(30));
        await fixture.GrantAccessAsync(secondBakery, trialStart, trialStart.AddDays(30));
        if (Convert.ToInt64(await fixture.AdminScalarAsync(
            "SELECT COUNT(*) FROM bakery_subscription_periods WHERE period_kind='trial' AND TIMESTAMPDIFF(MICROSECOND,starts_at,ends_at)=2592000000000")) != 2)
            throw new InvalidOperationException("Sample trial duration guard failed.");
        Console.WriteLine("Sample Catalog: 2 bakeries, exact thirty-day periods verified.");
        await fixture.SeedCakeAsync(firstBakery, "[LOCAL TEST] Bánh hoa vani", referencePrice: 450000m,
            flavor: "Vani", sizeLabel: "20 cm");
        // Chủ tiệm không có mật khẩu: chỉ harness dùng làm actor, không đăng nhập được.
        foreach (var (bakeryId, name) in new[] { (firstBakery, "[LOCAL TEST] Tiệm Hoa"), (secondBakery, "[LOCAL TEST] Tiệm Mây") })
        {
            var owner = await fixture.AdminExecuteAsync(
                "INSERT INTO users (email, full_name, system_role, status) VALUES (@e, @n, 'bakery', 'active')",
                ("@e", $"owner-{bakeryId}@local-test.example"), ("@n", "Chủ " + name));
            await fixture.AdminExecuteAsync(
                "INSERT INTO bakery_members (bakery_id, user_id, member_role) VALUES (@b, @u, 'owner')", ("@b", bakeryId), ("@u", owner));
            harnessBakeries[bakeryId] = (name, owner);
        }
    }

    if (kept is not null)
    {
        if (kept.IsNew) await SeedKeptDataAsync(fixture);
        kept.Commit();
    }

    var backendPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    await using (var connection = new MySqlConnection(administrator.ConnectionString))
    {
        await connection.OpenAsync();
        await using var change = new MySqlCommand($"ALTER USER '{fixture.UserName}'@'%' IDENTIFIED BY @password", connection);
        change.Parameters.AddWithValue("@password", backendPassword);
        await change.ExecuteNonQueryAsync();
        if (kept is not null) await kept.PrepareViewerAsync(connection, fixture.DatabaseName);
    }
    var backend = new MySqlConnectionStringBuilder(administrator.ConnectionString)
    {
        Database = fixture.DatabaseName, UserID = fixture.UserName, Password = backendPassword,
    };
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:DeCakesDb"] = backend.ConnectionString,
        ["Payments:PayOS:Enabled"] = "false",
        ["App:PublicBaseUrl"] = "https://localhost:5174",
    }).Build();
    var factory = new MySqlConnectionFactory(configuration);
    await using (var preflight = await factory.OpenConnectionAsync())
    {
        await using var command = new MySqlCommand("SELECT @@port, DATABASE(), CURRENT_USER()", preflight);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync() || reader.GetInt32(0) != mysqlPort
            || reader.GetString(1) != fixture.DatabaseName || reader.GetString(2) != fixture.UserName + "@%")
            throw new InvalidOperationException("Actual API connection factory guard failed.");
    }
    using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
    store.Open(OpenFlags.ReadOnly);
    var certificate = store.Certificates.Where(c => c.HasPrivateKey && c.NotBefore <= DateTime.Now && c.NotAfter > DateTime.Now
        && c.Extensions.Any(e => e.Oid?.Value == "1.3.6.1.4.1.311.84.1.1")).OrderByDescending(c => c.NotAfter).First();
    var apiPort = FreePort();
    var mailboxPort = FreePort();
    var mailbox = new LocalMailbox("https://localhost:5174");
    api = new LocalApiFactory(configuration, factory, mailbox, repository);
    api.UseKestrel(options => options.Listen(IPAddress.Loopback, apiPort, listen => listen.UseHttps(certificate)));
    api.StartServer();
    var mailboxBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", ContentRootPath = outputDirectory });
    mailboxBuilder.Configuration.Sources.Clear();
    mailboxBuilder.Logging.ClearProviders();
    mailboxBuilder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, mailboxPort, listen => listen.UseHttps(certificate)));
    mailboxServer = mailboxBuilder.Build();
    mailboxServer.MapGet("/", (HttpContext context) => {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        return Results.Content(mailbox.Render(), "text/html; charset=utf-8");
    });
    await mailboxServer.StartAsync();
    BakeryHarness? harness = null;
    if (sampleCatalog)
    {
        var harnessDirectory = Path.Combine(outputDirectory, "harness");
        Directory.CreateDirectory(harnessDirectory);
        harness = new BakeryHarness(harnessDirectory, api.Services, fixture, harnessBakeries);
    }
    await File.WriteAllTextAsync(Path.Combine(outputDirectory, "manifest.json"), JsonSerializer.Serialize(new {
        ApiOrigin = $"https://localhost:{apiPort}", FrontendOrigin = "https://localhost:5174", MysqlPort = mysqlPort,
        MailboxOrigin = $"https://localhost:{mailboxPort}", Kind = keep ? "decakes-persistent-local" : "decakes-disposable-local",
        SampleCatalog = sampleCatalog, BakeryHarness = sampleCatalog,
        Database = fixture.DatabaseName, BackendUser = fixture.UserName, Pid = Environment.ProcessId,
        ServerVersion = fixture.ServerVersion, Target = keep ? "persistent-loopback-only" : "disposable-loopback-only", RealEmail = false,
    }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine("READY isolated API and MySQL; no persistent configuration changed.");
    while (!File.Exists(stopFile) && !cancelled.IsCancellationRequested && !parent.HasExited)
    {
        if (harness is not null) await harness.ProcessPendingAsync();
        await Task.Delay(harness is null ? 500 : 100);
    }
    var summary = new {
        UserCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM users"),
        CustomerCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM users WHERE system_role='customer'"),
        VerifiedCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM users WHERE email_verified_at IS NOT NULL"),
        TokenCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM user_tokens"),
        Version = await fixture.AdminScalarAsync("SELECT MAX(version) FROM schema_migrations"),
        SessionVersion = await fixture.AdminScalarAsync("SELECT MAX(session_version) FROM users"),
        LocalEmailCount = mailbox.Count,
        RequestCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM design_requests"),
        SentCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM request_bakeries"),
        QuoteCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM quotes"),
        OrderCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM orders"),
        RequestsWithMultipleOrders = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM (SELECT design_request_id FROM orders GROUP BY design_request_id HAVING COUNT(*) > 1) duplicated"),
        ReviewEventCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM bakery_review_events"),
        TrialCount = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM bakery_subscription_periods WHERE period_kind='trial'"),
        TrialsWithWrongLength = await fixture.AdminScalarAsync("SELECT COUNT(*) FROM bakery_subscription_periods WHERE period_kind='trial' AND TIMESTAMPDIFF(MICROSECOND,starts_at,ends_at)<>2592000000000"),
    };
    await File.WriteAllTextAsync(Path.Combine(outputDirectory, "FINAL_METADATA.json"), JsonSerializer.Serialize(summary));
    exitCode = 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine("Local frontend host failed: " + (exception is KeptDataException ? exception.Message
        : exception.GetType().Name + (exception is MySqlException mysql ? " " + mysql.Number : "")));
}
finally
{
    if (api is not null) await api.DisposeAsync();
    if (mailboxServer is not null) { await mailboxServer.StopAsync(); await mailboxServer.DisposeAsync(); }
    if (fixture is not null) await fixture.DisposeAsync();
    if (server is not null && !server.HasExited && administrator is not null)
    {
        try
        {
            await using var connection = new MySqlConnection(administrator.ConnectionString);
            await connection.OpenAsync();
            if (!keep) await using (var check = new MySqlCommand("SELECT (SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name REGEXP '^decakes_test_'), (SELECT COUNT(*) FROM mysql.user WHERE user REGEXP '^dc_test_')", connection))
            await using (var reader = await check.ExecuteReaderAsync())
            {
                await reader.ReadAsync();
                Console.WriteLine($"Fixture cleanup: {reader.GetInt64(0)} databases, {reader.GetInt64(1)} test accounts remaining.");
            }
            await using var shutdown = new MySqlCommand("SHUTDOWN", connection);
            await shutdown.ExecuteNonQueryAsync();
        }
        catch (MySqlException) { }
        try { await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
        catch (TimeoutException)
        {
            if (!server.HasExited && server.StartInfo.ArgumentList.Contains("--datadir=" + dataDirectory))
            { server.Kill(entireProcessTree: true); await server.WaitForExitAsync(); }
            exitCode = 1;
        }
    }
    server?.Dispose();
    kept?.Dispose();
    if (Directory.Exists(temporaryDirectory))
    {
        var resolved = Path.GetFullPath(temporaryDirectory);
        if (!resolved.StartsWith(Path.GetFullPath(outputDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(resolved).StartsWith("mysql-disposable-", StringComparison.Ordinal))
            throw new InvalidOperationException("Cleanup path guard failed.");
        Directory.Delete(resolved, recursive: true);
    }
    if (File.Exists(stopFile)) File.Delete(stopFile);
    Console.WriteLine(kept is null ? "Disposable MySQL/data/private environment cleaned." : "MySQL local đã tắt. Dữ liệu được giữ tại " + kept.Root);
}
return exitCode;

// Dữ liệu ban đầu của môi trường giữ lại. Tài khoản không có mật khẩu: người dùng tự đặt qua Quên mật khẩu và hộp thư local.
// Giá gói theo quyết định 4.1. Tên có nhãn [LOCAL TEST]; is_demo=false để đi qua đúng bộ lọc Catalog thật.
static async Task SeedKeptDataAsync(MySqlTestDatabase database)
{
    await database.AdminExecuteAsync(
        "INSERT INTO users (email, full_name, system_role, status) VALUES ('admin@example.test', 'Quản trị viên local', 'admin', 'active')");
    var plan = await database.AdminExecuteAsync(
        "INSERT INTO subscription_plans (code, name, status, monthly_price, yearly_price) VALUES ('basic', 'Cơ bản', 'active', 600000, 6000000)");
    foreach (var (name, email, city, address) in new[]
             {
                 ("[LOCAL TEST] Tiệm Hoa", "tiemhoa@example.test", "TP. Hồ Chí Minh", "1 Đường Thử Nghiệm"),
                 ("[LOCAL TEST] Tiệm Mây", "tiemmay@example.test", "Hà Nội", "2 Đường Thử Nghiệm"),
             })
    {
        var bakery = await database.SeedBakeryAsync(name, city: city, addressLine: address, phone: "0900000000");
        var owner = await database.AdminExecuteAsync(
            "INSERT INTO users (email, full_name, system_role, status) VALUES (@e, @n, 'bakery', 'active')", ("@e", email), ("@n", "Chủ " + name));
        await database.AdminExecuteAsync(
            "INSERT INTO bakery_members (bakery_id, user_id, member_role) VALUES (@b, @u, 'owner')", ("@b", bakery), ("@u", owner));
        await database.AdminExecuteAsync(
            "INSERT INTO bakery_subscriptions (bakery_id, plan_id, selected_by_user_id) VALUES (@b, @p, @u)", ("@b", bakery), ("@p", plan), ("@u", owner));
        // Dài hơn 30 ngày thật để tiệm mẫu không hết hạn giữa lúc phát triển; tiệm do admin duyệt vẫn nhận đúng 30 ngày.
        await database.AdminExecuteAsync(
            """
            INSERT INTO bakery_subscription_periods (bakery_id, plan_id, period_kind, starts_at, ends_at)
            VALUES (@b, @p, 'trial', UTC_TIMESTAMP(3) - INTERVAL 1 MINUTE, UTC_TIMESTAMP(3) + INTERVAL 1 YEAR)
            """, ("@b", bakery), ("@p", plan));
        await database.SeedCakeAsync(bakery, "[LOCAL TEST] Bánh hoa vani", referencePrice: 450000m, flavor: "Vani", sizeLabel: "20 cm");
    }
}

sealed class LocalApiFactory(IConfiguration configuration, IMySqlConnectionFactory factory, IAccountEmailSender mailbox, string repository)
    : WebApplicationFactory<HealthController>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseContentRoot(Path.Combine(repository, "src", "DeCakes.Api"));
        builder.ConfigureAppConfiguration((_, config) => { config.Sources.Clear(); config.AddConfiguration(configuration); });
        builder.ConfigureLogging(logging => {
            logging.ClearProviders();
            logging.AddConsole();
            logging.AddFilter((category, level) => category == "DeCakes.Infrastructure.Email.ResendAccountEmailSender" && level >= LogLevel.Information);
        });
        builder.ConfigureTestServices(services => {
            services.RemoveAll<IMySqlConnectionFactory>();
            services.AddSingleton(factory);
            services.RemoveAll<IAccountEmailSender>();
            services.AddSingleton(mailbox);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        });
    }
}

// Chỉ tồn tại trong tiến trình local; không gửi ra Internet và không ghi token ra file/log.
sealed class LocalMailbox(string frontendOrigin) : IAccountEmailSender
{
    private readonly ConcurrentQueue<Message> _messages = new();
    private int _count;
    public int Count => _count;

    public Task SendEmailVerificationAsync(string toEmail, string fullName, string token, DateTime expiresAt, CancellationToken cancellationToken)
        => Add("Xác minh email", "verify-email", toEmail, token, expiresAt, cancellationToken);
    public Task SendPasswordResetAsync(string toEmail, string fullName, string token, DateTime expiresAt, CancellationToken cancellationToken)
        => Add("Đặt lại mật khẩu", "reset-password", toEmail, token, expiresAt, cancellationToken);
    public Task SendStaffInvitationAsync(string toEmail, string bakeryName, string token, DateTime expiresAt, CancellationToken cancellationToken)
        => Add("Lời mời nhân viên", "accept-invitation", toEmail, token, expiresAt, cancellationToken);

    private Task Add(string title, string route, string recipient, string token, DateTime expiresAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _messages.Enqueue(new Message(Interlocked.Increment(ref _count), title, recipient, frontendOrigin + "/" + route + "#token=" + token, expiresAt));
        while (_messages.Count > 100) _messages.TryDequeue(out _);
        return Task.CompletedTask;
    }

    public string Render()
    {
        static string E(string value) => WebUtility.HtmlEncode(value);
        var messages = string.Join("", _messages.ToArray().Reverse().Select(m =>
            $"<article><h2>{E(m.Title)} #{m.Id}</h2><p>Đến: {E(m.Recipient)}</p><p>Hạn dùng: {m.ExpiresAt:yyyy-MM-dd HH:mm:ss} UTC</p>"
            + $"<a href=\"{E(m.Link)}\" rel=\"noreferrer\">Mở liên kết {E(m.Title.ToLowerInvariant())} #{m.Id}</a></article>"));
        return "<!doctype html><html lang=\"vi\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
            + "<title>Hộp thư kiểm thử local | DeCakes</title><style>body{font:1rem/1.6 system-ui;max-width:50rem;margin:2rem auto;padding:1rem}article{border:1px solid #aaa;padding:1rem;margin:1rem 0}a{overflow-wrap:anywhere}</style>"
            + "<h1>Hộp thư kiểm thử local</h1><p>Chỉ có dữ liệu thử trên máy. Không gửi email thật. Tải lại trang để xem thư mới. Dừng môi trường sẽ xóa toàn bộ thư.</p>"
            + (messages.Length == 0 ? "<p>Chưa có thư.</p>" : messages) + "</html>";
    }

    private sealed record Message(int Id, string Title, string Recipient, string Link, DateTime ExpiresAt);
}
