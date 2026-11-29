using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SoulSignal.Models;

namespace SoulSignal.Services;

public sealed record LyricLine(double? Time, string Text);

public sealed record LyricsPayload(bool HasLyrics, bool Synced, IReadOnlyList<LyricLine> Lines, string Raw)
{
    public static readonly LyricsPayload Empty = new(false, false, [], string.Empty);
}

// Đọc, phân tích và lưu lời bài hát chuẩn .lrc trong thư mục Media/Lyrics mà không cần đổi schema CSDL.
public partial class LyricsService(IWebHostEnvironment environment)
{
    public const int MaxLyricsBytes = 256 * 1024;

    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"^\[(offset)\s*:\s*([+-]?\d+)\s*\]$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex OffsetRegex();

    [GeneratedRegex(@"^\[(ti|ar|al|au|by|re|ve|length|id)\s*:.*\]$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MetadataRegex();

    private string LyricsDirectory => Path.Combine(environment.ContentRootPath, "Media", "Lyrics");

    public async Task<LyricsPayload> LoadAsync(Song song, CancellationToken cancellationToken = default)
    {
        var path = ResolveLyricsPath(song);
        if (path is not null)
        {
            var raw = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken);
            return Parse(raw);
        }

        // Nếu chưa có tệp .lrc riêng, thử tự đọc lời nhúng (VORBIS_COMMENT) từ tệp FLAC gốc nếu có.
        if (!string.IsNullOrEmpty(song.FlacFileName) && Path.GetFileName(song.FlacFileName) == song.FlacFileName)
        {
            var flacPath = Path.Combine(environment.ContentRootPath, "Media", "Audio", song.FlacFileName);
            var embedded = await ExtractEmbeddedFromFlacAsync(flacPath, cancellationToken);
            if (!string.IsNullOrWhiteSpace(embedded)) return Parse(embedded);
        }

        return LyricsPayload.Empty;
    }

    // Tự tách lời bài hát nhúng trong khối VORBIS_COMMENT của tệp FLAC (ưu tiên lời có mốc [mm:ss.xx]).
    public async Task<string?> ExtractEmbeddedFromFlacAsync(string? flacPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(flacPath) || !File.Exists(flacPath)) return null;
        try
        {
            await using var stream = new FileStream(flacPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            if (stream.Length < 8) return null;
            var header = new byte[4];
            await stream.ReadExactlyAsync(header, cancellationToken);
            if (!header.AsSpan().SequenceEqual("fLaC"u8)) return null;

            while (stream.Position + 4 <= stream.Length)
            {
                await stream.ReadExactlyAsync(header, cancellationToken);
                var last = (header[0] & 0x80) != 0;
                var kind = header[0] & 0x7f;
                var length = (header[1] << 16) | (header[2] << 8) | header[3];
                if (length < 0 || length > stream.Length - stream.Position) break;

                // Khối loại 4 là VORBIS_COMMENT chứa thẻ metadata (LYRICS, SYNCEDLYRICS, UNSYNCEDLYRICS...).
                if (kind == 4 && length is >= 8 and <= 2 * 1024 * 1024)
                {
                    var block = new byte[length];
                    await stream.ReadExactlyAsync(block, cancellationToken);
                    var found = ParseVorbisCommentLyrics(block);
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
                else
                {
                    stream.Seek(length, SeekOrigin.Current);
                }

                if (last) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }

        return null;
    }

    private static string? ParseVorbisCommentLyrics(byte[] block)
    {
        var offset = 0;
        if (block.Length < 8) return null;
        var vendorLen = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(offset, 4));
        offset += 4;
        if (vendorLen > (uint)(block.Length - offset)) return null;
        offset += (int)vendorLen;

        if (offset + 4 > block.Length) return null;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(offset, 4));
        offset += 4;
        var maxEntries = Math.Min(count, 4096u);

        string? bestSynced = null;
        string? bestPlain = null;

        for (var i = 0u; i < maxEntries && offset + 4 <= block.Length; i++)
        {
            var entryLen = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(offset, 4));
            offset += 4;
            if (entryLen > (uint)(block.Length - offset)) break;
            var entryBytes = block.AsSpan(offset, (int)entryLen);
            offset += (int)entryLen;

            if (entryBytes.Length > MaxLyricsBytes) continue;
            var sep = entryBytes.IndexOf((byte)'=');
            if (sep <= 0 || sep >= entryBytes.Length - 1) continue;

            var key = Encoding.ASCII.GetString(entryBytes[..sep]).Trim().ToUpperInvariant();
            if (!IsLyricsTag(key)) continue;

            var value = CleanEmbeddedLyrics(Encoding.UTF8.GetString(entryBytes[(sep + 1)..]));
            if (string.IsNullOrWhiteSpace(value)) continue;

            var parsed = Parse(value);
            if (parsed.Synced)
            {
                if (bestSynced is null || key.Contains("SYNCED", StringComparison.Ordinal))
                    bestSynced = value;
            }
            else if (parsed.HasLyrics && bestPlain is null)
            {
                bestPlain = value;
            }
        }

        return bestSynced ?? bestPlain;
    }

    private static bool IsLyricsTag(string key) =>
        key is "LYRICS" or "LYRIC" or "SYNCEDLYRICS" or "SYNCED_LYRICS" or "UNSYNCEDLYRICS" or "UNSYNCED LYRICS" or "USLT"
        || key.StartsWith("LYRICS", StringComparison.Ordinal)
        || key.StartsWith("SYNCEDLYRICS", StringComparison.Ordinal)
        || key.StartsWith("UNSYNCEDLYRICS", StringComparison.Ordinal);

    private static string CleanEmbeddedLyrics(string value)
    {
        var text = value.Replace("\0", string.Empty).Trim();
        // Một số công cụ chuyển từ ID3 USLT sang FLAC giữ tiền tố ngôn ngữ dạng "eng||...".
        if (text.Length > 5 && text[3] == '|' && text[4] == '|' && char.IsLetter(text[0]) && char.IsLetter(text[1]) && char.IsLetter(text[2]))
            text = text[5..].Trim();
        return text;
    }

    public async Task<bool> SaveAsync(int songId, string? content, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(LyricsDirectory, $"{songId}.lrc");
        if (string.IsNullOrWhiteSpace(content))
        {
            if (File.Exists(path)) File.Delete(path);
            return false;
        }

        var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (Encoding.UTF8.GetByteCount(normalized) > MaxLyricsBytes)
            throw new InvalidOperationException("Nội dung lời bài hát vượt quá 256 KB.");

        Directory.CreateDirectory(LyricsDirectory);
        await File.WriteAllTextAsync(path, normalized + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
        return true;
    }

    private string? ResolveLyricsPath(Song song)
    {
        // Ưu tiên tệp gắn theo ID bài hát, sau đó đến tên gốc của tệp âm thanh (phục vụ bài mẫu).
        var byId = Path.Combine(LyricsDirectory, $"{song.Id}.lrc");
        if (File.Exists(byId)) return byId;

        foreach (var fileName in new[] { song.FlacFileName, song.AudioFileName })
        {
            if (string.IsNullOrEmpty(fileName) || Path.GetFileName(fileName) != fileName) continue;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (stem.EndsWith("-128", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("-320", StringComparison.OrdinalIgnoreCase))
                stem = stem[..^4];
            if (string.IsNullOrWhiteSpace(stem)) continue;
            var candidate = Path.Combine(LyricsDirectory, $"{stem}.lrc");
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    public static LyricsPayload Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return LyricsPayload.Empty;

        var normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var rawLines = normalized.Split('\n');
        var offsetSeconds = 0.0;
        var syncedLines = new List<(double Time, int Order, string Text)>();
        var plainLines = new List<LyricLine>();

        for (var index = 0; index < rawLines.Length; index++)
        {
            var line = rawLines[index].Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var offsetMatch = OffsetRegex().Match(line);
            if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var offsetMs))
            {
                offsetSeconds = offsetMs / 1000.0;
                continue;
            }

            if (MetadataRegex().IsMatch(line)) continue;

            var matches = TimestampRegex().Matches(line);
            if (matches.Count > 0)
            {
                var text = TimestampRegex().Replace(line, string.Empty).Trim();
                // Giữ dòng nghỉ nhạc dạng "♪" nếu có mốc thời gian nhưng không có chữ.
                if (string.IsNullOrEmpty(text)) text = "♪";

                foreach (Match match in matches)
                {
                    if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes)) continue;
                    if (!int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) continue;
                    var fraction = 0.0;
                    var fracGroup = match.Groups[3].Value;
                    if (!string.IsNullOrEmpty(fracGroup) && int.TryParse(fracGroup, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fracValue))
                    {
                        fraction = fracGroup.Length switch
                        {
                            1 => fracValue / 10.0,
                            2 => fracValue / 100.0,
                            _ => fracValue / 1000.0
                        };
                    }

                    var time = Math.Max(0, minutes * 60 + seconds + fraction + offsetSeconds);
                    syncedLines.Add((Math.Round(time, 3), index, text));
                }
            }
            else
            {
                plainLines.Add(new LyricLine(null, line));
            }
        }

        if (syncedLines.Count > 0)
        {
            var ordered = syncedLines
                .OrderBy(x => x.Time)
                .ThenBy(x => x.Order)
                .Select(x => new LyricLine(x.Time, x.Text))
                .ToList();
            return new LyricsPayload(true, true, ordered, normalized);
        }

        if (plainLines.Count > 0)
            return new LyricsPayload(true, false, plainLines, normalized);

        return LyricsPayload.Empty;
    }
}
