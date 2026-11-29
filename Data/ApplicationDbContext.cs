using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SoulSignal.Models;

namespace SoulSignal.Data;

// Dùng chung DbContext cho các bảng nghiệp vụ và bảng tài khoản Identity.
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Genre> Genres => Set<Genre>();
    public DbSet<Song> Songs => Set<Song>();
    public DbSet<VipPlan> VipPlans => Set<VipPlan>();
    public DbSet<VipSubscription> VipSubscriptions => Set<VipSubscription>();
    public DbSet<DemoOrder> DemoOrders => Set<DemoOrder>();
    public DbSet<Distributor> Distributors => Set<Distributor>();
    public DbSet<FavoriteSong> FavoriteSongs => Set<FavoriteSong>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        // Liên kết tài khoản với nguồn. Restrict chặn xóa nguồn khi tài khoản còn tham chiếu đến nguồn đó.
        builder.Entity<ApplicationUser>().HasOne(x => x.Distributor).WithMany()
            .HasForeignKey(x => x.DistributorId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<Genre>().HasIndex(x => x.Name).IsUnique();
        // Lưu tên trạng thái để đọc trong SQL. Chỉ mục tiếp theo hỗ trợ lọc theo trạng thái và ngày tạo.
        builder.Entity<Song>().Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.Entity<Song>().HasIndex(x => new { x.Status, x.CreatedAt });
        builder.Entity<Song>().HasOne(x => x.Genre).WithMany().HasForeignKey(x => x.GenreId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<Song>().HasOne(x => x.ImportedBy).WithMany().HasForeignKey(x => x.ImportedById)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<Song>().HasOne(x => x.Reviewer).WithMany().HasForeignKey(x => x.ReviewedById)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<Distributor>().HasIndex(x => x.Code).IsUnique();
        builder.Entity<Song>().HasOne(x => x.Distributor).WithMany().HasForeignKey(x => x.DistributorId)
            .OnDelete(DeleteBehavior.Restrict);
        // Mỗi mã bản ghi chỉ xuất hiện một lần trong cùng nguồn. Mã để trống được phép.
        builder.Entity<Song>().HasIndex(x => new { x.DistributorId, x.ExternalRecordingCode }).IsUnique()
            .HasFilter("[DistributorId] IS NOT NULL AND [ExternalRecordingCode] IS NOT NULL");
        // Khóa ghép bảo đảm mỗi người chỉ lưu mỗi bài hát một lần.
        builder.Entity<FavoriteSong>().HasKey(x => new { x.UserId, x.SongId });
        builder.Entity<FavoriteSong>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId);
        builder.Entity<FavoriteSong>().HasOne(x => x.Song).WithMany().HasForeignKey(x => x.SongId);
        builder.Entity<VipPlan>().Property(x => x.Price).HasPrecision(12, 2);
        // Chỉ mục hỗ trợ tra thời hạn VIP của một người dùng.
        builder.Entity<VipSubscription>().HasIndex(x => new { x.UserId, x.EndsAt });
        builder.Entity<VipSubscription>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        builder.Entity<VipSubscription>().HasOne(x => x.VipPlan).WithMany().HasForeignKey(x => x.VipPlanId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<DemoOrder>().Property(x => x.Amount).HasPrecision(12, 2);
        builder.Entity<DemoOrder>().Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        // Một tài khoản gửi lại cùng RequestId chỉ có một bản ghi đơn tương ứng.
        builder.Entity<DemoOrder>().HasIndex(x => new { x.UserId, x.RequestId }).IsUnique()
            .HasFilter("[RequestId] IS NOT NULL");
        builder.Entity<DemoOrder>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        builder.Entity<DemoOrder>().HasOne(x => x.VipPlan).WithMany().HasForeignKey(x => x.VipPlanId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
