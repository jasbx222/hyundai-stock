using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using HyundaiStock.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace HyundaiStock.Tests;

/// <summary>جرد الشحنات: import of the Hyundai shipment file, blind counting from the app, and the per-shipment report with role-based prices.</summary>
public sealed class ShipmentTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"hyst-ship-{Guid.NewGuid():N}.db");
    private readonly string _uploads = Path.Combine(Path.GetTempPath(), $"hyst-ship-up-{Guid.NewGuid():N}");
    private readonly AppDbContext _db;
    private readonly ShipmentService _svc;
    private readonly ShipmentCountService _count;
    private readonly AppUser _ali, _sara, _partsOnly, _guest;

    private static readonly AdminScope AccountsManager = new(1, "مدير حسابات", AdminRole.AccountsManager, null);
    private static readonly AdminScope Accountant = new(2, "محاسب", AdminRole.Accountant, null);
    private static readonly AdminScope Warehouse = new(3, "مدير مخزن", AdminRole.WarehouseManager, null);
    private static readonly AdminScope Super = new(4, "سوبر", AdminRole.SuperAdmin, null);
    private static readonly AdminScope Main = new(5, "رئيسي", AdminRole.MainAdmin, null);
    private static readonly AdminScope Spare = new(6, "قطع", AdminRole.SparePartsManager, null);

    public ShipmentTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_file}").Options);
        _db.Database.EnsureCreated();
        var pw = new PasswordService();
        _db.Admins.AddRange(
            new Admin { Id = 1, Name = "مدير حسابات", PhoneNumber = "07710000001", PasswordHash = pw.Hash("x"), Role = AdminRole.AccountsManager },
            new Admin { Id = 5, Name = "رئيسي", PhoneNumber = "07710000005", PasswordHash = pw.Hash("x"), Role = AdminRole.MainAdmin });
        _ali = new AppUser { Name = "علي", PhoneNumber = "07730000001", PasswordHash = pw.Hash("x"), CountType = CountType.Shipments };
        _sara = new AppUser { Name = "سارة", PhoneNumber = "07730000002", PasswordHash = pw.Hash("x"), CountType = CountType.All };
        _partsOnly = new AppUser { Name = "قطع", PhoneNumber = "07730000003", PasswordHash = pw.Hash("x"), CountType = CountType.Both };
        _guest = new AppUser { Name = "ضيف", PhoneNumber = "07730000004", PasswordHash = pw.Hash("x"), CountType = CountType.Shipments, IsGuest = true };
        _db.AppUsers.AddRange(_ali, _sara, _partsOnly, _guest);
        _db.SaveChanges();
        _svc = new ShipmentService(_db, Options.Create(new StorageOptions { UploadsPath = _uploads }), new TestHost());
        _count = new ShipmentCountService(_db);
    }

    // ---- workbook builders -------------------------------------------------

    /// <summary>The Sea Shipment layout: «Invoice» with prices, «Packing List» (blank first row, header on row 2) with the cases.</summary>
    private static MemoryStream SeaShipment()
    {
        using var wb = new XLWorkbook();
        var inv = wb.AddWorksheet("Invoice");
        string[] ih = { "Invoice No", "Order Number", "Confirmed Part Number", "Amend Code", "Ordered Part Number", "Unit Price", "Shipped Quantity", "Shipped Amount", "Country of Orifin(ISO)" };
        for (var c = 0; c < ih.Length; c++) inv.Cell(1, c + 1).Value = ih[c];
        object[][] iv =
        {
            new object[] { "S6KA0580", "MR1", "230602F930", "  ", "230602F930", "6.66", 10, 66.6, "KR" },
            new object[] { "S6KA0580", "MR1", "230602F930", "DU", "230602F930", "6.66", 40, 266.4, "KR" },
            new object[] { "S6KA0580", "MR1", "210202F900", "  ", "210202F900", "7.12", 55, 391.6, "KR" },
            new object[] { "S6KA0581", "MR2", "96611N9600", "SI", "96611N9500", "12.25", 3, 36.75, "KR" },
        };
        for (var r = 0; r < iv.Length; r++) for (var c = 0; c < iv[r].Length; c++) inv.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(iv[r][c]);

        var pl = wb.AddWorksheet("Packing List");
        string[] ph = { "Invoice No", "Case No", "Part-Number", "Part Name", "Ship Qty" };
        for (var c = 0; c < ph.Length; c++) pl.Cell(2, c + 1).Value = ph[c]; // row 1 stays blank, as in the real file
        object[][] pv =
        {
            new object[] { "S6KA0580 ", "SPD1PPJ00265 ", "230602F930", "BEARING PAIR SET-C/ROD", 10 },
            new object[] { "S6KA0580", "SPD1PPJ00265", "230602F930", "BEARING PAIR SET-C/ROD", 40 },   // same part twice in one case: merged to 50
            new object[] { "S6KA0580", "SPD1PPJ00265", "210202F900", "BEARING PAIR SET-CRK/SHF", 50 },
            new object[] { "S6KA0580", "SPD1PPJ00266", "210202F900", "BEARING PAIR SET-CRK/SHF", 5 },    // same part in another case: its own line
            new object[] { "S6KA0581", "SPD1PPJ00297", "96611N9600", "HORN ASSY-LOW PITCH", 3 },
        };
        for (var r = 0; r < pv.Length; r++) for (var c = 0; c < pv[r].Length; c++) pl.Cell(r + 3, c + 1).Value = XLCellValue.FromObject(pv[r][c]);
        return Save(wb);
    }

    private static MemoryStream Save(XLWorkbook wb) { var m = new MemoryStream(); wb.SaveAs(m); m.Position = 0; return m; }

    private async Task<int> ImportSea(AdminScope? who = null)
    {
        var r = await _svc.ImportAsync(SeaShipment(), "09-12-2026 Sea Shipment.xlsx", 1000, who ?? AccountsManager);
        Assert.True(r.Ok, r.Error);
        return r.Id!.Value;
    }

    private Task<int> LineId(string invoice, string caseNo, string part) =>
        _db.ShipmentLines.Where(x => x.InvoiceNo == invoice && x.CaseNo == caseNo && x.PartNumber == part).Select(x => x.Id).SingleAsync();

    // ---- reader ------------------------------------------------------------

    [Fact]
    public void Reader_merges_a_part_repeated_in_one_case_and_prices_it_from_the_invoice_sheet()
    {
        var res = ShipmentExcelReader.Read(SeaShipment());
        Assert.Empty(res.Errors);
        Assert.Equal(4, res.Lines.Count);                       // 5 packing rows, one pair merged
        var merged = Assert.Single(res.Lines, x => x.PartNumber == "230602F930");
        Assert.Equal(50, merged.ShipQuantity);
        Assert.Equal("S6KA0580", merged.InvoiceNo);              // trailing spaces trimmed
        Assert.Equal("SPD1PPJ00265", merged.CaseNo);
        Assert.Equal(6.66m, merged.UnitPrice);
        Assert.All(res.Lines.Where(x => x.PartNumber == "210202F900"), x => Assert.Equal(7.12m, x.UnitPrice)); // 391.6 / 55, shared by both cases
        Assert.Equal(2, res.Lines.Count(x => x.PartNumber == "210202F900"));
        Assert.Equal(12.25m, res.Lines.Single(x => x.PartNumber == "96611N9600").UnitPrice);
    }

    [Fact]
    public void Reader_accepts_the_single_sheet_counting_format_and_skips_its_note_row()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Invoice");
        string[] h = { "Invoice No", "Case No", "Order No", "L/I", "Country of Origin", "Part-Number", "Part Name", "Product Type", "Ship Qty", "H/S Code", "Unit Price", "Amount" };
        for (var c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        ws.Cell(2, 6).Value = "Supplied"; ws.Cell(2, 7).Value = "(Part-Number Ordered)";          // note row, no invoice
        ws.Cell(3, 1).Value = "S6LA0516"; ws.Cell(3, 2).Value = "SPD1PPK00101"; ws.Cell(3, 6).Value = "97139BE000"; ws.Cell(3, 7).Value = "EVAPORATOR ASSY"; ws.Cell(3, 9).Value = "4";
        var res = ShipmentExcelReader.Read(Save(wb));
        Assert.Empty(res.Errors);
        var line = Assert.Single(res.Lines);
        Assert.Equal(4, line.ShipQuantity);
        Assert.Null(line.UnitPrice);                                                              // prices are optional
    }

    [Fact]
    public void Reader_skips_the_TOTAL_row_at_the_end_of_the_hyundai_files()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Packing List");
        string[] h = { "Invoice No", "Case No", "Part-Number", "Part Name", "Ship Qty" };
        for (var c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        ws.Cell(2, 1).Value = "S1"; ws.Cell(2, 2).Value = "C1"; ws.Cell(2, 3).Value = "P1"; ws.Cell(2, 5).Value = 2;
        ws.Cell(3, 1).Value = ""; ws.Cell(3, 2).Value = "TOTAL"; ws.Cell(3, 5).Value = 2;
        var res = ShipmentExcelReader.Read(Save(wb));
        Assert.Empty(res.Errors);
        Assert.Single(res.Lines);
    }

    [Fact]
    public void Reader_reports_bad_rows_and_imports_nothing()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Packing List");
        string[] h = { "Invoice No", "Case No", "Part-Number", "Part Name", "Ship Qty" };
        for (var c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        ws.Cell(2, 1).Value = "S1"; ws.Cell(2, 3).Value = "P1"; ws.Cell(2, 5).Value = 2;          // no case
        ws.Cell(3, 1).Value = "S1"; ws.Cell(3, 2).Value = "C1"; ws.Cell(3, 3).Value = "P2"; ws.Cell(3, 5).Value = "abc"; // bad quantity
        ws.Cell(4, 1).Value = "S1"; ws.Cell(4, 2).Value = "C1"; ws.Cell(4, 3).Value = "P3"; ws.Cell(4, 5).Value = 0;     // zero quantity
        var res = ShipmentExcelReader.Read(Save(wb));
        Assert.Equal(3, res.Errors.Count);
        Assert.Empty(res.Lines);
    }

    [Fact]
    public void Reader_refuses_a_workbook_without_the_shipment_columns()
    {
        using var wb = new XLWorkbook();
        wb.AddWorksheet("Parts").Cell(1, 1).Value = "Quantity";
        Assert.Single(ShipmentExcelReader.Read(Save(wb)).Errors);
        Assert.Single(ShipmentExcelReader.Read(new MemoryStream(new byte[] { 1, 2, 3 })).Errors);
    }

    // ---- import ------------------------------------------------------------

    [Fact]
    public async Task Import_stores_the_lines_and_the_original_file()
    {
        var id = await ImportSea();
        Assert.Equal(4, await _db.ShipmentLines.CountAsync(x => x.BatchId == id));
        var f = await _svc.FileAsync(id, Warehouse);
        Assert.NotNull(f);
        Assert.True(File.Exists(f!.Value.path));
        Assert.Equal("09-12-2026 Sea Shipment.xlsx", f.Value.name);
    }

    [Fact]
    public async Task The_same_shipment_cannot_be_imported_twice()
    {
        await ImportSea();
        var again = await _svc.ImportAsync(SeaShipment(), "again.xlsx", 1000, Main);
        Assert.False(again.Ok);
        Assert.Contains("S6KA0580", again.Error);
        Assert.Equal(4, await _db.ShipmentLines.CountAsync());
        Assert.Single(await _db.ShipmentBatches.ToListAsync());
    }

    [Theory]
    [InlineData(AdminRole.AccountsManager, true)]
    [InlineData(AdminRole.MainAdmin, true)]
    [InlineData(AdminRole.SuperAdmin, false)]
    [InlineData(AdminRole.Accountant, false)]
    [InlineData(AdminRole.WarehouseManager, false)]
    [InlineData(AdminRole.SparePartsManager, false)]
    [InlineData(AdminRole.Admin, false)]
    public async Task Only_the_accounts_manager_and_main_admin_import(AdminRole role, bool allowed)
    {
        var r = await _svc.ImportAsync(SeaShipment(), "a.xlsx", 1000, new AdminScope(role == AdminRole.MainAdmin ? 5 : 1, "x", role, null)); // ids of the seeded admins
        Assert.Equal(allowed, r.Ok);
        Assert.Equal(allowed ? 4 : 0, await _db.ShipmentLines.CountAsync());
    }

    [Fact]
    public async Task Import_rejects_a_wrong_extension_and_an_empty_file()
    {
        Assert.False((await _svc.ImportAsync(SeaShipment(), "a.csv", 10, AccountsManager)).Ok);
        Assert.False((await _svc.ImportAsync(new MemoryStream(), "a.xlsx", 0, AccountsManager)).Ok);
        Assert.False((await _svc.ImportAsync(new MemoryStream(new byte[] { 1 }), "a.xlsx", 1, AccountsManager)).Ok);
    }

    // ---- mobile counting ---------------------------------------------------

    [Fact]
    public async Task Counting_follows_the_count_type_and_the_guest_rule()
    {
        await ImportSea();
        var line = await LineId("S6KA0580", "SPD1PPJ00265", "230602F930");
        Assert.Equal(403, (await _count.CountAsync(_partsOnly.Id, new ShipmentCountInput { LineId = line, Quantity = 1 })).Status);
        Assert.Equal(CountTypes.ShipmentsDenied, (await _count.ShipmentsAsync(_partsOnly.Id, new PageQuery(1, 10))).Error);
        Assert.Equal(Guests.Denied, (await _count.CountAsync(_guest.Id, new ShipmentCountInput { LineId = line, Quantity = 1 })).Error);
        Assert.Null((await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = 50 })).Error);
        Assert.Null((await _count.ShipmentsAsync(_sara.Id, new PageQuery(1, 10))).Error);
    }

    [Fact]
    public async Task The_built_in_app_guest_sees_no_shipments()
    {
        await ImportSea();
        var appGuest = new AppUser { Name = "ضيف", PhoneNumber = Guests.Phone, PasswordHash = "", CountType = CountType.All, IsGuest = true };
        _db.AppUsers.Add(appGuest); await _db.SaveChangesAsync();
        Assert.Empty((await _count.ShipmentsAsync(appGuest.Id, new PageQuery(1, 10))).Data!.Items);
        Assert.Empty((await _count.LinesAsync(appGuest.Id, new PageQuery(1, 10), null, null, null, false, null)).Data!.Items);
    }

    [Fact]
    public async Task A_line_is_counted_once_and_the_second_employee_is_told_who_without_the_quantity()
    {
        await ImportSea();
        var line = await LineId("S6KA0580", "SPD1PPJ00265", "230602F930");
        var first = await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = 48 });
        Assert.Null(first.Error);
        Assert.True(first.Data!.CountedByMe);
        Assert.Equal(48, first.Data.CountedQuantity);

        var second = await _count.CountAsync(_sara.Id, new ShipmentCountInput { LineId = line, Quantity = 50 });
        Assert.Equal(409, second.Status);
        Assert.Contains("علي", second.Error);
        Assert.Equal("علي", ((CountedByDetail)second.Detail!).CountedBy);

        var seenBySara = (await _count.LinesAsync(_sara.Id, new PageQuery(1, 10), "S6KA0580", "SPD1PPJ00265", null, false, "230602F930")).Data!.Items.Single();
        Assert.True(seenBySara.IsCounted);
        Assert.Equal("علي", seenBySara.CountedBy);
        Assert.Null(seenBySara.CountedQuantity);                                                  // the quantity stays private

        Assert.Null((await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = 50 })).Error); // the same employee may count again
        Assert.Equal(50, (await _db.ShipmentLines.SingleAsync(x => x.Id == line)).CountedQuantity);
    }

    [Fact]
    public async Task A_line_can_be_counted_by_shipment_case_and_scanned_part_number()
    {
        await ImportSea();
        var r = await _count.CountAsync(_ali.Id, new ShipmentCountInput { InvoiceNo = "s6ka0580", CaseNo = "spd1ppj00266", PartNumber = "210202 f900", Quantity = 5 });
        Assert.Null(r.Error);
        Assert.Equal("SPD1PPJ00266", r.Data!.CaseNo);
        Assert.Equal(404, (await _count.CountAsync(_ali.Id, new ShipmentCountInput { InvoiceNo = "S6KA0580", CaseNo = "NOPE", PartNumber = "210202F900", Quantity = 5 })).Status);
        Assert.Equal(400, (await _count.CountAsync(_ali.Id, new ShipmentCountInput { InvoiceNo = "S6KA0580", Quantity = 5 })).Status);
    }

    [Fact]
    public async Task Count_input_is_validated_and_a_location_is_not_required()
    {
        await ImportSea();
        var line = await LineId("S6KA0580", "SPD1PPJ00265", "230602F930");
        Assert.Equal(400, (await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = -1 })).Status);
        Assert.Equal(400, (await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = null })).Status);
        Assert.Equal(400, (await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = ShipmentCountService.MaxQuantity + 1 })).Status);
        Assert.Equal(400, (await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = 1, Latitude = 0, Longitude = 0 })).Status);
        Assert.Equal(404, (await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = 999999, Quantity = 1 })).Status);
        var ok = await _count.CountAsync(_ali.Id, new ShipmentCountInput { LineId = line, Quantity = 0 });   // zero is a real count
        Assert.Null(ok.Error);
        Assert.Equal(0, ok.Data!.CountedQuantity);
        Assert.Null((await _db.ShipmentLines.SingleAsync(x => x.Id == line)).Latitude);
    }

    [Fact]
    public void The_app_line_never_carries_the_shipped_quantity_or_the_price()
    {
        var names = typeof(MobileShipmentLine).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n => n.Contains("Ship", StringComparison.OrdinalIgnoreCase) && n != "InvoiceNo");
        Assert.DoesNotContain(names, n => n.Contains("Price", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(MobileShipment).GetProperties(), p => p.Name.Contains("Qty") || p.Name.Contains("Price"));
    }

    [Fact]
    public async Task Lines_can_be_found_by_shipment_case_and_scanned_part_across_shipments()
    {
        await ImportSea();
        var byCase = (await _count.LinesAsync(_ali.Id, new PageQuery(1, 10), "S6KA0580", "SPD1PPJ00265", null, false, null)).Data!;
        Assert.Equal(2, byCase.TotalCount);
        var byPart = (await _count.LinesAsync(_ali.Id, new PageQuery(1, 10), null, null, null, false, "210202-F900")).Data!;
        Assert.Equal(2, byPart.TotalCount);                                                      // the part sits in two cases
        var shipments = (await _count.ShipmentsAsync(_ali.Id, new PageQuery(1, 10))).Data!.Items;
        Assert.Equal(new[] { "S6KA0580", "S6KA0581" }, shipments.Select(x => x.InvoiceNo));
    }

    // ---- report ------------------------------------------------------------

    private async Task CountSome()
    {
        await _count.CountAsync(_ali.Id, new ShipmentCountInput { InvoiceNo = "S6KA0580", CaseNo = "SPD1PPJ00265", PartNumber = "230602F930", Quantity = 48 });  // ship 50: shortage 2 (6.66)
        await _count.CountAsync(_ali.Id, new ShipmentCountInput { InvoiceNo = "S6KA0580", CaseNo = "SPD1PPJ00265", PartNumber = "210202F900", Quantity = 50 });  // ship 50: match
        await _count.CountAsync(_ali.Id, new ShipmentCountInput { InvoiceNo = "S6KA0580", CaseNo = "SPD1PPJ00266", PartNumber = "210202F900", Quantity = 8 });   // ship 5: surplus 3 (7.12)
        // the S6KA0581 line stays uncounted
    }

    [Fact]
    public async Task The_report_totals_counted_uncounted_shortage_and_surplus()
    {
        await ImportSea(); await CountSome();
        var (page, sum) = await _svc.ReportAsync(new ShipmentFilter(), new PageQuery(1, 20), Accountant);
        Assert.Equal(4, page.TotalCount);
        Assert.Equal(4, sum.Lines); Assert.Equal(3, sum.CountedLines); Assert.Equal(1, sum.UncountedLines); Assert.Equal(1, sum.MatchedLines);
        Assert.Equal(1, sum.ShortageLines); Assert.Equal(2, sum.ShortageQty);
        Assert.Equal(1, sum.SurplusLines); Assert.Equal(3, sum.SurplusQty);
        Assert.Equal(108, sum.ShipQty); Assert.Equal(106, sum.CountedQty);
        Assert.Equal(13.32m, sum.ShortageValue);
        Assert.Equal(21.36m, sum.SurplusValue);
        var short1 = page.Items.Single(x => x.PartNumber == "230602F930");
        Assert.Equal("علي", short1.CountedBy);
        Assert.Equal(-13.32m, short1.ValueDifference);
    }

    [Fact]
    public async Task The_report_filters_by_shipment_case_part_and_state_and_the_totals_ignore_the_state()
    {
        await ImportSea(); await CountSome();
        Assert.Equal(3, (await _svc.ReportAsync(new ShipmentFilter { InvoiceNo = "s6ka0580" }, new PageQuery(1, 20), Accountant)).Page.TotalCount);
        Assert.Equal(1, (await _svc.ReportAsync(new ShipmentFilter { InvoiceNo = "S6KA0581" }, new PageQuery(1, 20), Accountant)).Page.TotalCount);
        Assert.Equal(2, (await _svc.ReportAsync(new ShipmentFilter { CaseNo = "00265" }, new PageQuery(1, 20), Accountant)).Page.TotalCount);
        Assert.Equal(1, (await _svc.ReportAsync(new ShipmentFilter { PartNumber = "HORN" }, new PageQuery(1, 20), Accountant)).Page.TotalCount);
        foreach (var (state, expected) in new[] { ("uncounted", 1), ("counted", 3), ("match", 1), ("shortage", 1), ("surplus", 1), ("diff", 2) })
        {
            var (page, sum) = await _svc.ReportAsync(new ShipmentFilter { State = state }, new PageQuery(1, 20), Accountant);
            Assert.Equal(expected, page.TotalCount);
            Assert.Equal(4, sum.Lines);   // the cards describe the whole shipment, whatever state is chosen
        }
    }

    [Fact]
    public async Task The_shipment_list_shows_progress_per_shipment()
    {
        await ImportSea(); await CountSome();
        var rows = (await _svc.ListAsync(new PageQuery(1, 10), Warehouse)).Items;
        var a = rows.Single(x => x.InvoiceNo == "S6KA0580");
        Assert.Equal(3, a.Lines); Assert.Equal(3, a.CountedLines); Assert.Equal(105, a.ShipQty); Assert.Equal(106, a.CountedQty);
        var b = rows.Single(x => x.InvoiceNo == "S6KA0581");
        Assert.Equal(1, b.Lines); Assert.Equal(0, b.CountedLines);
        Assert.Single((await _svc.ListAsync(new PageQuery(1, 10, "0581"), Warehouse)).Items);
        Assert.Equal(new[] { "S6KA0580", "S6KA0581" }, (await _svc.InvoiceNumbersAsync(Warehouse)).Order());
    }

    // ---- prices ------------------------------------------------------------

    [Theory]
    [InlineData(AdminRole.Accountant, true)]
    [InlineData(AdminRole.AccountsManager, true)]
    [InlineData(AdminRole.MainAdmin, true)]
    [InlineData(AdminRole.SuperAdmin, false)]
    [InlineData(AdminRole.WarehouseManager, false)]
    public async Task Prices_and_values_reach_accounts_roles_only(AdminRole role, bool sees)
    {
        await ImportSea(); await CountSome();
        var scope = new AdminScope(20, "x", role, null);
        var (page, sum) = await _svc.ReportAsync(new ShipmentFilter(), new PageQuery(1, 20), scope);
        Assert.Equal(4, page.TotalCount);
        Assert.Equal(sees, page.Items.All(x => x.UnitPrice != null));
        Assert.Equal(sees, page.Items.Any(x => x.ValueDifference != null));
        Assert.Equal(sees, sum.ShortageValue != null && sum.SurplusValue != null);
        if (!sees) Assert.All(page.Items, x => { Assert.Null(x.UnitPrice); Assert.Null(x.ValueDifference); });

        // the Excel file follows the same rule: the price columns do not exist for the others
        using var wb = new XLWorkbook(new MemoryStream((await _svc.ReportFileAsync(new ShipmentFilter(), scope)).Content));
        var headers = wb.Worksheet(1).Row(1).CellsUsed().Select(c => c.GetString()).ToList();
        Assert.Equal(sees, headers.Contains("Unit Price"));
        Assert.Equal(sees, headers.Contains("Value Difference"));
        Assert.Equal(5, wb.Worksheet(1).RowsUsed().Count());   // header + 4 lines
        if (!sees) Assert.DoesNotContain(wb.Worksheet(1).CellsUsed(), c => c.GetString().Contains("6.66"));
    }

    [Fact]
    public async Task Roles_outside_the_shipment_pages_see_nothing()
    {
        await ImportSea();
        var (page, sum) = await _svc.ReportAsync(new ShipmentFilter(), new PageQuery(1, 20), Spare);
        Assert.Empty(page.Items); Assert.Equal(0, sum.Lines);
        Assert.Empty((await _svc.ListAsync(new PageQuery(1, 10), Spare)).Items);
        Assert.Empty(await _svc.InvoiceNumbersAsync(Spare));
        Assert.Null(await _svc.FileAsync(1, Spare));
    }

    [Fact]
    public async Task A_file_without_prices_imports_and_shows_empty_prices_to_accounts()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Packing List");
        string[] h = { "Invoice No", "Case No", "Part-Number", "Part Name", "Ship Qty" };
        for (var c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        ws.Cell(2, 1).Value = "S7"; ws.Cell(2, 2).Value = "C1"; ws.Cell(2, 3).Value = "P1"; ws.Cell(2, 5).Value = 4;
        Assert.True((await _svc.ImportAsync(Save(wb), "np.xlsx", 100, AccountsManager)).Ok);
        await _count.CountAsync(_ali.Id, new ShipmentCountInput { InvoiceNo = "S7", CaseNo = "C1", PartNumber = "P1", Quantity = 3 });
        var (page, sum) = await _svc.ReportAsync(new ShipmentFilter(), new PageQuery(1, 20), Accountant);
        Assert.Null(page.Items.Single().UnitPrice);
        Assert.Null(page.Items.Single().ValueDifference);
        Assert.Equal(1, sum.ShortageQty);
        Assert.Equal(0m, sum.ShortageValue);
    }

    // ---- count type --------------------------------------------------------

    [Theory]
    [InlineData(CountType.Parts, true, false, false)]
    [InlineData(CountType.Vehicles, false, true, false)]
    [InlineData(CountType.Both, true, true, false)]            // existing users keep their access and gain no shipments
    [InlineData(CountType.Shipments, false, false, true)]
    [InlineData(CountType.PartsAndShipments, true, false, true)]
    [InlineData(CountType.VehiclesAndShipments, false, true, true)]
    [InlineData(CountType.All, true, true, true)]
    public void Count_type_flags_grant_exactly_what_they_name(CountType t, bool parts, bool vehicles, bool shipments)
    {
        Assert.Equal(parts, CountTypes.Parts(t));
        Assert.Equal(vehicles, CountTypes.Vehicles(t));
        Assert.Equal(shipments, CountTypes.Shipments(t));
        Assert.True(Enum.IsDefined(t));
        Assert.False(string.IsNullOrWhiteSpace(Labels.CountTypeLabel(t)));
    }

    [Fact]
    public async Task The_profile_tells_the_app_whether_shipments_are_allowed()
    {
        var mobile = new MobileService(_db, new SessionLookup(_db), new PasswordService());
        var ali = (await mobile.ProfileAsync(_ali.Id))!;
        Assert.True(ali.CanCountShipments); Assert.False(ali.CanCountParts); Assert.Equal("shipments", ali.CountType);
        var old = (await mobile.ProfileAsync(_partsOnly.Id))!;
        Assert.False(old.CanCountShipments); Assert.True(old.CanCountParts); Assert.True(old.CanScanVins); Assert.Equal("both", old.CountType);
        Assert.Equal("all", (await mobile.ProfileAsync(_sara.Id))!.CountType);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_file); } catch { }
        try { if (Directory.Exists(_uploads)) Directory.Delete(_uploads, true); } catch { }
    }

    private sealed class TestHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>The shipment endpoints of the mobile API, through the real host: access by count type, the envelope, and a blind count (no shipped quantity, no price).</summary>
public sealed class ShipmentApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    public ShipmentApiTests(ApiFactory factory) => _factory = factory;

    private static async Task<HttpClient> LoginAsync(ApiFactory f, string phone)
    {
        var client = f.CreateClient();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { phoneNumber = phone, password = "secret" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Shipment_endpoints_follow_the_count_type_and_never_expose_quantity_or_price()
    {
        int lineId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var admin = new Admin { Name = "رئيسي", PhoneNumber = "07750000001", PasswordHash = pw.Hash("secret"), Role = AdminRole.MainAdmin, IsActive = true };
            db.Admins.Add(admin);
            db.AppUsers.AddRange(
                new AppUser { Name = "شحنات", PhoneNumber = "07750000002", PasswordHash = pw.Hash("secret"), IsActive = true, CountType = CountType.Shipments },
                new AppUser { Name = "قديم", PhoneNumber = "07750000003", PasswordHash = pw.Hash("secret"), IsActive = true, CountType = CountType.Both });
            await db.SaveChangesAsync();
            var batch = new ShipmentBatch { FileName = "s.xlsx", StoredFileName = "s.xlsx", ImportedByAdminId = admin.Id };
            db.ShipmentBatches.Add(batch);
            await db.SaveChangesAsync();
            var line = new ShipmentLine { BatchId = batch.Id, InvoiceNo = "S9", CaseNo = "C1", PartNumber = "AB-12", Description = "فلتر", ShipQuantity = 7, UnitPrice = 12.5m };
            db.ShipmentLines.Add(line);
            await db.SaveChangesAsync();
            lineId = line.Id;
        }

        var shipments = await LoginAsync(_factory, "07750000002");
        var me = (await (await shipments.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.True(me.GetProperty("canCountShipments").GetBoolean());
        Assert.False(me.GetProperty("canCountParts").GetBoolean());
        Assert.Equal("shipments", me.GetProperty("countType").GetString());

        var list = await shipments.GetAsync("/api/v1/shipments");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("S9", (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0].GetProperty("invoiceNo").GetString());

        var lines = await shipments.GetStringAsync("/api/v1/shipments/lines?invoiceNo=S9&code=ab12");
        Assert.Contains("\"partNumber\":\"AB-12\"", lines);
        Assert.DoesNotContain("shipQuantity", lines, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unitPrice", lines, StringComparison.OrdinalIgnoreCase);

        var counted = await shipments.PostAsJsonAsync("/api/v1/shipments/counts", new { lineId, quantity = 6 });
        var body = await counted.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, counted.StatusCode);
        Assert.Contains("\"countedQuantity\":6", body);
        Assert.DoesNotContain("shipQuantity", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unitPrice", body, StringComparison.OrdinalIgnoreCase);

        var old = await LoginAsync(_factory, "07750000003");
        var oldMe = (await (await old.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.False(oldMe.GetProperty("canCountShipments").GetBoolean());
        Assert.True(oldMe.GetProperty("canCountParts").GetBoolean());
        foreach (var denied in new[] { await old.GetAsync("/api/v1/shipments"), await old.GetAsync("/api/v1/shipments/lines"), await old.PostAsJsonAsync("/api/v1/shipments/counts", new { lineId, quantity = 1 }) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            var env = await denied.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(env.GetProperty("success").GetBoolean());
            Assert.Equal(CountTypes.ShipmentsDenied, env.GetProperty("message").GetString());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/v1/shipments")).StatusCode);
    }
}
