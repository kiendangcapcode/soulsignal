namespace SoulSignal.Models;

// Bảng nối người dùng với bài hát. SavedAt dùng để sắp xếp theo lần lưu gần nhất.
public class FavoriteSong
{
    public string UserId { get; set; } = "";
    public int SongId { get; set; }
    public Song Song { get; set; } = null!;
    public DateTimeOffset SavedAt { get; set; }
}
