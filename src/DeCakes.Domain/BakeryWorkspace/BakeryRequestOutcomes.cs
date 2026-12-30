namespace DeCakes.Domain.BakeryWorkspace;

/// <summary>
/// Yêu cầu nhìn từ một tiệm đã nhận. Không nêu tên tiệm hay giá được chọn. design_requests.status 'cancelled' có hai nguồn:
/// khách hủy khi chưa có đơn, hoặc đơn bị từ chối/hủy; phân biệt bằng việc yêu cầu có đơn hay không.
/// </summary>
public static class BakeryRequestOutcomes
{
    public const string Open = "open";
    public const string Overdue = "overdue";
    public const string CustomerCancelled = "customer_cancelled";
    public const string ChoseOther = "chose_other";
    public const string OrderedHere = "ordered_here";
}
