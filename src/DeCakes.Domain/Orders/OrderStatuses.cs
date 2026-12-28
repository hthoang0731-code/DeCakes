namespace DeCakes.Domain.Orders;

/// <summary>Giá trị hợp lệ của orders.status (chk_orders_status).</summary>
public static class OrderStatuses
{
    public const string PendingConfirmation = "pending_confirmation";
    public const string Confirmed = "confirmed";
    public const string RejectedByBakery = "rejected_by_bakery";
    public const string Ready = "ready";
    public const string PickedUp = "picked_up";
    public const string Cancelled = "cancelled";

    public static bool IsKnown(string? status) =>
        status is PendingConfirmation or Confirmed or RejectedByBakery or Ready or PickedUp or Cancelled;
}

/// <summary>Quyết định của tiệm cho đơn chờ xác nhận (tham số p_decision của sp_bakery_decide_order).</summary>
public static class OrderDecisions
{
    public const string Confirm = "confirm";
    public const string Reject = "reject";

    // Lý do từ chối theo quy tắc chung ReasonText (Application/Common).
}

/// <summary>Loại lý do tiệm chọn khi hủy đơn đã xác nhận (orders.cancel_reason_code).</summary>
public static class BakeryCancelReasons
{
    public const string CustomerRequest = "customer_request";
    public const string BakeryUnable = "bakery_unable";
    public const string CustomerNoShow = "customer_no_show";

    public static bool IsKnown(string? reason) => reason is CustomerRequest or BakeryUnable or CustomerNoShow;
}
