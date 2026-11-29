using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace SoulSignal.Models;

// Bổ sung tên hiển thị và nguồn phân phối vào tài khoản ASP.NET Core Identity.
public class ApplicationUser : IdentityUser
{
    [Required, MaxLength(80)]
    public string DisplayName { get; set; } = string.Empty;
    public int? DistributorId { get; set; }
    public Distributor? Distributor { get; set; }
}

// Dùng chung tên vai trò khi cấp quyền và kiểm tra action.
public static class AppRoles
{
    public const string Listener = "Listener";
    public const string Admin = "Admin";
    public const string Distributor = "Distributor";
}
