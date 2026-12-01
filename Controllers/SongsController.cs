using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SoulSignal.Data;
using SoulSignal.Models;
using SoulSignal.Services;
using SoulSignal.ViewModels;

namespace SoulSignal.Controllers;

public class SongsController(ApplicationDbContext db, IWebHostEnvironment environment, VipEntitlements vip,
    AudioProcessingService audio, LyricsService lyrics) : Controller
{
    // Trang chi tiết có nút tải và trạng thái yêu thích phụ thuộc vào tài khoản đang xem.
    [HttpGet, ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Details(int id, CancellationToken cancellationToken)
    {
        var song = await FindSongAsync(id);
        if (song is null) return NotFound();
        if (!await CanAccessAsync(song)) return AccessFailure();
        // Giao diện cần biết cả tệp FLAC có sẵn và quyền nghe của người dùng để hiện nút phù hợp.
        var hasActiveVip = await vip.HasActiveListenerAsync(User, cancellationToken);
        var hasFlac = song.Status == SongStatus.Approved && audio.FindStoredFile(song.FlacFileName) is not null;
        var canStreamFlac = hasFlac && hasActiveVip;
        var listenerId = User.IsInRole(AppRoles.Listener) ? User.FindFirstValue(ClaimTypes.NameIdentifier) : null;
        var isFavorite = listenerId is not null
            && await db.FavoriteSongs.AnyAsync(x => x.UserId == listenerId && x.SongId == id, cancellationToken);
        var songLyrics = await lyrics.LoadAsync(song, cancellationToken);
        var canEditLyrics = await CanManageLyricsAsync(song);

        // Nạp danh sách bài gợi ý tiếp theo (ưu tiên cùng thể loại) để người nghe có thể bấm Next và tự chuyển bài.
        var upNextSongs = song.Status == SongStatus.Approved
            ? await db.Songs.AsNoTracking()
                .Include(x => x.Genre)
                .Where(x => x.Status == SongStatus.Approved && x.Id != song.Id)
                .OrderByDescending(x => x.GenreId == song.GenreId)
                .ThenByDescending(x => x.CreatedAt)
                .Take(8)
                .ToListAsync(cancellationToken)
            : [];
        var upNextFlacIds = upNextSongs
            .Where(x => audio.FindStoredFile(x.FlacFileName) is not null)
            .Select(x => x.Id)
            .ToHashSet();
        var upNextIds = upNextSongs.Select(x => x.Id).ToList();
        var upNextFavoriteIds = listenerId is not null && upNextIds.Count > 0
            ? (await db.FavoriteSongs.AsNoTracking()
                .Where(x => x.UserId == listenerId && upNextIds.Contains(x.SongId))
                .Select(x => x.SongId)
                .ToListAsync(cancellationToken)).ToHashSet()
            : [];

        return View(new SongDetailsViewModel
        {
            Song = song,
            HasFlac = hasFlac,
            CanStreamFlac = canStreamFlac,
            CanDownloadFlac = canStreamFlac && song.AllowDownload,
            IsFavorite = isFavorite,
            Lyrics = songLyrics,
            CanEditLyrics = canEditLyrics,
            UpNextSongs = upNextSongs,
            UpNextFlacSongIds = upNextFlacIds,
            UpNextFavoriteSongIds = upNextFavoriteIds,
            HasActiveVip = hasActiveVip
        });
    }

    // Trả lời bài hát dạng danh sách dòng chữ JSON cho khung hiển thị lời.
    [HttpGet, ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Lyrics(int id, CancellationToken cancellationToken)
    {
        var song = await FindSongAsync(id);
        if (song is null) return NotFound();
        if (!await CanAccessAsync(song)) return AccessFailure();
        var payload = await lyrics.LoadAsync(song, cancellationToken);
        Response.Headers.CacheControl = "private, no-store";
        return Json(new
        {
            songId = song.Id,
            title = song.Title,
            artist = song.Artist,
            hasLyrics = payload.HasLyrics,
            lines = payload.Lines
        });
    }

    // Admin hoặc nhà phân phối sở hữu bài có thể dán hoặc tải tệp .txt / .lrc để cập nhật lời bài hát.
    [HttpPost, Authorize(Roles = $"{AppRoles.Admin},{AppRoles.Distributor}")]
    public async Task<IActionResult> SaveLyrics(int id, string? lyricsText, IFormFile? lyricsFile, CancellationToken cancellationToken)
    {
        var song = await FindSongAsync(id);
        if (song is null) return NotFound();
        if (!await CanManageLyricsAsync(song)) return Forbid();

        var content = lyricsText;
        if (lyricsFile is not null && lyricsFile.Length > 0)
        {
            var extension = Path.GetExtension(lyricsFile.FileName);
            if (!string.Equals(extension, ".lrc", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
            {
                TempData["LyricsError"] = "Chỉ hỗ trợ tệp lời .txt hoặc .lrc.";
                return RedirectToAction(nameof(Details), new { id });
            }
            if (lyricsFile.Length > LyricsService.MaxLyricsBytes)
            {
                TempData["LyricsError"] = "Tệp lời bài hát không được vượt quá 256 KB.";
                return RedirectToAction(nameof(Details), new { id });
            }
            using var reader = new StreamReader(lyricsFile.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            content = await reader.ReadToEndAsync(cancellationToken);
        }

        try
        {
            var saved = await lyrics.SaveAsync(song.Id, content, cancellationToken);
            TempData["Success"] = saved ? "Đã lưu lời bài hát." : "Đã xóa lời bài hát.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["LyricsError"] = ex.Message;
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    // Kiểm tra quyền khi trình phát yêu cầu MP3, kể cả lúc mở URL tệp trực tiếp.
    [AcceptVerbs("GET", "HEAD")]
    public async Task<IActionResult> Stream(int id)
    {
        var song = await FindSongAsync(id);
        if (song is null) return NotFound();
        if (!await CanAccessAsync(song)) return AccessFailure();
        return AudioFile(song.AudioFileName, "audio/mpeg");
    }

    // Nghe và tải FLAC dùng chung một hàm kiểm tra quyền trên máy chủ.
    [AcceptVerbs("GET", "HEAD"), Authorize(Roles = AppRoles.Listener)]
    public Task<IActionResult> StreamFlac(int id, CancellationToken cancellationToken) =>
        VipFlacAsync(id, download: false, cancellationToken);

    [AcceptVerbs("GET", "HEAD"), Authorize(Roles = AppRoles.Listener)]
    public Task<IActionResult> Download(int id, CancellationToken cancellationToken) =>
        VipFlacAsync(id, download: true, cancellationToken);

    private async Task<IActionResult> VipFlacAsync(int id, bool download, CancellationToken cancellationToken)
    {
        // Nghe FLAC cần VIP còn hạn. Tải bản gốc cần thêm quyền tải của bài.
        if (!await vip.HasActiveListenerAsync(User, cancellationToken)) return Forbid();
        var song = await db.Songs.AsNoTracking().FirstOrDefaultAsync(
            x => x.Id == id && x.Status == SongStatus.Approved, cancellationToken);
        if (song is null) return NotFound();
        if (download && !song.AllowDownload) return Forbid();
        // Khi tải về, dùng mã tham chiếu của bài làm tên tệp cho người nghe.
        return AudioFile(song.FlacFileName, "audio/flac", download ? $"{song.ReferenceCode}.flac" : null);
    }

    // Admin dùng bản FLAC gốc để kiểm tra kỹ thuật trong môi trường Development.
    [AcceptVerbs("GET", "HEAD"), Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> FlacPreview(int id)
    {
        if (!environment.IsDevelopment()) return NotFound();
        var song = await FindSongAsync(id);
        if (song is null || string.IsNullOrEmpty(song.FlacFileName)) return NotFound();
        if (!await CanAccessAsync(song)) return Forbid();
        return AudioFile(song.FlacFileName, "audio/flac");
    }

    // Nạp kèm thể loại và nguồn phân phối cho các trang đọc thông tin bài hát.
    private Task<Song?> FindSongAsync(int id) => db.Songs.AsNoTracking()
        .Include(x => x.Genre).Include(x => x.Distributor).FirstOrDefaultAsync(x => x.Id == id);

    // Bản MP3 chất lượng cao dành cho admin nghe kiểm tra trong môi trường Development.
    [AcceptVerbs("GET", "HEAD"), Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> HighQualityPreview(int id)
    {
        if (!environment.IsDevelopment()) return NotFound();
        var song = await FindSongAsync(id);
        if (song is null || string.IsNullOrEmpty(song.HighQualityFileName)) return NotFound();
        return AudioFile(song.HighQualityFileName, "audio/mpeg");
    }

    [AcceptVerbs("GET", "HEAD")]
    public async Task<IActionResult> Cover(string id)
    {
        // Chỉ nhận tên tệp, sau đó kiểm tra xem có bài hát nào dùng ảnh bìa này mà người dùng được phép xem không.
        if (string.IsNullOrEmpty(id) || Path.GetFileName(id) != id) return NotFound();
        var songs = await db.Songs.AsNoTracking().Where(x => x.CoverFileName == id).ToListAsync();
        if (songs.Count == 0) return NotFound();
        var allowed = false;
        foreach (var candidate in songs)
        {
            if (await CanAccessAsync(candidate))
            {
                allowed = true;
                break;
            }
        }
        if (!allowed) return AccessFailure();
        var path = Path.Combine(environment.ContentRootPath, "Media", "Covers", id);
        if (!System.IO.File.Exists(path)) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        return PhysicalFile(path, Path.GetExtension(id) == ".png" ? "image/png" : "image/jpeg");
    }

    private async Task<bool> CanAccessAsync(Song song)
    {
        // Bài đã duyệt mở công khai. Bài chưa công khai chỉ mở cho admin và đúng nguồn phân phối.
        if (song.Status == SongStatus.Approved || User.IsInRole(AppRoles.Admin)) return true;
        if (!User.IsInRole(AppRoles.Distributor) || song.DistributorId is null) return false;
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return await db.Users.AnyAsync(x => x.Id == userId && x.DistributorId == song.DistributorId);
    }

    private async Task<bool> CanManageLyricsAsync(Song song)
    {
        if (User.IsInRole(AppRoles.Admin)) return true;
        if (!User.IsInRole(AppRoles.Distributor) || song.DistributorId is null) return false;
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return await db.Users.AnyAsync(x => x.Id == userId && x.DistributorId == song.DistributorId);
    }

    // Challenge yêu cầu đăng nhập. Forbid báo tài khoản hiện tại thiếu quyền.
    private IActionResult AccessFailure() => User.Identity?.IsAuthenticated == true ? Forbid() : Challenge();

    private IActionResult AudioFile(string? fileName, string contentType, string? downloadName = null)
    {
        var path = audio.FindStoredFile(fileName);
        if (path is null) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        // HTTP Range cho phép trình phát yêu cầu từng đoạn tệp khi người dùng tua.
        return PhysicalFile(path, contentType, downloadName, enableRangeProcessing: true);
    }
}
