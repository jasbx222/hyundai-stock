using System.Net;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using HyundaiStock.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace HyundaiStock.Tests;

/// <summary>Excel exports of the parts page: who may use them, and that a file holds only the rows the page lists for that account.</summary>
public sealed class PartsExportTests : IDisposable
{
    private readonly ApiFactory _factory = new();
    private readonly AsyncServiceScope _scope;
    private readonly AppDbContext _db;
    private readonly ExportService _export;
    private readonly PartService _parts;
    private readonly Branch _b1 = new() { Name = "بغداد", Number = 41 };
    private readonly Branch _b2 = new() { Name = "البصرة", Number = 42 };
    private readonly Branch _b3 = new() { Name = "أربيل", Number = 43 };
    private readonly StocktakingSession _old, _session;

    public PartsExportTests()
    {
        _scope = _factory.Services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _export = _scope.ServiceProvider.GetRequiredService<ExportService>();
        _parts = _scope.ServiceProvider.GetRequiredService<PartService>();
        var pw = _scope.ServiceProvider.GetRequiredService<IPasswordService>();
        _db.Branches.AddRange(_b1, _b2, _b3);
        _db.SaveChanges();
        var main = new Admin { Name = "رئيسي", PhoneNumber = "07741000001", PasswordHash = pw.Hash("secret"), Role = AdminRole.MainAdmin, IsActive = true };
        var acc = new Admin { Name = "محاسب", PhoneNumber = "07741000002", PasswordHash = pw.Hash("secret"), Role = AdminRole.Accountant, IsActive = true };
        acc.Branches.Add(new AdminBranch { BranchId = _b1.Id });
        acc.Branches.Add(new AdminBranch { BranchId = _b2.Id });
        var spare = new Admin { Name = "قطع", PhoneNumber = "07741000003", PasswordHash = pw.Hash("secret"), Role = AdminRole.SparePartsManager, BranchId = _b1.Id, IsActive = true };
        _db.Admins.AddRange(main, acc, spare);
        _db.SaveChanges();
        _old = new StocktakingSession { Year = 2025, Name = "جرد سنوي 2025", Status = SessionStatus.Completed, StartedByAdminId = main.Id, StartedAt = DateTime.UtcNow.AddYears(-1), FileName = "o.xlsx", StoredFileName = "o.xlsx" };
        _session = new StocktakingSession { Year = 2026, Name = "جرد سنوي 2026", Status = SessionStatus.InProgress, StartedByAdminId = main.Id, FileName = "a.xlsx", StoredFileName = "a.xlsx" };
        _db.Sessions.AddRange(_old, _session);
        _db.SaveChanges();
        void Part(StocktakingSession s, string number, Branch b, int system, int? counted) =>
            _db.InventoryParts.Add(new InventoryPart { SessionId = s.Id, PartNumber = number, Description = "قطعة", SystemQuantity = system, CountedQuantity = counted, BranchId = b.Id });
        Part(_session, "00A1", _b1, 5, 5); Part(_session, "00A2", _b1, 5, 3); Part(_session, "00A3", _b1, 5, null);
        Part(_session, "00B1", _b2, 5, 9); Part(_session, "00B2", _b2, 5, null);
        Part(_session, "00C1", _b3, 5, 1); Part(_session, "00C2", _b3, 5, null);
        Part(_old, "00OLD", _b1, 5, 5);
        _db.SaveChanges();
    }

    private AdminScope Main() => new(1, "رئيسي", AdminRole.MainAdmin, null);
    private AdminScope Accountant() => new(2, "محاسب", AdminRole.Accountant, null, null, new[] { _b1.Id, _b2.Id });
    private AdminScope AccountsAll() => new(3, "مدير حسابات", AdminRole.AccountsManager, null, null, null, AllBranches: true);
    private AdminScope AdminB2() => new(4, "أدمن", AdminRole.Admin, _b2.Id);

    private static string[] Numbers(byte[] content)
    {
        using var wb = new XLWorkbook(new MemoryStream(content));
        return wb.Worksheets.First().RowsUsed().Skip(1).Select(r => r.Cell(1).GetString()).ToArray();
    }

    [Theory]
    [InlineData(AdminRole.MainAdmin, true)]
    [InlineData(AdminRole.SuperAdmin, true)]
    [InlineData(AdminRole.Admin, true)]
    [InlineData(AdminRole.Accountant, true)]
    [InlineData(AdminRole.AccountsManager, true)]
    [InlineData(AdminRole.WarehouseManager, false)]
    [InlineData(AdminRole.SparePartsManager, false)]
    [InlineData(AdminRole.VehicleWarehouseManager, false)]
    public async Task Parts_Export_is_allowed_only_for_admins_and_the_accounts_roles(AdminRole role, bool allowed)
    {
        var (file, forbidden) = await _export.PartsPageAsync(PartExportKind.All, null, null, null, new AdminScope(9, "x", role, _b1.Id, null, new[] { _b1.Id }));
        Assert.Equal(!allowed, forbidden);
        Assert.Equal(allowed, file != null);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("counted", null)]
    [InlineData("diff", null)]
    [InlineData(null, "00B")]
    [InlineData("diff", "00A")]
    public async Task Parts_Export_holds_exactly_the_rows_of_the_page(string? view, string? search)
    {
        foreach (var scope in new[] { Main(), Accountant(), AccountsAll(), AdminB2() })
        foreach (var sessionId in new int?[] { null, _old.Id })
        {
            var (page, _) = await _parts.ListAsync(new PageQuery(1, 100, search), scope, view, sessionId);
            var (file, _) = await _export.PartsPageAsync(PartExportKind.All, search, view, sessionId, scope);
            Assert.Equal(page.Items.Select(x => x.PartNumber).Order(), Numbers(file!.Content).Order());
        }
    }

    [Fact]
    public async Task Parts_Export_gives_an_accountant_every_assigned_branch_and_no_other()
    {
        var (all, _) = await _export.PartsPageAsync(PartExportKind.All, null, null, null, Accountant());
        Assert.Equal(new[] { "00A1", "00A2", "00A3", "00B1", "00B2" }, Numbers(all!.Content));
        var (uncounted, _) = await _export.PartsPageAsync(PartExportKind.Uncounted, null, null, null, Accountant());
        Assert.Equal(new[] { "00A3", "00B2" }, Numbers(uncounted!.Content));
    }

    [Fact]
    public async Task Parts_Export_older_branch_link_still_cannot_leave_the_admins_branch()
    {
        Assert.Equal(new[] { "00B1", "00B2" }, Numbers((await _export.PartsAsync(PartExportKind.All, new ExportFilter { BranchId = _b2.Id }, AdminB2())).Content));
        Assert.Empty(Numbers((await _export.PartsAsync(PartExportKind.All, new ExportFilter { BranchId = _b1.Id }, AdminB2())).Content));
        Assert.Equal(new[] { "00C1", "00C2" }, Numbers((await _export.PartsAsync(PartExportKind.All, new ExportFilter { BranchId = _b3.Id }, Main())).Content));
    }

    private async Task<HttpClient> LoginAsync(string phone)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = WebUtility.HtmlDecode(Regex.Match(await client.GetStringAsync("/Account/Login"), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        var login = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["PhoneNumber"] = phone, ["Password"] = "secret", ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    [Fact]
    public async Task Parts_Export_buttons_on_the_accountants_page_download_the_filtered_file()
    {
        var client = await LoginAsync("07741000002");
        var html = await client.GetStringAsync("/Parts?search=00A&view=counted");
        var links = Regex.Matches(html, "href=\"(/Parts/Export[^\"]*)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray();
        Assert.Equal(2, links.Length);
        var res = await client.GetAsync(links.Single(x => x.Contains("kind=all")));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(ExportFile.ContentType, res.Content.Headers.ContentType!.MediaType);
        Assert.Equal(new[] { "00A1", "00A2" }, Numbers(await res.Content.ReadAsByteArrayAsync()));
        // The older export links stay closed to the accounts roles.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Exports/Parts?kind=all")).StatusCode);
    }

    [Fact]
    public async Task Parts_Export_is_hidden_and_refused_for_the_spare_parts_manager()
    {
        var client = await LoginAsync("07741000003");
        Assert.DoesNotContain("/Parts/Export", await client.GetStringAsync("/Parts"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Parts/Export?kind=all")).StatusCode);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _factory.Dispose();
    }
}
