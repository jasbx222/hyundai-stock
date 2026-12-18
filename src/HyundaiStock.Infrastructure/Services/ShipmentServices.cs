using System.Globalization;
using ClosedXML.Excel;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HyundaiStock.Infrastructure.Services;

public sealed class ShipmentImportResult
{
    public List<ShipmentLine> Lines { get; } = new();
    public List<string> Errors { get; } = new();
}

/// <summary>
/// Reads a shipment workbook (.xlsx or .xls). Sheets are recognised by their headers, so the Hyundai "Sea Shipment" file is uploaded as it comes:
/// 1) The lines to count come from the sheet that has Invoice No, Case No, Part-Number and Ship Qty (the «Packing List» sheet; the single
///    «Invoice» sheet of the "Invoice Format For Counting Shipment" file works too). Part Name is optional.
/// 2) Prices come from any sheet with Unit Price and/or Amount next to Invoice No, the part number and a quantity (the «Invoice» sheet:
///    Confirmed Part Number, Unit Price, Shipped Quantity, Shipped Amount). The unit price of a part in an invoice is its total amount divided by its quantity.
///    Prices are optional: a file without them imports with empty prices.
/// A part that repeats inside one case of one invoice is merged into one line with the summed quantity.
/// </summary>
public static class ShipmentExcelReader
{
    private const int HeaderScanRows = 40;
    private static readonly string[] InvoiceH = { "invoiceno", "invoicenumber", "رقمالفاتورة", "رقمالشحنة" };
    private static readonly string[] CaseH = { "caseno", "casenumber", "case", "رقمالصندوق" };
    private static readonly string[] PartH = { "confirmedpartnumber", "partnumber", "partno", "رقمالقطعة", "رمزالقطعة" };
    private static readonly string[] NameH = { "partname", "description", "اسمالقطعة", "الوصف" };
    private static readonly string[] QtyH = { "shipqty", "shipquantity", "shippedquantity", "quantity", "qty", "الكمية" };
    private static readonly string[] PriceH = { "unitprice", "سعرالوحدة", "السعر" };
    private static readonly string[] AmountH = { "amount", "shippedamount", "المبلغ" };

    private static bool IsTotal(string v) => v.Equals("TOTAL", StringComparison.OrdinalIgnoreCase) || v == "المجموع" || v == "الإجمالي";

    private static object? Cell(object?[] row, int c) => c >= 0 && c < row.Length ? row[c] : null;

    private static decimal? Money(object? o)
    {
        var t = ExcelImportService.Text(o);
        if (t.Length == 0) return null;
        return decimal.TryParse(t.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : null;
    }

    public static ShipmentImportResult Read(Stream stream)
    {
        var res = new ShipmentImportResult();
        var sheets = ExcelImportService.Load(stream);
        if (sheets == null) { res.Errors.Add("الملف ليس ملف Excel صالحًا (.xlsx أو .xls)"); return res; }

        var lines = new Dictionary<(string Inv, string Case, string Part), ShipmentLine>();
        var order = new List<(string Inv, string Case, string Part)>();
        var money = new Dictionary<(string Inv, string Part), (long Qty, decimal Amount)>();
        var foundLines = false;

        foreach (var (sheetName, rows) in sheets)
        {
            int hr = -1, cInv = -1, cPart = -1;
            for (int r = 0; r < Math.Min(HeaderScanRows, rows.Count) && hr < 0; r++)
            {
                cInv = ExcelImportService.Find(rows[r], InvoiceH); cPart = ExcelImportService.Find(rows[r], PartH);
                if (cInv >= 0 && cPart >= 0) hr = r;
            }
            if (hr < 0) continue;
            var h = rows[hr];
            int cCase = ExcelImportService.Find(h, CaseH), cName = ExcelImportService.Find(h, NameH), cQty = ExcelImportService.Find(h, QtyH);
            int cPrice = ExcelImportService.Find(h, PriceH), cAmount = ExcelImportService.Find(h, AmountH);
            var isLines = cCase >= 0 && cQty >= 0;
            var hasMoney = cQty >= 0 && (cPrice >= 0 || cAmount >= 0);
            if (!isLines && !hasMoney) continue;
            if (isLines) foundLines = true;

            for (int r = hr + 1; r < rows.Count; r++)
            {
                var row = rows[r];
                if (row.All(x => ExcelImportService.Text(x).Length == 0)) continue;
                var inv = ExcelImportService.Text(Cell(row, cInv)).ToUpperInvariant();
                var cs = isLines ? ExcelImportService.Text(Cell(row, cCase)).ToUpperInvariant() : "";
                var part = ExcelImportService.Text(Cell(row, cPart));
                if (ExcelImportService.Key(Cell(row, cPart)) == ExcelImportService.Key(h[cPart])) continue; // repeated header
                if (inv.Length == 0 && cs.Length == 0) continue; // note rows such as «Supplied (Part-Number Ordered)»
                if (IsTotal(inv) || IsTotal(cs) || IsTotal(part)) continue; // the TOTAL row at the end of the Hyundai files
                var where = $"ورقة {sheetName} سطر {r + 1}";
                if (inv.Length == 0) { if (isLines) res.Errors.Add($"{where}: رقم الفاتورة (Invoice No) مفقود"); continue; }
                if (part.Length == 0) { if (isLines) res.Errors.Add($"{where}: رقم القطعة مفقود"); continue; }
                var partKey = part.ToUpperInvariant();
                var qtyOk = ExcelImportService.TryInt(Cell(row, cQty), out var qty) && qty > 0;

                if (hasMoney && qtyOk)
                {
                    var amount = Money(Cell(row, cAmount)) ?? (Money(Cell(row, cPrice)) is decimal p ? p * qty : null);
                    if (amount != null)
                    {
                        money.TryGetValue((inv, partKey), out var acc);
                        money[(inv, partKey)] = (acc.Qty + qty, acc.Amount + amount.Value);
                    }
                }
                if (!isLines) continue;

                if (inv.Length > 32) { res.Errors.Add($"{where}: رقم الفاتورة أطول من 32 حرفًا"); continue; }
                if (cs.Length == 0) { res.Errors.Add($"{where}: رقم الصندوق (Case No) مفقود"); continue; }
                if (cs.Length > 64) { res.Errors.Add($"{where}: رقم الصندوق أطول من 64 حرفًا"); continue; }
                if (part.Length > 64) { res.Errors.Add($"{where}: رقم القطعة أطول من 64 حرفًا"); continue; }
                if (!qtyOk) { res.Errors.Add($"{where}: الكمية (Ship Qty) يجب أن تكون عددًا صحيحًا أكبر من صفر"); continue; }

                var key = (inv, cs, partKey);
                var name = cName >= 0 ? ExcelImportService.Cut(ExcelImportService.Text(Cell(row, cName)), 400) : "";
                if (lines.TryGetValue(key, out var existing))
                {
                    existing.ShipQuantity += qty; // the same part twice in one case: one line, summed
                    if (existing.Description.Length == 0) existing.Description = name;
                }
                else
                {
                    lines[key] = new ShipmentLine { InvoiceNo = inv, CaseNo = cs, PartNumber = part, Description = name, ShipQuantity = qty };
                    order.Add(key);
                }
            }
        }

        if (!foundLines && res.Errors.Count == 0)
            res.Errors.Add("لم يُعثر على ورقة الشحنة: يجب أن تحتوي الأعمدة Invoice No و Case No و Part-Number و Ship Qty (ورقة Packing List)");
        else if (res.Errors.Count == 0 && lines.Count == 0)
            res.Errors.Add("الملف فارغ: يحتوي عناوين الأعمدة فقط، أضف سطور الشحنة");
        if (res.Errors.Count > 0) return res;

        foreach (var key in order)
        {
            var line = lines[key];
            if (money.TryGetValue((key.Inv, key.Part), out var m) && m.Qty > 0)
                line.UnitPrice = Math.Round(m.Amount / m.Qty, 4, MidpointRounding.AwayFromZero);
            res.Lines.Add(line);
        }
        return res;
    }
}

public sealed record ShipmentRow(string InvoiceNo, int BatchId, string FileName, int Lines, int CountedLines, int ShipQty, int CountedQty, DateTime ImportedAt);
public sealed record ShipmentLineRow(int Id, string InvoiceNo, string CaseNo, string PartNumber, string Description, int ShipQuantity, int? CountedQuantity, string? CountedBy, DateTime? CountedAt, decimal? UnitPrice = null, decimal? ValueDifference = null);
public sealed record ShipmentSummary(int Lines, int CountedLines, int UncountedLines, int MatchedLines, int ShortageLines, int SurplusLines,
    int ShipQty, int CountedQty, int ShortageQty, int SurplusQty, decimal? ShortageValue, decimal? SurplusValue);

public sealed class ShipmentFilter
{
    public string? InvoiceNo { get; set; }
    public string? CaseNo { get; set; }
    public string? PartNumber { get; set; }
    /// <summary>uncounted | counted | match | shortage | surplus | diff</summary>
    public string? State { get; set; }
}

/// <summary>
/// جرد الشحنات on the dashboard: import a shipment file and report counted / uncounted lines, shortage and surplus per shipment.
/// Shipments belong to no branch or warehouse, so there is no branch scope. Prices are filtered here, in the service, by role.
/// </summary>
public sealed class ShipmentService(AppDbContext db, IOptions<StorageOptions> opt, Microsoft.Extensions.Hosting.IHostEnvironment env)
{
    private string Dir
    {
        get
        {
            var p = opt.Value.UploadsPath;
            var full = Path.IsPathRooted(p) ? p : Path.Combine(env.ContentRootPath, p);
            Directory.CreateDirectory(full);
            return full;
        }
    }

    private static bool IsUniqueViolation(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e.Message.Contains("IX_ShipmentLines_InvoiceNo_CaseNo_PartNumber", StringComparison.OrdinalIgnoreCase)
                || e.Message.Contains("UNIQUE constraint failed: ShipmentLines", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public async Task<OpResult> ImportAsync(Stream file, string fileName, long length, AdminScope s)
    {
        if (!s.CanImportShipments) return OpResult.Fail("استيراد الشحنات لمدير الحسابات والمسؤول الرئيسي فقط");
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xls")) return OpResult.Fail($"{fileName}: يجب أن يكون الملف بصيغة .xlsx أو .xls");
        if (length <= 0) return OpResult.Fail($"{fileName}: الملف فارغ");
        if (length > opt.Value.MaxUploadBytes) return OpResult.Fail("حجم الملف أكبر من المسموح");

        byte[] data;
        using (var m = new MemoryStream()) { await file.CopyToAsync(m); data = m.ToArray(); }
        var res = ShipmentExcelReader.Read(new MemoryStream(data));
        if (res.Errors.Count > 0)
            return OpResult.Fail(string.Join("\n", res.Errors.Take(15)) + (res.Errors.Count > 15 ? $"\n… و{res.Errors.Count - 15} أخطاء أخرى" : ""));

        var invoices = res.Lines.Select(x => x.InvoiceNo).Distinct().ToList();
        var already = await db.ShipmentLines.AsNoTracking().Where(x => invoices.Contains(x.InvoiceNo)).Select(x => x.InvoiceNo).Distinct().ToListAsync();
        if (already.Count > 0)
            return OpResult.Fail($"الشحنة {string.Join("، ", already)} مستوردة مسبقًا. لا تُستورد الشحنة نفسها مرتين حتى لا يتكرر جردها");

        var stored = $"{Guid.NewGuid():N}{ext}";
        var path = Path.Combine(Dir, stored);
        await File.WriteAllBytesAsync(path, data);
        var batch = new ShipmentBatch { FileName = Path.GetFileName(fileName).Length > 260 ? Path.GetFileName(fileName)[..260] : Path.GetFileName(fileName), StoredFileName = stored, ImportedByAdminId = s.Id };
        var prevDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync();
                db.ChangeTracker.AutoDetectChangesEnabled = true;
                batch.Id = 0;
                db.ShipmentBatches.Add(batch);
                await db.SaveChangesAsync();
                db.ChangeTracker.AutoDetectChangesEnabled = false;
                var now = DateTime.UtcNow;
                foreach (var chunk in res.Lines.Chunk(2000))
                {
                    foreach (var l in chunk) { l.Id = 0; l.BatchId = batch.Id; l.CreatedAt = now; }
                    db.ShipmentLines.AddRange(chunk);
                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                }
                await tx.CommitAsync();
            });
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Another import of the same shipment landed between the check above and the insert.
            db.ChangeTracker.Clear();
            try { File.Delete(path); } catch { /* the orphan file is harmless */ }
            return OpResult.Fail("هذه الشحنة مستوردة مسبقًا. حدّث الصفحة وتأكد من قائمة الشحنات");
        }
        finally { db.ChangeTracker.AutoDetectChangesEnabled = prevDetect; }
        return OpResult.Success(batch.Id);
    }

    public async Task<(string path, string name)?> FileAsync(int batchId, AdminScope s)
    {
        if (!s.CanViewShipments) return null;
        var e = await db.ShipmentBatches.AsNoTracking().FirstOrDefaultAsync(x => x.Id == batchId);
        if (e == null || string.IsNullOrEmpty(e.StoredFileName)) return null;
        var path = Path.Combine(Dir, Path.GetFileName(e.StoredFileName));
        return File.Exists(path) ? (path, e.FileName) : null;
    }

    /// <summary>Shipment numbers (invoice numbers) for the report filter, newest import first.</summary>
    public async Task<List<string>> InvoiceNumbersAsync(AdminScope s)
    {
        if (!s.CanViewShipments) return new();
        return await db.ShipmentLines.AsNoTracking().GroupBy(x => x.InvoiceNo)
            .OrderByDescending(g => g.Max(x => x.BatchId)).ThenBy(g => g.Key).Select(g => g.Key).ToListAsync();
    }

    public Task<PagedResult<ShipmentRow>> ListAsync(PageQuery p, AdminScope s)
    {
        if (!s.CanViewShipments) return Task.FromResult(new PagedResult<ShipmentRow> { Page = 1, PageSize = p.SafeSize });
        var q = db.ShipmentLines.AsNoTracking().AsQueryable();
        if (p.Term is string t) q = q.Where(x => x.InvoiceNo.Contains(t) || x.Batch!.FileName.Contains(t));
        var rows = q.GroupBy(x => new { x.InvoiceNo, x.BatchId, x.Batch!.FileName })
            .OrderByDescending(g => g.Key.BatchId).ThenBy(g => g.Key.InvoiceNo)
            .Select(g => new ShipmentRow(g.Key.InvoiceNo, g.Key.BatchId, g.Key.FileName, g.Count(), g.Count(x => x.CountedQuantity != null),
                g.Sum(x => x.ShipQuantity), g.Sum(x => x.CountedQuantity ?? 0), g.Min(x => x.CreatedAt)));
        return Task.FromResult(Paging.Build(rows, p));
    }

    private IQueryable<ShipmentLine> Filtered(ShipmentFilter f)
    {
        var q = db.ShipmentLines.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(f.InvoiceNo)) { var inv = f.InvoiceNo.Trim().ToUpperInvariant(); q = q.Where(x => x.InvoiceNo == inv); }
        if (!string.IsNullOrWhiteSpace(f.CaseNo)) { var cs = f.CaseNo.Trim().ToUpperInvariant(); q = q.Where(x => x.CaseNo.Contains(cs)); }
        if (!string.IsNullOrWhiteSpace(f.PartNumber)) { var pn = f.PartNumber.Trim(); q = q.Where(x => x.PartNumber.Contains(pn) || x.Description.Contains(pn)); }
        return f.State switch
        {
            "uncounted" => q.Where(x => x.CountedQuantity == null),
            "counted" => q.Where(x => x.CountedQuantity != null),
            "match" => q.Where(x => x.CountedQuantity == x.ShipQuantity),
            "shortage" => q.Where(x => x.CountedQuantity != null && x.CountedQuantity < x.ShipQuantity),
            "surplus" => q.Where(x => x.CountedQuantity != null && x.CountedQuantity > x.ShipQuantity),
            "diff" => q.Where(x => x.CountedQuantity != null && x.CountedQuantity != x.ShipQuantity),
            _ => q
        };
    }

    private static ShipmentLineRow WithValue(ShipmentLineRow r) =>
        r.UnitPrice is decimal p && r.CountedQuantity is int c ? r with { ValueDifference = (c - r.ShipQuantity) * p } : r;

    /// <summary>Report page: the filtered lines plus totals for the same filter. Prices and values are null unless the role may see them.</summary>
    public async Task<(PagedResult<ShipmentLineRow> Page, ShipmentSummary Summary)> ReportAsync(ShipmentFilter f, PageQuery p, AdminScope s)
    {
        // The totals describe the shipment, case and part chosen, whatever state filter is on, so the cards stay an overview and link to each state.
        var overview = new ShipmentFilter { InvoiceNo = f.InvoiceNo, CaseNo = f.CaseNo, PartNumber = f.PartNumber };
        if (!s.CanViewShipments) return (new PagedResult<ShipmentLineRow> { Page = 1, PageSize = p.SafeSize }, await SummaryAsync(overview, s));
        var prices = s.CanSeeShipmentPrices;
        var rows = Filtered(f).OrderBy(x => x.InvoiceNo).ThenBy(x => x.CaseNo).ThenBy(x => x.PartNumber).ThenBy(x => x.Id)
            .Select(x => new ShipmentLineRow(x.Id, x.InvoiceNo, x.CaseNo, x.PartNumber, x.Description, x.ShipQuantity, x.CountedQuantity,
                x.CountedByUser != null ? x.CountedByUser.Name : null, x.CountedAt, prices ? x.UnitPrice : null, null));
        var page = Paging.Build(rows, p);
        var shown = new PagedResult<ShipmentLineRow> { Items = page.Items.Select(WithValue).ToList(), Page = page.Page, PageSize = page.PageSize, TotalCount = page.TotalCount };
        return (shown, await SummaryAsync(overview, s));
    }

    public async Task<ShipmentSummary> SummaryAsync(ShipmentFilter f, AdminScope s)
    {
        if (!s.CanViewShipments) return new ShipmentSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null);
        var prices = s.CanSeeShipmentPrices;
        var rows = await Filtered(f).Select(x => new { x.ShipQuantity, x.CountedQuantity, x.UnitPrice }).ToListAsync();
        int lines = rows.Count, counted = 0, match = 0, shortLines = 0, surLines = 0, ship = 0, cnt = 0, shortQty = 0, surQty = 0;
        decimal shortVal = 0, surVal = 0;
        foreach (var r in rows)
        {
            ship += r.ShipQuantity;
            if (r.CountedQuantity is not int c) continue;
            counted++; cnt += c;
            var d = c - r.ShipQuantity;
            if (d == 0) match++;
            else if (d < 0) { shortLines++; shortQty += -d; if (r.UnitPrice is decimal p1) shortVal += -d * p1; }
            else { surLines++; surQty += d; if (r.UnitPrice is decimal p2) surVal += d * p2; }
        }
        return new ShipmentSummary(lines, counted, lines - counted, match, shortLines, surLines, ship, cnt, shortQty, surQty, prices ? shortVal : null, prices ? surVal : null);
    }

    /// <summary>The Excel file of the report, with exactly the rows of the filter. The price columns exist only for roles that may see prices.</summary>
    public async Task<ExportFile> ReportFileAsync(ShipmentFilter f, AdminScope s)
    {
        var prices = s.CanSeeShipmentPrices;
        var (page, _) = await ReportAsync(f, new PageQuery(1, 10) { Unpaged = true }, s);
        var headers = new List<string> { "Shipment", "Case No", "Part Number", "Description", "Ship Quantity", "Counted Quantity", "Difference", "State", "Counted By", "Counted At" };
        var widths = new List<double> { 14, 20, 22, 36, 14, 16, 12, 12, 22, 20 };
        if (prices) { headers.AddRange(new[] { "Unit Price", "Value Difference" }); widths.AddRange(new[] { 14.0, 16 }); }
        var data = page.Items.Select(x =>
        {
            var row = new List<object?> { x.InvoiceNo, x.CaseNo, x.PartNumber, x.Description, x.ShipQuantity, x.CountedQuantity, x.CountedQuantity is int c ? c - x.ShipQuantity : null,
                Labels.ShipmentState(x.CountedQuantity, x.ShipQuantity), x.CountedBy ?? "", x.CountedAt };
            if (prices) { row.Add(x.UnitPrice); row.Add(x.ValueDifference); }
            return row.ToArray();
        });
        var name = string.IsNullOrWhiteSpace(f.InvoiceNo) ? "Shipments-report" : $"Shipment-{f.InvoiceNo.Trim().ToUpperInvariant()}";
        return ExportService.Build("Shipment report", name, headers.ToArray(), widths.ToArray(), data);
    }

    /// <summary>Sample workbook in the layout of the Hyundai Sea Shipment file: «Packing List» for counting, «Invoice» for the optional prices.</summary>
    public static byte[] ImportTemplate()
    {
        using var wb = new XLWorkbook();
        var pl = wb.Worksheets.Add("Packing List");
        string[] plh = { "Invoice No", "Case No", "Part-Number", "Part Name", "Ship Qty" };
        for (int i = 0; i < plh.Length; i++) pl.Cell(1, i + 1).Value = plh[i];
        pl.Cell(2, 1).Value = "S6KA0580"; pl.Cell(2, 2).Value = "SPD1PPJ00265"; pl.Cell(2, 3).Value = "210202F900"; pl.Cell(2, 4).Value = "BEARING PAIR SET-CRK/SHF"; pl.Cell(2, 5).Value = 50;
        var inv = wb.Worksheets.Add("Invoice");
        string[] ih = { "Invoice No", "Confirmed Part Number", "Unit Price", "Shipped Quantity", "Shipped Amount" };
        for (int i = 0; i < ih.Length; i++) inv.Cell(1, i + 1).Value = ih[i];
        inv.Cell(2, 1).Value = "S6KA0580"; inv.Cell(2, 2).Value = "210202F900"; inv.Cell(2, 3).Value = 7.12; inv.Cell(2, 4).Value = 50; inv.Cell(2, 5).Value = 356;
        foreach (var ws in new[] { pl, inv }) { ws.Row(1).Style.Font.Bold = true; ws.Columns().AdjustToContents(); }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}

public sealed record MobileShipment(string InvoiceNo, int Lines, int CountedLines);
/// <summary>A line to count. The shipped quantity and the price are never sent; the counted quantity, time and location only to the user who counted it.</summary>
public sealed record MobileShipmentLine(int Id, string InvoiceNo, string CaseNo, string PartNumber, string Description, bool IsCounted, string? CountedBy, bool CountedByMe, int? CountedQuantity, DateTime? CountedAt);
public sealed class ShipmentCountInput
{
    public int? LineId { get; set; }
    public string? InvoiceNo { get; set; }
    public string? CaseNo { get; set; }
    public string? PartNumber { get; set; }
    public int? Quantity { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}

/// <summary>
/// Shipment counting from the mobile app. Blind count (no shipped quantity, no price), no warehouse and no location, any employee whose count type
/// includes shipments counts any line. A counted line is counted once: another employee is told who counted it, never the quantity.
/// </summary>
public sealed class ShipmentCountService(AppDbContext db)
{
    public const int MaxQuantity = 1_000_000;

    private async Task<(bool Allowed, bool Guest, bool AppGuest)> AccessAsync(int userId)
    {
        var u = await db.AppUsers.AsNoTracking().Where(x => x.Id == userId).Select(x => new { x.CountType, x.IsGuest, x.PhoneNumber }).FirstOrDefaultAsync();
        if (u == null) return (false, false, false);
        return (CountTypes.Shipments(u.CountType), u.IsGuest, u.IsGuest && u.PhoneNumber == Guests.Phone);
    }

    private static IQueryable<MobileShipmentLine> Project(IQueryable<ShipmentLine> q, int userId) => q.Select(x => new MobileShipmentLine(x.Id, x.InvoiceNo, x.CaseNo, x.PartNumber, x.Description,
        x.CountedQuantity != null, x.CountedQuantity != null && x.CountedByUser != null ? x.CountedByUser.Name : null, x.CountedByUserId == userId,
        x.CountedByUserId == userId ? x.CountedQuantity : null, x.CountedByUserId == userId ? x.CountedAt : null));

    public async Task<MobileResult<PagedResult<MobileShipment>>> ShipmentsAsync(int userId, PageQuery p)
    {
        var (allowed, _, appGuest) = await AccessAsync(userId);
        if (appGuest) return new(new PagedResult<MobileShipment> { Page = p.SafePage, PageSize = p.SafeSize }, null);
        if (!allowed) return new(null, CountTypes.ShipmentsDenied, 403);
        var q = db.ShipmentLines.AsNoTracking().AsQueryable();
        if (p.Term is string t) { var up = t.ToUpperInvariant(); q = q.Where(x => x.InvoiceNo.Contains(up)); }
        var rows = q.GroupBy(x => x.InvoiceNo).OrderBy(g => g.Key).Select(g => new MobileShipment(g.Key, g.Count(), g.Count(x => x.CountedQuantity != null)));
        return new(Paging.Build(rows, p), null);
    }

    /// <summary>Lines of one shipment or one case, or every line of a part (code = the scanned part number, matched without spaces, dashes or dots).</summary>
    public async Task<MobileResult<PagedResult<MobileShipmentLine>>> LinesAsync(int userId, PageQuery p, string? invoiceNo, string? caseNo, bool? counted, bool mine, string? code)
    {
        var (allowed, _, appGuest) = await AccessAsync(userId);
        if (appGuest) return new(new PagedResult<MobileShipmentLine> { Page = p.SafePage, PageSize = p.SafeSize }, null);
        if (!allowed) return new(null, CountTypes.ShipmentsDenied, 403);
        var q = db.ShipmentLines.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(invoiceNo)) { var inv = invoiceNo.Trim().ToUpperInvariant(); q = q.Where(x => x.InvoiceNo == inv); }
        if (!string.IsNullOrWhiteSpace(caseNo)) { var cs = caseNo.Trim().ToUpperInvariant(); q = q.Where(x => x.CaseNo == cs); }
        if (counted == true) q = q.Where(x => x.CountedQuantity != null);
        if (counted == false) q = q.Where(x => x.CountedQuantity == null);
        if (mine) q = q.Where(x => x.CountedByUserId == userId && x.CountedQuantity != null);
        if (code != null)
        {
            var cn = MobileService.NormalizePartCode(code);
            q = q.Where(x => x.PartNumber.Replace(" ", "").Replace("-", "").Replace(".", "").ToUpper() == cn);
        }
        if (p.Term is string t)
        {
            var tn = MobileService.NormalizePartCode(t);
            q = q.Where(x => x.PartNumber.Contains(t) || x.Description.Contains(t) || x.CaseNo.Contains(t.ToUpper()) ||
                (tn.Length >= 3 && x.PartNumber.Replace(" ", "").Replace("-", "").Replace(".", "").ToUpper().Contains(tn)));
        }
        return new(Paging.Build(Project(q.OrderBy(x => x.InvoiceNo).ThenBy(x => x.CaseNo).ThenBy(x => x.PartNumber).ThenBy(x => x.Id), userId), p), null);
    }

    public async Task<MobileResult<MobileShipmentLine>> CountAsync(int userId, ShipmentCountInput i)
    {
        var (allowed, guest, _) = await AccessAsync(userId);
        if (guest) return new(null, Guests.Denied, 403);
        if (!allowed) return new(null, CountTypes.ShipmentsDenied, 403);
        if (i.Quantity is null || i.Quantity < 0 || i.Quantity > MaxQuantity) return new(null, "الكمية مطلوبة ويجب ألا تكون سالبة", 400);
        // No location is needed for a shipment. A position that is sent must still be a real one.
        if ((i.Latitude != null || i.Longitude != null) && Validators.GpsError(i.Latitude, i.Longitude) is string g) return new(null, g, 400);

        int? id = i.LineId;
        if (id == null)
        {
            var inv = i.InvoiceNo?.Trim().ToUpperInvariant(); var cs = i.CaseNo?.Trim().ToUpperInvariant(); var pn = MobileService.NormalizePartCode(i.PartNumber);
            if (string.IsNullOrEmpty(inv) || string.IsNullOrEmpty(cs) || pn.Length == 0) return new(null, "lineId أو (رقم الشحنة ورقم الصندوق ورقم القطعة) مطلوب", 400);
            id = await db.ShipmentLines.AsNoTracking().Where(x => x.InvoiceNo == inv && x.CaseNo == cs && x.PartNumber.Replace(" ", "").Replace("-", "").Replace(".", "").ToUpper() == pn)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync();
        }
        var line = id is int lid ? await db.ShipmentLines.AsNoTracking().Where(x => x.Id == lid).Select(x => new { x.Id, x.CountedQuantity, x.CountedByUserId }).FirstOrDefaultAsync() : null;
        if (line == null) return new(null, "السطر غير موجود في الشحنة", 404);

        // One statement does the check and the write, so two employees counting the same line at once cannot both win.
        var qty = i.Quantity.Value;
        var now = DateTime.UtcNow;
        var done = await db.ShipmentLines.Where(x => x.Id == line.Id && (x.CountedQuantity == null || x.CountedByUserId == userId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CountedQuantity, (int?)qty).SetProperty(x => x.CountedByUserId, (int?)userId)
                .SetProperty(x => x.CountedAt, (DateTime?)now).SetProperty(x => x.Latitude, i.Latitude).SetProperty(x => x.Longitude, i.Longitude));
        if (done == 0)
        {
            var by = await db.ShipmentLines.AsNoTracking().Where(x => x.Id == line.Id && x.CountedByUser != null).Select(x => x.CountedByUser!.Name).FirstOrDefaultAsync();
            return new(null, MobileService.AlreadyCountedBy(by), 409, new CountedByDetail(by));
        }
        return new(await Project(db.ShipmentLines.AsNoTracking().Where(x => x.Id == line.Id), userId).FirstAsync(), null);
    }
}
