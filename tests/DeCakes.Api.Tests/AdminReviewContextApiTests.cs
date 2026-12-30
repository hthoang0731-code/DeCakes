using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeCakes.Api.Tests.Infrastructure;
using DeCakes.Application.Admin;
using DeCakes.Application.BakeryOnboarding;

namespace DeCakes.Api.Tests;

public sealed class AdminReviewContextApiTests
{
    private const string Url = "/api/admin/bakeries/7/review-context";
    private const string Password = "Local-admin-context-test!";

    private static AdminBakeryReviewContextDto Context() => new(
        new AdminBakeryDto(7, "Tiệm Hoa", "tiem-hoa", null, "1 Lê Lợi", "Huế", "0901", "pending_review", false, DateTime.UnixEpoch, DateTime.UnixEpoch),
        [new(11, "Chủ tiệm", "owner@example.test", "active", DateTime.UnixEpoch)],
        new(5, "basic", "Cơ bản", "active", null, 1000000m, "VND", 11, DateTime.UnixEpoch, DateTime.UnixEpoch),
        null, 25);

    [Theory]
    [InlineData(null, 401)]
    [InlineData("customer", 403)]
    [InlineData("bakery", 403)]
    [InlineData("admin", 200)]
    public async Task Context_is_admin_only_and_returns_safe_snapshot(string? role, int expected)
    {
        using var app = new TestApp();
        app.Onboarding.ReviewContext = Context();
        using var client = app.CreateApiClient();
        if (role is not null)
        {
            app.AddUser("actor@example.test", Password, role);
            (await client.LoginAsync("actor@example.test", Password)).EnsureSuccessStatusCode();
        }
        var response = await client.GetAsync(Url);
        Assert.Equal(expected, (int)response.StatusCode);
        if (expected != 200) return;
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.Equal(new[] { "lastReviewEventId", "owners", "profile", "reviewVersion", "selectedPlan", "trial" }, json.RootElement.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(new[] { "email", "emailVerifiedAt", "fullName", "status", "userId" }, json.RootElement.GetProperty("owners")[0].EnumerateObject().Select(p => p.Name).Order());
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Context().ReviewVersion, json.RootElement.GetProperty("reviewVersion").GetString());
        Assert.Empty(app.Onboarding.Calls); // Read does not call any onboarding mutation.
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-11-03")]
    [InlineData("v1_bad")]
    public async Task Missing_or_malformed_version_is_400_before_store(string? reviewVersion)
    {
        using var app = new TestApp();
        app.AddUser("actor@example.test", Password, "admin");
        using var client = app.CreateApiClient();
        (await client.LoginAsync("actor@example.test", Password)).EnsureSuccessStatusCode();
        var response = await client.PostAsync("/api/admin/bakeries/7/review", new { decision = "approve", reviewVersion }, await client.GetCsrfTokenAsync());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("reviewVersion", out _));
        Assert.Equal(0, app.Onboarding.Count(nameof(IBakeryOnboardingStore.ReviewAsync)));
    }

    [Fact]
    public async Task Valid_version_is_forwarded_exactly_and_context_missing_is_404()
    {
        using var app = new TestApp();
        app.AddUser("actor@example.test", Password, "admin");
        using var client = app.CreateApiClient();
        (await client.LoginAsync("actor@example.test", Password)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Url)).StatusCode);
        var version = Context().ReviewVersion;
        app.Onboarding.ReviewResult = ReviewOutcome.SnapshotChanged;
        var response = await client.PostAsync("/api/admin/bakeries/7/review", new ReviewDecisionRequest("approve", null, version), await client.GetCsrfTokenAsync());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(version, app.Onboarding.LastReviewVersion);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("REVIEW_SNAPSHOT_CHANGED", json.RootElement.GetProperty("code").GetString());
    }
}
