namespace DeCakes.Application.Orders;

/// <summary>
/// Đơn và bản chốt, đọc từ orders.agreed_* (không dựng lại từ báo giá, yêu cầu hay ảnh hiện tại). Không gồm customer_id,
/// người quyết định hay URL ảnh (cơ chế phục vụ ảnh riêng tư chưa chốt); ảnh chỉ có metadata.
/// BakeryName là tên hiện tại của tiệm, không thuộc bản chốt.
/// </summary>
public sealed record OrderDto(
    long Id,
    long RequestId,
    long QuoteId,
    long BakeryId,
    string BakeryName,
    string Status,
    long AgreedQuoteRevisionNo,
    decimal AgreedPrice,
    string Currency,
    DateTime AgreedPickupAt,
    string? AgreedSizeDescription,
    int? AgreedServings,
    string AgreedFlavor,
    string AgreedDecorationDescription,
    string? AgreedInscriptionText,
    string? AgreedNote,
    long? AgreedDesignAssetId,
    string? AgreedDesignAssetKind,
    long? AgreedDesignVersionNo,
    DateTime? BakeryDecidedAt,
    string? RejectionReason,
    DateTime? PickedUpAt,
    DateTime? CancelledAt,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    /// <summary>
    /// Người nhận và số điện thoại khách nhập khi chọn báo giá. Khách luôn thấy; tiệm chỉ nhận được sau khi đã xác nhận đơn,
    /// trước đó store trả null. Đơn tạo trước V010 cũng là null.
    /// </summary>
    public string? RecipientName { get; init; }

    public string? RecipientPhone { get; init; }

    /// <summary>Số điện thoại công khai hiện tại của tiệm; chỉ trả cho khách.</summary>
    public string? BakeryPhone { get; init; }

    // Record tự sinh ToString() in mọi thuộc tính: không để số điện thoại lọt vào log hay thông báo lỗi.
    public override string ToString() => $"OrderDto {{ Id = {Id}, Status = {Status} }}";
}

/// <summary>Người nhận và số điện thoại khách xác nhận khi chọn báo giá; cả hai bắt buộc.</summary>
public sealed record OrderContactInput(string? RecipientName, string? RecipientPhone)
{
    public override string ToString() => nameof(OrderContactInput);
}

/// <summary>Liên hệ đã được service kiểm tra.</summary>
public sealed record OrderContact(string RecipientName, string RecipientPhone)
{
    public override string ToString() => nameof(OrderContact);
}

/// <summary>
/// Quyết định của tiệm: decision là "confirm" hoặc "reject". Reason bắt buộc khi reject; khi confirm phải bỏ trống
/// (chuỗi rỗng/khoảng trắng coi như không gửi), lý do có nội dung bị từ chối thay vì âm thầm bỏ qua.
/// </summary>
public sealed record OrderDecisionInput(string? Decision, string? Reason);
