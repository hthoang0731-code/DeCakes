using DeCakes.Application.BakeryWorkspace;
using DeCakes.Application.DesignRequests;

namespace DeCakes.Infrastructure.DesignRequests;

/// <summary>
/// Allowlist mã SIGNAL (SQLSTATE 45000) riêng cho sp_cancel_design_request và sp_decline_request (migrations/V008), gồm các
/// guard mà procedure đó gọi. Mã ngoài danh sách không được ánh xạ và lan ra thành lỗi 500 đã che.
/// </summary>
internal static class RequestResponseProcedureErrors
{
    public const string SqlState = "45000";

    public static readonly IReadOnlyDictionary<string, CancelRequestOutcome> Cancel = new Dictionary<string, CancelRequestOutcome>(StringComparer.Ordinal)
    {
        ["INVALID_ARGUMENT"] = CancelRequestOutcome.InvalidArgument,
        ["REQUEST_NOT_FOUND"] = CancelRequestOutcome.RequestNotFound,
        ["NOT_REQUEST_OWNER"] = CancelRequestOutcome.RequestNotFound,
        ["REQUEST_NOT_OPEN"] = CancelRequestOutcome.RequestNotOpen,
        ["USER_NOT_FOUND"] = CancelRequestOutcome.AccountNotAllowed,
        ["USER_NOT_ACTIVE"] = CancelRequestOutcome.AccountNotAllowed,
        ["USER_NOT_CUSTOMER"] = CancelRequestOutcome.AccountNotAllowed,
    };

    public static readonly IReadOnlyDictionary<string, RespondRequestOutcome> Decline = new Dictionary<string, RespondRequestOutcome>(StringComparer.Ordinal)
    {
        ["INVALID_ARGUMENT"] = RespondRequestOutcome.InvalidArgument,
        ["DECLINE_REASON_REQUIRED"] = RespondRequestOutcome.ReasonRequired,
        ["REQUEST_NOT_FOUND"] = RespondRequestOutcome.RequestNotFound,
        ["REQUEST_NOT_SENT_TO_BAKERY"] = RespondRequestOutcome.RequestNotFound,
        ["USER_NOT_FOUND"] = RespondRequestOutcome.BakeryNotFound,
        ["USER_NOT_ACTIVE"] = RespondRequestOutcome.BakeryNotFound,
        ["NOT_BAKERY_MEMBER"] = RespondRequestOutcome.BakeryNotFound,
        ["REQUEST_DECLINED_BY_BAKERY"] = RespondRequestOutcome.AlreadyDeclined,
        ["REQUEST_NOT_OPEN"] = RespondRequestOutcome.RequestNotOpen,
        ["QUOTE_MUST_BE_WITHDRAWN"] = RespondRequestOutcome.QuoteMustBeWithdrawn,
    };

    public static bool TryMap<T>(IReadOnlyDictionary<string, T> allowlist, string? sqlState, string? message, out T? outcome)
    {
        outcome = default;
        return sqlState == SqlState && message is not null && allowlist.TryGetValue(message, out outcome);
    }
}
