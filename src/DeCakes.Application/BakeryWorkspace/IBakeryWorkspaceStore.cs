using DeCakes.Application.DesignRequests;

namespace DeCakes.Application.BakeryWorkspace;

/// <summary>
/// Đọc và phản hồi yêu cầu của tiệm theo góc nhìn thành viên. Mọi truy vấn tự kiểm tra tư cách thành viên active của
/// <c>userId</c>: bakeryId từ route không bao giờ được coi là bằng chứng có quyền.
/// </summary>
public interface IBakeryWorkspaceStore
{
    Task<IReadOnlyList<WorkspaceBakeryDto>> ListMemberBakeriesAsync(long userId, CancellationToken cancellationToken);

    Task<bool> IsActiveMemberAsync(long userId, long bakeryId, CancellationToken cancellationToken);

    /// <summary>Null khi tiệm không tồn tại hoặc user không phải thành viên active.</summary>
    Task<PagedResult<BakeryInboxItemDto>?> ListInboxAsync(
        long userId, long bakeryId, string? status, string? requestStatus, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Null khi user không phải thành viên active, hoặc yêu cầu không tồn tại/chưa gửi đến tiệm.</summary>
    Task<BakeryInboxRequestDto?> FindInboxRequestAsync(long userId, long bakeryId, long requestId, CancellationToken cancellationToken);

    /// <summary>Đổi pending → viewed bằng một câu UPDATE; mọi trạng thái khác giữ nguyên nên gọi lặp an toàn.</summary>
    Task MarkViewedAsync(long userId, long bakeryId, long requestId, CancellationToken cancellationToken);

    /// <summary>Từ chối qua sp_decline_request (tự quản lý transaction, không retry).</summary>
    Task<RespondRequestOutcome> DeclineAsync(long userId, long bakeryId, long requestId, string reason, CancellationToken cancellationToken);
}

/// <summary>Kết quả tiệm phản hồi yêu cầu, từ kiểm tra phạm vi hoặc mã SIGNAL của sp_decline_request.</summary>
public enum RespondRequestOutcome
{
    Saved,
    BakeryNotFound,       // không phải thành viên active
    RequestNotFound,      // không tồn tại hoặc chưa gửi đến tiệm
    InvalidArgument,
    ReasonRequired,       // DECLINE_REASON_REQUIRED
    AlreadyDeclined,      // REQUEST_DECLINED_BY_BAKERY
    RequestNotOpen,       // REQUEST_NOT_OPEN
    QuoteMustBeWithdrawn, // QUOTE_MUST_BE_WITHDRAWN
}
