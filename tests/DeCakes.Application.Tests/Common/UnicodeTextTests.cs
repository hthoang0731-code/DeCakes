using DeCakes.Application.Accounts;
using DeCakes.Application.BakeryOnboarding;
using DeCakes.Application.Common;
using DeCakes.Application.DesignRequests;
using DeCakes.Application.Quotes;
using DeCakes.Application.Tests.Accounts;

namespace DeCakes.Application.Tests.Common;

/// <summary>
/// Dải dấu tổ hợp dài bị từ chối trước khi chuẩn hóa. Các chuỗi ở đây đều nằm trong giới hạn độ dài của trường,
/// nên chỉ quy tắc về dải dấu mới làm chúng bị từ chối; không kiểm tra bằng đo thời gian.
/// </summary>
public class UnicodeTextTests
{
    private const string ValidPassword = "mat-khau-du-dai-1";
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string TooManyMarks = WithMarks(UnicodeText.MaxConsecutiveMarks + 1);

    private static CancellationToken Ct => CancellationToken.None;

    // Hai dấu khác lớp tổ hợp xen kẽ: trường hợp buộc Normalize phải sắp xếp lại cả dải.
    private static string WithMarks(int count) => "a" + string.Concat(Enumerable.Range(0, count).Select(i => i % 2 == 0 ? '\u0301' : '\u0316'));

    [Fact]
    public void Decomposed_vietnamese_is_composed()
    {
        Assert.Equal("Tiếng Việt", UnicodeText.ToNfcOrNull("Tie\u0302\u0301ng Vie\u0323\u0302t"));
    }

    [Fact]
    public void Limit_applies_to_consecutive_marks_not_to_the_total()
    {
        var atLimit = WithMarks(UnicodeText.MaxConsecutiveMarks);

        Assert.NotNull(UnicodeText.ToNfcOrNull(atLimit));
        Assert.NotNull(UnicodeText.ToNfcOrNull(string.Concat(Enumerable.Repeat(atLimit, 100))));
        Assert.Null(UnicodeText.ToNfcOrNull(TooManyMarks));
        Assert.Null(UnicodeText.ToNfcOrNull("bình thường " + TooManyMarks + " bình thường"));
    }

    [Fact]
    public void Marks_outside_the_basic_plane_are_counted()
    {
        // U+1D165 là dấu tổ hợp, biểu diễn bằng cặp surrogate.
        Assert.Null(UnicodeText.ToNfcOrNull("a" + string.Concat(Enumerable.Repeat("\U0001D165", UnicodeText.MaxConsecutiveMarks + 1))));
    }

    [Fact]
    public async Task Login_fails_like_wrong_credentials_after_one_dummy_verification_without_lookup()
    {
        var store = new FakeUserStore();
        var hasher = new FakeHasher();

        var result = await new AccountService(store, hasher).LoginAsync(new LoginRequest(TooManyMarks + "@example.com", ValidPassword), Ct);

        Assert.IsType<LoginResult.InvalidCredentials>(result);
        Assert.Equal([(null, ValidPassword)], hasher.Verifications);
        Assert.Equal(0, store.FindByEmailCalls);
    }

    [Fact]
    public async Task Register_reports_email_and_full_name()
    {
        var store = new FakeUserStore();

        var result = await new AccountService(store, new FakeHasher())
            .RegisterAsync(new RegisterRequest(TooManyMarks + "@example.com", ValidPassword, TooManyMarks, null), Ct);

        Assert.Equal(["email", "fullName"], Assert.IsType<RegisterResult.ValidationFailed>(result).Errors.Keys.Order());
        Assert.Null(store.LastCreated);
    }

    [Fact]
    public void Forgot_password_reports_invalid_email()
    {
        Assert.NotNull(AccountSecurityService.ValidateForgotPassword(new(TooManyMarks + "@example.com")));
    }

    [Fact]
    public void Reason_is_rejected()
    {
        var errors = new Dictionary<string, string[]>();

        Assert.Null(ReasonText.Normalize(TooManyMarks, errors));
        Assert.Equal([UnicodeText.TooManyMarksMessage], errors["reason"]);
    }

    [Fact]
    public void Design_request_reports_every_text_field_even_optional_ones()
    {
        var errors = DesignRequestValidator.Validate(
            new DesignRequestInput(TooManyMarks, TooManyMarks, null, 500_000m, TooManyMarks, null, TooManyMarks, TooManyMarks,
                "2026-11-10T09:30:00+07:00", null) { HandoverNote = TooManyMarks }, Now).Errors;

        AssertTooManyMarks(errors, "flavor", "handoverNote", "ideaDescription", "inscriptionText", "sizeDescription", "title");
    }

    [Fact]
    public void Quote_reports_every_text_field_even_optional_ones()
    {
        var errors = QuoteValidator.Validate(
            new QuoteInput(2_500_000m, TooManyMarks, null, TooManyMarks, TooManyMarks, TooManyMarks, TooManyMarks,
                "2026-11-10T09:30:00+07:00", "2026-11-05T00:00:00Z", null), Now).Errors;

        AssertTooManyMarks(errors, "decorationDescription", "flavor", "inscriptionText", "note", "sizeDescription");
    }

    [Fact]
    public void Bakery_profile_reports_every_text_field_even_optional_ones()
    {
        var errors = new Dictionary<string, string[]>();

        Assert.Null(BakeryProfileRules.Normalize(new BakeryProfileInput(TooManyMarks, TooManyMarks, TooManyMarks, TooManyMarks, null), errors));

        AssertTooManyMarks(errors, "addressLine", "city", "description", "name");
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task Bakery_review_reason_is_rejected_before_the_store(string decision)
    {
        var service = new BakeryReviewService(store: null!, TimeProvider.System);

        var result = await service.ReviewAsync(1, 2, new ReviewDecisionRequest(decision, TooManyMarks, new string('a', 64)), Ct);

        Assert.Equal([UnicodeText.TooManyMarksMessage], result.Errors!["reason"]);
    }

    private static void AssertTooManyMarks(Dictionary<string, string[]> errors, params string[] fields)
    {
        Assert.Equal(fields, errors.Keys.Order());
        Assert.All(errors.Values, messages => Assert.Equal([UnicodeText.TooManyMarksMessage], messages));
    }
}
