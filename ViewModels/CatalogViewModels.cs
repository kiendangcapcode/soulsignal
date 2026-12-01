using SoulSignal.Models;
using SoulSignal.Services;

namespace SoulSignal.ViewModels;

// Dữ liệu chung cho danh mục và yêu thích, gồm kết quả, bộ lọc và trạng thái phát.
public class CatalogViewModel
{
    public IReadOnlyList<Song> Songs { get; set; } = [];
    public IReadOnlyList<Genre> Genres { get; set; } = [];
    public string? Query { get; set; }
    public string? Artist { get; set; }
    public int? GenreId { get; set; }
    public HashSet<int> FlacSongIds { get; set; } = [];
    public HashSet<int> FavoriteSongIds { get; set; } = [];
    public bool HasActiveVip { get; set; }
}

// Các cờ giúp Razor tạo nút phát, tải và yêu thích phù hợp với từng bài.
public record PlaybackLinkViewModel(
    Song Song, bool CanStreamFlac, bool CanDownloadFlac, bool Compact, bool HasFlac, bool IsFavorite = false);

// Trang chi tiết nhận thông tin bài và quyền phát hoặc tải đã được tính trước.
public class SongDetailsViewModel
{
    public Song Song { get; set; } = null!;
    public bool HasFlac { get; set; }
    public bool CanStreamFlac { get; set; }
    public bool CanDownloadFlac { get; set; }
    public bool IsFavorite { get; set; }
    public LyricsPayload Lyrics { get; set; } = LyricsPayload.Empty;
    public bool CanEditLyrics { get; set; }
    public IReadOnlyList<Song> UpNextSongs { get; set; } = [];
    public HashSet<int> UpNextFlacSongIds { get; set; } = [];
    public HashSet<int> UpNextFavoriteSongIds { get; set; } = [];
    public bool HasActiveVip { get; set; }
}

// Số lượng theo trạng thái và danh sách bài gần đây cho trang quản trị.
public class AdminDashboardViewModel
{
    public int UserCount { get; set; }
    public int DistributorCount { get; set; }
    public int ApprovedSongCount { get; set; }
    public int PendingSongCount { get; set; }
    public IReadOnlyList<Song> RecentSongs { get; set; } = [];
    public IReadOnlyList<Distributor> Distributors { get; set; } = [];
}
