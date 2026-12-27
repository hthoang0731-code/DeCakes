using System.Data;
using DeCakes.Application.Admin;
using DeCakes.Application.BakeryOnboarding;
using MySqlConnector;

namespace DeCakes.Infrastructure.BakeryOnboarding;

public sealed partial class MySqlBakeryOnboardingStore
{
    public async Task<AdminBakeryReviewContextDto?> FindReviewContextAsync(long bakeryId, CancellationToken cancellationToken)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        // One repeatable-read snapshot for all displayed values. GET has no writes or locking reads.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var result = await ReadReviewContextAsync(connection, transaction, bakeryId, lockRows: false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static async Task<AdminBakeryReviewContextDto?> ReadReviewContextAsync(
        MySqlConnection connection, MySqlTransaction transaction, long bakeryId, bool lockRows, CancellationToken cancellationToken)
    {
        var locking = lockRows ? " FOR SHARE" : "";
        AdminBakeryDto profile;
        await using (var command = Command(connection, transaction,
            "SELECT id,name,slug,description,address_line,city,phone,profile_status,is_demo,created_at,updated_at FROM bakeries WHERE id=@id" + locking,
            ("@id", bakeryId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            profile = new(reader.GetInt64("id"), reader.GetString("name"), reader.GetString("slug"), NullableString(reader, "description"),
                NullableString(reader, "address_line"), NullableString(reader, "city"), NullableString(reader, "phone"),
                reader.GetString("profile_status"), reader.GetBoolean("is_demo"), reader.GetDateTime("created_at"), reader.GetDateTime("updated_at"));
        }

        var owners = new List<AdminBakeryOwnerDto>();
        await using (var command = Command(connection, transaction, """
            SELECT u.id,u.full_name,u.email,u.status,u.email_verified_at
              FROM bakery_members bm JOIN users u ON u.id=bm.user_id
             WHERE bm.bakery_id=@id AND bm.member_role='owner' AND bm.status='active'
             ORDER BY u.id
            """ + locking, ("@id", bakeryId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                owners.Add(new(reader.GetInt64("id"), reader.GetString("full_name"), reader.GetString("email"), reader.GetString("status"),
                    reader.IsDBNull(reader.GetOrdinal("email_verified_at")) ? null : reader.GetDateTime("email_verified_at")));
        }

        AdminSelectedPlanDto? plan = null;
        await using (var command = Command(connection, transaction, """
            SELECT sp.id,sp.code,sp.name,sp.status,sp.monthly_price,sp.yearly_price,sp.currency,
                   bs.selected_by_user_id,bs.updated_at AS selected_at,sp.updated_at AS plan_updated_at
              FROM bakery_subscriptions bs JOIN subscription_plans sp ON sp.id=bs.plan_id WHERE bs.bakery_id=@id
            """ + locking, ("@id", bakeryId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
                plan = new(reader.GetInt64("id"), reader.GetString("code"), reader.GetString("name"), reader.GetString("status"),
                    NullableDecimal(reader, "monthly_price"), NullableDecimal(reader, "yearly_price"), reader.GetString("currency"),
                    reader.GetInt64("selected_by_user_id"), reader.GetDateTime("selected_at"), reader.GetDateTime("plan_updated_at"));
        }

        AdminTrialDto? trial = null;
        await using (var command = Command(connection, transaction,
            "SELECT id,plan_id,starts_at,ends_at FROM bakery_subscription_periods WHERE bakery_id=@id AND period_kind='trial'" + locking, ("@id", bakeryId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
                trial = new(reader.GetInt64("id"), reader.GetInt64("plan_id"), reader.GetDateTime("starts_at"), reader.GetDateTime("ends_at"));
        }

        long? lastEventId;
        await using (var command = Command(connection, transaction,
            "SELECT id FROM bakery_review_events WHERE bakery_id=@id ORDER BY id DESC LIMIT 1" + locking, ("@id", bakeryId)))
        {
            var value = await command.ExecuteScalarAsync(cancellationToken);
            lastEventId = value is null or DBNull ? null : Convert.ToInt64(value);
        }

        return new(profile, owners, plan, trial, lastEventId);
    }
}
