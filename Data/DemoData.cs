using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SoulSignal.Models;

namespace SoulSignal.Data;

// Chuẩn bị tài khoản, nguồn, bài hát và gói VIP để chạy thử trong Development.
public static class DemoData
{
    public const string DemoPassword = "123456";

    public static async Task InitializeAsync(IServiceProvider services)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var db = services.GetRequiredService<ApplicationDbContext>();
        // Tạo các vai trò còn thiếu trước khi gán cho tài khoản mẫu.
        foreach (var role in new[] { AppRoles.Listener, AppRoles.Distributor, AppRoles.Admin })
            if (!await roles.RoleExistsAsync(role)) Check(await roles.CreateAsync(new IdentityRole(role)));
        await EnsureUserAsync(users, "listener@soulsignal.local", "Người nghe demo", AppRoles.Listener);
        await EnsureUserAsync(users, "thuong@soulsignal.local", "Người nghe thường", AppRoles.Listener);
        await EnsureUserAsync(users, "listener2@soulsignal.local", "Người nghe thử mua VIP", AppRoles.Listener);
        var activeListener = await EnsureUserAsync(users, "vip@soulsignal.local", "Người nghe VIP", AppRoles.Listener);
        var expiredListener = await EnsureUserAsync(users, "viphethan@soulsignal.local", "Người nghe VIP hết hạn", AppRoles.Listener);
        var admin = await EnsureUserAsync(users, "admin@soulsignal.local", "Quản trị Soul Signal", AppRoles.Admin);

        // Ba nhà phân phối nhạc số phổ biến.
        var sources = new[]
        {
            (Name: "DistroKid", Code: "DKT", OldCode: "DKT-DEMO", Login: "distrokid", OldLogin: "distrokite",
                Description: "Đơn vị phân phối nhạc số toàn cầu dành cho nghệ sĩ độc lập."),
            (Name: "TuneCore", Code: "TKR", OldCode: "TKR-DEMO", Login: "tunecore", OldLogin: "tunekore",
                Description: "Nền tảng phát hành và quản lý danh mục bản ghi nhạc số."),
            (Name: "CD Baby", Code: "CDB", OldCode: "CDB-DEMO", Login: "cdbaby", OldLogin: "cdbabi",
                Description: "Nhà phân phối nhạc độc lập và cấp phép bản quyền quốc tế.")
        };
        foreach (var source in sources)
        {
            var existing = await db.Distributors.FirstOrDefaultAsync(x => x.Code == source.Code || x.Code == source.OldCode);
            if (existing is null)
            {
                db.Distributors.Add(new Distributor
                {
                    Name = source.Name,
                    Code = source.Code,
                    Description = source.Description
                });
            }
            else
            {
                existing.Name = source.Name;
                existing.Code = source.Code;
                existing.Description = source.Description;
            }
        }
        var genreNames = new[]
        {
            "Electronic", "Ambient", "Lo-fi",
            "V-Pop", "Pop", "Ballad", "Hip-Hop / Rap", "R&B / Soul",
            "Indie", "Acoustic", "Dance / EDM", "Rock", "Alternative",
            "Jazz", "Classical", "K-Pop", "J-Pop",
            "Soundtrack / OST", "Trữ tình / Bolero", "Instrumental"
        };
        foreach (var name in genreNames)
            if (!await db.Genres.AnyAsync(x => x.Name == name)) db.Genres.Add(new Genre { Name = name });
        await db.SaveChangesAsync();

        // Tra ID của nguồn vừa lưu để gắn tài khoản với đúng nguồn.
        var distributors = await db.Distributors.ToDictionaryAsync(x => x.Code, x => x.Id);
        var distrokidUser = await EnsureDistributorAsync(users, "distrokid@soulsignal.local", "distrokite@soulsignal.local", "DistroKid", distributors["DKT"]);
        await EnsureDistributorAsync(users, "tunecore@soulsignal.local", "tunekore@soulsignal.local", "TuneCore", distributors["TKR"]);
        await EnsureDistributorAsync(users, "cdbaby@soulsignal.local", "cdbabi@soulsignal.local", "CD Baby", distributors["CDB"]);

        // Dọn 3 nguồn cũ không dùng nữa (chuyển bài đã gửi nếu có sang DistroKid để không mất dữ liệu).
        var removedCodes = new[] { "RNT-DEMO", "AMS-DEMO", "DTT-DEMO" };
        var removedLogins = new[] { "routenoot@soulsignal.local", "amusee@soulsignal.local", "dittoo@soulsignal.local" };
        var removedDistributors = await db.Distributors.Where(x => removedCodes.Contains(x.Code)).ToListAsync();
        if (removedDistributors.Count > 0)
        {
            var removedIds = removedDistributors.Select(x => x.Id).ToList();
            var orphanedSongs = await db.Songs.Where(x => x.DistributorId != null && removedIds.Contains(x.DistributorId.Value)).ToListAsync();
            foreach (var song in orphanedSongs) song.DistributorId = distributors["DKT"];
            await db.SaveChangesAsync();
        }
        foreach (var oldEmail in removedLogins)
        {
            var oldUser = await users.FindByEmailAsync(oldEmail);
            if (oldUser is null) continue;
            var imported = await db.Songs.Where(x => x.ImportedById == oldUser.Id).ToListAsync();
            foreach (var song in imported) song.ImportedById = distrokidUser.Id;
            if (imported.Count > 0) await db.SaveChangesAsync();
            oldUser.DistributorId = null;
            Check(await users.UpdateAsync(oldUser));
            Check(await users.DeleteAsync(oldUser));
        }
        if (removedDistributors.Count > 0)
        {
            db.Distributors.RemoveRange(removedDistributors);
            await db.SaveChangesAsync();
        }

        var genres = await db.Genres.ToDictionaryAsync(x => x.Name, x => x.Id);
        // Dữ liệu mẫu có bài đã duyệt, bài đang chờ duyệt và bài có bản FLAC.
        var samples = new[]
        {
            new { Title = "Saigon Dawn", File = "saigon-dawn", Genre = "Lo-fi", Duration = 24,
                Source = "DKT", Description = "Một buổi sớm chậm rãi, những hợp âm ấm và nhịp điệu nhẹ. Bản nhạc mẫu được tổng hợp riêng cho Soul Signal.",
                Status = SongStatus.Approved, HasFlac = true },
            new { Title = "Afterglow", File = "afterglow", Genre = "Electronic", Duration = 28,
                Source = "DKT", Description = "Dư âm của ánh đèn thành phố, giai điệu điện tử mềm và tiết tấu vừa phải. Nhạc mẫu gốc của dự án.",
                Status = SongStatus.Approved, HasFlac = false },
            new { Title = "Quiet Orbit", File = "quiet-orbit", Genre = "Ambient", Duration = 32,
                Source = "TKR", Description = "Một quỹ đạo yên tĩnh với lớp âm thanh rộng, dành cho vài phút nghỉ ngơi. Nhạc mẫu gốc của dự án.",
                Status = SongStatus.Approved, HasFlac = false },
            new { Title = "Quiet Orbit — bản nháp", File = "quiet-orbit", Genre = "Ambient", Duration = 32,
                Source = "TKR", Description = "Gói nhạc chờ duyệt mẫu. Chỉ admin được kiểm tra trước khi công khai.",
                Status = SongStatus.Pending, HasFlac = false }
        };
        for (var index = 0; index < samples.Length; index++)
        {
            var sample = samples[index];
            var song = await db.Songs.FirstOrDefaultAsync(x => x.Title == sample.Title && x.AudioFileName == sample.File + ".mp3");
            if (song is null)
            {
                song = new Song
                {
                    Title = sample.Title, Artist = "Soul Signal Studio", Description = sample.Description,
                    DurationSeconds = sample.Duration, CoverPath = $"/images/covers/{sample.File}.svg",
                    AudioFileName = $"{sample.File}.mp3", FlacFileName = sample.HasFlac ? $"{sample.File}.flac" : null,
                    GenreId = genres[sample.Genre], Status = sample.Status,
                    CreatedAt = DateTimeOffset.UtcNow.AddDays(-4 + index)
                };
                db.Songs.Add(song);
            }
            // Chuyển người nhập bài mẫu sang admin và giữ bản ghi bài cùng quyết định xét duyệt.
            song.ImportedById = admin.Id;
            if (sample.HasFlac && song.FlacFileName == $"{sample.File}.flac") song.AllowDownload = true;
            song.DistributorId ??= distributors[sample.Source];
            song.ExternalRecordingCode ??= $"DEMO-REC-{index + 1:000}";
            song.ExternalReleaseCode ??= $"DEMO-REL-{index + 1:000}";
            if (string.IsNullOrEmpty(song.RightsHolder)) song.RightsHolder = "Soul Signal Studio (dữ liệu mẫu)";
            if (string.IsNullOrEmpty(song.RightsEvidence))
                song.RightsEvidence = "Âm thanh tổng hợp bằng scripts/generate-demo-audio.py; ảnh SVG riêng cho đồ án.";
        }
        if (!await db.VipPlans.AnyAsync()) db.VipPlans.Add(new VipPlan
            { Name = "Soul Signal VIP", Price = 29000, DurationDays = 30 });
        await db.SaveChangesAsync();

        var plan = await db.VipPlans.Where(x => x.Price > 0 && x.DurationDays >= 1 && x.DurationDays <= 3660)
            .OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (plan is not null)
        {
            var now = DateTimeOffset.UtcNow;
            var expiredEnd = now.AddDays(-1);
            // Hai tài khoản mẫu minh họa thuê bao đang còn hạn và đã hết hạn.
            var fixtures = new[]
            {
                (UserId: activeListener.Id, StartsAt: now, EndsAt: now.AddDays(plan.DurationDays)),
                (UserId: expiredListener.Id, StartsAt: expiredEnd.AddDays(-plan.DurationDays), EndsAt: expiredEnd)
            };
            foreach (var fixture in fixtures)
            {
                if (await db.VipSubscriptions.AnyAsync(x => x.UserId == fixture.UserId)) continue;
                db.VipSubscriptions.Add(new VipSubscription
                {
                    UserId = fixture.UserId,
                    VipPlanId = plan.Id,
                    StartsAt = fixture.StartsAt,
                    EndsAt = fixture.EndsAt
                });
            }
            await db.SaveChangesAsync();
        }

        // Khóa tài khoản Publisher cũ và giữ bản ghi để tra lịch sử.
        var legacy = await users.FindByEmailAsync("publisher@soulsignal.local");
        if (legacy is not null)
        {
            Check(await users.RemoveFromRolesAsync(legacy, await users.GetRolesAsync(legacy)));
            Check(await users.SetLockoutEnabledAsync(legacy, true));
            Check(await users.SetLockoutEndDateAsync(legacy, DateTimeOffset.MaxValue));
            Check(await users.UpdateSecurityStampAsync(legacy));
        }
    }

    private static async Task<ApplicationUser> EnsureUserAsync(UserManager<ApplicationUser> users,
        string email, string displayName, string role)
    {
        var user = await users.FindByEmailAsync(email);
        // Dùng phần trước dấu @ làm tên đăng nhập ngắn của tài khoản mẫu.
        var userName = email.Split('@')[0];
        if (user is null)
        {
            user = new ApplicationUser { UserName = userName, Email = email, DisplayName = displayName, EmailConfirmed = true };
            Check(await users.CreateAsync(user, DemoPassword));
        }
        else
        {
            // Cập nhật tài khoản mẫu cũ tại chỗ để giữ ID và các liên kết đã lưu.
            if (user.UserName != userName)
            {
                Check(await users.SetUserNameAsync(user, userName));
                Check(await users.UpdateSecurityStampAsync(user));
            }
            if (!await users.CheckPasswordAsync(user, DemoPassword))
            {
                var token = await users.GeneratePasswordResetTokenAsync(user);
                Check(await users.ResetPasswordAsync(user, token, DemoPassword));
            }
            if (user.AccessFailedCount != 0) Check(await users.ResetAccessFailedCountAsync(user));
            if (user.LockoutEnd.HasValue) Check(await users.SetLockoutEndDateAsync(user, null));
        }
        if (!await users.IsInRoleAsync(user, role)) Check(await users.AddToRoleAsync(user, role));
        return user;
    }

    private static async Task<ApplicationUser> EnsureDistributorAsync(UserManager<ApplicationUser> users,
        string email, string legacyEmail, string name, int distributorId)
    {
        var user = await users.FindByEmailAsync(email) ?? await users.FindByEmailAsync(legacyEmail);
        var userName = email.Split('@')[0];
        if (user is null)
        {
            user = await EnsureUserAsync(users, email, name, AppRoles.Distributor);
        }
        else
        {
            if (!string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase))
                Check(await users.SetEmailAsync(user, email));
            if (user.UserName != userName)
                Check(await users.SetUserNameAsync(user, userName));
            if (user.DisplayName != name)
            {
                user.DisplayName = name;
                Check(await users.UpdateAsync(user));
            }
            user = await EnsureUserAsync(users, email, name, AppRoles.Distributor);
        }
        if (user.DistributorId != distributorId)
        {
            user.DistributorId = distributorId;
            Check(await users.UpdateAsync(user));
            Check(await users.UpdateSecurityStampAsync(user));
        }
        return user;
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Description)));
    }
}
