using System.Text.RegularExpressions;

namespace SoulSignal.Services;

public sealed record ArtistCredit(string Name, bool IsFeatured);

// Chuẩn hóa và tách danh sách nhiều nghệ sĩ (Nghệ sĩ chính & Góp giọng feat.) từ cột Song.Artist.
public static partial class ArtistCredits
{
    [GeneratedRegex(@"\s*\(\s*(?:feat\.?|ft\.?|featuring)\s+([^)]+)\)\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ParenFeatRegex();

    [GeneratedRegex(@"\s+(?:feat\.?|ft\.?|featuring)\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InlineFeatRegex();

    public static IReadOnlyList<ArtistCredit> Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        var text = raw.Trim();
        var featuredParts = new List<string>();

        // Hỗ trợ cả dạng "(feat. B)" lẫn dạng "feat. B".
        text = ParenFeatRegex().Replace(text, match =>
        {
            featuredParts.Add(match.Groups[1].Value);
            return " ";
        }).Trim();

        var inlineSplit = InlineFeatRegex().Split(text, 2);
        var primaryText = inlineSplit[0];
        if (inlineSplit.Length > 1) featuredParts.Add(inlineSplit[1]);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ArtistCredit>();

        void AddNames(string segment, bool isFeatured)
        {
            foreach (var part in segment.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                var name = part.Trim();
                if (name.Length == 0 || !seen.Add(name)) continue;
                result.Add(new ArtistCredit(name, isFeatured));
            }
        }

        AddNames(primaryText, isFeatured: false);
        foreach (var feat in featuredParts) AddNames(feat, isFeatured: true);

        // Đảm bảo luôn có ít nhất một nghệ sĩ chính nếu chuỗi chỉ chứa phần feat.
        if (result.Count > 0 && result.All(x => x.IsFeatured))
            result[0] = result[0] with { IsFeatured = false };

        return result;
    }

    public static string Format(IEnumerable<ArtistCredit> credits)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var primary = new List<string>();
        var featured = new List<string>();

        foreach (var credit in credits)
        {
            var name = credit.Name?.Trim() ?? string.Empty;
            if (name.Length == 0 || !seen.Add(name)) continue;
            if (credit.IsFeatured) featured.Add(name);
            else primary.Add(name);
        }

        if (primary.Count == 0 && featured.Count > 0)
        {
            primary.Add(featured[0]);
            featured.RemoveAt(0);
        }

        if (primary.Count == 0) return string.Empty;
        var main = string.Join(", ", primary);
        return featured.Count == 0 ? main : $"{main} feat. {string.Join(", ", featured)}";
    }

    public static bool ContainsArtist(string? raw, string artistName)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.IsNullOrWhiteSpace(artistName)) return false;
        var target = artistName.Trim();
        return Parse(raw).Any(x => string.Equals(x.Name, target, StringComparison.OrdinalIgnoreCase));
    }
}
