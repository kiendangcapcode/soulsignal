using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using SoulSignal.Models;

namespace SoulSignal.Services;

public sealed record LyricsPayload(bool HasLyrics, IReadOnlyList<string> Lines, string Raw)
{
    public static readonly LyricsPayload Empty = new(false, [], string.Empty);
}

// Đọc và lưu lời bài hát dạng văn bản trong thư mục Media/Lyrics mà không cần đổi schema CSDL.
public partial class LyricsService(IWebHostEnvironment environment)
{
    public const int MaxLyricsBytes = 256 * 1024;

    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"^\[(ti|ar|al|au|by|re|ve|length|id|offset)\s*:.*\]$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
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

        // Nếu chưa có tệp lời riêng, thử tự đọc lời nhúng (VORBIS_COMMENT) từ tệp FLAC gốc nếu có.
        if (!string.IsNullOrEmpty(song.FlacFileName) && Path.GetFileName(song.FlacFileName) == song.FlacFileName)
        {
            var flacPath = Path.Combine(environment.ContentRootPath, "Media", "Audio", song.FlacFileName);
            var embedded = await ExtractEmbeddedFromFlacAsync(flacPath, cancellationToken);
            if (!string.IsNullOrWhiteSpace(embedded)) return Parse(embedded);
        }

        return LyricsPayload.Empty;
    }

    // Tự tách lời bài hát nhúng trong khối VORBIS_COMMENT của tệp FLAC.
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

                // Khối loại 4 là VORBIS_COMMENT chứa thẻ metadata lời bài hát (LYRICS, UNSYNCEDLYRICS...).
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
            if (Parse(value).HasLyrics) return value;
        }

        return null;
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
        foreach (var ext in new[] { ".lrc", ".txt" })
        {
            var byId = Path.Combine(LyricsDirectory, $"{song.Id}{ext}");
            if (File.Exists(byId)) return byId;
        }

        foreach (var fileName in new[] { song.FlacFileName, song.AudioFileName })
        {
            if (string.IsNullOrEmpty(fileName) || Path.GetFileName(fileName) != fileName) continue;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (stem.EndsWith("-128", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("-320", StringComparison.OrdinalIgnoreCase))
                stem = stem[..^4];
            if (string.IsNullOrWhiteSpace(stem)) continue;
            foreach (var ext in new[] { ".lrc", ".txt" })
            {
                var candidate = Path.Combine(LyricsDirectory, $"{stem}{ext}");
                if (File.Exists(candidate)) return candidate;
            }
        }

        return null;
    }

    // Lọc bỏ thẻ metadata/mốc thời gian (nếu tệp là .lrc) để hiển thị gọn từng dòng lời bài hát.
    public static LyricsPayload Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return LyricsPayload.Empty;

        var normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var lines = new List<string>();

        foreach (var rawLine in normalized.Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || MetadataRegex().IsMatch(trimmed)) continue;

            var text = TimestampRegex().Replace(trimmed, string.Empty).Trim();
            if (!string.IsNullOrEmpty(text))
                lines.Add(text);
        }

        if (lines.Count == 0) return LyricsPayload.Empty;
        return new LyricsPayload(true, lines, string.Join('\n', lines));
    }
}
