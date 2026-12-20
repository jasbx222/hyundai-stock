using ClosedXML.Excel;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using HyundaiStock.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyundaiStock.Tests;

/// <summary>A session can count the whole company, one branch, or one warehouse. Sessions of different branches or warehouses run side by side.</summary>
public sealed class BranchWarehouseSessionTests
{
    /// <summary>One part row per (part number, branch number) pair.</summary>
    private static MemoryStream Workbook(params (string part, int? branchNumber)[] rows)
    {
        using var wb = new XLWorkbook(); var sheet = wb.AddWorksheet("Parts");
        var headers = new[] { "Part Number", "System Quantity", "Branch" };
        for (var c = 0; c < headers.Length; c++) sheet.Cell(1, c + 1).Value = headers[c];
        for (var r = 0; r < rows.Length; r++)
        {
            sheet.Cell(r + 2, 1).Value = rows[r].part; sheet.Cell(r + 2, 2).Value = 4; sheet.Cell(r + 2, 3).Value = rows[r].branchNumber ?? 0;
        }
        var stream = new MemoryStream(); wb.SaveAs(stream); stream.Position = 0; return stream;
    }

    private static Task<OpResult> Start(SessionService svc, AdminScope me, int month, MemoryStream f, int? branchId = null, int? warehouseId = null) =>
        svc.StartAsync(SessionKind.Monthly, 2031, month, new[] { ((Stream)f, "m.xlsx", f.Length) }, me, branchId, warehouseId);

    private sealed record Fixture(ApiFactory Factory, AsyncServiceScope Scope, AppDbContext Db, SessionService Svc, AdminScope Me, List<Branch> Branches, List<Warehouse> Warehouses);

    private static async Task<Fixture> Open()
    {
        var factory = new ApiFactory { Demo = true };
        var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var svc = scope.ServiceProvider.GetRequiredService<SessionService>();
        var main = await db.Admins.SingleAsync(x => x.Role == AdminRole.MainAdmin);
        var me = new AdminScope(main.Id, main.Name, AdminRole.AccountsManager, null);
        // The demo year is open: close it so the scoped sessions below are the only ones.
        var live = await db.Sessions.SingleAsync(x => x.Status == SessionStatus.InProgress);
        Assert.True((await svc.EndAsync(live.Id, me)).Ok);
        var branches = await db.Branches.OrderBy(x => x.Id).Take(2).ToListAsync();
        var warehouses = await db.Warehouses.Where(x => x.BranchId == branches[0].Id).OrderBy(x => x.Id).ToListAsync();
        return new(factory, scope, db, svc, me, branches, warehouses);
    }

    [Fact]
    public async Task Sessions_of_different_branches_are_open_together_but_the_same_scope_is_not()
    {
        var f = await Open();
        using var _ = f.Factory; await using var __ = f.Scope;
        var (a, b) = (f.Branches[0], f.Branches[1]);

        // The file holds both branches; each session keeps only its own branch.
        using (var file = Workbook(("BR-A-1", a.Number), ("BR-A-2", a.Number), ("BR-B-1", b.Number)))
            Assert.True((await Start(f.Svc, f.Me, 1, file, a.Id)).Ok);
        using (var file = Workbook(("BR-A-1", a.Number), ("BR-B-1", b.Number)))
            Assert.True((await Start(f.Svc, f.Me, 1, file, b.Id)).Ok);

        var sa = await f.Db.Sessions.SingleAsync(x => x.BranchId == a.Id);
        var sb = await f.Db.Sessions.SingleAsync(x => x.BranchId == b.Id);
        Assert.Equal(SessionStatus.InProgress, sa.Status); Assert.Equal(SessionStatus.InProgress, sb.Status);
        Assert.Contains(a.Name, sa.Name); Assert.Contains(b.Name, sb.Name);
        Assert.Equal(new[] { "BR-A-1", "BR-A-2" }, await f.Db.InventoryParts.Where(x => x.SessionId == sa.Id).Select(x => x.PartNumber).OrderBy(x => x).ToArrayAsync());
        Assert.Equal(new[] { "BR-B-1" }, await f.Db.InventoryParts.Where(x => x.SessionId == sb.Id).Select(x => x.PartNumber).ToArrayAsync());

        // The same branch cannot be opened twice, nor can the whole company while a branch is open.
        using (var file = Workbook(("BR-A-3", a.Number)))
            Assert.Contains("جلسة جرد مفتوحة", (await Start(f.Svc, f.Me, 2, file, a.Id)).Error);
        using (var file = Workbook(("ALL-1", a.Number)))
            Assert.Contains("جلسة جرد مفتوحة", (await Start(f.Svc, f.Me, 3, file)).Error);
        // A warehouse of a branch that has an open session is covered by it too.
        using (var file = Workbook(("BR-A-4", a.Number)))
            Assert.Contains("جلسة جرد مفتوحة", (await Start(f.Svc, f.Me, 4, file, a.Id, f.Warehouses[0].Id)).Error);
        Assert.Equal(2, await f.Db.Sessions.CountAsync(x => x.Status == SessionStatus.InProgress));

        // Ending one branch frees only that branch.
        Assert.True((await f.Svc.EndAsync(sa.Id, f.Me)).Ok);
        using (var file = Workbook(("BR-A-5", a.Number)))
            Assert.True((await Start(f.Svc, f.Me, 5, file, a.Id)).Ok);
        Assert.True((await f.Svc.EndAsync((await f.Db.Sessions.SingleAsync(x => x.BranchId == a.Id && x.Status == SessionStatus.InProgress)).Id, f.Me)).Ok);
        // The month is unique per scope: branch A in January is taken, branch B in February is free.
        using (var file = Workbook(("BR-A-6", a.Number)))
            Assert.Contains("للشهر نفسه", (await Start(f.Svc, f.Me, 1, file, a.Id)).Error);
    }

    [Fact]
    public async Task A_warehouse_session_keeps_only_that_warehouse_and_blocks_only_it()
    {
        var f = await Open();
        using var _ = f.Factory; await using var __ = f.Scope;
        var a = f.Branches[0]; var (w1, w2) = (f.Warehouses[0], f.Warehouses[1]);

        // A file with nothing for the chosen branch is refused and creates nothing.
        var before = await f.Db.Sessions.CountAsync();
        using (var file = Workbook(("ONLY-B", f.Branches[1].Number)))
            Assert.Contains("لا يحتوي بيانات", (await Start(f.Svc, f.Me, 4, file, a.Id)).Error);
        Assert.Equal(before, await f.Db.Sessions.CountAsync());

        using (var file = Workbook(("W-1", a.Number), ("W-2", a.Number), ("OTHER-BRANCH", f.Branches[1].Number)))
            Assert.True((await Start(f.Svc, f.Me, 1, file, null, w1.Id)).Ok);
        var s1 = await f.Db.Sessions.SingleAsync(x => x.WarehouseId == w1.Id);
        Assert.Equal(a.Id, s1.BranchId); // the branch comes from the warehouse
        Assert.Contains(w1.Name, s1.Name);
        // The branch-level rows are placed in the session warehouse and other branches are dropped.
        Assert.Equal(new[] { "W-1", "W-2" }, await f.Db.InventoryParts.Where(x => x.SessionId == s1.Id && x.WarehouseId == w1.Id).Select(x => x.PartNumber).OrderBy(x => x).ToArrayAsync());
        Assert.Equal(2, await f.Db.InventoryParts.CountAsync(x => x.SessionId == s1.Id));

        // Another warehouse of the same branch is a different scope; the whole branch is not.
        using (var file = Workbook(("W-3", a.Number)))
            Assert.True((await Start(f.Svc, f.Me, 1, file, a.Id, w2.Id)).Ok);
        using (var file = Workbook(("W-4", a.Number)))
            Assert.Contains("جلسة جرد مفتوحة", (await Start(f.Svc, f.Me, 2, file, a.Id)).Error);
        // A warehouse that is not of the chosen branch is refused.
        using (var file = Workbook(("W-5", a.Number)))
            Assert.Equal("المخزن لا يتبع الفرع المحدد", (await Start(f.Svc, f.Me, 3, file, f.Branches[1].Id, w1.Id)).Error);
    }

    [Fact]
    public async Task The_app_follows_the_session_of_the_users_branch()
    {
        var f = await Open();
        using var _ = f.Factory; await using var __ = f.Scope;
        var (a, b) = (f.Branches[0], f.Branches[1]);
        var mobile = f.Scope.ServiceProvider.GetRequiredService<MobileService>();
        var userA = await f.Db.AppUserWarehouses.Where(x => x.Warehouse!.BranchId == a.Id).Select(x => x.AppUserId).FirstAsync();
        var userB = await f.Db.AppUserWarehouses.Where(x => x.Warehouse!.BranchId == b.Id).Select(x => x.AppUserId).FirstAsync();

        // Only branch A is open: A's user sees it, B's user has no session.
        using (var file = Workbook(("APP-A", a.Number)))
            Assert.True((await Start(f.Svc, f.Me, 1, file, a.Id)).Ok);
        var sa = await f.Db.Sessions.SingleAsync(x => x.BranchId == a.Id);
        Assert.Equal(sa.Id, (await mobile.CurrentSessionAsync(userA))!.Id);
        Assert.Null(await mobile.CurrentSessionAsync(userB));
        var none = await mobile.PartsAsync(userB, new PageQuery(1, 20), null, null);
        Assert.Equal(409, none.Status);

        // Branch B opens beside it. Each user sees and counts only their own session.
        using (var file = Workbook(("APP-B", b.Number)))
            Assert.True((await Start(f.Svc, f.Me, 1, file, b.Id)).Ok);
        var sb = await f.Db.Sessions.SingleAsync(x => x.BranchId == b.Id);
        Assert.Equal(sb.Id, (await mobile.CurrentSessionAsync(userB))!.Id);
        Assert.Equal(sa.Id, (await mobile.CurrentSessionAsync(userA))!.Id);
        var listA = await mobile.PartsAsync(userA, new PageQuery(1, 20), null, null);
        Assert.Equal("APP-A", Assert.Single(listA.Data!.Items).PartNumber);
        var listB = await mobile.PartsAsync(userB, new PageQuery(1, 20), null, null);
        Assert.Equal("APP-B", Assert.Single(listB.Data!.Items).PartNumber);

        var partB = (await f.Db.InventoryParts.SingleAsync(x => x.SessionId == sb.Id)).Id;
        // A cannot count B's row, B can.
        Assert.Equal(404, (await mobile.CountAsync(userA, new CountInput { PartId = partB, Quantity = 3, Latitude = 33.3, Longitude = 44.4 })).Status);
        var counted = await mobile.CountAsync(userB, new CountInput { PartId = partB, Quantity = 3, Latitude = 33.3, Longitude = 44.4 });
        Assert.Null(counted.Error);
        Assert.Equal(3, (await f.Db.InventoryParts.SingleAsync(x => x.Id == partB)).CountedQuantity);

        // Ending A leaves B running.
        Assert.True((await f.Svc.EndAsync(sa.Id, f.Me)).Ok);
        Assert.Null(await mobile.CurrentSessionAsync(userA));
        Assert.Equal(sb.Id, (await mobile.CurrentSessionAsync(userB))!.Id);
    }
}
