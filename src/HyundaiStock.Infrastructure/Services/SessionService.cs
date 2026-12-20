using System.Data;
using System.Globalization;
using System.Text;
using ExcelDataReader;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HyundaiStock.Infrastructure.Services;

public sealed class StorageOptions
{
    /// <summary>Folder for uploaded session files (relative to content root or absolute).</summary>
    public string UploadsPath { get; set; } = "App_Data/uploads";
    public long MaxUploadBytes { get; set; } = 20 * 1024 * 1024;
}

public sealed record WarehouseOption(int Id, string Name, int BranchId);
public sealed record SessionScopeOptions(List<NamedItem> Branches, List<WarehouseOption> Warehouses);

public sealed class ImportResult
{
    public List<InventoryPart> Parts { get; } = new();
    public List<ExpectedVin> Vins { get; } = new();
    public List<string> Errors { get; } = new();
}

/// <summary>
/// Reads session workbooks (.xlsx or .xls). Two kinds of input are accepted, detected by their headers:
/// 1) Our template:
///    sheet «Parts»: Quantity | Description | Location | Serial | BranchNo.  (Serial = part number, BranchNo. = Branch.Number)
///    sheet «Vins»:  VIN | WarehouseNo. | VehicleType | Dealer | ManufactureYear  (VIN = chassis number; WarehouseNo., Dealer and ManufactureYear may be empty)
/// 2) Raw reports exported from the Hyundai system, uploaded as they are:
///    «القطع الموجودة» report: a title block with «الفرع &lt;name&gt;», then a header row
///       (ك.الموجودة | المتوفر | … | الوصف | الموقع | M. Class | [II] رمز القطعة | [I] رمز القطعة | ص), page footers and a totals row.
///       The branch is matched by name against the branches in the system.
///    Vehicle stock report: header row with Engine No. | VIN | Model | Type (Specs) | … | Status | Branch | …
///       Vehicle type = Model + Type (Specs); the branch is matched by name when possible.
/// 3) Exported inventory: Part Number | Description | Location In Stock | System Quantity | Branch.
///    Branch is resolved per row by registered name or numeric code; counted/export-only columns are ignored.
/// The header row is searched for within the first rows of each sheet, so title blocks above it are skipped.
/// </summary>
public sealed class ExcelImportService
{
    static ExcelImportService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static readonly string[] PartsHeaders = { "Quantity", "Description", "Location", "Serial", "BranchNo." };
    public static readonly string[] VinsHeaders = { "VIN", "WarehouseNo.", "VehicleType", "Dealer", "ManufactureYear" };

    private const int HeaderScanRows = 40;
    private static readonly string[] Serial = { "serial", "partnumber", "partno", "iرمزالقطعة", "رمزالقطعة", "رقمالقطعة" };
    private static readonly string[] Desc = { "description", "الوصف" };
    private static readonly string[] Qty = { "quantity", "qty", "systemquantity", "كالموجودة", "الكميةالموجودة", "الكمية", "الكميةالنظامية", "كميةالنظام" };
    private static readonly string[] Loc = { "location", "locationinstock", "الموقع", "موقعالمخزون", "الموقعفيالمخزن" };
    private static readonly string[] BranchNo = { "branchno", "branchnumber", "رقمالفرع", "رمزالفرع" };
    private static readonly string[] BranchName = { "branch", "الفرع", "اسمالفرع" };
    private static readonly string[] VinH = { "vin", "رقمالشاصي", "الشاصي" };
    private static readonly string[] WhNo = { "warehouseno", "warehousenumber", "warehouse", "رقمالمخزن", "رقمالمستودع", "المخزن", "المستودع" };
    private static readonly string[] TypeH = { "vehicletype", "type", "نوعالمركبة", "نوعالسيارة", "model" };
    private static readonly string[] ModelH = { "model" };
    private static readonly string[] SpecsH = { "typespecs" };
    private static readonly string[] DealerH = { "dealer", "agent", "الوكيل", "وكيل", "اسمالوكيل" };
    private static readonly string[] MfgYearH = { "manufactureyear", "modelyear", "yearofmanufacture", "سنةالصنع", "سنةالتصنيع", "سنهالصنع" };

    /// <summary>Header key: lower-case letters/digits only, Arabic tatweel and alef/yaa/taa-marbuta forms unified.</summary>
    internal static string Key(object? o) => Norm(new string((o?.ToString() ?? "").ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) && ch != '\u0640').ToArray()));

    internal static string Norm(string v) => v.Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');

    /// <summary>Branch name key for matching report titles («الفرع فرع النجف») to branch names («فرع النجف» / «النجف»).</summary>
    private static string BranchKey(string v)
    {
        var k = Key(v);
        foreach (var w in new[] { "الفرع", "فرع", "branch" }) if (k.StartsWith(w)) k = k[w.Length..];
        return k.StartsWith("ال") && k.Length > 4 ? k[2..] : k;
    }

    /// <summary>Cell → text without losing anything: whole numbers have no ".0", strings are trimmed as-is.</summary>
    public static string Text(object? o) => o switch
    {
        null or DBNull => "",
        double d when d == Math.Floor(d) && Math.Abs(d) < 1e15 => d.ToString("0", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        _ => o.ToString()!.Trim()
    };

    internal static bool TryInt(object? o, out int v)
    {
        v = 0;
        switch (o)
        {
            case double d when d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue: v = (int)d; return true;
            case int i: v = i; return true;
            default:
                var t = new string(Text(o).Select(c => c switch
                {
                    >= '\u0660' and <= '\u0669' => (char)('0' + c - '\u0660'),
                    >= '\u06f0' and <= '\u06f9' => (char)('0' + c - '\u06f0'),
                    _ => c
                }).ToArray());
                if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return true;
                return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var dd) && dd == Math.Floor(dd) && dd is >= int.MinValue and <= int.MaxValue && (v = (int)dd) == dd;
        }
    }

    internal static int Find(object?[] header, string[] names)
    {
        foreach (var n in names)
            for (int c = 0; c < header.Length; c++) if (Key(header[c]) == Norm(n)) return c;
        return -1;
    }

    internal static string Cut(string v, int max) => v.Length > max ? v[..max] : v;

    internal static List<(string name, List<object?[]> rows)>? Load(Stream stream)
    {
        var sheets = new List<(string name, List<object?[]> rows)>();
        try
        {
            using var reader = ExcelReaderFactory.CreateReader(stream);
            do
            {
                var rows = new List<object?[]>();
                while (reader.Read())
                {
                    var r = new object?[reader.FieldCount];
                    for (int c = 0; c < r.Length; c++) r[c] = reader.GetValue(c);
                    rows.Add(r);
                }
                sheets.Add((reader.Name ?? "", rows));
            } while (reader.NextResult());
        }
        catch (Exception) { return null; }
        return sheets;
    }

    public ImportResult Read(Stream stream, IReadOnlyList<Warehouse> warehouses, IReadOnlyList<Branch> branches)
        => Read(new[] { ("", stream) }, warehouses, branches);

    /// <summary>Reads one or more workbooks into one session (e.g. a parts report per branch plus the vehicles report).</summary>
    /// <param name="only">When set, the file belongs to this branch: every row is placed in it and the BranchNo. / Branch columns and the report title are ignored,
    /// so a file whose branch numbers do not match the system still imports. Null = each row names its own branch.</param>
    public ImportResult Read(IEnumerable<(string fileName, Stream stream)> files, IReadOnlyList<Warehouse> warehouses, IReadOnlyList<Branch> branches, Branch? only = null)
    {
        var res = new ImportResult();
        var brByNo = branches.Where(x => x.Number != null).ToDictionary(x => x.Number!.Value);
        var whByNo = warehouses.Where(x => x.Number != null).ToDictionary(x => x.Number!.Value);
        var brByName = new Dictionary<string, Branch>();
        foreach (var b in branches) brByName.TryAdd(BranchKey(b.Name), b);
        var seenVins = new HashSet<string>();
        bool any = false;
        foreach (var (fileName, stream) in files)
        {
            var sheets = Load(stream);
            var fl = fileName.Length > 0 ? $"{fileName}: " : "";
            if (sheets == null) { res.Errors.Add($"{fl}الملف ليس ملف Excel صالحًا (.xlsx أو .xls)"); continue; }
            foreach (var (sheetName, rows) in sheets)
            {
                var name = fl + sheetName;
                // Header row: first row (within the title block) that holds a VIN column or a part-number column.
                int hr = -1, cVin = -1, cSerial = -1;
                for (int r = 0; r < Math.Min(HeaderScanRows, rows.Count) && hr < 0; r++)
                {
                    cVin = Find(rows[r], VinH); cSerial = Find(rows[r], Serial);
                    if (cVin >= 0 || cSerial >= 0) hr = r;
                }
                if (hr < 0) continue;
                var h = rows[hr];
                bool isVins = Key(sheetName) == "vins" || (cVin >= 0 && cSerial < 0);
                if (isVins)
                {
                    any = true;
                    int cWh = Find(h, WhNo), cModel = Find(h, ModelH), cSpecs = Find(h, SpecsH), cType = Find(h, TypeH), cBrName = Find(h, BranchName), cDealer = Find(h, DealerH), cMfg = Find(h, MfgYearH);
                    if (cSpecs >= 0 && cType == cSpecs) cType = -1;
                    for (int r = hr + 1; r < rows.Count; r++)
                    {
                        var row = rows[r];
                        // VINs in the system file sometimes carry a trailing marker such as «*»: keep letters/digits only.
                        var vin = new string(Text(row[cVin]).ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
                        if (vin.Length == 0 || Key(row[cVin]) == Key(h[cVin])) continue; // blank rows, repeated headers
                        if (!Validators.IsVin(vin)) { res.Errors.Add($"{name} سطر {r + 1}: VIN غير صالح «{vin}»"); continue; }
                        if (!seenVins.Add(vin)) continue; // repeated VIN: import once
                        Warehouse? w = null; Branch? br = null;
                        var wt = cWh >= 0 ? Text(row[cWh]) : "";
                        if (wt.Length > 0)
                        {
                            if (!TryInt(row[cWh], out var wn)) { res.Errors.Add($"{name} سطر {r + 1}: رقم المخزن غير صالح «{wt}»"); continue; }
                            if (!whByNo.TryGetValue(wn, out w)) { res.Errors.Add($"{name} سطر {r + 1}: المخزن رقم {wn} غير موجود في النظام"); continue; }
                        }
                        else if (only != null) br = only;
                        else if (cBrName >= 0 && Text(row[cBrName]) is { Length: > 0 } bn) brByName.TryGetValue(BranchKey(bn), out br);
                        string type;
                        if (cModel >= 0 || cSpecs >= 0)
                            type = string.Join(" - ", new[] { cModel >= 0 ? Text(row[cModel]) : "", cSpecs >= 0 ? Text(row[cSpecs]) : "" }.Where(x => x.Length > 0));
                        else type = cType >= 0 ? Text(row[cType]) : "";
                        var dealer = cDealer >= 0 ? Text(row[cDealer]) : "";
                        int? mfg = null;
                        if (cMfg >= 0 && Text(row[cMfg]) is { Length: > 0 } mt)
                        {
                            if (!TryInt(row[cMfg], out var my) || my < 1950 || my > 2100) { res.Errors.Add($"{name} سطر {r + 1}: سنة الصنع غير صالحة «{mt}»"); continue; }
                            mfg = my;
                        }
                        res.Vins.Add(new ExpectedVin { Vin = vin, Model = type.Length > 0 ? Cut(type, 100) : null, Dealer = dealer.Length > 0 ? Cut(dealer, 100) : null, ManufactureYear = mfg, WarehouseId = w?.Id, BranchId = w?.BranchId ?? br?.Id });
                    }
                }
                else
                {
                    any = true;
                    int cDesc = Find(h, Desc), cQty = Find(h, Qty), cLoc = Find(h, Loc), cBr = Find(h, BranchNo), cBrName = Find(h, BranchName);
                    if (cQty < 0) { res.Errors.Add($"ورقة {name}: عمود الكمية («Quantity» أو «ك.الموجودة») مفقود"); continue; }
                    // Raw report: no BranchNo. column, the branch name is in the title block («الفرع فرع النجف»).
                    Branch? sheetBranch = only;
                    if (only == null && cBr < 0 && cBrName < 0)
                    {
                        string? title = null;
                        for (int r = 0; r < hr && title == null; r++)
                            foreach (var c in rows[r])
                                if (Text(c) is var t && t.StartsWith("الفرع") && t.Length > 5) { title = t[5..].Trim(); break; }
                        if (title == null) { res.Errors.Add($"ورقة {name}: لا يوجد عمود «BranchNo.» أو «Branch» ولا اسم الفرع في عنوان التقرير"); continue; }
                        if (!brByName.TryGetValue(BranchKey(title), out sheetBranch))
                        { res.Errors.Add($"ورقة {name}: الفرع «{title}» غير موجود في النظام، أضفه من صفحة الفروع بنفس الاسم"); continue; }
                    }
                    for (int r = hr + 1; r < rows.Count; r++)
                    {
                        var row = rows[r]; var pn = Text(row[cSerial]);
                        if (row.All(x => Text(x).Length == 0)) continue;
                        if (Key(row[cSerial]) == Key(h[cSerial])) continue; // header repeated on each printed page
                        // Raw report page footers («صفحة 1 من 14») and totals row («المجموع» / «العدد الكلي للقطع»).
                        if (cBr < 0 && cBrName < 0 && (pn.Length == 0 || row.Any(x => Text(x) is var t && (t == "المجموع" || t.StartsWith("العدد الكلي") || t.StartsWith("صفحة "))))) continue;
                        if (pn.Length == 0 || pn.Length > 64) { res.Errors.Add($"{name} سطر {r + 1}: رقم القطعة غير صالح"); continue; }
                        int q = 0;
                        if (Text(row[cQty]).Length > 0 && !TryInt(row[cQty], out q)) { res.Errors.Add($"{name} سطر {r + 1}: الكمية غير صالحة"); continue; }
                        if (q < 0) { res.Errors.Add($"{name} سطر {r + 1}: الكمية سالبة"); continue; }
                        var br = sheetBranch;
                        if (only == null && cBr >= 0 && Text(row[cBr]).Length > 0)
                        {
                            if (!TryInt(row[cBr], out var bn)) { res.Errors.Add($"{name} سطر {r + 1}: رقم الفرع (BranchNo.) غير صالح"); continue; }
                            if (!brByNo.TryGetValue(bn, out br)) { res.Errors.Add($"{name} سطر {r + 1}: الفرع رقم {bn} غير موجود في النظام. سجّل رقمه بصفحة الفروع، أو اختر الفرع من نموذج بدء الجلسة"); continue; }
                        }
                        if (only == null && cBrName >= 0 && Text(row[cBrName]) is { Length: > 0 } branchValue)
                        {
                            Branch? namedBranch;
                            if (TryInt(row[cBrName], out var bn)) brByNo.TryGetValue(bn, out namedBranch);
                            else brByName.TryGetValue(BranchKey(branchValue), out namedBranch);
                            if (namedBranch == null) { res.Errors.Add($"{name} سطر {r + 1}: الفرع «{branchValue}» غير موجود في النظام، أضفه من صفحة الفروع أولاً، أو اختر الفرع من نموذج بدء الجلسة"); continue; }
                            if (br != null && br.Id != namedBranch.Id) { res.Errors.Add($"{name} سطر {r + 1}: رقم الفرع لا يطابق اسم الفرع"); continue; }
                            br = namedBranch;
                        }
                        if (br == null) { res.Errors.Add($"{name} سطر {r + 1}: الفرع مطلوب (BranchNo. أو Branch)"); continue; }
                        var loc = cLoc >= 0 ? Text(row[cLoc]) : "";
                        res.Parts.Add(new InventoryPart { PartNumber = pn, Description = cDesc >= 0 ? Cut(Text(row[cDesc]), 400) : "", SystemQuantity = q,
                            SystemLocation = loc.Length > 0 ? Cut(loc, 64) : null, BranchId = br.Id });
                    }
                }
            }
        }
        if (!any && res.Errors.Count == 0) res.Errors.Add("لم يُعثر على بيانات: ارفع قالب الجرد (ورقة Parts وورقة Vins) أو تقارير النظام (القطع الموجودة / المركبات)");
        else if (res.Errors.Count == 0 && res.Parts.Count == 0 && res.Vins.Count == 0) res.Errors.Add("الملف فارغ: يحتوي عناوين الأعمدة فقط، أضف صفوف قطع الغيار أو أرقام VIN");
        return res;
    }
}

public sealed class SessionService(AppDbContext db, ExcelImportService importer, IOptions<StorageOptions> opt, Microsoft.Extensions.Hosting.IHostEnvironment env, IStockNotifier? notify = null)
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

    public Task<PagedResult<SessionRow>> ListAsync(PageQuery p)
    {
        var q = db.Sessions.AsNoTracking().AsQueryable();
        if (p.Term is string t) q = q.Where(x => x.Year.ToString().Contains(t) || x.Name.Contains(t) || x.FileName.Contains(t) || x.StartedByAdmin!.Name.Contains(t));
        var rows = q.OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.Id).Select(x => new SessionRow(x.Id, x.Year, x.Status, x.StartedByAdmin!.Name, x.StartedAt, x.EndedAt, x.FileName, x.Parts.Count(), x.ExpectedVins.Count(), x.Name, x.Kind, x.Month, x.Branch != null ? x.Branch.Name : null, x.Warehouse != null ? x.Warehouse.Name : null));
        return Task.FromResult(Paging.Build(rows, p));
    }

    /// <summary>Name of one session in progress, if any. Several can be open at once, one per branch or warehouse.</summary>
    public Task<string?> ActiveNameAsync() => db.Sessions.AsNoTracking().Where(x => x.Status == SessionStatus.InProgress)
        .OrderByDescending(x => x.StartedAt).Select(x => x.Name != "" ? x.Name : "جلسة جرد " + x.Year).FirstOrDefaultAsync();

    /// <summary>Names of every session in progress, newest first.</summary>
    public Task<List<string>> ActiveNamesAsync() => db.Sessions.AsNoTracking().Where(x => x.Status == SessionStatus.InProgress)
        .OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.Id).Select(x => x.Name != "" ? x.Name : "جلسة جرد " + x.Year).ToListAsync();

    public static string ActiveMessage(string name) => $"لا يمكن فتح جلسة جديدة: توجد جلسة جرد مفتوحة حاليًا («{name}») تشمل نفس الفرع أو المخزن. أنهِها أولاً ثم افتح الجلسة الجديدة، أو اختر فرعًا أو مخزنًا آخر.";

    /// <summary>The open session whose branch or warehouse overlaps the one being opened, if any. A session for all branches overlaps every other.</summary>
    private async Task<string?> OverlappingOpenAsync(int? branchId, int? warehouseId)
    {
        var open = await db.Sessions.AsNoTracking().Where(x => x.Status == SessionStatus.InProgress)
            .Select(x => new { x.Name, x.Year, x.BranchId, x.WarehouseId }).ToListAsync();
        var hit = open.FirstOrDefault(x => SessionScope.Overlaps(x.BranchId, x.WarehouseId, branchId, warehouseId));
        return hit == null ? null : hit.Name != "" ? hit.Name : "جلسة جرد " + hit.Year;
    }

    /// <summary>Branches and warehouses for the start form (the warehouse list carries its branch id).</summary>
    public async Task<SessionScopeOptions> ScopeOptionsAsync() => new(
        await db.Branches.AsNoTracking().OrderBy(x => x.Name).Select(x => new NamedItem(x.Id, x.Name, null)).ToListAsync(),
        await db.Warehouses.AsNoTracking().OrderBy(x => x.Name).Select(x => new WarehouseOption(x.Id, x.Name, x.BranchId)).ToListAsync());

    private static bool IsActiveSessionViolation(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e.Message.Contains("IX_Sessions_Status", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public Task<OpResult> StartAsync(int year, Stream file, string fileName, long length, AdminScope s)
        => StartAsync(SessionKind.Annual, year, null, new[] { (file, fileName, length) }, s);

    public Task<OpResult> StartAsync(int year, IReadOnlyList<(Stream file, string fileName, long length)> files, AdminScope s)
        => StartAsync(SessionKind.Annual, year, null, files, s);

    /// <summary>Starts an annual or monthly session from one or more files (our template, or the system's raw reports as exported).
    /// One annual session per year and one monthly session per month for each branch and warehouse (none chosen = the whole company).
    /// Sessions of different branches or warehouses can be open together; two sessions that would count the same stock cannot.
    /// A session for one branch or warehouse takes every row of the file as that branch's. See <see cref="StartManyAsync"/> for several branches at once.</summary>
    public async Task<OpResult> StartAsync(SessionKind kind, int year, int? month, IReadOnlyList<(Stream file, string fileName, long length)> files, AdminScope s, int? branchId = null, int? warehouseId = null)
        => (await StartManyAsync(kind, year, month, files, s, branchId is int b ? new[] { b } : Array.Empty<int>(), warehouseId)).Result;

    private sealed record StartScope(int? BranchId, int? WarehouseId, string? BranchName, string? WarehouseName);

    /// <summary>Starts one session per chosen branch from the same file(s). With one branch (or none) it is the plain start. With several, each row goes to the session
    /// of the branch its BranchNo. / Branch column names, so the numbers must be registered; rows of branches that were not chosen are left out.
    /// Every branch is checked first (open overlap, month already used, rows present) and nothing is created if any fails.
    /// Count = sessions opened. <paramref name="warehouseByBranch"/> picks one warehouse for a chosen branch (its session then counts that warehouse only; a branch without an entry counts all its warehouses).
    /// <paramref name="warehouseId"/> is the same for the single-branch case.</summary>
    public async Task<(OpResult Result, int Count)> StartManyAsync(SessionKind kind, int year, int? month, IReadOnlyList<(Stream file, string fileName, long length)> files, AdminScope s, IReadOnlyList<int> branchIds, int? warehouseId = null,
        IReadOnlyDictionary<int, int>? warehouseByBranch = null)
    {
        static (OpResult, int) Fail(string error) => (OpResult.Fail(error), 0);
        if (!s.CanStartSession) return Fail("فتح جلسة الجرد لمدير الحسابات فقط");
        if (!Enum.IsDefined(kind)) return Fail("نوع الجرد غير صالح");
        if (year < 2000 || year > 2100) return Fail("السنة غير صالحة");
        if (kind == SessionKind.Monthly && month is not (>= 1 and <= 12)) return Fail("اختر شهر الجرد");
        if (kind == SessionKind.Annual) month = null;
        if (files.Count == 0) return Fail("اختر ملف Excel");
        foreach (var (_, fileName, length) in files)
        {
            var e = Path.GetExtension(fileName).ToLowerInvariant();
            if (e is not (".xlsx" or ".xls")) return Fail($"{fileName}: يجب أن يكون الملف بصيغة .xlsx أو .xls");
            if (length <= 0) return Fail($"{fileName}: الملف فارغ");
        }
        if (files.Sum(x => x.length) > opt.Value.MaxUploadBytes) return Fail("حجم الملفات أكبر من المسموح");
        var picked = branchIds.Distinct().ToList();
        if (warehouseId != null && picked.Count > 1) return Fail("المخزن يتبع فرعاً واحداً، اختر مخزن كل فرع من قائمة مخازن ذاك الفرع");
        if (warehouseId != null && warehouseByBranch is { Count: > 0 }) return Fail("اختر المخزن مرة وحدة");

        var scopes = new List<StartScope>();
        if (warehouseId is int wid)
        {
            var wh = await db.Warehouses.AsNoTracking().Where(x => x.Id == wid).Select(x => new { x.Name, x.BranchId, BranchName = x.Branch!.Name }).FirstOrDefaultAsync();
            if (wh == null) return Fail("المخزن غير موجود");
            if (picked.Count == 1 && picked[0] != wh.BranchId) return Fail("المخزن لا يتبع الفرع المحدد");
            scopes.Add(new(wh.BranchId, wid, wh.BranchName, wh.Name));
        }
        else if (picked.Count == 0) scopes.Add(new(null, null, null, null));
        else
            foreach (var bid in picked)
            {
                var bn = await db.Branches.AsNoTracking().Where(x => x.Id == bid).Select(x => x.Name).FirstOrDefaultAsync();
                if (bn == null) return Fail("الفرع غير موجود");
                if (warehouseByBranch != null && warehouseByBranch.TryGetValue(bid, out var pickedWarehouse))
                {
                    var wn = await db.Warehouses.AsNoTracking().Where(x => x.Id == pickedWarehouse && x.BranchId == bid).Select(x => x.Name).FirstOrDefaultAsync();
                    if (wn == null) return Fail($"المخزن المختار لا يتبع فرع «{bn}»");
                    scopes.Add(new(bid, pickedWarehouse, bn, wn));
                }
                else scopes.Add(new(bid, null, bn, null));
            }
        foreach (var sc in scopes)
        {
            if (await OverlappingOpenAsync(sc.BranchId, sc.WarehouseId) is string active) return Fail(ActiveMessage(active));
            var scName = Labels.SessionName(kind, year, month, sc.BranchName, sc.WarehouseName);
            var existing = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(x => x.Year == year && x.Kind == kind && x.Month == month && x.BranchId == sc.BranchId && x.WarehouseId == sc.WarehouseId);
            if (existing != null) return Fail(kind == SessionKind.Monthly
                ? $"توجد جلسة «{scName}» ({Labels.Session(existing.Status)}). لا يمكن إنشاء أكثر من جرد للشهر نفسه لنفس الفرع والمخزن حتى لو كان مكتملًا"
                : $"توجد جلسة «{scName}» ({Labels.Session(existing.Status)}). لا يمكن إنشاء أكثر من جلسة للسنة نفسها لنفس الفرع والمخزن حتى لو كانت مكتملة");
        }

        var buffers = new List<(string name, byte[] data)>();
        foreach (var (file, fileName, _) in files)
        {
            using var m = new MemoryStream();
            await file.CopyToAsync(m);
            buffers.Add((Path.GetFileName(fileName), m.ToArray()));
        }
        var whs = await db.Warehouses.AsNoTracking().ToListAsync();
        var brs = await db.Branches.AsNoTracking().ToListAsync();
        // One branch: the whole file is that branch's, whatever its BranchNo. says. Several or none: each row names its own branch.
        var only = scopes.Count == 1 && scopes[0].BranchId is int onlyId ? brs.FirstOrDefault(x => x.Id == onlyId) : null;
        var res = importer.Read(buffers.Select(b => (files.Count > 1 ? b.name : "", (Stream)new MemoryStream(b.data))).ToList(), whs, brs, only);
        if (res.Errors.Count > 0) return Fail(string.Join("\n", res.Errors.Take(15)) + (res.Errors.Count > 15 ? $"\n… و{res.Errors.Count - 15} أخطاء أخرى" : ""));

        var work = new List<(StartScope Scope, List<InventoryPart> Parts, List<ExpectedVin> Vins)>();
        foreach (var sc in scopes)
        {
            var (parts, vins) = RowsOf(res, sc);
            if (parts.Count == 0 && vins.Count == 0 && sc.BranchId != null)
                return Fail(scopes.Count == 1
                    ? $"الملف لا يحتوي بيانات لـ {Labels.SessionScopeLabel(sc.BranchName, sc.WarehouseName)}. ارفع ملف هذا الفرع أو المخزن"
                    : $"الملف لا يحتوي صفوفاً لـ {Labels.SessionScopeLabel(sc.BranchName, sc.WarehouseName)}. تأكد أن رقم الفرع (BranchNo.) أو اسمه بالملف يطابق الفرع المسجّل، أو احذف هذا الفرع من الاختيار");
            work.Add((sc, parts, vins));
        }

        string stored, shownName;
        if (buffers.Count == 1)
        {
            stored = $"{Guid.NewGuid():N}{Path.GetExtension(buffers[0].name).ToLowerInvariant()}";
            await File.WriteAllBytesAsync(Path.Combine(Dir, stored), buffers[0].data);
            shownName = buffers[0].name;
        }
        else
        {
            // Several reports: keep them together as one zip so the session file download returns all of them.
            stored = $"{Guid.NewGuid():N}.zip";
            using (var zs = File.Create(Path.Combine(Dir, stored)))
            using (var zip = new System.IO.Compression.ZipArchive(zs, System.IO.Compression.ZipArchiveMode.Create))
            {
                var used = new HashSet<string>();
                foreach (var (n, d) in buffers)
                {
                    var en = n; for (int i = 2; !used.Add(en); i++) en = $"{Path.GetFileNameWithoutExtension(n)}-{i}{Path.GetExtension(n)}";
                    using var es = zip.CreateEntry(en).Open();
                    await es.WriteAsync(d);
                }
            }
            shownName = $"session-{Labels.SessionCode(kind, year, month)}-files.zip";
        }
        // The sessions of several branches share the one stored file.
        var created = new List<int>();
        foreach (var (sc, parts, vins) in work)
        {
            var session = new StocktakingSession
            {
                Year = year, Kind = kind, Month = month, Name = Labels.SessionName(kind, year, month, sc.BranchName, sc.WarehouseName), BranchId = sc.BranchId, WarehouseId = sc.WarehouseId,
                StartedByAdminId = s.Id, StartedAt = DateTime.UtcNow, FileName = shownName.Length > 260 ? shownName[..260] : shownName, StoredFileName = stored
            };
            try { await PersistAsync(session, parts, vins); }
            catch (DbUpdateException ex) when (IsActiveSessionViolation(ex))
            {
                // Another session was opened between the check above and the insert. The database allows one open session per branch and warehouse.
                db.ChangeTracker.Clear();
                if (created.Count == 0) try { File.Delete(Path.Combine(Dir, stored)); } catch { /* the orphan file is harmless */ }
                var message = ActiveMessage(await OverlappingOpenAsync(sc.BranchId, sc.WarehouseId) ?? "جلسة جرد");
                return (OpResult.Fail(created.Count == 0 ? message : $"فُتحت {created.Count} جلسة قبل أن يتعذّر فتح «{session.Name}». {message}"), created.Count);
            }
            created.Add(session.Id);
            if (notify != null)
            {
                try { await notify.SessionStartedAsync(session.Id); }
                catch { /* a missed notification does not undo the session */ }
            }
        }
        return (OpResult.Success(created[0]), created.Count);
    }

    /// <summary>Fast path for ~16k rows: save the session, then bulk-add rows with change tracking off, all in one transaction
    /// (wrapped in the execution strategy so SQL Server retry-on-failure works with a user transaction).</summary>
    private async Task PersistAsync(StocktakingSession session, List<InventoryPart> parts, List<ExpectedVin> vins)
    {
        var prevDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync();
                db.ChangeTracker.AutoDetectChangesEnabled = true;
                session.Id = 0;
                db.Sessions.Add(session);
                await db.SaveChangesAsync();
                db.ChangeTracker.AutoDetectChangesEnabled = false;
                var now = DateTime.UtcNow;
                foreach (var chunk in parts.Chunk(5000))
                {
                    foreach (var p in chunk) { p.Id = 0; p.SessionId = session.Id; p.CreatedAt = now; }
                    db.InventoryParts.AddRange(chunk);
                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                }
                foreach (var chunk in vins.Chunk(5000))
                {
                    foreach (var v in chunk) { v.Id = 0; v.SessionId = session.Id; v.CreatedAt = now; }
                    db.ExpectedVins.AddRange(chunk);
                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                }
                await tx.CommitAsync();
            });
        }
        finally { db.ChangeTracker.AutoDetectChangesEnabled = prevDetect; }
    }

    /// <summary>The rows of one session scope. A scope has its own branch, so its rows never overlap another scope's. For a warehouse scope, rows of the branch with no
    /// warehouse are placed in that warehouse and rows that name another warehouse are left out. The whole company (no branch) takes everything.</summary>
    private static (List<InventoryPart> Parts, List<ExpectedVin> Vins) RowsOf(ImportResult res, StartScope sc)
    {
        if (sc.BranchId == null) return (res.Parts, res.Vins);
        var parts = res.Parts.Where(p => p.BranchId == sc.BranchId && (sc.WarehouseId == null || p.WarehouseId == null || p.WarehouseId == sc.WarehouseId)).ToList();
        var vins = res.Vins.Where(v => v.BranchId == sc.BranchId && (sc.WarehouseId == null || v.WarehouseId == null || v.WarehouseId == sc.WarehouseId)).ToList();
        if (sc.WarehouseId != null)
        {
            foreach (var p in parts) p.WarehouseId = sc.WarehouseId;
            foreach (var v in vins) v.WarehouseId = sc.WarehouseId;
        }
        return (parts, vins);
    }

    public async Task<OpResult> EndAsync(int id, AdminScope s)
    {
        if (!s.CanEndSession) return OpResult.Fail("إنهاء جلسة الجرد لمدير الحسابات فقط");
        await using var tx = await db.Database.BeginTransactionAsync();
        var e = await db.Sessions.FindAsync(id);
        if (e == null) return OpResult.Fail("الجلسة غير موجودة");
        if (e.Status != SessionStatus.InProgress) return OpResult.Fail("الجلسة منتهية");
        e.Status = SessionStatus.Completed; e.EndedAt = DateTime.UtcNow; e.EndedByAdminId = s.Id;
        var now = DateTime.UtcNow;
        var open = await db.NewPartRequests.Where(x => x.SessionId == id &&
            (x.Status == NewPartRequestStatus.PendingSparePartsManager || x.Status == NewPartRequestStatus.PendingAccountant || x.Status == NewPartRequestStatus.ReturnedToEmployee)).ToListAsync();
        foreach (var r in open)
        {
            var prev = r.Status;
            r.Status = NewPartRequestStatus.SessionClosed; r.UpdatedAt = now;
            db.WorkflowAudits.Add(new WorkflowAudit
            {
                Subject = AuditActions.NewPart, SubjectId = r.Id, NewPartRequestId = r.Id, Action = AuditActions.SessionClosed,
                FromStatus = prev.ToString(), ToStatus = nameof(NewPartRequestStatus.SessionClosed), ActorAdminId = s.Id, ActorRole = s.Role.ToString(),
                SessionId = r.SessionId, WarehouseId = r.WarehouseId, BranchId = r.BranchId
            });
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return OpResult.Success();
    }

    public async Task<(string path, string name)?> FileAsync(int id)
    {
        var e = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (e == null || string.IsNullOrEmpty(e.StoredFileName)) return null;
        var path = Path.Combine(Dir, Path.GetFileName(e.StoredFileName));
        return File.Exists(path) ? (path, e.FileName) : null;
    }
}
