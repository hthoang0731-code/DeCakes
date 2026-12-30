using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using DeCakes.Infrastructure.Tests.MySql;
using MySqlConnector;

/// <summary>Lỗi của dữ liệu local được giữ lại; thông điệp in được ra terminal (không chứa bí mật).</summary>
sealed class KeptDataException(string message) : Exception(message);

/// <summary>
/// Dữ liệu MySQL giữ lại giữa các lần chạy <c>npm run dev:local:keep</c>, nằm ở .local/dev-data cạnh BE/FE (ngoài hai repo).
/// Bất biến khi mở, trước khi MySQL chạy:
///   - thiếu file version: lần tạo đầu chưa xong, dữ liệu chưa dùng được nên tạo lại;
///   - có thư mục backup: lần nâng cấp trước chưa xong, quay lại đúng dữ liệu trước nâng cấp.
/// File lock được giữ suốt lượt chạy nên hai lượt không dùng chung dữ liệu.
/// </summary>
sealed class KeptData : IDisposable
{
    /// <summary>Cổng cố định để công cụ xem database (DBeaver) lưu được kết nối.</summary>
    public const int Port = 3308;

    private const string ViewerUser = "dbeaver";

    private readonly FileStream _lock;
    private readonly string _backup;
    private readonly string _discarded;
    private readonly string _versionFile;
    private readonly string _processFile;

    private KeptData(string directory)
    {
        Root = directory;
        DataDirectory = Path.Combine(directory, "data");
        _backup = Path.Combine(directory, "backup");
        _discarded = Path.Combine(directory, "discarded");
        _versionFile = Path.Combine(directory, "version");
        _processFile = Path.Combine(directory, "mysqld.process");
        Directory.CreateDirectory(directory);
        try { _lock = new FileStream(Path.Combine(directory, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new KeptDataException("Dữ liệu local đang được một lượt chạy khác dùng. Dừng lượt đó trước (npm run dev:local:stop)."); }
    }

    public string Root { get; }

    public string DataDirectory { get; }

    /// <summary>True khi chưa có dữ liệu: cần khởi tạo MySQL và nạp dữ liệu ban đầu.</summary>
    public bool IsNew { get; private set; }

    public static KeptData Open(string directory)
    {
        var store = new KeptData(directory);
        try { store.Prepare(); return store; }
        catch { store.Dispose(); throw; }
    }

    /// <summary>Ghi nhận MySQL của lượt này để lượt sau tắt được nếu terminal bị đóng đột ngột.</summary>
    public void Track(Process server) => File.WriteAllText(_processFile, Identity(server));

    /// <summary>Schema và dữ liệu ban đầu đã đủ. Đổi tên backup trước khi ghi version để không bao giờ có backup kèm version mới.</summary>
    public void Commit()
    {
        if (Directory.Exists(_backup)) Directory.Move(_backup, _discarded);
        var temporary = _versionFile + ".tmp";
        File.WriteAllText(temporary, SchemaScript.LatestVersion.ToString(CultureInfo.InvariantCulture));
        File.Move(temporary, _versionFile, overwrite: true);
        Delete(_discarded);
    }

    public static void EnsurePortIsFree()
    {
        using var listener = new TcpListener(IPAddress.Loopback, Port);
        try { listener.Start(); }
        catch (SocketException) { throw new KeptDataException($"Cổng {Port} đang được chương trình khác dùng. Đóng chương trình đó rồi chạy lại."); }
    }

    /// <summary>
    /// Tài khoản riêng cho DBeaver: xem và sửa dữ liệu của đúng database local, không đổi được cấu trúc hay tài khoản.
    /// Mật khẩu ngẫu nhiên, giữ nguyên giữa các lần chạy, chỉ nằm trong file cạnh dữ liệu (ngoài hai repo).
    /// </summary>
    public async Task PrepareViewerAsync(MySqlConnection administrator, string database)
    {
        var file = Path.Combine(Root, "dbeaver-password.txt");
        if (!File.Exists(file)) await File.WriteAllTextAsync(file, RandomNumberGenerator.GetHexString(32, lowercase: true));
        var password = (await File.ReadAllTextAsync(file)).Trim();
        foreach (var sql in new[]
                 {
                     $"DROP USER IF EXISTS '{ViewerUser}'@'localhost'",
                     $"CREATE USER '{ViewerUser}'@'localhost' IDENTIFIED BY @password",
                     $"GRANT SELECT, INSERT, UPDATE, DELETE, SHOW VIEW ON `{database}`.* TO '{ViewerUser}'@'localhost'",
                     $"GRANT SHOW_ROUTINE ON *.* TO '{ViewerUser}'@'localhost'",
                 })
        {
            await using var command = new MySqlCommand(sql, administrator);
            command.Parameters.AddWithValue("@password", password);
            await command.ExecuteNonQueryAsync();
        }
    }

    public void Dispose() => _lock.Dispose();

    private void Prepare()
    {
        StopOrphan();
        if (Directory.Exists(_backup))
        {
            Console.WriteLine("Lần nâng cấp trước chưa xong: quay lại dữ liệu trước nâng cấp.");
            Delete(DataDirectory);
            Directory.Move(_backup, DataDirectory);
        }

        Delete(_discarded);
        if (!File.Exists(_versionFile)) Delete(DataDirectory);
        IsNew = !Directory.Exists(DataDirectory);
        if (IsNew)
        {
            if (File.Exists(_versionFile)) File.Delete(_versionFile);
            return;
        }

        var version = int.Parse(File.ReadAllText(_versionFile), CultureInfo.InvariantCulture);
        if (version > SchemaScript.LatestVersion)
        {
            throw new KeptDataException(
                $"Dữ liệu local ở schema {version}, mới hơn mã nguồn đang mở ({SchemaScript.LatestVersion}). Chuyển về nhánh mới hơn, "
                + $"hoặc đổi tên thư mục {Root} để bắt đầu dữ liệu khác.");
        }

        if (version < SchemaScript.LatestVersion)
        {
            Console.WriteLine($"Nâng cấp dữ liệu local từ schema {version} lên {SchemaScript.LatestVersion}; đang sao chép dự phòng.");
            Copy(DataDirectory, _discarded);
            Directory.Move(_discarded, _backup);
        }
    }

    // Chỉ tắt đúng tiến trình lượt trước đã ghi lại: khớp cả tên và thời điểm khởi động, không dựa riêng vào PID.
    private void StopOrphan()
    {
        if (!File.Exists(_processFile)) return;
        var recorded = File.ReadAllText(_processFile);
        if (int.TryParse(recorded.Split(' ')[0], out var pid))
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.ProcessName == "mysqld" && Identity(process) == recorded)
                {
                    Console.WriteLine("Lượt trước bị đóng đột ngột: tắt MySQL còn sót.");
                    process.Kill();
                    process.WaitForExit(20_000);
                }
            }
            catch (ArgumentException) { } // Đã thoát.
        }

        File.Delete(_processFile);
    }

    private static string Identity(Process process) =>
        string.Create(CultureInfo.InvariantCulture, $"{process.Id} {process.StartTime.ToUniversalTime().Ticks}");

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)));
    }

    private void Delete(string directory)
    {
        if (!directory.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Kept data path guard failed.");
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
