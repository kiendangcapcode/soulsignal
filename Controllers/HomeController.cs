using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SoulSignal.Data;
using SoulSignal.Models;
using SoulSignal.Services;
using SoulSignal.ViewModels;

namespace SoulSignal.Controllers;

public class HomeController(ApplicationDbContext db, VipEntitlements vip, AudioProcessingService audio) : Controller
{
    // Danh mục chứa trạng thái VIP và yêu thích riêng của tài khoản đang xem.
    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string? q, int? genreId, string? artist, CancellationToken cancellationToken)
    {
        // Chuẩn hóa từ khóa và giới hạn độ dài trước khi dựng truy vấn.
        q = q?.Trim();
        if (q?.Length > 120) q = q[..120];
        artist = artist?.Trim();
        if (artist?.Length > 120) return BadRequest();

        // Danh mục công khai chỉ hiển thị bài đã được admin duyệt.
        var songs = db.Songs.AsNoTracking().Include(x => x.Genre).Include(x => x.Distributor)
            .Where(x => x.Status == SongStatus.Approved);
        // Lọc sơ bộ bằng Contains để tìm cả bài hợp tác nhiều nghệ sĩ, rồi khớp chính xác từng tên sau khi tải.
        if (!string.IsNullOrEmpty(artist)) songs = songs.Where(x => x.Artist.Contains(artist));
        if (!string.IsNullOrWhiteSpace(q))
            songs = songs.Where(x => x.Title.Contains(q) || x.Artist.Contains(q));
        if (genreId.HasValue) songs = songs.Where(x => x.GenreId == genreId);
        // Danh mục chung lấy tối đa 100 bài. Trang nghệ sĩ lấy toàn bộ kết quả đã lọc.
        var orderedSongs = songs.OrderBy(x => x.Id);
        var results = await (string.IsNullOrEmpty(artist) ? orderedSongs.Take(100) : orderedSongs)
            .ToListAsync(cancellationToken);
        if (!string.IsNullOrEmpty(artist))
            results = results.Where(x => ArtistCredits.ContainsArtist(x.Artist, artist)).ToList();
        // Chỉ đánh dấu bài có tệp FLAC thực tế để giao diện hiện lựa chọn chất lượng phù hợp.
        var flacSongIds = results.Where(x => audio.FindStoredFile(x.FlacFileName) is not null)
            .Select(x => x.Id).ToHashSet();
        var hasVip = flacSongIds.Count > 0
            && await vip.HasActiveListenerAsync(User, cancellationToken);
        HashSet<int> favoriteSongIds = [];
        if (results.Count > 0 && User.IsInRole(AppRoles.Listener) &&
            User.FindFirstValue(ClaimTypes.NameIdentifier) is string listenerId)
        {
            // Lấy trạng thái yêu thích của đúng tài khoản và chỉ cho các bài đang hiển thị.
            var visibleIds = results.Select(song => song.Id).ToArray();
            favoriteSongIds = (await db.FavoriteSongs.AsNoTracking()
                .Where(favorite => favorite.UserId == listenerId && visibleIds.Contains(favorite.SongId))
                .Select(favorite => favorite.SongId).ToListAsync(cancellationToken)).ToHashSet();
        }
        // Giữ bộ lọc đã chọn trong ViewModel để Razor hiển thị lại cùng kết quả.
        return View(new CatalogViewModel
        {
            Songs = results,
            FlacSongIds = flacSongIds,
            FavoriteSongIds = favoriteSongIds,
            HasActiveVip = hasVip,
            Genres = await db.Genres.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken),
            Query = q, GenreId = genreId, Artist = artist
        });
    }

    [HttpGet]
    public IActionResult Policy() => View();

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        // Hiện mã yêu cầu để đối chiếu lỗi với log trên máy chủ.
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
