using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SoulSignal.Data;
using SoulSignal.Models;
using SoulSignal.Services;

var builder = WebApplication.CreateBuilder(args);
// Cho phép mỗi máy ghi đè cấu hình cục bộ bằng appsettings.Local.json (đã loại trừ trong .gitignore).
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();
// Kiểm tra token chống giả mạo cho các action thay đổi dữ liệu.
builder.Services.AddControllersWithViews(options =>
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
// Service nghiệp vụ được tạo theo yêu cầu. Kho tiến độ dùng chung giữa các yêu cầu upload và đọc trạng thái.
builder.Services.AddScoped<MediaUploadService>();
builder.Services.AddScoped<AudioProcessingService>();
builder.Services.AddScoped<LyricsService>();
builder.Services.AddScoped<VipEntitlements>();
builder.Services.AddSingleton<UploadProgressStore>();
// EF Core lấy chuỗi kết nối từ cấu hình và thử lại khi SQL Server gặp lỗi tạm thời.
builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(
    builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Chưa cấu hình ConnectionStrings:DefaultConnection."),
    sql => sql.EnableRetryOnFailure(3)));
// Identity quản lý tài khoản, mật khẩu dạng băm và vai trò lưu qua EF Core.
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 6;
        // Nới quy tắc thành phần mật khẩu để dùng được các tài khoản mẫu trong Development.
        if (builder.Environment.IsDevelopment())
        {
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
        }
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddClaimsPrincipalFactory<ApplicationUserClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();
// Cookie giữ phiên đăng nhập. Cấu hình đường dẫn cho trường hợp cần đăng nhập hoặc thiếu quyền.
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = ".SoulSignal.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
});
var app = builder.Build();
// Khi chạy demo, nâng cấp cấu trúc CSDL trước rồi mới tạo dữ liệu mẫu.
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.MigrateAsync();
    await DemoData.InitializeAsync(scope.ServiceProvider);
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "SAMEORIGIN";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next(context);
});
app.UseRouting();
// Xác định người dùng từ cookie trước khi kiểm tra quyền của action.
app.UseAuthentication();
app.UseAuthorization();
// Phục vụ tệp tĩnh và định tuyến yêu cầu theo dạng Controller/Action/Id.
app.MapStaticAssets();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();
app.Run();
