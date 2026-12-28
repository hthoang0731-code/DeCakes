using DeCakes.Application.Common;
using DeCakes.Application.DesignRequests;
using DeCakes.Domain.BakeryWorkspace;
using DeCakes.Domain.DesignRequests;

namespace DeCakes.Application.BakeryWorkspace;

/// <summary>Inbox của tiệm. GET không ghi; giao diện gọi MarkViewed riêng khi mở chi tiết.</summary>
public interface IBakeryWorkspaceService
{
    Task<IReadOnlyList<WorkspaceBakeryDto>> ListBakeriesAsync(long userId, CancellationToken cancellationToken);

    Task<BakeryInboxListResult> ListInboxAsync(
        long userId, long bakeryId, string? status, string? requestStatus, int? page, int? pageSize, CancellationToken cancellationToken);

    Task<BakeryInboxRequestResult> GetInboxRequestAsync(long userId, long bakeryId, long requestId, CancellationToken cancellationToken);

    /// <summary>Saved, BakeryNotFound hoặc RequestNotFound. Gọi lặp an toàn.</summary>
    Task<RespondRequestOutcome> MarkViewedAsync(long userId, long bakeryId, long requestId, CancellationToken cancellationToken);

    Task<DeclineRequestResult> DeclineAsync(
        long userId, long bakeryId, long requestId, DeclineRequestInput input, CancellationToken cancellationToken);
}

public abstract record DeclineRequestResult
{
    public sealed record Declined(BakeryInboxRequestDto Request) : DeclineRequestResult;

    public sealed record ValidationFailed(IReadOnlyDictionary<string, string[]> Errors) : DeclineRequestResult;

    public sealed record Failed(RespondRequestOutcome Reason) : DeclineRequestResult;
}

public abstract record BakeryInboxListResult
{
    public sealed record Ok(PagedResult<BakeryInboxItemDto> Page) : BakeryInboxListResult;

    public sealed record ValidationFailed(IReadOnlyDictionary<string, string[]> Errors) : BakeryInboxListResult;

    /// <summary>Tiệm không tồn tại hoặc user không phải thành viên active.</summary>
    public sealed record BakeryNotFound : BakeryInboxListResult;
}

public abstract record BakeryInboxRequestResult
{
    public sealed record Ok(BakeryInboxRequestDto Request) : BakeryInboxRequestResult;

    /// <summary>Tiệm không tồn tại hoặc user không phải thành viên active.</summary>
    public sealed record BakeryNotFound : BakeryInboxRequestResult;

    /// <summary>Yêu cầu không tồn tại hoặc chưa được gửi đến tiệm này.</summary>
    public sealed record RequestNotFound : BakeryInboxRequestResult;
}

public sealed class BakeryWorkspaceService(IBakeryWorkspaceStore store, TimeProvider timeProvider) : IBakeryWorkspaceService
{
    public Task<IReadOnlyList<WorkspaceBakeryDto>> ListBakeriesAsync(long userId, CancellationToken cancellationToken) =>
        store.ListMemberBakeriesAsync(userId, cancellationToken);

    public async Task<BakeryInboxListResult> ListInboxAsync(
        long userId, long bakeryId, string? status, string? requestStatus, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var normalizedStatus = Normalize(status);
        if (normalizedStatus is not null && !RequestBakeryStatuses.IsKnown(normalizedStatus))
        {
            errors["status"] = ["status phải là pending, viewed, quoted hoặc declined."];
        }

        var normalizedRequestStatus = Normalize(requestStatus);
        if (normalizedRequestStatus is not null && !DesignRequestStatuses.IsKnown(normalizedRequestStatus))
        {
            errors["requestStatus"] = ["requestStatus phải là draft, open, ordered hoặc cancelled."];
        }

        var (pageNumber, size) = Paging.Normalize(page, pageSize, errors);
        if (errors.Count > 0)
        {
            return new BakeryInboxListResult.ValidationFailed(errors);
        }

        var result = await store.ListInboxAsync(
            userId, bakeryId, normalizedStatus, normalizedRequestStatus, pageNumber, size, cancellationToken);
        if (result is null) return new BakeryInboxListResult.BakeryNotFound();

        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new BakeryInboxListResult.Ok(result with
        {
            Items = result.Items.Select(i => i with { Outcome = Outcome(i.Outcome, i.RequestStatus, i.PickupAt, now) }).ToList(),
        });
    }

    public async Task<BakeryInboxRequestResult> GetInboxRequestAsync(
        long userId, long bakeryId, long requestId, CancellationToken cancellationToken)
    {
        if (await store.FindInboxRequestAsync(userId, bakeryId, requestId, cancellationToken) is { } request)
        {
            return new BakeryInboxRequestResult.Ok(request with
            {
                Outcome = Outcome(request.Outcome, request.RequestStatus, request.PickupAt, timeProvider.GetUtcNow().UtcDateTime),
            });
        }

        // Truy vấn đọc đã tự kiểm tra thành viên; lần kiểm tra này chỉ để chọn mã lỗi.
        return await store.IsActiveMemberAsync(userId, bakeryId, cancellationToken)
            ? new BakeryInboxRequestResult.RequestNotFound()
            : new BakeryInboxRequestResult.BakeryNotFound();
    }

    public async Task<RespondRequestOutcome> MarkViewedAsync(long userId, long bakeryId, long requestId, CancellationToken cancellationToken)
    {
        switch (await GetInboxRequestAsync(userId, bakeryId, requestId, cancellationToken))
        {
            case BakeryInboxRequestResult.BakeryNotFound: return RespondRequestOutcome.BakeryNotFound;
            case BakeryInboxRequestResult.RequestNotFound: return RespondRequestOutcome.RequestNotFound;
        }

        await store.MarkViewedAsync(userId, bakeryId, requestId, cancellationToken);
        return RespondRequestOutcome.Saved;
    }

    public async Task<DeclineRequestResult> DeclineAsync(
        long userId, long bakeryId, long requestId, DeclineRequestInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var reason = ReasonText.Normalize(input.Reason, errors);
        if (reason is null) errors.TryAdd("reason", ["Lý do từ chối là bắt buộc."]);
        if (errors.Count > 0) return new DeclineRequestResult.ValidationFailed(errors);

        var outcome = await store.DeclineAsync(userId, bakeryId, requestId, reason!, cancellationToken);
        if (outcome != RespondRequestOutcome.Saved) return new DeclineRequestResult.Failed(outcome);

        return await GetInboxRequestAsync(userId, bakeryId, requestId, cancellationToken) is BakeryInboxRequestResult.Ok { Request: var request }
            ? new DeclineRequestResult.Declined(request)
            : throw new InvalidOperationException("Không đọc lại được yêu cầu vừa từ chối.");
    }

    // Store trả 'open' cho yêu cầu đang mở; quá hạn tính theo giờ server lúc trả lời.
    private static string Outcome(string outcome, string requestStatus, DateTime pickupAt, DateTime now) =>
        DesignRequestStatuses.IsOverdue(requestStatus, pickupAt, now) ? BakeryRequestOutcomes.Overdue : outcome;

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
