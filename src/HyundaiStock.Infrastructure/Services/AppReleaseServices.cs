using System.Text.RegularExpressions;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HyundaiStock.Infrastructure.Services;

/// <summary>What the main admin types when publishing a version of the field app.</summary>
public sealed record AppReleaseInput(string? Platform, string? VersionName, int? BuildNumber, string? DownloadUrl, string? Notes, bool IsRequired, bool Notify = false);

public sealed record AppReleaseRow(int Id, string Platform, string VersionName, int BuildNumber, string DownloadUrl, string? Notes, bool IsRequired, bool IsActive, string PublishedBy, DateTime CreatedAt);

/// <summary>Answer to the app's update check. Everything but <see cref="Available"/> is null when the app is up to date.</summary>
public sealed record AppUpdateInfo(bool Available, bool Required, string? VersionName, int? BuildNumber, string? Notes, string? DownloadUrl);

/// <summary>
/// Versions of the field app (تحديثات التطبيق). The main admin publishes a version with an https link to the APK (or the store page);
/// the app asks <see cref="CheckAsync"/> with its own build number and shows an update button when a newer one is active.
/// The server never stores or serves the file, so a redeploy cannot lose it and the upload size limit does not apply.
/// </summary>
public sealed class AppReleaseService(AppDbContext db, IStockNotifier? notify = null)
{
    public static readonly string[] Platforms = { "android", "ios" };
    public const int MaxUrlLength = 500;
    public const int MaxNotesLength = 1000;
    private static readonly Regex VersionName = new(@"^\d{1,3}(\.\d{1,3}){1,3}$", RegexOptions.Compiled);
    public static readonly AppUpdateInfo UpToDate = new(false, false, null, null, null, null);

    public static string? NormalizePlatform(string? platform)
    {
        var p = platform?.Trim().ToLowerInvariant();
        return Platforms.Contains(p) ? p : null;
    }

    /// <summary>https only, no user info, a real host. Returns the cleaned link, or null when it is not acceptable.</summary>
    public static string? CleanUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var t = url.Trim();
        if (t.Length > MaxUrlLength) return null;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(u.Host) || !string.IsNullOrEmpty(u.UserInfo)) return null;
        return u.AbsoluteUri.Length <= MaxUrlLength ? u.AbsoluteUri : null;
    }

    /// <summary>Called by the app on every start (anonymous, so a forced update also reaches the login screen).</summary>
    public async Task<AppUpdateInfo> CheckAsync(string? platform, int build, CancellationToken ct = default)
    {
        var p = NormalizePlatform(platform);
        if (p == null) return UpToDate;
        var newer = await db.AppReleases.AsNoTracking()
            .Where(x => x.Platform == p && x.IsActive && x.BuildNumber > build)
            .OrderByDescending(x => x.BuildNumber)
            .Select(x => new { x.VersionName, x.BuildNumber, x.Notes, x.DownloadUrl, x.IsRequired })
            .ToListAsync(ct);
        if (newer.Count == 0) return UpToDate;
        var latest = newer[0];
        // A forced release is not skipped by a later optional one: anything older than it still has to update.
        return new AppUpdateInfo(true, newer.Any(x => x.IsRequired), latest.VersionName, latest.BuildNumber, latest.Notes, latest.DownloadUrl);
    }

    /// <summary>
    /// The forced release a caller must install before it may use the API, or null. The app sends its build and platform in
    /// <c>X-App-Build</c> and <c>X-App-Platform</c>. A call with no build header comes from an app that predates the update check:
    /// it cannot show an update button, so it is treated as build 0 on Android (the APK flow) and told in the error message where to download.
    /// </summary>
    public async Task<AppUpdateInfo?> BlockingAsync(string? platformHeader, string? buildHeader, CancellationToken ct = default)
    {
        var hasBuild = int.TryParse(buildHeader, out var build) && build >= 0;
        var platform = hasBuild ? NormalizePlatform(platformHeader) : "android";
        if (platform == null) return null;
        var info = await CheckAsync(platform, hasBuild ? build : 0, ct);
        return info is { Available: true, Required: true } ? info : null;
    }

    public async Task<PagedResult<AppReleaseRow>> ListAsync(PageQuery p, AdminScope s)
    {
        if (!s.CanPublishAppRelease) return new PagedResult<AppReleaseRow> { Page = p.SafePage, PageSize = p.SafeSize };
        var q = db.AppReleases.AsNoTracking().AsQueryable();
        if (p.Term is string t) q = q.Where(x => x.VersionName.Contains(t) || (x.Notes != null && x.Notes.Contains(t)));
        return Paging.Build(q.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Select(x => new AppReleaseRow(x.Id, x.Platform, x.VersionName, x.BuildNumber, x.DownloadUrl, x.Notes, x.IsRequired, x.IsActive,
                x.PublishedByAdmin != null ? x.PublishedByAdmin.Name : "", x.CreatedAt)), p);
    }

    /// <summary>The release each platform currently offers: the active one with the highest build.</summary>
    public async Task<Dictionary<string, AppReleaseRow>> CurrentAsync(AdminScope s)
    {
        var res = new Dictionary<string, AppReleaseRow>();
        if (!s.CanPublishAppRelease) return res;
        foreach (var platform in Platforms)
        {
            var row = await db.AppReleases.AsNoTracking().Where(x => x.Platform == platform && x.IsActive)
                .OrderByDescending(x => x.BuildNumber)
                .Select(x => new AppReleaseRow(x.Id, x.Platform, x.VersionName, x.BuildNumber, x.DownloadUrl, x.Notes, x.IsRequired, x.IsActive,
                    x.PublishedByAdmin != null ? x.PublishedByAdmin.Name : "", x.CreatedAt))
                .FirstOrDefaultAsync();
            if (row != null) res[platform] = row;
        }
        return res;
    }

    /// <summary>The highest build number ever published per platform (withdrawn ones count: a new build must still be higher).</summary>
    public async Task<Dictionary<string, int>> LatestBuildsAsync(AdminScope s)
    {
        if (!s.CanPublishAppRelease) return new Dictionary<string, int>();
        return await db.AppReleases.AsNoTracking().GroupBy(x => x.Platform).Select(g => new { g.Key, Max = g.Max(x => x.BuildNumber) }).ToDictionaryAsync(x => x.Key, x => x.Max);
    }

    /// <param name="pageHost">The host the dashboard was opened on (e.g. stock.hyundai.iq). The notification tells people to type <c>host/app</c>, a page with one download button.</param>
    public async Task<OpResult> PublishAsync(AppReleaseInput i, AdminScope s, string? pageHost = null)
    {
        if (!s.CanPublishAppRelease) return OpResult.Fail("نشر تحديثات التطبيق للمسؤول الرئيسي فقط");
        var platform = NormalizePlatform(i.Platform);
        if (platform == null) return OpResult.Fail("اختر المنصة: أندرويد أو آيفون");
        var version = i.VersionName?.Trim() ?? "";
        if (!VersionName.IsMatch(version)) return OpResult.Fail("رقم الإصدار يكتب مثل 1.0.3");
        if (i.BuildNumber is not int build || build < 1 || build > 1_000_000) return OpResult.Fail("رقم البناء (Build) عدد صحيح من 1 إلى 1000000، وهو الرقم بعد + في إصدار التطبيق");
        var url = CleanUrl(i.DownloadUrl);
        if (url == null) return OpResult.Fail("رابط التنزيل يجب أن يكون رابط https صحيح وأقل من 500 حرف");
        var notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes.Trim();
        if (notes != null && notes.Length > MaxNotesLength) return OpResult.Fail($"ملاحظات الإصدار أطول من {MaxNotesLength} حرف");

        // The build number is what the app compares, so it must keep growing. A typo here would otherwise leave every phone asking for an update forever, or never.
        var highest = await db.AppReleases.Where(x => x.Platform == platform).MaxAsync(x => (int?)x.BuildNumber);
        if (highest is int h && build <= h) return OpResult.Fail($"رقم البناء {build} غير جديد: آخر رقم منشور لهذه المنصة هو {h}. لازم يكون أكبر منه");

        var release = new AppRelease
        {
            Platform = platform, VersionName = version, BuildNumber = build, DownloadUrl = url, Notes = notes,
            IsRequired = i.IsRequired, IsActive = true, PublishedByAdminId = s.Id
        };
        db.AppReleases.Add(release);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return OpResult.Fail("رقم البناء هذا نُشر قبل قليل، حدّث الصفحة وحاول مرة ثانية"); }
        // After the save, so a failed publish never notifies. The notifier logs its own failures and never throws.
        if (i.Notify && notify != null) await notify.AppUpdatePublishedAsync(platform, version, build, string.IsNullOrWhiteSpace(pageHost) ? url : pageHost.Trim().TrimEnd('/') + "/app", i.IsRequired);
        return OpResult.Success(release.Id);
    }

    /// <summary>Withdraw a release (the app stops offering it) or offer it again. Nothing is deleted.</summary>
    public async Task<OpResult> SetActiveAsync(int id, bool active, AdminScope s)
    {
        if (!s.CanPublishAppRelease) return OpResult.Fail("نشر تحديثات التطبيق للمسؤول الرئيسي فقط");
        var r = await db.AppReleases.FirstOrDefaultAsync(x => x.Id == id);
        if (r == null) return OpResult.Fail("الإصدار غير موجود");
        r.IsActive = active;
        await db.SaveChangesAsync();
        return OpResult.Success(r.Id);
    }
}
