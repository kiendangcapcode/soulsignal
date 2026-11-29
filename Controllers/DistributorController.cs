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

// Chỉ tài khoản có vai trò Nhà phân phối mới được vào khu vực nộp và theo dõi bài.
[Authorize(Roles = AppRoles.Distributor)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class DistributorController(ApplicationDbContext db, MediaUploadService media,
    LyricsService lyrics, IWebHostEnvironment environment, ILogger<DistributorController> logger, UploadProgressStore progressStore) : Controller
{
    private sealed record TrackUploadSpec(
        string FieldPrefix,
        string Title,
        string Artist,
        string? RecordingCode,
        IFormFile FlacFile,
        string? LyricsContent);

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var source = await CurrentSourceAsync();
        if (source is null) return Forbid();
        // Danh sách giới hạn theo đơn vị của tài khoản và xếp bài mới nộp lên trước.
        return View(new DistributorDashboardViewModel
        {
            Source = source,
            Songs = await db.Songs.AsNoTracking().Include(x => x.Genre)
                .Where(x => x.DistributorId == source.Id).OrderByDescending(x => x.CreatedAt).ToListAsync()
        });
    }

    [HttpGet]
    public async Task<IActionResult> Upload()
    {
        var source = await CurrentSourceAsync();
        return source is null ? Forbid() : View(await PopulateAsync(new DistributorUploadViewModel(), source));
    }

    [HttpPost, RequestSizeLimit(1024L * 1024 * 1024),
        RequestFormLimits(MultipartBodyLengthLimit = 1024L * 1024 * 1024)]
    public async Task<IActionResult> Upload(DistributorUploadViewModel model, CancellationToken cancellationToken)
    {
        var source = await CurrentSourceAsync();
        if (source is null) return Forbid();
        // Lượt do giao diện tạo phải thuộc người gửi, còn hiệu lực và chưa được dùng.
        var progress = progressStore.Claim(model.UploadId, User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (!string.IsNullOrEmpty(model.UploadId) && progress is null)
        {
            ModelState.AddModelError(string.Empty, "Lượt tải không hợp lệ hoặc đã được sử dụng. Vui lòng gửi lại.");
            return BadRequest(new { errors = UploadResponses.Errors(ModelState) });
        }
        // Dừng xử lý khi yêu cầu HTTP bị ngắt hoặc người gửi bấm hủy lượt tải.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
            progress?.CancellationToken ?? CancellationToken.None);
        cancellationToken = linked.Token;

        // Chuẩn hóa thông tin chung của gói phát hành.
        model.Artist = ArtistCredits.Format(ArtistCredits.Parse(model.Artist));
        model.AlbumTitle = model.AlbumTitle?.Trim();
        model.RightsHolder = model.RightsHolder?.Trim() ?? string.Empty;
        model.RightsEvidence = model.RightsEvidence?.Trim() ?? string.Empty;
        model.ExternalReleaseCode = NormalizeCode(model.ExternalReleaseCode);

        ValidateLength(nameof(model.Artist), model.Artist, 2, 120);
        ValidateLength(nameof(model.RightsHolder), model.RightsHolder, 2, 160);
        ValidateLength(nameof(model.RightsEvidence), model.RightsEvidence, 10, 2000);
        if (!await db.Genres.AnyAsync(x => x.Id == model.GenreId, cancellationToken))
            ModelState.AddModelError(nameof(model.GenreId), "Thể loại không tồn tại.");

        var trackSpecs = new List<TrackUploadSpec>();
        var filesToValidate = new List<(string Field, IFormFile? File)>();
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (model.IsAlbum)
        {
            // Ở chế độ Album/EP, tên bài và tệp FLAC đến từ danh sách Tracks chứ không phải trường Single.
            ModelState.Remove(nameof(model.Title));
            ModelState.Remove(nameof(model.FlacFile));

            if (string.IsNullOrWhiteSpace(model.AlbumTitle) || model.AlbumTitle.Length < 2 || model.AlbumTitle.Length > 160)
                ModelState.AddModelError(nameof(model.AlbumTitle), "Tên Album / EP cần từ 2 đến 160 ký tự.");

            var activeTracks = model.Tracks
                .Select((track, index) => (Track: track, Index: index))
                .Where(x => x.Track is not null && (!string.IsNullOrWhiteSpace(x.Track.Title) || x.Track.FlacFile is not null))
                .ToList();

            if (activeTracks.Count < 2)
                ModelState.AddModelError(string.Empty, "Album / EP cần ít nhất 2 bài hát (nếu chỉ có 1 bài, hãy chọn Đĩa đơn).");
            else if (activeTracks.Count > DistributorUploadViewModel.MaxAlbumTracks)
                ModelState.AddModelError(string.Empty, $"Mỗi lượt tải Album / EP hỗ trợ tối đa {DistributorUploadViewModel.MaxAlbumTracks} bài hát.");

            foreach (var (track, index) in activeTracks)
            {
                var prefix = $"Tracks[{index}]";
                var title = track.Title?.Trim() ?? string.Empty;
                if (title.Length < 2 || title.Length > 160)
                    ModelState.AddModelError($"{prefix}.Title", $"Bài #{index + 1}: tên bài hát cần từ 2 đến 160 ký tự.");

                var artist = string.IsNullOrWhiteSpace(track.Artist)
                    ? model.Artist
                    : ArtistCredits.Format(ArtistCredits.Parse(track.Artist));
                if (artist.Length < 2 || artist.Length > 120)
                    ModelState.AddModelError($"{prefix}.Artist", $"Bài #{index + 1}: tên nghệ sĩ cần từ 2 đến 120 ký tự.");

                var recCode = NormalizeCode(track.ExternalRecordingCode);
                if (recCode is not null)
                {
                    if (!seenCodes.Add(recCode))
                        ModelState.AddModelError($"{prefix}.ExternalRecordingCode", $"Bài #{index + 1}: mã ISRC bị trùng với bài khác trong cùng album.");
                    else if (await db.Songs.AnyAsync(x => x.DistributorId == source.Id && x.ExternalRecordingCode == recCode, cancellationToken))
                        ModelState.AddModelError($"{prefix}.ExternalRecordingCode", $"Bài #{index + 1}: mã ISRC này đã được gửi từ đơn vị của bạn.");
                }

                filesToValidate.Add(($"{prefix}.FlacFile", track.FlacFile));
                var lyricsText = await ValidateLyricsAsync(track.LyricsFile, $"{prefix}.LyricsFile", cancellationToken);
                if (track.FlacFile is not null)
                    trackSpecs.Add(new TrackUploadSpec(prefix, title, artist, recCode, track.FlacFile, lyricsText));
            }
        }
        else
        {
            model.Title = model.Title?.Trim() ?? string.Empty;
            model.ExternalRecordingCode = NormalizeCode(model.ExternalRecordingCode);
            ValidateLength(nameof(model.Title), model.Title, 2, 160);
            if (model.ExternalRecordingCode is not null && await db.Songs.AnyAsync(x =>
                    x.DistributorId == source.Id && x.ExternalRecordingCode == model.ExternalRecordingCode, cancellationToken))
                ModelState.AddModelError(nameof(model.ExternalRecordingCode), "Mã bản ghi (ISRC) này đã được gửi từ đơn vị của bạn.");

            filesToValidate.Add((nameof(model.FlacFile), model.FlacFile));
            var lyricsText = await ValidateLyricsAsync(model.LyricsFile, nameof(model.LyricsFile), cancellationToken);
            if (model.FlacFile is not null)
                trackSpecs.Add(new TrackUploadSpec(string.Empty, model.Title, model.Artist, model.ExternalRecordingCode, model.FlacFile, lyricsText));
        }

        foreach (var (field, message) in await media.ValidateFilesAsync(filesToValidate, model.CoverFile))
            ModelState.AddModelError(field, message);

        if (!ModelState.IsValid)
        {
            progress?.Fail("Thông tin chưa hợp lệ. Vui lòng kiểm tra các trường được đánh dấu.");
            return UploadResponses.WantsJson(Request) ? BadRequest(new { errors = UploadResponses.Errors(ModelState) })
                : View(await PopulateAsync(model, source));
        }

        var createdAudioFiles = new List<string>();
        var createdCoverFiles = new List<string>();
        string? sharedCover = null;
        var saved = false;
        var currentErrorField = nameof(model.FlacFile);

        try
        {
            if (model.CoverFile is not null)
            {
                sharedCover = await media.SaveAsync(model.CoverFile, cover: true, cancellationToken: cancellationToken);
                createdCoverFiles.Add(sharedCover);
            }

            var processedTracks = new List<(TrackUploadSpec Spec, ProcessedAudio Audio, string? Cover)>();
            var totalTracks = trackSpecs.Count;

            for (var index = 0; index < totalTracks; index++)
            {
                var spec = trackSpecs[index];
                currentErrorField = string.IsNullOrEmpty(spec.FieldPrefix) ? nameof(model.FlacFile) : $"{spec.FieldPrefix}.FlacFile";
                var trackLabel = totalTracks > 1 ? $"Bài {index + 1}/{totalTracks} ({spec.Title}): " : string.Empty;

                var processed = await media.ProcessFlacAsync(spec.FlacFile, cancellationToken, progress is null ? null : p =>
                {
                    int? overallPercent = p.Percent.HasValue
                        ? (int)Math.Clamp(Math.Floor(((index * 100.0) + p.Percent.Value) / totalTracks), 0, 99)
                        : null;
                    progress.Report(new MediaProcessingProgress(p.Phase, overallPercent, trackLabel + p.Message));
                });

                createdAudioFiles.Add(processed.Mp3FileName);
                createdAudioFiles.Add(processed.HighQualityFileName);
                createdAudioFiles.Add(processed.FlacFileName);
                if (processed.EmbeddedCoverFileName is not null)
                    createdCoverFiles.Add(processed.EmbeddedCoverFileName);

                var coverForTrack = sharedCover ?? processed.EmbeddedCoverFileName;
                if (sharedCover is not null && processed.EmbeddedCoverFileName is not null)
                {
                    media.DeleteCreatedFile(processed.EmbeddedCoverFileName, cover: true);
                    createdCoverFiles.Remove(processed.EmbeddedCoverFileName);
                }

                processedTracks.Add((spec, processed, coverForTrack));
            }

            progress?.Saving();
            var importerId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var createdAtBase = DateTimeOffset.UtcNow;
            var createdSongs = new List<(Song Song, string? LyricsContent)>();

            for (var index = 0; index < processedTracks.Count; index++)
            {
                var (spec, processed, coverForTrack) = processedTracks[index];
                var description = model.IsAlbum
                    ? $"Album: {model.AlbumTitle} · Track {index + 1:00}/{processedTracks.Count:00}"
                    : string.Empty;

                var song = new Song
                {
                    Title = spec.Title,
                    Artist = spec.Artist,
                    Description = description,
                    GenreId = model.GenreId,
                    DurationSeconds = processed.DurationSeconds,
                    ImportedById = importerId,
                    DistributorId = source.Id,
                    ExternalRecordingCode = spec.RecordingCode,
                    ExternalReleaseCode = model.ExternalReleaseCode,
                    AudioFileName = processed.Mp3FileName,
                    HighQualityFileName = processed.HighQualityFileName,
                    FlacFileName = processed.FlacFileName,
                    CoverFileName = coverForTrack,
                    AllowDownload = true,
                    CoverPath = coverForTrack is null ? "/images/covers/saigon-dawn.svg" : $"/Songs/Cover/{coverForTrack}",
                    RightsHolder = model.RightsHolder,
                    RightsEvidence = model.RightsEvidence,
                    Status = SongStatus.Pending,
                    CreatedAt = createdAtBase.AddSeconds(index)
                };
                db.Songs.Add(song);
                createdSongs.Add((song, spec.LyricsContent));
            }

            // Lưu lần đầu để nhận ID duy nhất, sau đó tự cấp chuẩn ISRC riêng từng bài và 1 mã EAN-13 chung cho cả gói phát hành.
            await db.SaveChangesAsync(cancellationToken);

            var prefix = SourcePrefix(source.Code);
            var year = DateTimeOffset.UtcNow.ToString("yy");
            var releaseCode = model.ExternalReleaseCode
                ?? GenerateEan13(source.Id, createdSongs[0].Song.Id, DateTimeOffset.UtcNow.Year);
            var needsCodeUpdate = false;

            foreach (var (song, _) in createdSongs)
            {
                if (song.ExternalReleaseCode is null)
                {
                    song.ExternalReleaseCode = releaseCode;
                    needsCodeUpdate = true;
                }
                if (song.ExternalRecordingCode is null)
                {
                    var candidate = $"VN-{prefix}-{year}-{song.Id:00000}";
                    if (await db.Songs.AnyAsync(x => x.DistributorId == source.Id && x.ExternalRecordingCode == candidate, cancellationToken))
                        candidate = $"VN-{prefix}-{year}-{song.Id:00000}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
                    song.ExternalRecordingCode = candidate;
                    needsCodeUpdate = true;
                }
            }

            if (needsCodeUpdate) await db.SaveChangesAsync(cancellationToken);

            foreach (var (song, lyricsContent) in createdSongs)
            {
                var contentToSave = lyricsContent;
                if (string.IsNullOrWhiteSpace(contentToSave) && !string.IsNullOrEmpty(song.FlacFileName))
                {
                    // Nếu không chọn tệp .lrc riêng, tự trích lời nhúng sẵn trong tệp FLAC (nếu có).
                    var flacPath = Path.Combine(environment.ContentRootPath, "Media", "Audio", song.FlacFileName);
                    contentToSave = await lyrics.ExtractEmbeddedFromFlacAsync(flacPath, cancellationToken);
                }
                if (!string.IsNullOrWhiteSpace(contentToSave))
                    await lyrics.SaveAsync(song.Id, contentToSave, cancellationToken);
            }

            saved = true;
            progress?.Complete();

            if (model.IsAlbum)
            {
                TempData["Success"] = $"Đã gửi Album \"{model.AlbumTitle}\" gồm {createdSongs.Count} bài hát (mã UPC/EAN {releaseCode}). Các bài đang chờ admin duyệt.";
                var indexUrl = Url.Action(nameof(Index))!;
                return UploadResponses.WantsJson(Request) ? Json(new { redirectUrl = indexUrl }) : RedirectToAction(nameof(Index));
            }

            var single = createdSongs[0].Song;
            TempData["Success"] = $"Đã gửi {single.ReferenceCode} (ISRC {single.ExternalRecordingCode} · UPC/EAN {single.ExternalReleaseCode}). Bài hát đang chờ admin kiểm tra và duyệt.";
            var detailUrl = Url.Action(nameof(Details), new { id = single.Id })!;
            return UploadResponses.WantsJson(Request) ? Json(new { redirectUrl = detailUrl }) : RedirectToAction(nameof(Details), new { id = single.Id });
        }
        catch (MediaProcessingException ex)
        {
            progress?.Fail(ex.Message);
            ModelState.AddModelError(currentErrorField, ex.Message);
            return UploadResponses.WantsJson(Request) ? BadRequest(new { errors = UploadResponses.Errors(ModelState) })
                : View(await PopulateAsync(model, source));
        }
        catch (OperationCanceledException)
        {
            progress?.Cancel();
            throw;
        }
        catch (Exception ex) when (ex is IOException or DbUpdateException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Cannot save a distributor submission from source {DistributorId}", source.Id);
            ModelState.AddModelError(string.Empty, "Chưa lưu được bản phát hành hoặc mã bản ghi bị trùng. Vui lòng kiểm tra thông tin và chọn lại tệp.");
            progress?.Fail("Chưa lưu được bản phát hành. Vui lòng kiểm tra thông tin và thử lại.");
            return UploadResponses.WantsJson(Request) ? BadRequest(new { errors = UploadResponses.Errors(ModelState) })
                : View(await PopulateAsync(model, source));
        }
        finally
        {
            // Dọn toàn bộ tệp vừa tạo nếu lượt gửi thất bại hoặc bị hủy.
            if (!saved)
            {
                foreach (var file in createdAudioFiles) media.DeleteCreatedFile(file);
                foreach (var coverFile in createdCoverFiles) media.DeleteCreatedFile(coverFile, cover: true);
            }
        }
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var source = await CurrentSourceAsync();
        if (source is null) return Forbid();
        var song = await db.Songs.AsNoTracking().Include(x => x.Genre).Include(x => x.Distributor)
            .Include(x => x.ImportedBy).Include(x => x.Reviewer)
            // Ràng buộc mã bài với nguồn của người đang đăng nhập ngay trong truy vấn.
            .FirstOrDefaultAsync(x => x.Id == id && x.DistributorId == source.Id);
        return song is null ? NotFound() : View(song);
    }

    private async Task<string?> ValidateLyricsAsync(IFormFile? file, string fieldName, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0) return null;
        var ext = Path.GetExtension(file.FileName);
        if (!string.Equals(ext, ".lrc", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(fieldName, "Tệp lời bài hát chỉ hỗ trợ định dạng .lrc hoặc .txt.");
            return null;
        }
        if (file.Length > LyricsService.MaxLyricsBytes)
        {
            ModelState.AddModelError(fieldName, "Tệp lời bài hát không được vượt quá 256 KB.");
            return null;
        }
        using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    // Tra liên kết giữa tài khoản và đơn vị phân phối trong cơ sở dữ liệu.
    private async Task<Distributor?> CurrentSourceAsync()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return await db.Users.AsNoTracking().Where(x => x.Id == userId && x.DistributorId != null)
            .Select(x => x.Distributor).FirstOrDefaultAsync();
    }

    // Nạp lại nguồn và các lựa chọn thể loại khi mở form hoặc khi form có lỗi.
    private async Task<DistributorUploadViewModel> PopulateAsync(DistributorUploadViewModel model, Distributor source)
    {
        model.Source = source;
        model.Genres = await db.Genres.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
        return model;
    }

    // Chuẩn hóa mã tùy chọn. Nếu để trống sẽ được tự cấp sau khi lưu bài.
    private static string? NormalizeCode(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim();

    private static string SourcePrefix(string code)
    {
        var part = code.Split('-', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "SRC";
        var letters = new string(part.Where(char.IsLetterOrDigit).Take(4).ToArray()).ToUpperInvariant();
        return string.IsNullOrEmpty(letters) ? "SRC" : letters;
    }

    // Sinh mã vạch gói phát hành chuẩn EAN-13 Việt Nam (đầu 893, tổng 13 chữ số có chữ số kiểm tra GS1).
    private static string GenerateEan13(int distributorId, int firstSongId, int year)
    {
        var body = $"893{year % 100:00}{distributorId % 100:00}{firstSongId % 100000:00000}";
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            var digit = body[i] - '0';
            sum += i % 2 == 0 ? digit : digit * 3;
        }
        var checkDigit = (10 - (sum % 10)) % 10;
        return body + checkDigit;
    }

    private void ValidateLength(string field, string value, int minimum, int maximum)
    {
        if (value.Length < minimum || value.Length > maximum)
            ModelState.AddModelError(field, $"Nội dung cần từ {minimum} đến {maximum} ký tự sau khi bỏ khoảng trắng.");
    }
}
