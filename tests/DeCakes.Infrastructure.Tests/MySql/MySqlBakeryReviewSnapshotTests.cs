using System.Diagnostics;
using DeCakes.Application.BakeryOnboarding;
using DeCakes.Domain.BakeryOnboarding;
using DeCakes.Domain.Subscriptions;
using MySqlConnector;

namespace DeCakes.Infrastructure.Tests.MySql;

public partial class MySqlBakeryOnboardingStoreTests
{
    [MySqlFact]
    public async Task Admin_context_returns_owner_verification_selection_trial_and_nulls_without_writes()
    {
        var (owner, bakery, staff) = await BakeryAsync();
        var empty = (await Store.FindReviewContextAsync(bakery, Ct))!;
        Assert.Null(empty.SelectedPlan);
        Assert.Null(empty.Trial);
        Assert.Null(empty.LastReviewEventId);
        Assert.Null(Assert.Single(empty.Owners).EmailVerifiedAt);
        Assert.Equal(owner, empty.Owners[0].UserId);
        Assert.DoesNotContain(empty.Owners, o => o.UserId == staff);
        Assert.Null(await Store.FindReviewContextAsync(long.MaxValue, Ct));
        await database.AdminExecuteAsync("UPDATE users SET email_verified_at=@now WHERE id=@u", ("@now", Now), ("@u", owner));
        var plan = await SubmittedAsync(owner, bakery);
        var before = await ContextMetadata(bakery);
        var context = (await Store.FindReviewContextAsync(bakery, Ct))!;
        Assert.Equal(Now, context.Owners[0].EmailVerifiedAt);
        Assert.Equal((plan, "active", owner), (context.SelectedPlan!.PlanId, context.SelectedPlan.Status, context.SelectedPlan.SelectedByUserId));
        Assert.Null(context.SelectedPlan.MonthlyPrice);
        Assert.Equal("pending_review", context.Profile.ProfileStatus);
        Assert.True(context.LastReviewEventId > 0);
        Assert.Equal(context.ReviewVersion, (await Store.FindReviewContextAsync(bakery, Ct))!.ReviewVersion);
        Assert.Equal(before, await ContextMetadata(bakery));
        var admin = await UserAsync(UniqueEmail("admin"), "admin");
        Assert.Equal(ReviewOutcome.Succeeded, await Store.ReviewAsync(admin, bakery, BakeryReviewEvents.Approved, null, Now, SubscriptionRules.TrialLength, Ct, context.ReviewVersion));
        var approved = (await Store.FindReviewContextAsync(bakery, Ct))!;
        Assert.Equal(plan, approved.Trial!.PlanId);
        Assert.Equal(TimeSpan.FromDays(30), approved.Trial.EndsAt - approved.Trial.StartsAt);
        Assert.NotEqual(context.ReviewVersion, approved.ReviewVersion);
    }

    [MySqlFact]
    public async Task Plan_changes_in_same_millisecond_including_switch_back_invalidate_all_decisions_without_side_effects()
    {
        foreach (var decision in new[] { BakeryReviewEvents.Approved, BakeryReviewEvents.ChangesRequested, BakeryReviewEvents.Rejected })
        {
            var (owner, bakery, _) = await BakeryAsync();
            var firstPlan = await SubmittedAsync(owner, bakery);
            var context = (await Store.FindReviewContextAsync(bakery, Ct))!;
            var secondPlan = await PlanAsync();
            Assert.Equal(OwnerActionOutcome.Succeeded, await Store.SelectPlanAsync(owner, bakery, secondPlan, Now, Ct));
            var changed = (await Store.FindReviewContextAsync(bakery, Ct))!;
            Assert.NotEqual(context.ReviewVersion, changed.ReviewVersion);
            Assert.True(changed.SelectedPlan!.SelectedAt > context.SelectedPlan!.SelectedAt);
            Assert.Equal(OwnerActionOutcome.Succeeded, await Store.SelectPlanAsync(owner, bakery, firstPlan, Now, Ct));
            var current = (await Store.FindReviewContextAsync(bakery, Ct))!;
            Assert.NotEqual(context.ReviewVersion, current.ReviewVersion);
            var before = await ContextMetadata(bakery);
            var admin = await UserAsync(UniqueEmail("admin"), "admin");
            Assert.Equal(ReviewOutcome.SnapshotChanged, await Store.ReviewAsync(admin, bakery, decision,
                decision == BakeryReviewEvents.Approved ? null : "Lý do", Now, SubscriptionRules.TrialLength, Ct, context.ReviewVersion));
            Assert.Equal(before, await ContextMetadata(bakery));
            Assert.Equal(ReviewOutcome.Succeeded, await Store.ReviewAsync(admin, bakery, decision,
                decision == BakeryReviewEvents.Approved ? null : "Lý do", Now, SubscriptionRules.TrialLength, Ct, current.ReviewVersion));
        }
    }

    [MySqlFact]
    public async Task Resubmission_owner_verification_plan_metadata_and_cross_bakery_snapshot_are_rejected()
    {
        var admin = await UserAsync(UniqueEmail("admin"), "admin");
        foreach (var change in new[] { "resubmit", "verify", "price", "cross-bakery" })
        {
            var (owner, bakery, _) = await BakeryAsync();
            var plan = await SubmittedAsync(owner, bakery);
            var context = (await Store.FindReviewContextAsync(bakery, Ct))!;
            if (change == "resubmit")
            {
                Assert.Equal(ReviewOutcome.Succeeded, await Store.ReviewAsync(admin, bakery, BakeryReviewEvents.ChangesRequested, "Sửa", Now, SubscriptionRules.TrialLength, Ct, context.ReviewVersion));
                Assert.Equal(SubmitProfileStatus.Submitted, (await Store.SubmitAsync(owner, bakery, Now, Ct)).Status);
            }
            else if (change == "verify") await database.AdminExecuteAsync("UPDATE users SET email_verified_at=@now WHERE id=@u", ("@now", Now), ("@u", owner));
            else if (change == "price") await database.AdminExecuteAsync("UPDATE subscription_plans SET monthly_price=100 WHERE id=@p", ("@p", plan));
            else context = context with { Profile = context.Profile with { Id = bakery + 1 } };
            var before = await ContextMetadata(bakery);
            Assert.Equal(ReviewOutcome.SnapshotChanged, await Store.ReviewAsync(admin, bakery, BakeryReviewEvents.Approved, null, Now, SubscriptionRules.TrialLength, Ct, context.ReviewVersion));
            Assert.Equal(before, await ContextMetadata(bakery));
        }
    }

    [MySqlFact]
    public async Task Decision_waiting_on_bakery_lock_compares_current_selection_after_lock_is_released()
    {
        var admin = await UserAsync(UniqueEmail("admin"), "admin");
        var (owner, bakery, _) = await BakeryAsync();
        await SubmittedAsync(owner, bakery);
        var context = (await Store.FindReviewContextAsync(bakery, Ct))!;
        var otherPlan = await PlanAsync();
        await using var blocking = await database.AdminFactory.OpenConnectionAsync();
        await using var transaction = await blocking.BeginTransactionAsync();
        await using (var command = new MySqlCommand("SELECT id FROM bakeries WHERE id=@b FOR UPDATE", blocking, transaction))
        {
            command.Parameters.AddWithValue("@b", bakery);
            await command.ExecuteScalarAsync();
        }
        var deciding = Store.ReviewAsync(admin, bakery, BakeryReviewEvents.Approved, null, Now, SubscriptionRules.TrialLength, Ct, context.ReviewVersion);
        var committed = false;
        try
        {
            var timer = Stopwatch.StartNew();
            var waiting = false;
            while (timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                var count = await CountAsync("""
                    SELECT COUNT(*) FROM information_schema.innodb_trx t
                    JOIN performance_schema.threads th ON th.PROCESSLIST_ID=t.trx_mysql_thread_id
                    WHERE t.trx_state='LOCK WAIT' AND th.PROCESSLIST_DB=@db
                    """, ("@db", database.DatabaseName));
                if (count > 0) { waiting = true; break; }
                // InnoDB refreshes innodb_trx only after 100 ms without readers; faster polling keeps seeing stale rows.
                await Task.Delay(120);
            }
            Assert.True(waiting, "Review did not reach a verified database lock wait.");
            await using var update = new MySqlCommand("UPDATE bakery_subscriptions SET plan_id=@p WHERE bakery_id=@b", blocking, transaction);
            update.Parameters.AddWithValue("@p", otherPlan);
            update.Parameters.AddWithValue("@b", bakery);
            await update.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
            committed = true;
        }
        finally { if (!committed) await transaction.RollbackAsync(); }
        Assert.Equal(ReviewOutcome.SnapshotChanged, await deciding.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM bakery_subscription_periods WHERE bakery_id=@b", ("@b", bakery)));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM bakery_review_events WHERE bakery_id=@b", ("@b", bakery)));
    }

    private Task<object?> ContextMetadata(long bakery) => ScalarAsync("""
        SELECT JSON_OBJECT('status', b.profile_status, 'updated', b.updated_at,
          'selection', (SELECT CONCAT(plan_id,':',updated_at) FROM bakery_subscriptions WHERE bakery_id=b.id),
          'events', (SELECT COUNT(*) FROM bakery_review_events WHERE bakery_id=b.id),
          'periods', (SELECT COUNT(*) FROM bakery_subscription_periods WHERE bakery_id=b.id))
        FROM bakeries b WHERE b.id=@b
        """, ("@b", bakery));
}
