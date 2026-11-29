using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulSignal.Models;
using SoulSignal.Services;

namespace SoulSignal.Controllers;

// Chỉ người có quyền tải nhạc được tạo và theo dõi lượt xử lý.
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Distributor)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class UploadProgressController(UploadProgressStore progress) : Controller
{
    // Tạo mã theo dõi cho tài khoản trước khi giao diện gửi tệp lên.
    [HttpPost]
    public IActionResult Start()
    {
        var id = progress.Start(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return id is null ? StatusCode(429, new { message = "Có quá nhiều lượt tải đang mở. Vui lòng đợi rồi thử lại." })
            : Json(new { uploadId = id });
    }

    // Trả trạng thái mới nhất cho lượt còn hiệu lực của chính người gọi.
    [HttpGet]
    public IActionResult Status(string id)
    {
        var state = progress.Get(id, User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return state is null ? NotFound() : Json(state);
    }

    // Phát tín hiệu hủy để bước xử lý đang chạy có thể dừng qua token đã liên kết.
    [HttpPost]
    public IActionResult Cancel(string id)
    {
        var state = progress.Cancel(id, User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return state is null ? NotFound() : Json(state);
    }
}
