namespace HyundaiStock.Domain;

public enum AdminRole { MainAdmin = 0, SuperAdmin = 1, Admin = 2, WarehouseManager = 3, SparePartsManager = 4, Accountant = 5, AccountsManager = 6, VehicleWarehouseManager = 7 }
public enum WarehouseType { Type1 = 1, Type2 = 2 }
public enum SessionStatus { InProgress = 0, Completed = 1 }
public enum RequestStatus { Pending = 0, Approved = 1, Rejected = 2 }
public enum ApprovalLevel { None = 0, First = 1, Final = 2 }
public enum RecountStatus { Pending = 0, Completed = 1 }
/// <summary>
/// What a mobile user may count. The values are bit flags: 1 = spare parts, 2 = vehicles (VIN scans), 4 = shipments.
/// Existing users keep Both (parts and vehicles); shipment counting is an explicit grant.
/// </summary>
public enum CountType
{
    Parts = 1, Vehicles = 2, Both = 3,
    Shipments = 4, PartsAndShipments = 5, VehiclesAndShipments = 6, All = 7
}

/// <summary>Missing-part request. Terminal states are Approved, Cancelled and SessionClosed.</summary>
public enum NewPartRequestStatus
{
    PendingSparePartsManager = 0,
    PendingAccountant = 1,
    ReturnedToEmployee = 2,
    Approved = 3,
    Cancelled = 4,
    SessionClosed = 5
}

public abstract class Entity
{
    public int Id { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Branch : Entity
{
    /// <summary>BranchNo. used by the Hyundai system Excel files.</summary>
    public int? Number { get; set; }
    public string Name { get; set; } = "";
    public ICollection<Warehouse> Warehouses { get; set; } = new List<Warehouse>();
}

public class Warehouse : Entity
{
    /// <summary>WarehouseNo. used by the Hyundai system Excel files.</summary>
    public int? Number { get; set; }
    public string Name { get; set; } = "";
    public WarehouseType Type { get; set; } = WarehouseType.Type1;
    public int BranchId { get; set; }
    public Branch? Branch { get; set; }
}

/// <summary>Dashboard account (مسؤول رئيسي / سوبر أدمن / أدمن).</summary>
public class Admin : Entity
{
    public string Name { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public AdminRole Role { get; set; } = AdminRole.Admin;
    public int? BranchId { get; set; }
    public Branch? Branch { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Explicit grant to see every branch. Null BranchId never means this.</summary>
    public bool AllBranches { get; set; }
    public ICollection<AdminBranch> Branches { get; set; } = new List<AdminBranch>();
    public ICollection<AdminWarehouse> Warehouses { get; set; } = new List<AdminWarehouse>();
}

/// <summary>Branches an accountant may access. Cleared when the role changes.</summary>
public class AdminBranch
{
    public int AdminId { get; set; }
    public Admin? Admin { get; set; }
    public int BranchId { get; set; }
    public Branch? Branch { get; set; }
}

/// <summary>Warehouses a warehouse manager may access. Cleared when the role changes.</summary>
public class AdminWarehouse
{
    public int AdminId { get; set; }
    public Admin? Admin { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
}

/// <summary>Mobile app user (counter).</summary>
public class AppUser : Entity
{
    public string Name { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsActive { get; set; } = true;
    /// <summary>When one part number has several rows, this user sees every row and picks one. Without it the default row is counted.</summary>
    public bool CanPickDuplicateRow { get; set; }
    /// <summary>Allowed count type: spare parts, vehicles (VIN scans), or both. Enforced by the API.</summary>
    public CountType CountType { get; set; } = CountType.Both;
    /// <summary>Guest (view only): opens the app and sees its warehouses, but every count, scan and request is refused with 403.</summary>
    public bool IsGuest { get; set; }
    /// <summary>Set when the user deletes the account from the app. The row stays for count history; login data is erased and the account is hidden from the dashboard.</summary>
    public DateTime? DeletedAt { get; set; }
    public int? CreatedByAdminId { get; set; }
    public Admin? CreatedByAdmin { get; set; }
    public ICollection<AppUserBranch> Branches { get; set; } = new List<AppUserBranch>();
    public ICollection<AppUserWarehouse> Warehouses { get; set; } = new List<AppUserWarehouse>();
}

public class AppUserBranch
{
    public int AppUserId { get; set; }
    public AppUser? AppUser { get; set; }
    public int BranchId { get; set; }
    public Branch? Branch { get; set; }
}

public class AppUserWarehouse
{
    public int AppUserId { get; set; }
    public AppUser? AppUser { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
}

/// <summary>Annual count (one per year) or monthly count (one per month). Both work the same way: parts, vehicles and variances to accounts.</summary>
public enum SessionKind { Annual = 0, Monthly = 1 }

/// <summary>Which branch and warehouse a session counts. Null branch = everything, null warehouse = the whole branch.</summary>
public static class SessionScope
{
    /// <summary>True when the session counts this warehouse (of this branch).</summary>
    public static bool Covers(int? sessionBranchId, int? sessionWarehouseId, int warehouseId, int? warehouseBranchId) =>
        sessionBranchId == null || (sessionBranchId == warehouseBranchId && (sessionWarehouseId == null || sessionWarehouseId == warehouseId));

    /// <summary>True when two sessions would count some of the same stock, so they may not be open at the same time.</summary>
    public static bool Overlaps(int? branchA, int? warehouseA, int? branchB, int? warehouseB) =>
        branchA == null || branchB == null || (branchA == branchB && (warehouseA == null || warehouseB == null || warehouseA == warehouseB));
}

public class StocktakingSession : Entity
{
    public int Year { get; set; }
    public SessionKind Kind { get; set; } = SessionKind.Annual;
    /// <summary>1 to 12 for a monthly count, null for an annual one.</summary>
    public int? Month { get; set; }
    /// <summary>Shown everywhere a session is named: «جرد سنوي 2026» or «جرد شباط 2026». Set when the session starts.</summary>
    public string Name { get; set; } = "";
    /// <summary>Branch this session counts. Null = every branch (the whole company). A warehouse session always carries its branch too.</summary>
    public int? BranchId { get; set; }
    public Branch? Branch { get; set; }
    /// <summary>Warehouse this session counts. Null = every warehouse of <see cref="BranchId"/> (or of all branches when that is null too).</summary>
    public int? WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.InProgress;
    public int StartedByAdminId { get; set; }
    public Admin? StartedByAdmin { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAt { get; set; }
    public int? EndedByAdminId { get; set; }
    public string FileName { get; set; } = "";
    public string StoredFileName { get; set; } = "";
    public ICollection<InventoryPart> Parts { get; set; } = new List<InventoryPart>();
    public ICollection<ExpectedVin> ExpectedVins { get; set; } = new List<ExpectedVin>();
}

/// <summary>A spare part line loaded from the session Excel (system stock) plus its count.</summary>
public class InventoryPart : Entity
{
    public int SessionId { get; set; }
    public StocktakingSession? Session { get; set; }
    public string PartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Price { get; set; }
    public int SystemQuantity { get; set; }
    public string? SystemLocation { get; set; }
    public int? WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public int? BranchId { get; set; }
    public Branch? Branch { get; set; }
    public int? CountedQuantity { get; set; }
    public string? CountedLocation { get; set; }
    public int? CountedByUserId { get; set; }
    public AppUser? CountedByUser { get; set; }
    public DateTime? CountedAt { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public ICollection<PartChangeLog> ChangeLogs { get; set; } = new List<PartChangeLog>();

    public int? Difference => CountedQuantity.HasValue ? CountedQuantity.Value - SystemQuantity : null;
    public bool IsMatched => CountedQuantity.HasValue && CountedQuantity.Value == SystemQuantity
        && (string.IsNullOrWhiteSpace(SystemLocation) || string.Equals(SystemLocation?.Trim(), CountedLocation?.Trim(), StringComparison.OrdinalIgnoreCase));
}

public class PartChangeLog : Entity
{
    public int InventoryPartId { get; set; }
    public InventoryPart? InventoryPart { get; set; }
    public string Field { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string ChangedBy { get; set; } = "";
    public string Source { get; set; } = "";
}

public class ExpectedVin : Entity
{
    public int SessionId { get; set; }
    public StocktakingSession? Session { get; set; }
    /// <summary>Chassis number (رقم الشاصي). Stored as the 17-character VIN.</summary>
    public string Vin { get; set; } = "";
    public string? Model { get; set; }
    /// <summary>Agent (الوكيل) from the session file. Optional.</summary>
    public string? Dealer { get; set; }
    /// <summary>Manufacture year (سنة الصنع) from the session file. Optional.</summary>
    public int? ManufactureYear { get; set; }
    public int? WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public int? BranchId { get; set; }
    public Branch? Branch { get; set; }
}

/// <summary>
/// One imported shipment file (جرد الشحنات). It lives outside the annual/monthly sessions: a shipment can arrive and be counted at any time,
/// by any employee whose count type includes shipments, wherever the goods are.
/// </summary>
public class ShipmentBatch : Entity
{
    public string FileName { get; set; } = "";
    public string StoredFileName { get; set; } = "";
    public int ImportedByAdminId { get; set; }
    public Admin? ImportedByAdmin { get; set; }
    public ICollection<ShipmentLine> Lines { get; set; } = new List<ShipmentLine>();
}

/// <summary>
/// One line to count: a part inside one case (صندوق) of one shipment (the invoice number, e.g. S6KA0580).
/// Lines that repeat the same invoice, case and part in the file are merged into one line with the summed quantity.
/// The shipped quantity and the price never reach the mobile app, which counts blind.
/// </summary>
public class ShipmentLine : Entity
{
    public int BatchId { get; set; }
    public ShipmentBatch? Batch { get; set; }
    /// <summary>Shipment number (Invoice No).</summary>
    public string InvoiceNo { get; set; } = "";
    public string CaseNo { get; set; } = "";
    public string PartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    public int ShipQuantity { get; set; }
    /// <summary>From the invoice sheet when the file has prices. Shown to accounts roles only.</summary>
    public decimal? UnitPrice { get; set; }
    public int? CountedQuantity { get; set; }
    public int? CountedByUserId { get; set; }
    public AppUser? CountedByUser { get; set; }
    public DateTime? CountedAt { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    public int? Difference => CountedQuantity.HasValue ? CountedQuantity.Value - ShipQuantity : null;
}

/// <summary>
/// A published version of the field app. The app asks which build is newest for its platform and shows an update button that opens
/// <see cref="DownloadUrl"/> (an https link to the APK, or the store page). The file itself lives outside this server, so a redeploy never loses it.
/// </summary>
public class AppRelease : Entity
{
    /// <summary>android | ios</summary>
    public string Platform { get; set; } = "android";
    /// <summary>Shown to people, e.g. 1.0.3.</summary>
    public string VersionName { get; set; } = "";
    /// <summary>The number after the + in the app's pubspec version (1.0.2+3 is build 3). Newer means a bigger number.</summary>
    public int BuildNumber { get; set; }
    public string DownloadUrl { get; set; } = "";
    public string? Notes { get; set; }
    /// <summary>An app older than this build cannot be used until it updates.</summary>
    public bool IsRequired { get; set; }
    /// <summary>Withdrawn releases are kept for the record but the app no longer offers them.</summary>
    public bool IsActive { get; set; } = true;
    public int PublishedByAdminId { get; set; }
    public Admin? PublishedByAdmin { get; set; }
}

/// <summary>A vehicle scanned in the app (المركبات).</summary>
public class ScannedVin : Entity
{
    public int SessionId { get; set; }
    public StocktakingSession? Session { get; set; }
    public string Vin { get; set; } = "";
    public int UserId { get; set; }
    public AppUser? User { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public int BranchId { get; set; }
    public Branch? Branch { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}

/// <summary>Retired: quantity-correction requests were removed from the dashboard and the app. The table stays for history.</summary>
public class QuantityCorrectionRequest : Entity
{
    public int? InventoryPartId { get; set; }
    public InventoryPart? InventoryPart { get; set; }
    public string PartNumber { get; set; } = "";
    public string PartDescription { get; set; } = "";
    public int? OldQuantity { get; set; }
    public int NewQuantity { get; set; }
    public string Reason { get; set; } = "";
    public int? BranchId { get; set; }
    public int? WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    /// <summary>1 = one user, 2 = users of the branch, 3 = users of the warehouse. Null on older and mobile-created rows.</summary>
    public int? AudienceKind { get; set; }
    public int? AudienceUserId { get; set; }
    public AppUser? AudienceUser { get; set; }
    /// <summary>Set when an admin created the request from the dashboard.</summary>
    public int? RequestedByAdminId { get; set; }
    public Admin? RequestedByAdmin { get; set; }
    /// <summary>Set when a counter created the request from the mobile app.</summary>
    public int? RequestedByUserId { get; set; }
    public AppUser? RequestedByUser { get; set; }
    public ApprovalLevel ApprovalLevel { get; set; } = ApprovalLevel.None;
    public RequestStatus Status { get; set; } = RequestStatus.Pending;
    public int? FirstApprovedByAdminId { get; set; }
    public DateTime? FirstApprovedAt { get; set; }
    public int? FinalApprovedByAdminId { get; set; }
    public DateTime? FinalApprovedAt { get; set; }
    public int? RejectedByAdminId { get; set; }
    public DateTime? RejectedAt { get; set; }
    /// <summary>Latest rejection reason. Earlier reasons stay in <see cref="WorkflowAudit"/>.</summary>
    public string? DecisionReason { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class RecountRequest : Entity
{
    public int InventoryPartId { get; set; }
    public InventoryPart? InventoryPart { get; set; }
    public int AssignedUserId { get; set; }
    public AppUser? AssignedUser { get; set; }
    public int RequestedByAdminId { get; set; }
    public Admin? RequestedByAdmin { get; set; }
    public RecountStatus Status { get; set; } = RecountStatus.Pending;
    public int? ResultQuantity { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public enum RecountAskStatus { Pending = 0, Approved = 1, Rejected = 2 }

/// <summary>The counter who counted a part asks to count it again. Approval creates a recount task for that same counter and notifies them.</summary>
public class RecountAsk : Entity
{
    public int InventoryPartId { get; set; }
    public InventoryPart? InventoryPart { get; set; }
    public int RequestedByUserId { get; set; }
    public AppUser? RequestedByUser { get; set; }
    public RecountAskStatus Status { get; set; } = RecountAskStatus.Pending;
    public int? DecidedByAdminId { get; set; }
    public Admin? DecidedByAdmin { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionReason { get; set; }
}

/// <summary>A counter asked to add a part that is not in the current session. Inventory is created only on final approval.</summary>
public class NewPartRequest : Entity
{
    public string PartNumber { get; set; } = "";
    public string NormalizedPartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    public int Quantity { get; set; }
    public string Location { get; set; } = "";
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public int BranchId { get; set; }
    public Branch? Branch { get; set; }
    public int SessionId { get; set; }
    public StocktakingSession? Session { get; set; }
    public int RequestedByUserId { get; set; }
    public AppUser? RequestedByUser { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public NewPartRequestStatus Status { get; set; } = NewPartRequestStatus.PendingSparePartsManager;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public int? SparePartsApprovedByAdminId { get; set; }
    public DateTime? SparePartsApprovedAt { get; set; }
    public int? AccountantApprovedByAdminId { get; set; }
    public DateTime? AccountantApprovedAt { get; set; }
    public string? ReturnReason { get; set; }
    public DateTime? CancelledAt { get; set; }
    public int? InventoryPartId { get; set; }
    public InventoryPart? InventoryPart { get; set; }
    public ICollection<WorkflowAudit> Audits { get; set; } = new List<WorkflowAudit>();
}

/// <summary>Append-only approval history for quantity and missing-part requests.</summary>
public class WorkflowAudit : Entity
{
    public string Subject { get; set; } = "";
    public int SubjectId { get; set; }
    public string Action { get; set; } = "";
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = "";
    public int? ActorAdminId { get; set; }
    public Admin? ActorAdmin { get; set; }
    public int? ActorUserId { get; set; }
    public AppUser? ActorUser { get; set; }
    public string ActorRole { get; set; } = "";
    public string? Reason { get; set; }
    public int? SessionId { get; set; }
    public int? WarehouseId { get; set; }
    public int? BranchId { get; set; }
    public int? InventoryPartId { get; set; }
    public int? NewPartRequestId { get; set; }
    public NewPartRequest? NewPartRequest { get; set; }
}

public static class AuditActions
{
    public const string Quantity = "Quantity";
    public const string NewPart = "NewPart";
    public const string Submitted = "Submitted";
    public const string FirstApproved = "FirstApproved";
    public const string Returned = "Returned";
    public const string FinalApproved = "FinalApproved";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";
    public const string SessionClosed = "SessionClosed";
}

/// <summary>Push token owned by the authenticated mobile user. A token belongs to one user at a time.</summary>
public class DeviceRegistration : Entity
{
    public int AppUserId { get; set; }
    public AppUser? AppUser { get; set; }
    public string Token { get; set; } = "";
    public string Platform { get; set; } = "android";
    public bool IsActive { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class VinCorrectionRequest : Entity
{
    public int ScannedVinId { get; set; }
    public ScannedVin? ScannedVin { get; set; }
    public string CurrentVin { get; set; } = "";
    public string NewVin { get; set; } = "";
    public string Reason { get; set; } = "";
    public int RequestedByUserId { get; set; }
    public AppUser? RequestedByUser { get; set; }
    public int? ApprovedByAdminId { get; set; }
    public Admin? ApprovedByAdmin { get; set; }
    public RequestStatus Status { get; set; } = RequestStatus.Pending;
    public DateTime? ApprovedAt { get; set; }
}

public static class Labels
{
    public static string Role(AdminRole r) => r switch
    {
        AdminRole.MainAdmin => "مسؤول رئيسي",
        AdminRole.SuperAdmin => "سوبر أدمن",
        AdminRole.WarehouseManager => "مدير مخزن",
        AdminRole.SparePartsManager => "مدير قطع الغيار",
        AdminRole.Accountant => "محاسب",
        AdminRole.AccountsManager => "مدير حسابات",
        AdminRole.VehicleWarehouseManager => "مدير مخزن سيارات",
        _ => "أدمن"
    };
    public static string RoleHint(AdminRole r) => r switch
    {
        AdminRole.MainAdmin => "يشوف كل شيء في النظام: المشرفين، الجلسات، الجرد، الطلبات، والمالية.",
        AdminRole.SuperAdmin => "يدير الجلسات والفروع والمخازن، ويشوف كل البيانات بدون إنشاء مسؤول رئيسي.",
        AdminRole.Admin => "يدير مستخدمي فرعه ويوافق على تصحيح VIN وإعادة العد.",
        AdminRole.WarehouseManager => "يشوف مخازنه فقط ويطلب إعادة العد.",
        AdminRole.SparePartsManager => "اطلاع فقط على تقدّم جرد القطع والفروقات (أعلى / أقل / مطابق) بدون المركبات أو كمية النظام أو السعر أو التعديل.",
        AdminRole.Accountant => "المالية (الفروقات بالزيادة والنقص)، ويطلب إعادة العد ضمن الفروع المحددة.",
        AdminRole.AccountsManager => "نفس صلاحيات المحاسب: المالية وطلب إعادة العد، ويبدأ جلسة جرد.",
        AdminRole.VehicleWarehouseManager => "المركبات وتصحيح VIN واطلاع على تقدّم الجرد بدون تعديل الكميات أو المالية.",
        _ => ""
    };
    /// <summary>Higher / lower / matching. Does not reveal the system quantity.</summary>
    public static string Direction(int? counted, int system) => counted is not int c ? "—" : c > system ? "أعلى" : c < system ? "أقل" : "مطابق";
    public static string Type(WarehouseType t) => t == WarehouseType.Type1 ? "نوع 1" : "نوع 2";
    public static string Session(SessionStatus s) => s == SessionStatus.InProgress ? "قيد التنفيذ" : "مكتمل";
    public static readonly string[] Months = { "كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران", "تموز", "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول" };
    public static string MonthName(int month) => month is >= 1 and <= 12 ? Months[month - 1] : month.ToString();
    public static string SessionKindLabel(SessionKind k) => k == SessionKind.Monthly ? "شهري" : "سنوي";
    /// <summary>Display name of a session: «جرد سنوي 2026» or «جرد شباط 2026».</summary>
    public static string SessionName(SessionKind kind, int year, int? month) =>
        kind == SessionKind.Monthly && month is int m ? $"جرد {MonthName(m)} {year}" : $"جرد سنوي {year}";
    /// <summary>Same name with the scope appended when the session counts one branch or warehouse: «جرد شباط 2026 - فرع النجف - مخزن 1».</summary>
    public static string SessionName(SessionKind kind, int year, int? month, string? branchName, string? warehouseName)
    {
        var name = SessionName(kind, year, month);
        if (!string.IsNullOrWhiteSpace(branchName)) name += " - " + branchName.Trim();
        if (!string.IsNullOrWhiteSpace(warehouseName)) name += " - " + warehouseName.Trim();
        return name;
    }
    /// <summary>Scope part of a session for lists: «كل الفروع», the branch, or branch and warehouse.</summary>
    public static string SessionScopeLabel(string? branchName, string? warehouseName) =>
        string.IsNullOrWhiteSpace(branchName) ? "كل الفروع" : string.IsNullOrWhiteSpace(warehouseName) ? branchName : $"{branchName} - {warehouseName}";
    /// <summary>ASCII code for file names: 2026 or 2026-02.</summary>
    public static string SessionCode(SessionKind kind, int year, int? month) =>
        kind == SessionKind.Monthly && month is int m ? $"{year}-{m:00}" : year.ToString();
    public static string Qty(RequestStatus s) => s switch { RequestStatus.Pending => "قيد الانتظار", RequestStatus.Approved => "مقبول", _ => "مرفوض" };
    /// <summary>Labels shown to the counter. Pending is split by the existing approval level so older rows stay valid.</summary>
    public static string QtyMobile(RequestStatus s, ApprovalLevel l) => s switch
    {
        RequestStatus.Approved => "مقبول",
        RequestStatus.Rejected => "مرفوض",
        _ => l == ApprovalLevel.First ? "بانتظار المالية" : "بانتظار مدير المخزن"
    };
    public static string NewPart(NewPartRequestStatus s) => s switch
    {
        NewPartRequestStatus.PendingSparePartsManager => "بانتظار مدير قطع الغيار",
        NewPartRequestStatus.PendingAccountant => "بانتظار الحسابات",
        NewPartRequestStatus.ReturnedToEmployee => "رجع للموظف",
        NewPartRequestStatus.Approved => "مثبت",
        NewPartRequestStatus.Cancelled => "ملغي",
        _ => "انتهت جلسة الجرد"
    };
    public static bool NewPartOpen(NewPartRequestStatus s) => s is NewPartRequestStatus.PendingSparePartsManager or NewPartRequestStatus.PendingAccountant or NewPartRequestStatus.ReturnedToEmployee;
    public static string Vin(RequestStatus s) => s switch { RequestStatus.Pending => "قيد الانتظار", RequestStatus.Approved => "موافق عليه", _ => "مرفوض" };
    public static string Level(ApprovalLevel l) => l switch { ApprovalLevel.None => "القبول الأول", ApprovalLevel.First => "القبول النهائي", _ => "مكتمل" };
    public static string Recount(RecountStatus s) => s == RecountStatus.Pending ? "قيد المعالجة" : "مكتمل";
    public static string CountTypeLabel(CountType t) => t switch
    {
        CountType.Parts => "قطع الغيار فقط",
        CountType.Vehicles => "السيارات فقط",
        CountType.Shipments => "جرد الشحنات فقط",
        CountType.PartsAndShipments => "قطع الغيار وجرد الشحنات",
        CountType.VehiclesAndShipments => "السيارات وجرد الشحنات",
        CountType.All => "قطع الغيار والسيارات وجرد الشحنات",
        _ => "قطع الغيار والسيارات"
    };
    /// <summary>Count type shown for a mobile user; a guest counts nothing.</summary>
    public static string UserCountLabel(CountType t, bool guest) => guest ? "ضيف (مشاهدة فقط)" : CountTypeLabel(t);
    /// <summary>API code for the count type: parts | vehicles | both | shipments | parts_shipments | vehicles_shipments | all.</summary>
    public static string CountTypeCode(CountType t) => t switch
    {
        CountType.Parts => "parts",
        CountType.Vehicles => "vehicles",
        CountType.Shipments => "shipments",
        CountType.PartsAndShipments => "parts_shipments",
        CountType.VehiclesAndShipments => "vehicles_shipments",
        CountType.All => "all",
        _ => "both"
    };
    /// <summary>Shipment line against its shipped quantity, in the wording of the finance page.</summary>
    public static string ShipmentState(int? counted, int shipped) => counted is not int c ? "غير معدود" : c > shipped ? "زيادة" : c < shipped ? "نقص" : "مطابق";
    /// <summary>Finance wording for a count against the system quantity.</summary>
    public static string Variance(int? counted, int system) => counted is not int c ? "غير معدود" : c > system ? "زيادة" : c < system ? "نقص" : "مطابق";
}
