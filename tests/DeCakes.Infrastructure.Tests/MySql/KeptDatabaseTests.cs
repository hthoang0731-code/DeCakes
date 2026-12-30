using MySqlConnector;

namespace DeCakes.Infrastructure.Tests.MySql;

/// <summary>Database giữ lại giữa các lần chạy (npm run dev:local:keep): mở lại không mất dữ liệu và chỉ chạy migration còn thiếu.</summary>
[Collection(MySqlCollection.Name)]
public sealed class KeptDatabaseTests
{
    [MySqlFact]
    public async Task Reopening_keeps_data_applies_only_missing_migrations_and_replaces_the_backend_account()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        MySqlTestDatabase Open(int maxVersion = int.MaxValue) => new()
        {
            KeepData = true, MaxVersion = maxVersion,
            DatabaseName = MySqlTestSettings.DatabasePrefix + suffix, UserName = MySqlTestSettings.UserPrefix + suffix,
        };

        var previous = SchemaScript.LatestVersion - 1;
        var first = Open(previous);
        try
        {
            await first.InitializeAsync();
            Assert.Equal(previous, await VersionAsync(first));
            await first.AdminExecuteAsync(
                "INSERT INTO users (email, full_name, system_role, status) VALUES ('kept@example.test', 'Người giữ lại', 'customer', 'active')");
            await first.DisposeAsync();

            foreach (var _ in Enumerable.Range(0, 2)) // Lần đầu nâng cấp, lần sau không còn gì để chạy.
            {
                var reopened = Open();
                await reopened.InitializeAsync();
                Assert.Equal(SchemaScript.LatestVersion, await VersionAsync(reopened));
                await using (var backend = await reopened.Factory.OpenConnectionAsync())
                await using (var command = MySqlTestDatabase.Command(backend, "SELECT full_name FROM users WHERE email = 'kept@example.test'"))
                {
                    Assert.Equal("Người giữ lại", await command.ExecuteScalarAsync());
                }

                await reopened.DisposeAsync();
            }

            await Assert.ThrowsAsync<MySqlException>(() => first.Factory.OpenConnectionAsync());
        }
        finally
        {
            await first.AdminExecuteAsync($"DROP USER IF EXISTS '{first.UserName}'@'%'");
            await first.AdminExecuteAsync($"DROP DATABASE IF EXISTS `{first.DatabaseName}`");
        }
    }

    private static async Task<int> VersionAsync(MySqlTestDatabase database) =>
        Convert.ToInt32(await database.AdminScalarAsync("SELECT MAX(version) FROM schema_migrations"));
}
