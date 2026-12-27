using DeCakes.Application.Admin;
using DeCakes.Application.BakeryOnboarding;

namespace DeCakes.Application.Tests.BakeryOnboarding;

public sealed class AdminReviewVersionTests
{
    [Fact]
    public void Snapshot_is_stable_but_profile_selection_owner_plan_trial_and_new_submission_change_version()
    {
        var original = new AdminBakeryReviewContextDto(
            new AdminBakeryDto(1, "Tiệm", "tiem", null, "A", "Huế", "1", "pending_review", false, DateTime.UnixEpoch, DateTime.UnixEpoch),
            [new(2, "Owner", "owner@example.test", "active", null)],
            new(3, "basic", "Cơ bản", "active", null, null, "VND", 2, DateTime.UnixEpoch, DateTime.UnixEpoch), null, 4);
        Assert.Equal(original.ReviewVersion, (original with { }).ReviewVersion);
        Assert.True(AdminBakeryReviewContextDto.IsValidVersion(original.ReviewVersion));
        foreach (var changed in new[] {
            original with { Profile = original.Profile with { City = "Hà Nội" } },
            original with { Profile = original.Profile with { UpdatedAt = DateTime.UnixEpoch.AddMilliseconds(1) } },
            original with { SelectedPlan = original.SelectedPlan! with { PlanId = 5 } },
            original with { SelectedPlan = original.SelectedPlan! with { Status = "retired" } },
            original with { SelectedPlan = original.SelectedPlan! with { MonthlyPrice = 100m } },
            original with { Owners = [original.Owners[0] with { EmailVerifiedAt = DateTime.UnixEpoch }] },
            original with { Trial = new(8, 3, DateTime.UnixEpoch, DateTime.UnixEpoch.AddDays(30)) },
            original with { LastReviewEventId = 9 },
            original with { Profile = original.Profile with { Id = 2 } },
        }) Assert.NotEqual(original.ReviewVersion, changed.ReviewVersion);
    }
}
