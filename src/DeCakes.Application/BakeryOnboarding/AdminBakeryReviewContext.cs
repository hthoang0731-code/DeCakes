using System.Security.Cryptography;
using System.Text.Json;
using DeCakes.Application.Admin;

namespace DeCakes.Application.BakeryOnboarding;

public sealed record AdminBakeryOwnerDto(long UserId, string FullName, string Email, string Status, DateTime? EmailVerifiedAt);

public sealed record AdminSelectedPlanDto(
    long PlanId, string Code, string Name, string Status, decimal? MonthlyPrice, decimal? YearlyPrice,
    string Currency, long SelectedByUserId, DateTime SelectedAt, DateTime PlanUpdatedAt);

public sealed record AdminTrialDto(long Id, long PlanId, DateTime StartsAt, DateTime EndsAt);

/// <summary>Stable read snapshot. Time-dependent access status is deliberately excluded from its version.</summary>
public sealed record AdminBakeryReviewContextDto(
    AdminBakeryDto Profile, IReadOnlyList<AdminBakeryOwnerDto> Owners, AdminSelectedPlanDto? SelectedPlan,
    AdminTrialDto? Trial, long? LastReviewEventId)
{
    // Optimistic concurrency marker, not a credential. Includes exact values, timestamps and submission/event id.
    public string ReviewVersion => VersionOf(new { Profile, Owners, SelectedPlan, Trial, LastReviewEventId });

    private static string VersionOf(object snapshot) => "v1_" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot)));

    public static bool IsValidVersion(string? value) => value is { Length: 67 } && value.StartsWith("v1_", StringComparison.Ordinal)
        && value.AsSpan(3).ContainsAnyExcept("0123456789abcdef".AsSpan()) == false;
}
