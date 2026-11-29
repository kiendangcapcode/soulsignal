using SoulSignal.Models;

namespace SoulSignal.ViewModels;

// Trang VIP nhận gói, hạn thuê bao, đơn gần đây và điều kiện mở thanh toán mô phỏng.
public class VipIndexViewModel
{
    public VipPlan? Plan { get; init; }
    public DateTimeOffset? EndsAt { get; init; }
    public DateTimeOffset? LastExpiredAt { get; init; }
    public Guid RequestId { get; init; }
    public bool CheckoutEnabled { get; init; }
    public IReadOnlyList<VipOrderViewModel> Orders { get; init; } = [];
}

public record VipOrderViewModel(int Id, string PlanName, decimal Amount, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, DemoOrderStatus Status)
{
    // Mã dùng để đối chiếu nội dung chuyển khoản mô phỏng với đơn.
    public string Code => $"SSVIP{Id:000000}";
}
