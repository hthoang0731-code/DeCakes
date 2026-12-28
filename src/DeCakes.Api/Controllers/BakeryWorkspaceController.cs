using System.Globalization;
using System.Security.Claims;
using DeCakes.Api.Authentication;
using DeCakes.Application.BakeryWorkspace;
using DeCakes.Application.DesignRequests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DeCakes.Api.Controllers;

/// <summary>
/// Không gian làm việc của thành viên tiệm: tiệm của tôi, inbox yêu cầu, ghi nhận đã xem và từ chối yêu cầu.
/// Thao tác ghi cần CSRF (filter toàn cục). Không phải Catalog công khai.
/// Quyền theo từng tiệm được kiểm tra trong truy vấn của store, không ở controller.
/// </summary>
[ApiController]
[Route("api/bakery-workspace/bakeries")]
[Authorize(Policy = AuthPolicies.Bakery)]
public class BakeryWorkspaceController(IBakeryWorkspaceService service) : ControllerBase
{
    // User id luôn lấy từ claim của cookie đã kiểm tra; bakeryId từ route chỉ là tham số tra cứu.
    private long UserId => long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

    [HttpGet]
    [ProducesResponseType<IReadOnlyList<WorkspaceBakeryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListBakeries(CancellationToken cancellationToken) =>
        Ok(await service.ListBakeriesAsync(UserId, cancellationToken));

    [HttpGet("{bakeryId:long:min(1)}/requests")]
    [ProducesResponseType<PagedResult<BakeryInboxItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListRequests(
        long bakeryId,
        [FromQuery] string? status,
        [FromQuery] string? requestStatus,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken) =>
        await service.ListInboxAsync(UserId, bakeryId, status, requestStatus, page, pageSize, cancellationToken) switch
        {
            BakeryInboxListResult.Ok ok => Ok(ok.Page),
            BakeryInboxListResult.ValidationFailed failed =>
                ValidationProblem(new ValidationProblemDetails(failed.Errors.ToDictionary(e => e.Key, e => e.Value))),
            BakeryInboxListResult.BakeryNotFound => BakeryNotFound(),
            var other => throw new InvalidOperationException($"Kết quả không mong đợi: {other.GetType().Name}"),
        };

    [HttpGet("{bakeryId:long:min(1)}/requests/{requestId:long:min(1)}")]
    [ProducesResponseType<BakeryInboxRequestDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRequest(long bakeryId, long requestId, CancellationToken cancellationToken) =>
        await service.GetInboxRequestAsync(UserId, bakeryId, requestId, cancellationToken) switch
        {
            BakeryInboxRequestResult.Ok ok => Ok(ok.Request),
            BakeryInboxRequestResult.BakeryNotFound => BakeryNotFound(),
            // Không tồn tại và chưa gửi đến tiệm này dùng chung 404.
            BakeryInboxRequestResult.RequestNotFound => Coded(StatusCodes.Status404NotFound, "REQUEST_NOT_FOUND", "Không tìm thấy yêu cầu."),
            var other => throw new InvalidOperationException($"Kết quả không mong đợi: {other.GetType().Name}"),
        };

    /// <summary>Ghi nhận tiệm đã mở chi tiết yêu cầu (pending → viewed). Gọi lặp trả 204 như cũ và không đổi trạng thái khác.</summary>
    [HttpPost("{bakeryId:long:min(1)}/requests/{requestId:long:min(1)}/viewed")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkViewed(long bakeryId, long requestId, CancellationToken cancellationToken) =>
        await service.MarkViewedAsync(UserId, bakeryId, requestId, cancellationToken) is var outcome && outcome == RespondRequestOutcome.Saved
            ? NoContent()
            : RespondError(outcome);

    /// <summary>Từ chối yêu cầu, lý do bắt buộc và khách xem được. Đã có báo giá hiện hành thì phải rút trước.</summary>
    [HttpPost("{bakeryId:long:min(1)}/requests/{requestId:long:min(1)}/decline")]
    [ProducesResponseType<BakeryInboxRequestDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Decline(
        long bakeryId, long requestId, DeclineRequestInput input, CancellationToken cancellationToken) =>
        await service.DeclineAsync(UserId, bakeryId, requestId, input, cancellationToken) switch
        {
            DeclineRequestResult.Declined declined => Ok(declined.Request),
            DeclineRequestResult.ValidationFailed failed =>
                ValidationProblem(new ValidationProblemDetails(failed.Errors.ToDictionary(e => e.Key, e => e.Value))),
            DeclineRequestResult.Failed failed => RespondError(failed.Reason),
            var other => throw new InvalidOperationException($"Kết quả không mong đợi: {other.GetType().Name}"),
        };

    private ObjectResult RespondError(RespondRequestOutcome outcome) => outcome switch
    {
        RespondRequestOutcome.BakeryNotFound => BakeryNotFound(),
        RespondRequestOutcome.RequestNotFound => Coded(StatusCodes.Status404NotFound, "REQUEST_NOT_FOUND", "Không tìm thấy yêu cầu."),
        RespondRequestOutcome.InvalidArgument => Coded(StatusCodes.Status400BadRequest, "INVALID_ARGUMENT", "Tham số không hợp lệ."),
        RespondRequestOutcome.ReasonRequired => Coded(StatusCodes.Status400BadRequest, "DECLINE_REASON_REQUIRED", "Lý do từ chối là bắt buộc."),
        RespondRequestOutcome.AlreadyDeclined => Coded(StatusCodes.Status409Conflict, "REQUEST_DECLINED_BY_BAKERY", "Tiệm đã từ chối yêu cầu này."),
        RespondRequestOutcome.RequestNotOpen => Coded(StatusCodes.Status409Conflict, "REQUEST_NOT_OPEN", "Yêu cầu không còn mở."),
        RespondRequestOutcome.QuoteMustBeWithdrawn => Coded(StatusCodes.Status409Conflict, "QUOTE_MUST_BE_WITHDRAWN",
            "Tiệm đang có báo giá cho yêu cầu này; rút báo giá trước khi từ chối."),
        _ => throw new InvalidOperationException($"Kết quả phản hồi không xác định: {outcome}"),
    };

    // Tiệm không tồn tại và user không phải thành viên active dùng chung 404 để không lộ sự tồn tại của tiệm.
    private ObjectResult BakeryNotFound() =>
        Coded(StatusCodes.Status404NotFound, "BAKERY_NOT_FOUND", "Không tìm thấy tiệm bánh.");

    private ObjectResult Coded(int status, string code, string title)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: status, title: title);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
