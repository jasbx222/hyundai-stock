using ClosedXML.Excel;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using HyundaiStock.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace HyundaiStock.Tests;

/// <summary>
/// Cars page: scanned (مجرود) and unscanned (غير مجرود) chassis in one list, the status / branch / warehouse / employee filters,
/// role scope, and the Excel "export by filter" that must list exactly what the page lists.
/// </summary>
public sealed class CarsPageTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"hyst-cars-{Guid.NewGuid():N}.db");
    private readonly AppDbContext _db;
    private readonly VinService _svc;
    private readonly Branch _b1 = new() { Name = "بغداد", Number = 1 };
    private readonly Branch _b2 = new() { Name = "البصرة", Number = 2 };
    private readonly Warehouse _w1a, _w1b, _w2;
    private readonly AppUser _u1 = new() { Name = "أحمد", PhoneNumber = "07710000011", PasswordHash = "x" };
    private readonly AppUser _u2 = new() { Name = "علي", PhoneNumber = "07710000012", PasswordHash = "x" };
    private readonly StocktakingSession _session;
    private readonly StocktakingSession _old;

    // Session file: V1..V6. Scanned: V1 (u1, w1a), V2 (u2, w1a), V3 (u1, w2), plus V7 which is not in the file (u2, w1b). Unscanned: V4 (w1a), V5 (w1b), V6 (w2).
    private const string V1 = "TMAJB81D4TJ000001", V2 = "TMAJB81D4TJ000002", V3 = "TMAJB81D4TJ000003", V4 = "TMAJB81D4TJ000004",
        V5 = "TMAJB81D4TJ000005", V6 = "TMAJB81D4TJ000006", V7 = "TMAJB81D4TJ000007", Old = "TMAJB81D4TJ000099";

    public CarsPageTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_file}").Options);
        _db.Database.EnsureCreated();
        _svc = new VinService(_db, new SessionLookup(_db));
        _db.Branches.AddRange(_b1, _b2);
        _db.SaveChanges();
        _w1a = new Warehouse { Name = "مخزن بغداد 1", Number = 1, BranchId = _b1.Id, Type = WarehouseType.Type1 };
        _w1b = new Warehouse { Name = "مخزن بغداد 2", Number = 2, BranchId = _b1.Id, Type = WarehouseType.Type1 };
        _w2 = new Warehouse { Name = "مخزن البصرة", Number = 3, BranchId = _b2.Id, Type = WarehouseType.Type1 };
        _db.Warehouses.AddRange(_w1a, _w1b, _w2);
        var admin = new Admin { Name = "رئيسي", PhoneNumber = "07710000001", PasswordHash = "x", Role = AdminRole.MainAdmin, IsActive = true };
        _db.Admins.Add(admin);
        _db.AppUsers.AddRange(_u1, _u2);
        _db.SaveChanges();
        _old = new StocktakingSession { Year = 2025, Name = "جرد سنوي 2025", Status = SessionStatus.Completed, StartedByAdminId = admin.Id, StartedAt = DateTime.UtcNow.AddYears(-1), FileName = "o.xlsx", StoredFileName = "o.xlsx" };
        _session = new StocktakingSession { Year = 2026, Name = "جرد سنوي 2026", Status = SessionStatus.InProgress, StartedByAdminId = admin.Id, FileName = "a.xlsx", StoredFileName = "a.xlsx" };
        _db.Sessions.AddRange(_old, _session);
        _db.SaveChanges();

        void Expect(StocktakingSession s, string vin, Warehouse w, string? model) =>
            _db.ExpectedVins.Add(new ExpectedVin { SessionId = s.Id, Vin = vin, WarehouseId = w.Id, BranchId = w.BranchId, Model = model, ManufactureYear = 2025 });
        Expect(_session, V1, _w1a, "Tucson"); Expect(_session, V2, _w1a, "Elantra"); Expect(_session, V3, _w2, "Accent");
        Expect(_session, V4, _w1a, "Creta"); Expect(_session, V5, _w1b, "Santa Fe"); Expect(_session, V6, _w2, "Sonata");
        Expect(_old, Old, _w1a, "Old");
        var t = DateTime.UtcNow;
        void Scan(StocktakingSession s, string vin, Warehouse w, AppUser u, int minutesAgo) =>
            _db.ScannedVins.Add(new ScannedVin { SessionId = s.Id, Vin = vin, WarehouseId = w.Id, BranchId = w.BranchId, UserId = u.Id, Latitude = 33.3, Longitude = 44.4, CreatedAt = t.AddMinutes(-minutesAgo) });
        Scan(_session, V1, _w1a, _u1, 1); Scan(_session, V2, _w1a, _u2, 2); Scan(_session, V3, _w2, _u1, 3); Scan(_session, V7, _w1b, _u2, 4);
        Scan(_old, Old, _w1a, _u1, 60);
        _db.SaveChanges();
    }

    private AdminScope Main() => new(1, "رئيسي", AdminRole.MainAdmin, null);
    private AdminScope Super() => new(2, "سوبر", AdminRole.SuperAdmin, null);
    private AdminScope AccB1() => new(3, "محاسب", AdminRole.Accountant, null, null, new[] { _b1.Id });
    private AdminScope ManagerAll() => new(4, "مدير حسابات", AdminRole.AccountsManager, null, null, null, AllBranches: true);
    private AdminScope AdminB2() => new(5, "أدمن", AdminRole.Admin, _b2.Id);
    private AdminScope WhManagerW1a() => new(6, "مدير مخزن", AdminRole.WarehouseManager, null, new[] { _w1a.Id });
    private AdminScope Spare() => new(7, "قطع", AdminRole.SparePartsManager, _b1.Id);
    private AdminScope VehicleMgr() => new(8, "مركبات", AdminRole.VehicleWarehouseManager, _b1.Id);

    private Task<PagedResult<CarRow>> List(VinFilter f, AdminScope s, string? search = null, int page = 1, int size = 50) => _svc.ListAsync(f, new PageQuery(page, size, search), s);
    private static string[] Vins(PagedResult<CarRow> p) => p.Items.Select(x => x.Vin).ToArray();

    [Fact]
    public async Task Cars_List_shows_scanned_first_then_unscanned_with_the_status_of_each()
    {
        var page = await List(new VinFilter(), Main());
        Assert.Equal(7, page.TotalCount);
        Assert.Equal(new[] { V1, V2, V3, V7, V4, V5, V6 }, Vins(page));
        Assert.All(page.Items.Take(4), x => { Assert.True(x.Scanned); Assert.NotNull(x.UserName); Assert.NotNull(x.ScannedAt); });
        Assert.All(page.Items.Skip(4), x => { Assert.False(x.Scanned); Assert.Null(x.UserName); Assert.Null(x.ScannedAt); Assert.Null(x.Latitude); });
        var v1 = page.Items.Single(x => x.Vin == V1);
        Assert.Equal("Tucson", v1.VehicleType);
        Assert.Equal("أحمد", v1.UserName);
        var v4 = page.Items.Single(x => x.Vin == V4);
        Assert.Equal("Creta", v4.VehicleType);
        Assert.Equal("مخزن بغداد 1", v4.WarehouseName);
        Assert.Equal("بغداد", v4.BranchName);
        Assert.All(page.Items, x => Assert.Equal("جرد سنوي 2026", x.SessionName));
    }

    [Fact]
    public async Task Cars_List_default_session_is_the_open_one_and_sessionId_picks_another()
    {
        var def = await List(new VinFilter(), Main());
        Assert.DoesNotContain(Old, Vins(def));
        var old = await List(new VinFilter { SessionId = _old.Id }, Main());
        Assert.Equal(new[] { Old }, Vins(old));
        Assert.True(old.Items.Single().Scanned);
        Assert.Empty((await List(new VinFilter { SessionId = 9999 }, Main())).Items);
    }

    [Fact]
    public async Task Cars_List_status_filter_keeps_only_scanned_or_only_unscanned()
    {
        var scanned = await List(new VinFilter { Status = VinFilter.Scanned }, Main());
        Assert.Equal(new[] { V1, V2, V3, V7 }, Vins(scanned));
        Assert.Equal(4, scanned.TotalCount);
        var unscanned = await List(new VinFilter { Status = VinFilter.Unscanned }, Main());
        Assert.Equal(new[] { V4, V5, V6 }, Vins(unscanned));
        Assert.All(unscanned.Items, x => Assert.False(x.Scanned));
        Assert.Equal(7, (await List(new VinFilter { Status = "" }, Main())).TotalCount);
    }

    [Fact]
    public async Task Cars_List_branch_filter_applies_to_both_kinds()
    {
        var b1 = await List(new VinFilter { BranchId = _b1.Id }, Main());
        Assert.Equal(new[] { V1, V2, V7, V4, V5 }, Vins(b1));
        var b2 = await List(new VinFilter { BranchId = _b2.Id }, Main());
        Assert.Equal(new[] { V3, V6 }, Vins(b2));
        Assert.Equal(new[] { V6 }, Vins(await List(new VinFilter { BranchId = _b2.Id, Status = VinFilter.Unscanned }, Main())));
    }

    [Fact]
    public async Task Cars_List_warehouse_filter_applies_to_both_kinds()
    {
        Assert.Equal(new[] { V1, V2, V4 }, Vins(await List(new VinFilter { WarehouseId = _w1a.Id }, Main())));
        Assert.Equal(new[] { V7, V5 }, Vins(await List(new VinFilter { WarehouseId = _w1b.Id }, Main())));
        Assert.Equal(new[] { V3, V6 }, Vins(await List(new VinFilter { WarehouseId = _w2.Id }, Main())));
        Assert.Empty((await List(new VinFilter { BranchId = _b2.Id, WarehouseId = _w1a.Id }, Main())).Items);
    }

    [Fact]
    public async Task Cars_List_employee_filter_keeps_scanned_rows_of_that_employee_only()
    {
        var u1 = await List(new VinFilter { UserId = _u1.Id }, Main());
        Assert.Equal(new[] { V1, V3 }, Vins(u1));
        Assert.All(u1.Items, x => { Assert.True(x.Scanned); Assert.Equal("أحمد", x.UserName); });
        Assert.Equal(new[] { V2, V7 }, Vins(await List(new VinFilter { UserId = _u2.Id }, Main())));
        // Unscanned chassis have no scanner, so asking for them together with an employee gives nothing.
        Assert.Empty((await List(new VinFilter { UserId = _u1.Id, Status = VinFilter.Unscanned }, Main())).Items);
        // Employee + warehouse + branch narrow together.
        Assert.Equal(new[] { V1 }, Vins(await List(new VinFilter { UserId = _u1.Id, BranchId = _b1.Id, WarehouseId = _w1a.Id }, Main())));
        Assert.Empty((await List(new VinFilter { UserId = _u1.Id, BranchId = _b2.Id, WarehouseId = _w1a.Id }, Main())).Items);
    }

    [Fact]
    public async Task Cars_List_search_matches_vin_model_warehouse_and_employee()
    {
        Assert.Equal(new[] { V4 }, Vins(await List(new VinFilter(), Main(), "000004")));
        Assert.Equal(new[] { V6 }, Vins(await List(new VinFilter(), Main(), "Sonata")));          // model: unscanned only
        Assert.Equal(new[] { V2, V7 }, Vins(await List(new VinFilter(), Main(), "علي")));         // employee: scanned only
        Assert.Equal(new[] { V1, V2, V4 }, Vins(await List(new VinFilter(), Main(), "بغداد 1"))); // warehouse name of both kinds
        Assert.Equal(new[] { V4 }, Vins(await List(new VinFilter { Status = VinFilter.Unscanned }, Main(), "بغداد 1")));
    }

    [Fact]
    public async Task Cars_List_pages_across_the_scanned_and_unscanned_boundary()
    {
        var p1 = await List(new VinFilter(), Main(), page: 1, size: 3);
        var p2 = await List(new VinFilter(), Main(), page: 2, size: 3);
        var p3 = await List(new VinFilter(), Main(), page: 3, size: 3);
        Assert.Equal(new[] { V1, V2, V3 }, Vins(p1));
        Assert.Equal(new[] { V7, V4, V5 }, Vins(p2));
        Assert.Equal(new[] { V6 }, Vins(p3));
        Assert.All(new[] { p1, p2, p3 }, p => Assert.Equal(7, p.TotalCount));
        Assert.Equal(3, p3.Page);
        // Past the last page falls back to it.
        Assert.Equal(new[] { V6 }, Vins(await List(new VinFilter(), Main(), page: 9, size: 3)));
        // Only unscanned rows: the second page starts right after the first.
        Assert.Equal(new[] { V6 }, Vins(await List(new VinFilter { Status = VinFilter.Unscanned }, Main(), page: 2, size: 2)));
    }

    [Fact]
    public async Task Cars_List_accountant_sees_only_assigned_branches_and_cannot_widen_it_with_a_filter()
    {
        var acc = await List(new VinFilter(), AccB1());
        Assert.Equal(new[] { V1, V2, V7, V4, V5 }, Vins(acc));
        Assert.DoesNotContain(V3, Vins(acc));
        Assert.DoesNotContain(V6, Vins(acc));
        Assert.Empty((await List(new VinFilter { BranchId = _b2.Id }, AccB1())).Items);
        Assert.Empty((await List(new VinFilter { WarehouseId = _w2.Id }, AccB1())).Items);
        Assert.Empty((await List(new VinFilter { WarehouseId = _w2.Id, Status = VinFilter.Unscanned }, AccB1())).Items);
        // The employee filter cannot reach a scan outside the scope either: u1 also scanned V3 in Basra.
        Assert.Equal(new[] { V1 }, Vins(await List(new VinFilter { UserId = _u1.Id }, AccB1())));
    }

    [Fact]
    public async Task Cars_List_accounts_manager_with_all_branches_and_super_admin_see_everything()
    {
        Assert.Equal(7, (await List(new VinFilter(), ManagerAll())).TotalCount);
        Assert.Equal(7, (await List(new VinFilter(), Super())).TotalCount);
    }

    [Fact]
    public async Task Cars_List_branch_admin_and_warehouse_manager_are_scoped_for_scanned_and_unscanned()
    {
        Assert.Equal(new[] { V3, V6 }, Vins(await List(new VinFilter(), AdminB2())));
        Assert.Equal(new[] { V1, V2, V4 }, Vins(await List(new VinFilter(), WhManagerW1a())));
        Assert.Empty((await List(new VinFilter { WarehouseId = _w1b.Id }, WhManagerW1a())).Items);
    }

    [Fact]
    public async Task Cars_List_session_file_rows_without_a_warehouse_stay_hidden_from_scoped_roles()
    {
        _db.ExpectedVins.Add(new ExpectedVin { SessionId = _session.Id, Vin = "TMAJB81D4TJ000008", Model = "NoWarehouse" });
        await _db.SaveChangesAsync();
        Assert.Contains("TMAJB81D4TJ000008", Vins(await List(new VinFilter { Status = VinFilter.Unscanned }, Main())));
        Assert.DoesNotContain("TMAJB81D4TJ000008", Vins(await List(new VinFilter(), AccB1())));
    }

    [Fact]
    public async Task Cars_Scanners_lists_the_employees_who_scanned_inside_the_scope()
    {
        Assert.Equal(new HashSet<string> { "أحمد", "علي" }, (await _svc.ScannersAsync(Main(), null)).Select(x => x.Name).ToHashSet());
        var basra = await _svc.ScannersAsync(AdminB2(), null);
        Assert.Equal(new[] { _u1.Id }, basra.Select(x => x.Id).ToArray());
        Assert.Equal(new[] { _u1.Id }, (await _svc.ScannersAsync(Main(), _old.Id)).Select(x => x.Id).ToArray());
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
    public async Task Cars_Export_is_allowed_only_for_admins_and_the_accounts_roles(AdminRole role, bool allowed)
    {
        var scope = new AdminScope(10, "x", role, _b1.Id, new[] { _w1a.Id }, new[] { _b1.Id }, AllBranches: true);
        Assert.Equal(allowed, scope.CanExportCars);
        var (file, forbidden) = await _svc.ExportAsync(new VinFilter(), null, scope);
        Assert.Equal(!allowed, forbidden);
        Assert.Equal(allowed, file != null);
    }

    private static List<string[]> Read(ExportFile f)
    {
        using var wb = new XLWorkbook(new MemoryStream(f.Content));
        var ws = wb.Worksheet("Cars");
        var rows = new List<string[]>();
        foreach (var r in ws.RowsUsed())
            rows.Add(Enumerable.Range(1, VinService.ExportHeaders.Length).Select(c => r.Cell(c).GetString()).ToArray());
        return rows;
    }

    [Fact]
    public async Task Cars_Export_has_the_headers_the_status_and_the_scanner_of_each_row()
    {
        var (file, _) = await _svc.ExportAsync(new VinFilter(), null, AccB1());
        var rows = Read(file!);
        Assert.Equal(VinService.ExportHeaders, rows[0]);
        Assert.Equal(1 + 5, rows.Count);
        var v1 = rows.Single(r => r[0] == V1);
        Assert.Equal("Scanned", v1[1]); Assert.Equal("أحمد", v1[5]); Assert.NotEqual("", v1[8]); Assert.StartsWith("https://www.google.com/maps?q=", v1[11]);
        var v4 = rows.Single(r => r[0] == V4);
        Assert.Equal("Not Scanned", v4[1]); Assert.Equal("Creta", v4[2]); Assert.Equal("", v4[5]); Assert.Equal("", v4[8]);
        Assert.StartsWith("Cars-", file!.FileName);
    }

    [Theory]
    [InlineData(null, null, null, null, null)]
    [InlineData("scanned", null, null, null, null)]
    [InlineData("unscanned", null, null, null, null)]
    [InlineData(null, "b1", null, null, null)]
    [InlineData(null, null, "w1a", null, null)]
    [InlineData(null, null, null, "u1", null)]
    [InlineData("unscanned", "b1", null, null, "Santa")]
    [InlineData(null, "b1", "w1a", "u2", null)]
    [InlineData(null, null, null, null, "بغداد")]
    public async Task Cars_Export_matches_exactly_what_the_page_lists(string? status, string? branch, string? warehouse, string? user, string? search)
    {
        var f = new VinFilter
        {
            Status = status,
            BranchId = branch == "b1" ? _b1.Id : null,
            WarehouseId = warehouse == "w1a" ? _w1a.Id : null,
            UserId = user == "u1" ? _u1.Id : user == "u2" ? _u2.Id : null
        };
        foreach (var scope in new[] { Main(), AccB1(), ManagerAll() })
        {
            var page = await List(f, scope, search);
            var (file, forbidden) = await _svc.ExportAsync(f, search, scope);
            Assert.False(forbidden);
            var rows = Read(file!).Skip(1).ToList();
            Assert.Equal(Vins(page), rows.Select(r => r[0]).ToArray());
            Assert.Equal(page.Items.Select(x => x.Scanned ? "Scanned" : "Not Scanned").ToArray(), rows.Select(r => r[1]).ToArray());
        }
    }

    [Fact]
    public async Task Cars_Export_follows_the_chosen_session_and_never_leaks_other_branches_to_an_accountant()
    {
        var (oldFile, _) = await _svc.ExportAsync(new VinFilter { SessionId = _old.Id }, null, AccB1());
        Assert.Equal(new[] { Old }, Read(oldFile!).Skip(1).Select(r => r[0]).ToArray());
        Assert.Contains("2025", oldFile!.FileName);

        var (mine, _) = await _svc.ExportAsync(new VinFilter(), null, AccB1());
        Assert.DoesNotContain(Read(mine!), r => r[0] is V3 or V6);
        var (otherBranch, forbidden) = await _svc.ExportAsync(new VinFilter { BranchId = _b2.Id }, null, AccB1());
        Assert.False(forbidden);
        Assert.Empty(Read(otherBranch!).Skip(1));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_file); } catch { }
    }
}
