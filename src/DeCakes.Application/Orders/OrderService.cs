using DeCakes.Application.Accounts;
using DeCakes.Application.Common;
using DeCakes.Application.DesignRequests;
using DeCakes.Domain.Orders;

namespace DeCakes.Application.Orders;

public interface IOrderService
{
    Task<ListOrdersResult> ListForCustomerAsync(
        long customerId, string? status, int? page, int? pageSize, CancellationToken cancellationToken);

    Task<OrderReadResult> GetForCustomerAsync(long customerId, long orderId, CancellationToken cancellationToken);

    Task<OrderReadResult> GetForCustomerRequestAsync(long customerId, long requestId, CancellationToken cancellationToken);

    Task<ListOrdersResult> ListForBakeryAsync(
        long actorUserId, long bakeryId, string? status, int? page, int? pageSize, CancellationToken cancellationToken);

    Task<OrderReadResult> GetForBakeryAsync(long actorUserId, long bakeryId, long orderId, CancellationToken cancellationToken);

    Task<SaveOrderResult> AcceptAsync(
        long customerId, long requestId, long quoteId, OrderContactInput input, CancellationToken cancellationToken);

    Task<SaveOrderResult> DecideAsync(
        long actorUserId, long bakeryId, long orderId, OrderDecisionInput input, CancellationToken cancellationToken);

    Task<SaveOrderResult> CancelForCustomerAsync(long customerId, long orderId, CancelOrderInput input, CancellationToken cancellationToken);

    Task<SaveOrderResult> ReportUndeliveredAsync(long customerId, long orderId, CancellationToken cancellationToken);

    Task<SaveOrderResult> MarkReadyAsync(long actorUserId, long bakeryId, long orderId, CancellationToken cancellationToken);

    Task<SaveOrderResult> CompleteAsync(long actorUserId, long bakeryId, long orderId, CancellationToken cancellationToken);

    Task<SaveOrderResult> CancelForBakeryAsync(
        long actorUserId, long bakeryId, long orderId, BakeryCancelOrderInput input, CancellationToken cancellationToken);
}

public abstract record ListOrdersResult
{
    public sealed record Ok(OrderListResult Result) : ListOrdersResult;

    public sealed record ValidationFailed(IReadOnlyDictionary<string, string[]> Errors) : ListOrdersResult;
}

public abstract record SaveOrderResult
{
    /// <summary>Đơn vừa tạo hoặc vừa được quyết định, đọc lại sau CALL trong phạm vi của actor.</summary>
    public sealed record Saved(OrderDto Order) : SaveOrderResult;

    public sealed record ValidationFailed(IReadOnlyDictionary<string, string[]> Errors) : SaveOrderResult;

    public sealed record Rejected(OrderWriteOutcome Reason) : SaveOrderResult;
}

public sealed class OrderService(IOrderStore store) : IOrderService
{
    private const int PhoneMinDigits = 8;
    private const int PhoneMaxDigits = 15;

    public Task<ListOrdersResult> ListForCustomerAsync(
        long customerId, string? status, int? page, int? pageSize, CancellationToken cancellationToken) =>
        ListAsync(status, page, pageSize, (filter, number, size) =>
            store.ListForCustomerAsync(customerId, filter, number, size, cancellationToken));

    public Task<OrderReadResult> GetForCustomerAsync(long customerId, long orderId, CancellationToken cancellationToken) =>
        store.FindForCustomerAsync(customerId, orderId, cancellationToken);

    public Task<OrderReadResult> GetForCustomerRequestAsync(long customerId, long requestId, CancellationToken cancellationToken) =>
        store.FindForCustomerRequestAsync(customerId, requestId, cancellationToken);

    public Task<ListOrdersResult> ListForBakeryAsync(
        long actorUserId, long bakeryId, string? status, int? page, int? pageSize, CancellationToken cancellationToken) =>
        ListAsync(status, page, pageSize, (filter, number, size) =>
            store.ListForBakeryAsync(actorUserId, bakeryId, filter, number, size, cancellationToken));

    public Task<OrderReadResult> GetForBakeryAsync(long actorUserId, long bakeryId, long orderId, CancellationToken cancellationToken) =>
        store.FindForBakeryAsync(actorUserId, bakeryId, orderId, cancellationToken);

    public async Task<SaveOrderResult> AcceptAsync(
        long customerId, long requestId, long quoteId, OrderContactInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (NormalizeContact(input, errors) is not { } contact) return new SaveOrderResult.ValidationFailed(errors);

        return await ReadBackAsync(await store.AcceptAsync(customerId, requestId, quoteId, contact, cancellationToken),
            id => store.FindForCustomerAsync(customerId, id, cancellationToken));
    }

    public async Task<SaveOrderResult> DecideAsync(
        long actorUserId, long bakeryId, long orderId, OrderDecisionInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var reason = ReasonText.Normalize(input.Reason, errors);
        switch (input.Decision)
        {
            case OrderDecisions.Confirm when reason is not null:
                errors["reason"] = ["Chỉ gửi lý do khi từ chối đơn."];
                break;
            case OrderDecisions.Reject when reason is null:
                errors.TryAdd("reason", ["Lý do từ chối là bắt buộc."]);
                break;
            case OrderDecisions.Confirm or OrderDecisions.Reject:
                break;
            default:
                errors["decision"] = ["decision phải là confirm hoặc reject."];
                break;
        }

        if (errors.Count > 0) return new SaveOrderResult.ValidationFailed(errors);

        var result = await store.DecideAsync(actorUserId, bakeryId, orderId, input.Decision!, reason, cancellationToken);
        return await ReadBackAsync(result, id => store.FindForBakeryAsync(actorUserId, bakeryId, id, cancellationToken));
    }

    public async Task<SaveOrderResult> CancelForCustomerAsync(
        long customerId, long orderId, CancelOrderInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var reason = ReasonText.Normalize(input.Reason, errors);
        if (errors.Count > 0) return new SaveOrderResult.ValidationFailed(errors);

        return await ReadBackAsync(await store.CancelForCustomerAsync(customerId, orderId, reason, cancellationToken),
            id => store.FindForCustomerAsync(customerId, id, cancellationToken));
    }

    public async Task<SaveOrderResult> ReportUndeliveredAsync(long customerId, long orderId, CancellationToken cancellationToken) =>
        await ReadBackAsync(await store.ReportUndeliveredAsync(customerId, orderId, cancellationToken),
            id => store.FindForCustomerAsync(customerId, id, cancellationToken));

    public async Task<SaveOrderResult> MarkReadyAsync(long actorUserId, long bakeryId, long orderId, CancellationToken cancellationToken) =>
        await ReadBackAsync(await store.MarkReadyAsync(actorUserId, bakeryId, orderId, cancellationToken),
            id => store.FindForBakeryAsync(actorUserId, bakeryId, id, cancellationToken));

    public async Task<SaveOrderResult> CompleteAsync(long actorUserId, long bakeryId, long orderId, CancellationToken cancellationToken) =>
        await ReadBackAsync(await store.CompleteAsync(actorUserId, bakeryId, orderId, cancellationToken),
            id => store.FindForBakeryAsync(actorUserId, bakeryId, id, cancellationToken));

    public async Task<SaveOrderResult> CancelForBakeryAsync(
        long actorUserId, long bakeryId, long orderId, BakeryCancelOrderInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var detail = ReasonText.Normalize(input.Detail, errors, "detail");
        if (detail is null) errors.TryAdd("detail", ["Chi tiết hủy đơn là bắt buộc."]);
        if (!BakeryCancelReasons.IsKnown(input.ReasonCode))
        {
            errors["reasonCode"] = ["reasonCode phải là customer_request, bakery_unable hoặc customer_no_show."];
        }

        if (errors.Count > 0) return new SaveOrderResult.ValidationFailed(errors);

        return await ReadBackAsync(
            await store.CancelForBakeryAsync(actorUserId, bakeryId, orderId, input.ReasonCode!, detail!, cancellationToken),
            id => store.FindForBakeryAsync(actorUserId, bakeryId, id, cancellationToken));
    }

    // Cùng quy tắc ký tự với tài khoản; thêm bắt buộc và 8–15 chữ số để tiệm gọi được.
    private static OrderContact? NormalizeContact(OrderContactInput input, Dictionary<string, string[]> errors)
    {
        var rules = new Dictionary<string, string[]>();
        var name = AccountService.NormalizeFullName(input.RecipientName, rules);
        if (rules.Count > 0) errors["recipientName"] = [$"Tên người nhận là bắt buộc và tối đa {AccountService.FullNameMaxLength} ký tự."];

        var phone = AccountService.NormalizePhone(input.RecipientPhone, "recipientPhone", errors);
        if (phone is null || (!errors.ContainsKey("recipientPhone") && phone.Count(char.IsAsciiDigit) is < PhoneMinDigits or > PhoneMaxDigits))
        {
            errors["recipientPhone"] = [$"Số điện thoại là bắt buộc và phải có từ {PhoneMinDigits} đến {PhoneMaxDigits} chữ số."];
        }

        return errors.Count == 0 ? new OrderContact(name!, phone!) : null;
    }

    // Procedure không trả result set: đọc lại đơn theo đúng phạm vi của actor; không đọc lại được thì không coi là thành công.
    private static async Task<SaveOrderResult> ReadBackAsync(OrderWriteResult result, Func<long, Task<OrderReadResult>> read)
    {
        if (result.Outcome != OrderWriteOutcome.Saved) return new SaveOrderResult.Rejected(result.Outcome);

        var id = result.OrderId ?? throw new InvalidOperationException("Store không trả id đơn đã ghi.");
        return await read(id) is { Outcome: OrderReadOutcome.Found, Order: { } order }
            ? new SaveOrderResult.Saved(order)
            : throw new InvalidOperationException("Không đọc lại được đơn vừa ghi.");
    }

    private static async Task<ListOrdersResult> ListAsync(
        string? status, int? page, int? pageSize, Func<string?, int, int, Task<OrderListResult>> query)
    {
        var errors = new Dictionary<string, string[]>();
        var filter = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
        if (filter is not null && !OrderStatuses.IsKnown(filter))
        {
            errors["status"] = ["Trạng thái phải là pending_confirmation, confirmed, rejected_by_bakery, ready, picked_up hoặc cancelled."];
        }

        var (number, size) = Paging.Normalize(page, pageSize, errors);
        if (errors.Count > 0) return new ListOrdersResult.ValidationFailed(errors);

        return new ListOrdersResult.Ok(await query(filter, number, size));
    }
}
