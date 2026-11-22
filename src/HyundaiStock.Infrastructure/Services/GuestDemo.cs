using HyundaiStock.Infrastructure.Common;

namespace HyundaiStock.Infrastructure.Services;

/// <summary>
/// Made-up data shown to the app guest («الدخول كضيف»). The guest never sees a real warehouse, part or VIN,
/// so a store reviewer or anyone who installs the app can look around without reaching company inventory.
/// Ids are negative so they never match a real row.
/// </summary>
public static class GuestDemo
{
    public static readonly MobileWarehouse Warehouse = new(-1, "مخزن تجريبي", "نوع 1", -1, "فرع تجريبي");

    public static readonly IReadOnlyList<MobileWarehouse> Warehouses = [Warehouse];

    public static readonly IReadOnlyList<MobilePart> Parts =
    [
        Part(-1, "00000-DEMO1", "فلتر زيت (عينة)", "A-01-1", true, "موظف تجريبي"),
        Part(-2, "00000-DEMO2", "فلتر هواء (عينة)", "A-01-2", true, "موظف تجريبي"),
        Part(-3, "00000-DEMO3", "بواجي (عينة)", "A-02-1", false, null),
        Part(-4, "00000-DEMO4", "فحمات فرامل أمامية (عينة)", "B-01-1", false, null),
        Part(-5, "00000-DEMO5", "مساحات زجاج (عينة)", "B-02-3", false, null),
        Part(-6, "00000-DEMO6", "سير مولدة (عينة)", "C-01-1", true, "موظف تجريبي"),
    ];

    /// <summary>17 characters starting with DEMO, so they never match a VIN from a session file.</summary>
    public static readonly IReadOnlyList<MobileVin> Vins =
    [
        new(-1, "DEMO0000000000001", Warehouse.Id, Warehouse.Name, null, null, new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc), true, "سيارة تجريبية", "وكيل تجريبي", 2026),
        new(-2, "DEMO0000000000002", Warehouse.Id, Warehouse.Name, null, null, new DateTime(2026, 1, 1, 9, 30, 0, DateTimeKind.Utc), true, "سيارة تجريبية", "وكيل تجريبي", 2025),
    ];

    private static MobilePart Part(int id, string number, string description, string location, bool counted, string? by) =>
        new(id, number, description, location, Warehouse.Id, Warehouse.Name, null, null, null, false, false, 1, 1, counted, by);

    /// <summary>Same filters as the real parts list: search, counted state, exact code, paging.</summary>
    public static PagedResult<MobilePart> PartsPage(PageQuery p, int? warehouseId, bool? counted, string? code)
    {
        IEnumerable<MobilePart> q = warehouseId is int w && w != Warehouse.Id ? [] : Parts;
        if (counted is bool c) q = q.Where(x => x.IsCounted == c);
        if (p.Term is string t)
        {
            var tn = MobileService.NormalizePartCode(t);
            q = q.Where(x => x.PartNumber.Contains(t, StringComparison.OrdinalIgnoreCase) || x.Description.Contains(t)
                || (tn.Length >= 3 && MobileService.NormalizePartCode(x.PartNumber).Contains(tn)));
        }
        if (code != null) q = q.Where(x => MobileService.NormalizePartCode(x.PartNumber) == MobileService.NormalizePartCode(code));
        return Page(q.ToList(), p);
    }

    public static PagedResult<MobileVin> VinsPage(PageQuery p)
    {
        IEnumerable<MobileVin> q = Vins;
        if (p.Term is string t) q = q.Where(x => x.Vin.Contains(t, StringComparison.OrdinalIgnoreCase));
        return Page(q.ToList(), p);
    }

    private static PagedResult<T> Page<T>(List<T> all, PageQuery p) => new()
    {
        Items = all.Skip((p.SafePage - 1) * p.SafeSize).Take(p.SafeSize).ToList(),
        Page = p.SafePage,
        PageSize = p.SafeSize,
        TotalCount = all.Count,
    };
}
