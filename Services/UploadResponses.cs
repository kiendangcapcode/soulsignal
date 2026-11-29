using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace SoulSignal.Services;

public static class UploadResponses
{
    // Yêu cầu tải tệp bằng JavaScript dùng header này để nhận kết quả JSON.
    public static bool WantsJson(HttpRequest request) =>
        string.Equals(request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);

    // Chuyển lỗi kiểm tra dữ liệu thành danh sách tên trường và thông báo để giao diện gắn lỗi đúng ô.
    public static object Errors(ModelStateDictionary state) => state
        .SelectMany(field => field.Value?.Errors.Select(error => new
        {
            field = field.Key,
            message = string.IsNullOrWhiteSpace(error.ErrorMessage) ? "Thông tin chưa hợp lệ." : error.ErrorMessage
        }) ?? []).ToArray();
}
