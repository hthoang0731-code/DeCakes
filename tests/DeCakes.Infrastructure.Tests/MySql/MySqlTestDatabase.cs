using System.Security.Cryptography;
using DeCakes.Infrastructure.Persistence;
using MySqlConnector;

namespace DeCakes.Infrastructure.Tests.MySql;

/// <summary>
/// Tạo một database decakes_test_* và một tài khoản dc_test_* riêng trên MySQL 8.4 kiểm thử (loopback),
/// nạp schema và procedure nguồn, cấp cho tài khoản kiểm thử đúng quyền của backend (security/app_user_grants.sql),
/// rồi xóa cả hai khi xong. Procedure do tài khoản quản trị kiểm thử tạo (DEFINER), giống production.
/// </summary>
public sealed class MySqlTestDatabase : IAsyncLifetime
{
    private MySqlConnectionStringBuilder? _admin;

    public bool Available { get; private set; }

    // Catalog dùng tài khoản chỉ đọc; các luồng ghi giữ đúng quyền backend nguồn.
    public bool CatalogReadOnly { get; init; }

    /// <summary>
    /// Giữ database sau khi dừng và mở lại lần sau (công cụ LocalWebHost). Database đã có thì chỉ chạy migration còn thiếu;
    /// tài khoản backend được tạo lại mỗi lần với quyền và mật khẩu mới. Cần đặt DatabaseName và UserName cố định.
    /// </summary>
    public bool KeepData { get; init; }

    /// <summary>Chỉ nạp migration tới version này; dùng để kiểm thử nâng cấp trên dữ liệu có sẵn.</summary>
    public int MaxVersion { get; init; } = int.MaxValue;

    public string DatabaseName { get; init; } = MySqlTestSettings.DatabasePrefix + Guid.NewGuid().ToString("N")[..12];

    public string UserName { get; init; } = MySqlTestSettings.UserPrefix + Guid.NewGuid().ToString("N")[..12];

    public string ServerVersion { get; private set; } = "";

    /// <summary>Kết nối bằng tài khoản kiểm thử có quyền như decakes_app. Dùng cho store đang được kiểm thử.</summary>
    public IMySqlConnectionFactory Factory { get; private set; } = null!;

    /// <summary>Kết nối quản trị vào database kiểm thử. Chỉ dùng để chuẩn bị dữ liệu và mô phỏng thao tác đồng thời.</summary>
    public IMySqlConnectionFactory AdminFactory { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var raw = MySqlTestSettings.AdminConnectionString;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return; // Không có MySQL kiểm thử: các ca [MySqlFact] đã được đánh dấu Skip.
        }

        _admin = MySqlTestSettings.ValidateAdminConnectionString(raw);
        if (!MySqlTestSettings.IsTestDatabaseName(DatabaseName))
        {
            throw new InvalidOperationException("Tên database kiểm thử không hợp lệ.");
        }

        var exists = false;
        await using (var connection = new MySqlConnection(_admin.ConnectionString))
        {
            await connection.OpenAsync();
            ServerVersion = connection.ServerVersion;
            if (!ServerVersion.StartsWith(MySqlTestSettings.RequiredServerVersionPrefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Cần MySQL {MySqlTestSettings.RequiredServerVersionPrefix}x, server là {ServerVersion}.");
            }

            if (KeepData)
            {
                await using var find = Command(
                    connection, "SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = @name", ("@name", DatabaseName));
                exists = Convert.ToInt64(await find.ExecuteScalarAsync()) == 1;
            }

            if (!exists)
            {
                await ExecuteAsync(connection, $"CREATE DATABASE `{DatabaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci");
            }
        }

        var adminInDatabase = new MySqlConnectionStringBuilder(_admin.ConnectionString)
        {
            Database = DatabaseName,
            DateTimeKind = MySqlDateTimeKind.Utc,
        };
        AdminFactory = new TestConnectionFactory(adminInDatabase.ConnectionString);

        // Nạp schema rồi procedure trong đúng database tạm; kiểm tra lại database hiện tại trước khi chạy.
        await using (var connection = await AdminFactory.OpenConnectionAsync())
        {
            await using (var check = new MySqlCommand("SELECT DATABASE()", connection))
            {
                if (!string.Equals(await check.ExecuteScalarAsync() as string, DatabaseName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Kết nối nạp script không ở database kiểm thử.");
                }
            }

            var applied = 0;
            if (exists)
            {
                await using var version = new MySqlCommand("SELECT MAX(version) FROM schema_migrations", connection);
                applied = Convert.ToInt32(await version.ExecuteScalarAsync());
            }

            var install = exists ? Array.Empty<string>() : [SchemaScript.SchemaFile, SchemaScript.ProceduresFile];
            var migrations = SchemaScript.MigrationFiles.Where(file => SchemaScript.VersionOf(file) > applied && SchemaScript.VersionOf(file) <= MaxVersion);
            foreach (var file in install.Concat(migrations))
            {
                foreach (var statement in SqlScriptSplitter.Split(SchemaScript.LoadSanitized(file)))
                {
                    await ExecuteAsync(connection, statement);
                }
            }
        }

        // Tài khoản kiểm thử tạo sau khi có bảng (GRANT mức bảng/cột cần bảng đã tồn tại).
        await using (var connection = new MySqlConnection(_admin.ConnectionString))
        {
            await connection.OpenAsync();
            var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
            if (KeepData)
            {
                await ExecuteAsync(connection, $"DROP USER IF EXISTS '{UserName}'@'%'");
            }

            await ExecuteAsync(connection, $"CREATE USER '{UserName}'@'%' IDENTIFIED BY @password", ("@password", password));
            var grants = CatalogReadOnly
                ? new[] { $"GRANT SELECT ON `{DatabaseName}`.* TO '{UserName}'@'%'" }
                : SchemaScript.LoadGrantsFor(DatabaseName, UserName);
            foreach (var grant in grants)
            {
                await ExecuteAsync(connection, grant);
            }

            var testUser = new MySqlConnectionStringBuilder(_admin.ConnectionString)
            {
                Database = DatabaseName,
                UserID = UserName,
                Password = password,
                DateTimeKind = MySqlDateTimeKind.Utc,
            };
            Factory = new TestConnectionFactory(testUser.ConnectionString);
        }

        Available = true;
    }

    /// <summary>Nạp một tiệm bằng kết nối setup, chỉ trong database kiểm thử riêng; không tăng quyền của Factory.</summary>
    public async Task<long> SeedBakeryAsync(
        string name, string profileStatus = "active", bool isDemo = false, string? city = null,
        string? description = null, string? addressLine = null, string? phone = null)
    {
        if (!Available || _admin is null || !MySqlTestSettings.IsTestDatabaseName(DatabaseName))
        {
            throw new InvalidOperationException("Chưa có database kiểm thử an toàn để nạp bakery.");
        }

        var setup = new MySqlConnectionStringBuilder(_admin.ConnectionString) { Database = DatabaseName };
        await using var connection = new MySqlConnection(setup.ConnectionString);
        await connection.OpenAsync();
        await using (var check = new MySqlCommand("SELECT DATABASE()", connection))
        {
            if (!string.Equals(await check.ExecuteScalarAsync() as string, DatabaseName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Kết nối setup không ở database kiểm thử.");
            }
        }

        await using var command = new MySqlCommand(
            """
            INSERT INTO bakeries (name, slug, city, profile_status, is_demo, description, address_line, phone)
            VALUES (@name, @slug, @city, @profileStatus, @isDemo, @description, @addressLine, @phone)
            """, connection);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@slug", "test-" + Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("@city", (object?)city ?? DBNull.Value);
        command.Parameters.AddWithValue("@profileStatus", profileStatus);
        command.Parameters.AddWithValue("@isDemo", isDemo);
        command.Parameters.AddWithValue("@description", (object?)description ?? DBNull.Value);
        command.Parameters.AddWithValue("@addressLine", (object?)addressLine ?? DBNull.Value);
        command.Parameters.AddWithValue("@phone", (object?)phone ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return command.LastInsertedId;
    }

    public async Task<long> SeedCakeAsync(
        long bakeryId, string name, string visibility = "published", bool isDemo = false,
        decimal? referencePrice = null, string? description = null, string? flavor = null, string? sizeLabel = null)
    {
        if (!Available || _admin is null || !MySqlTestSettings.IsTestDatabaseName(DatabaseName))
        {
            throw new InvalidOperationException("Chưa có database kiểm thử an toàn để nạp cake.");
        }

        var setup = new MySqlConnectionStringBuilder(_admin.ConnectionString) { Database = DatabaseName };
        await using var connection = new MySqlConnection(setup.ConnectionString);
        await connection.OpenAsync();
        await using (var check = new MySqlCommand("SELECT DATABASE()", connection))
        {
            if (!string.Equals(await check.ExecuteScalarAsync() as string, DatabaseName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Kết nối setup không ở database kiểm thử.");
            }
        }

        await using var command = new MySqlCommand(
            """
            INSERT INTO cakes (bakery_id, name, visibility, is_demo, reference_price, description, flavor, size_label)
            VALUES (@bakeryId, @name, @visibility, @isDemo, @price, @description, @flavor, @sizeLabel)
            """, connection);
        command.Parameters.AddWithValue("@bakeryId", bakeryId);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@visibility", visibility);
        command.Parameters.AddWithValue("@isDemo", isDemo);
        command.Parameters.AddWithValue("@price", (object?)referencePrice ?? DBNull.Value);
        command.Parameters.AddWithValue("@description", (object?)description ?? DBNull.Value);
        command.Parameters.AddWithValue("@flavor", (object?)flavor ?? DBNull.Value);
        command.Parameters.AddWithValue("@sizeLabel", (object?)sizeLabel ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return command.LastInsertedId;
    }

    /// <summary>
    /// Cấp cho tiệm một kỳ sử dụng (trial) bằng kết nối quản trị kiểm thử, từ hôm qua tới một năm sau theo giờ thật (procedure
    /// so với giờ database). Từ migrations/V005 tiệm cần kỳ còn hạn để nhận yêu cầu/báo giá/đơn mới.
    /// </summary>
    public async Task GrantAccessAsync(long bakeryId, DateTime? startsAt = null, DateTime? endsAt = null)
    {
        var planId = await AdminExecuteAsync(
            "INSERT INTO subscription_plans (code, name, status) VALUES (@c, 'Gói kiểm thử', 'active')",
            ("@c", "test-" + Guid.NewGuid().ToString("N")[..12]));
        await AdminExecuteAsync(
            "INSERT INTO bakery_subscription_periods (bakery_id, plan_id, period_kind, starts_at, ends_at) VALUES (@b, @p, 'trial', @s, @e)",
            ("@b", bakeryId), ("@p", planId), ("@s", startsAt ?? DateTime.UtcNow.AddDays(-1)), ("@e", endsAt ?? DateTime.UtcNow.AddYears(1)));
    }

    public async Task DisposeAsync()
    {
        if (_admin is null)
        {
            return;
        }

        MySqlConnection.ClearAllPools();
        if (KeepData)
        {
            return;
        }

        await using var connection = new MySqlConnection(_admin.ConnectionString);
        await connection.OpenAsync();
        if (MySqlTestSettings.IsTestDatabaseName(DatabaseName))
        {
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{DatabaseName}`");
        }

        await ExecuteAsync(connection, $"DROP USER IF EXISTS '{UserName}'@'%'");
    }

    /// <summary>Chạy câu lệnh bằng tài khoản quản trị trong database kiểm thử; trả về LAST_INSERT_ID.</summary>
    public async Task<long> AdminExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await AdminFactory.OpenConnectionAsync();
        await using var command = Command(connection, sql, parameters);
        await command.ExecuteNonQueryAsync();
        return command.LastInsertedId;
    }

    public async Task<object?> AdminScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await AdminFactory.OpenConnectionAsync();
        await using var command = Command(connection, sql, parameters);
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    public static MySqlCommand Command(MySqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = new MySqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new MySqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestConnectionFactory(string connectionString) : IMySqlConnectionFactory
    {
        public async Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}

[CollectionDefinition(Name)]
public sealed class MySqlCollection : ICollectionFixture<MySqlTestDatabase>
{
    public const string Name = "MySQL kiểm thử";
}
