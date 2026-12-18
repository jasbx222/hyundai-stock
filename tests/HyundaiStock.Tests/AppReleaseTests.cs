using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using HyundaiStock.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyundaiStock.Tests;

/// <summary>تحديثات التطبيق: the main admin publishes a version link, the app asks whether its build is old.</summary>
public sealed class AppReleaseTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"hyst-rel-{Guid.NewGuid():N}.db");
    private readonly AppDbContext _db;
    private readonly AppReleaseService _svc;

    private static readonly AdminScope Main = new(5, "رئيسي", AdminRole.MainAdmin, null);
    private const string Apk = "https://github.com/hyundai/app/releases/download/v1.0.3/app-release.apk";

    public AppReleaseTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_file}").Options);
        _db.Database.EnsureCreated();
        _db.Admins.Add(new Admin { Id = 5, Name = "رئيسي", PhoneNumber = "07710000005", PasswordHash = new PasswordService().Hash("x"), Role = AdminRole.MainAdmin });
        _db.SaveChanges();
        _svc = new AppReleaseService(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch { /* temp file */ }
    }

    private static AppReleaseInput Input(string platform = "android", string version = "1.0.3", int? build = 4, string? url = Apk, string? notes = "جرد الشحنات", bool required = false)
        => new(platform, version, build, url, notes, required);

    [Fact]
    public async Task A_published_release_is_offered_to_an_older_build_only()
    {
        Assert.True((await _svc.PublishAsync(Input(), Main)).Ok);

        var old = await _svc.CheckAsync("android", 3);
        Assert.True(old.Available);
        Assert.False(old.Required);
        Assert.Equal("1.0.3", old.VersionName);
        Assert.Equal(4, old.BuildNumber);
        Assert.Equal(Apk, old.DownloadUrl);
        Assert.Equal("جرد الشحنات", old.Notes);

        Assert.False((await _svc.CheckAsync("android", 4)).Available); // already on it
        Assert.False((await _svc.CheckAsync("android", 9)).Available); // newer than anything published
        Assert.False((await _svc.CheckAsync("ios", 1)).Available);     // the other platform has nothing
    }

    [Fact]
    public async Task The_newest_active_release_is_offered_and_a_forced_one_is_not_skipped()
    {
        Assert.True((await _svc.PublishAsync(Input(version: "1.0.3", build: 4, required: true), Main)).Ok);
        Assert.True((await _svc.PublishAsync(Input(version: "1.0.4", build: 5, required: false), Main)).Ok);

        var fromThree = await _svc.CheckAsync("android", 3);
        Assert.Equal(5, fromThree.BuildNumber);   // offers the newest
        Assert.True(fromThree.Required);          // but the forced 4 sits between, so it must update

        var fromFour = await _svc.CheckAsync("android", 4);
        Assert.Equal(5, fromFour.BuildNumber);
        Assert.False(fromFour.Required);          // the forced build is already installed
    }

    private sealed class Capture : IStockNotifier
    {
        public readonly List<(string Platform, string Version, int Build, string Url, bool Required)> Sent = new();
        public Task SessionStartedAsync(int sessionId) => Task.CompletedTask;
        public Task RecountAssignedAsync(int userId, int recountId, string partNumber) => Task.CompletedTask;
        public Task AppUpdatePublishedAsync(string platform, string versionName, int buildNumber, string address, bool required)
        {
            Sent.Add((platform, versionName, buildNumber, address, required));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Publishing_with_the_notify_box_sends_one_push_and_a_failed_publish_sends_none()
    {
        var push = new Capture();
        var svc = new AppReleaseService(_db, push);
        Assert.True((await svc.PublishAsync(Input(required: true) with { Notify = true }, Main)).Ok);
        var sent = Assert.Single(push.Sent);
        Assert.Equal(("android", "1.0.3", 4, Apk, true), sent);

        Assert.True((await svc.PublishAsync(Input(version: "1.0.4", build: 5), Main)).Ok); // box not ticked
        Assert.False((await svc.PublishAsync(Input(version: "1.0.5", build: 3) with { Notify = true }, Main)).Ok); // build is not new
        var notMain = await svc.PublishAsync(Input(version: "1.0.6", build: 9) with { Notify = true }, new AdminScope(1, "x", AdminRole.SuperAdmin, null));
        Assert.False(notMain.Ok);
        Assert.Single(push.Sent);
    }

    [Fact]
    public async Task Without_push_credentials_the_notify_box_skips_quietly_and_the_release_is_still_published()
    {
        var pw = new PasswordService();
        var active = new AppUser { Name = "علي", PhoneNumber = "07730000001", PasswordHash = pw.Hash("x"), IsActive = true };
        var off = new AppUser { Name = "معطل", PhoneNumber = "07730000002", PasswordHash = pw.Hash("x"), IsActive = false };
        var ios = new AppUser { Name = "آيفون", PhoneNumber = "07730000003", PasswordHash = pw.Hash("x"), IsActive = true };
        _db.AppUsers.AddRange(active, off, ios);
        await _db.SaveChangesAsync();
        _db.DeviceRegistrations.AddRange(
            new DeviceRegistration { AppUserId = active.Id, Token = new string('a', 30), Platform = "android" },
            new DeviceRegistration { AppUserId = off.Id, Token = new string('b', 30), Platform = "android" },
            new DeviceRegistration { AppUserId = ios.Id, Token = new string('c', 30), Platform = "ios" },
            new DeviceRegistration { AppUserId = active.Id, Token = new string('d', 30), Platform = "android", IsActive = false });
        await _db.SaveChangesAsync();

        // The real notifier with no FCM credentials: it must skip quietly, never throw, and never fail the publish.
        var notifier = new StockNotifier(_db, Microsoft.Extensions.Logging.Abstractions.NullLogger<StockNotifier>.Instance,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), new NoHttp());
        var svc = new AppReleaseService(_db, notifier);
        Assert.True((await svc.PublishAsync(Input() with { Notify = true }, Main)).Ok);
        Assert.Equal(1, await _db.AppReleases.CountAsync());
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    [Fact]
    public async Task A_withdrawn_release_is_no_longer_offered_and_can_be_restored()
    {
        var id = (await _svc.PublishAsync(Input(), Main)).Id!.Value;
        Assert.True((await _svc.SetActiveAsync(id, false, Main)).Ok);
        Assert.False((await _svc.CheckAsync("android", 1)).Available);
        Assert.Empty(await _svc.CurrentAsync(Main));
        Assert.False((await _svc.ListAsync(new PageQuery(), Main)).Items.Single().IsActive); // kept for the record

        Assert.True((await _svc.SetActiveAsync(id, true, Main)).Ok);
        Assert.True((await _svc.CheckAsync("android", 1)).Available);
        Assert.Equal(4, (await _svc.CurrentAsync(Main))["android"].BuildNumber);
        Assert.False((await _svc.SetActiveAsync(9999, true, Main)).Ok);
    }

    [Theory]
    [InlineData("windows", "1.0.3", 4, Apk)]                         // unknown platform
    [InlineData("android", "v1", 4, Apk)]                              // not a version number
    [InlineData("android", "1.0.3", 0, Apk)]                           // build must be positive
    [InlineData("android", "1.0.3", null, Apk)]                        // build missing
    [InlineData("android", "1.0.3", 4, "http://example.com/app.apk")]  // not https
    [InlineData("android", "1.0.3", 4, "javascript:alert(1)")]         // not a web link
    [InlineData("android", "1.0.3", 4, "https://user:pw@example.com/a.apk")] // user info
    [InlineData("android", "1.0.3", 4, "not a link")]
    [InlineData("android", "1.0.3", 4, "")]
    public async Task Bad_input_is_refused_and_nothing_is_saved(string platform, string version, int? build, string url)
    {
        var r = await _svc.PublishAsync(Input(platform, version, build, url), Main);
        Assert.False(r.Ok);
        Assert.NotNull(r.Error);
        Assert.Equal(0, await _db.AppReleases.CountAsync());
    }

    [Fact]
    public async Task The_build_number_must_keep_growing_per_platform()
    {
        Assert.True((await _svc.PublishAsync(Input(build: 4), Main)).Ok);
        var same = await _svc.PublishAsync(Input(version: "1.0.4", build: 4), Main);
        var lower = await _svc.PublishAsync(Input(version: "1.0.4", build: 2), Main);
        Assert.False(same.Ok);
        Assert.False(lower.Ok);
        Assert.Contains("4", same.Error);
        Assert.True((await _svc.PublishAsync(Input(platform: "ios", build: 1, url: "https://apps.apple.com/app/id1"), Main)).Ok); // another platform counts on its own
        Assert.Equal(2, await _db.AppReleases.CountAsync());
    }

    [Fact]
    public async Task The_database_refuses_the_same_build_twice()
    {
        _db.AppReleases.Add(new AppRelease { Platform = "android", VersionName = "1.0.3", BuildNumber = 4, DownloadUrl = Apk, PublishedByAdminId = 5 });
        await _db.SaveChangesAsync();
        _db.AppReleases.Add(new AppRelease { Platform = "android", VersionName = "1.0.9", BuildNumber = 4, DownloadUrl = Apk, PublishedByAdminId = 5 });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Theory]
    [InlineData(AdminRole.SuperAdmin)]
    [InlineData(AdminRole.AccountsManager)]
    [InlineData(AdminRole.Accountant)]
    [InlineData(AdminRole.WarehouseManager)]
    [InlineData(AdminRole.Admin)]
    public async Task Only_the_main_admin_publishes_withdraws_or_lists(AdminRole role)
    {
        var scope = new AdminScope(1, "x", role, null);
        Assert.True((await _svc.PublishAsync(Input(), Main)).Ok);
        var id = (await _svc.ListAsync(new PageQuery(), Main)).Items.Single().Id;

        Assert.False((await _svc.PublishAsync(Input(version: "1.0.4", build: 5), scope)).Ok);
        Assert.False((await _svc.SetActiveAsync(id, false, scope)).Ok);
        Assert.Empty((await _svc.ListAsync(new PageQuery(), scope)).Items);
        Assert.Empty(await _svc.CurrentAsync(scope));
        Assert.Equal(1, await _db.AppReleases.CountAsync());
        Assert.True((await _db.AppReleases.SingleAsync()).IsActive);
    }

    [Fact]
    public async Task Notes_are_trimmed_and_too_long_notes_are_refused()
    {
        Assert.True((await _svc.PublishAsync(Input(notes: "  تحسينات  "), Main)).Ok);
        Assert.Equal("تحسينات", (await _db.AppReleases.SingleAsync()).Notes);
        Assert.False((await _svc.PublishAsync(Input(version: "1.0.4", build: 5, notes: new string('ا', 1001)), Main)).Ok);
    }

    [Fact]
    public async Task The_list_filters_by_version_and_shows_who_published()
    {
        await _svc.PublishAsync(Input(version: "1.0.3", build: 4), Main);
        await _svc.PublishAsync(Input(version: "1.1.0", build: 5), Main);
        var hit = (await _svc.ListAsync(new PageQuery(1, 10, "1.1"), Main)).Items.Single();
        Assert.Equal("1.1.0", hit.VersionName);
        Assert.Equal("رئيسي", hit.PublishedBy);
    }
}

public sealed class AppUpdateApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    public AppUpdateApiTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task The_update_check_is_public_and_answers_in_the_api_envelope()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var admin = new Admin { Name = "رئيسي", PhoneNumber = "07760000001", PasswordHash = pw.Hash("secret"), Role = AdminRole.MainAdmin, IsActive = true };
            db.Admins.Add(admin);
            await db.SaveChangesAsync();
            db.AppReleases.Add(new AppRelease { Platform = "android", VersionName = "9.9.9", BuildNumber = 900, DownloadUrl = "https://example.com/a.apk", Notes = "جديد", IsRequired = true, PublishedByAdminId = admin.Id });
            await db.SaveChangesAsync();
        }

        var anon = _factory.CreateClient(); // no token on purpose: the login screen asks too
        var old = await anon.GetAsync("/api/v1/app/update?platform=android&build=3");
        Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        var body = await old.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("success").GetBoolean());
        var data = body.GetProperty("data");
        Assert.True(data.GetProperty("available").GetBoolean());
        Assert.True(data.GetProperty("required").GetBoolean());
        Assert.Equal("9.9.9", data.GetProperty("versionName").GetString());
        Assert.Equal(900, data.GetProperty("buildNumber").GetInt32());
        Assert.Equal("https://example.com/a.apk", data.GetProperty("downloadUrl").GetString());

        var current = (await (await anon.GetAsync("/api/v1/app/update?platform=android&build=900")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.False(current.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, current.GetProperty("downloadUrl").ValueKind);

        Assert.Equal(HttpStatusCode.BadRequest, (await anon.GetAsync("/api/v1/app/update?platform=symbian&build=1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.GetAsync("/api/v1/app/update?build=1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.GetAsync("/api/v1/app/update?platform=ios&build=-1")).StatusCode);
    }

    private static string Token(string html) => WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

    private async Task<HttpClient> DashboardAsync(string phone)
    {
        var client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await client.GetStringAsync("/Account/Login");
        var login = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["PhoneNumber"] = phone, ["Password"] = "secret", ["__RequestVerificationToken"] = Token(page)
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    [Fact]
    public async Task The_dashboard_page_publishes_a_release_for_the_main_admin_only()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            db.Admins.AddRange(
                new Admin { Name = "رئيسي", PhoneNumber = "07760000011", PasswordHash = pw.Hash("secret"), Role = AdminRole.MainAdmin, IsActive = true },
                new Admin { Name = "سوبر", PhoneNumber = "07760000012", PasswordHash = pw.Hash("secret"), Role = AdminRole.SuperAdmin, IsActive = true });
            await db.SaveChangesAsync();
        }

        var anon = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.NotEqual(HttpStatusCode.OK, (await anon.GetAsync("/AppReleases")).StatusCode);

        var super = await DashboardAsync("07760000012");
        Assert.Equal(HttpStatusCode.Forbidden, (await super.GetAsync("/AppReleases")).StatusCode);
        Assert.DoesNotContain("/AppReleases", await super.GetStringAsync("/"));

        var main = await DashboardAsync("07760000011");
        var home = await main.GetStringAsync("/");
        Assert.Contains("تحديثات التطبيق", home); // the menu entry
        var list = await main.GetStringAsync("/AppReleases");
        Assert.Contains("نشر إصدار جديد", list);
        Assert.Contains("ما نُشر إصدار بعد", list);

        var post = await main.PostAsync("/AppReleases/Publish", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["platform"] = "ios", ["versionName"] = "2.0.0", ["buildNumber"] = "20", ["downloadUrl"] = "https://apps.apple.com/app/id123",
            ["notes"] = "نسخة الآيفون", ["isRequired"] = "true", ["__RequestVerificationToken"] = Token(list)
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);

        var after = await main.GetStringAsync("/AppReleases");
        Assert.Contains("2.0.0", after);
        Assert.Contains("نسخة الآيفون", after);
        Assert.Contains("إجباري", after);
        Assert.Contains("https://apps.apple.com/app/id123", after);

        var check = (await (await anon.GetAsync("/api/v1/app/update?platform=ios&build=19")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.True(check.GetProperty("available").GetBoolean());
        Assert.True(check.GetProperty("required").GetBoolean());

        // The super admin cannot publish by posting straight to the action.
        var forbidden = await super.PostAsync("/AppReleases/Publish", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["platform"] = "android", ["versionName"] = "9.0.0", ["buildNumber"] = "90", ["downloadUrl"] = "https://example.com/x.apk", ["__RequestVerificationToken"] = Token(await super.GetStringAsync("/"))
        }));
        Assert.NotEqual(HttpStatusCode.Redirect, forbidden.StatusCode);
        await using var check2 = _factory.Services.CreateAsyncScope();
        Assert.False(await check2.ServiceProvider.GetRequiredService<AppDbContext>().AppReleases.AnyAsync(x => x.VersionName == "9.0.0"));
    }
}

/// <summary>A forced release stops old builds at the API. Builds from before the update check get the download link in the error message.</summary>
public sealed class AppUpdateGateTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    public AppUpdateGateTests(ApiFactory factory) => _factory = factory;

    private static HttpRequestMessage Req(string url, string? build = null, string? platform = null)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        if (build != null) r.Headers.Add("X-App-Build", build);
        if (platform != null) r.Headers.Add("X-App-Platform", platform);
        return r;
    }

    private async Task Publish(AppDbContext db, int adminId, string platform, int build, bool required, bool active = true)
    {
        db.AppReleases.Add(new AppRelease { Platform = platform, VersionName = $"2.0.{build}", BuildNumber = build, DownloadUrl = $"https://example.com/{platform}-{build}.apk", IsRequired = required, IsActive = active, PublishedByAdminId = adminId });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_public_app_page_offers_one_download_button_without_login()
    {
        var http = _factory.CreateClient();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var admin = new Admin { Name = "رئيسي", PhoneNumber = "07770000002", PasswordHash = pw.Hash("secret"), Role = AdminRole.MainAdmin, IsActive = true };
            db.Admins.Add(admin);
            await db.SaveChangesAsync();
            await Publish(db, admin.Id, "android", 50, required: false);
        }
        var r = await http.GetAsync("/app");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("https://example.com/android-50.apk", html);
        Assert.Contains("تنزيل التطبيق", html);
        Assert.Contains("2.0.50", html);
    }

    [Fact]
    public async Task Old_builds_are_told_where_to_download_and_current_builds_are_not_touched()
    {
        var http = _factory.CreateClient();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
        var admin = new Admin { Name = "رئيسي", PhoneNumber = "07770000001", PasswordHash = pw.Hash("secret"), Role = AdminRole.MainAdmin, IsActive = true };
        db.Admins.Add(admin);
        await db.SaveChangesAsync();

        // Nothing forced yet (an optional release does not block anyone).
        await Publish(db, admin.Id, "android", 10, required: false);
        Assert.NotEqual(HttpStatusCode.UpgradeRequired, (await http.SendAsync(Req("/api/v1/me"))).StatusCode);

        // A forced release: a build with no headers (before the update check) is refused at once, even on the login call.
        await Publish(db, admin.Id, "android", 11, required: true);
        var legacy = await http.SendAsync(Req("/api/v1/me"));
        Assert.Equal(HttpStatusCode.UpgradeRequired, legacy.StatusCode);
        var body = await legacy.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("success").GetBoolean());
        var message = body.GetProperty("message").GetString()!;
        Assert.Contains("/app", message); // a short address to type: an old app cannot open or copy a link
        Assert.Contains(legacy.RequestMessage!.RequestUri!.Host, message);
        Assert.DoesNotContain("example.com/android-11.apk", message);
        Assert.Contains("2.0.11", message);
        Assert.Equal("https://example.com/android-11.apk", body.GetProperty("data").GetProperty("downloadUrl").GetString());
        var login = await http.PostAsJsonAsync("/api/v1/auth/login", new { phoneNumber = "07700000000", password = "x" });
        Assert.Equal(HttpStatusCode.UpgradeRequired, login.StatusCode);

        // A build older than the forced one is refused too; the forced build itself, and newer ones, are not.
        Assert.Equal(HttpStatusCode.UpgradeRequired, (await http.SendAsync(Req("/api/v1/me", "9", "android"))).StatusCode);
        Assert.Equal(HttpStatusCode.UpgradeRequired, (await http.SendAsync(Req("/api/v1/me", "10", "android"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req("/api/v1/me", "11", "android"))).StatusCode); // reaches the API: no token
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req("/api/v1/me", "12", "android"))).StatusCode);

        // The check endpoint stays open for every build, so a new build can still read what to install.
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req("/api/v1/app/update?platform=android&build=1"))).StatusCode);

        // Another platform, or a build that names no known platform, is not stopped by an Android release.
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req("/api/v1/me", "1", "ios"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req("/api/v1/me", "1", "symbian"))).StatusCode);

        // Withdrawing the forced release lets the old builds in again.
        foreach (var r in db.AppReleases.Where(x => x.IsRequired)) r.IsActive = false;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req("/api/v1/me"))).StatusCode);
    }
}
