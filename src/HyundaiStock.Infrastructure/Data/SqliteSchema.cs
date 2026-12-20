using System.Data;
using Microsoft.EntityFrameworkCore;

namespace HyundaiStock.Infrastructure.Data;

/// <summary>
/// Sqlite is created with EnsureCreated, which does not alter a database that already exists.
/// This adds the approval-workflow tables and columns without dropping local data.
/// </summary>
public static class SqliteSchema
{
    public static async Task EnsureCurrentAsync(AppDbContext db)
    {
        if (!db.Database.IsSqlite()) return;
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();

        if (!await Table(conn, "RecountAsks"))
        {
            await Sql(db, """
                CREATE TABLE RecountAsks (
                    Id INTEGER NOT NULL CONSTRAINT PK_RecountAsks PRIMARY KEY AUTOINCREMENT,
                    InventoryPartId INTEGER NOT NULL,
                    RequestedByUserId INTEGER NOT NULL,
                    Status INTEGER NOT NULL,
                    DecidedByAdminId INTEGER NULL,
                    DecidedAt TEXT NULL,
                    DecisionReason TEXT NULL,
                    CreatedAt TEXT NOT NULL,
                    CONSTRAINT FK_RecountAsks_InventoryParts_InventoryPartId FOREIGN KEY (InventoryPartId) REFERENCES InventoryParts (Id) ON DELETE CASCADE,
                    CONSTRAINT FK_RecountAsks_AppUsers_RequestedByUserId FOREIGN KEY (RequestedByUserId) REFERENCES AppUsers (Id) ON DELETE RESTRICT,
                    CONSTRAINT FK_RecountAsks_Admins_DecidedByAdminId FOREIGN KEY (DecidedByAdminId) REFERENCES Admins (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_RecountAsks_InventoryPartId_RequestedByUserId_Status ON RecountAsks (InventoryPartId, RequestedByUserId, Status)");
        }

        if (!await Table(conn, "AdminBranches"))
        {
            await Sql(db, """
                CREATE TABLE AdminBranches (
                    AdminId INTEGER NOT NULL,
                    BranchId INTEGER NOT NULL,
                    CONSTRAINT PK_AdminBranches PRIMARY KEY (AdminId, BranchId),
                    CONSTRAINT FK_AdminBranches_Admins_AdminId FOREIGN KEY (AdminId) REFERENCES Admins (Id) ON DELETE CASCADE,
                    CONSTRAINT FK_AdminBranches_Branches_BranchId FOREIGN KEY (BranchId) REFERENCES Branches (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_AdminBranches_BranchId ON AdminBranches (BranchId)");
        }

        if (!await Table(conn, "AdminWarehouses"))
        {
            await Sql(db, """
                CREATE TABLE AdminWarehouses (
                    AdminId INTEGER NOT NULL,
                    WarehouseId INTEGER NOT NULL,
                    CONSTRAINT PK_AdminWarehouses PRIMARY KEY (AdminId, WarehouseId),
                    CONSTRAINT FK_AdminWarehouses_Admins_AdminId FOREIGN KEY (AdminId) REFERENCES Admins (Id) ON DELETE CASCADE,
                    CONSTRAINT FK_AdminWarehouses_Warehouses_WarehouseId FOREIGN KEY (WarehouseId) REFERENCES Warehouses (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_AdminWarehouses_WarehouseId ON AdminWarehouses (WarehouseId)");
        }

        await Column(conn, db, "QuantityCorrections", "WarehouseId", "WarehouseId INTEGER NULL");
        await Column(conn, db, "QuantityCorrections", "FirstApprovedAt", "FirstApprovedAt TEXT NULL");
        await Column(conn, db, "QuantityCorrections", "FinalApprovedAt", "FinalApprovedAt TEXT NULL");
        await Column(conn, db, "QuantityCorrections", "RejectedAt", "RejectedAt TEXT NULL");
        await Column(conn, db, "QuantityCorrections", "DecisionReason", "DecisionReason TEXT NULL");
        await Column(conn, db, "QuantityCorrections", "AudienceKind", "AudienceKind INTEGER NULL");
        await Column(conn, db, "QuantityCorrections", "AudienceUserId", "AudienceUserId INTEGER NULL");
        await Sql(db, """
            UPDATE QuantityCorrections
            SET WarehouseId = (SELECT p.WarehouseId FROM InventoryParts AS p WHERE p.Id = QuantityCorrections.InventoryPartId)
            WHERE WarehouseId IS NULL AND InventoryPartId IS NOT NULL
            AND EXISTS (SELECT 1 FROM InventoryParts AS p WHERE p.Id = QuantityCorrections.InventoryPartId AND p.WarehouseId IS NOT NULL)
            """);
        await Sql(db, "CREATE INDEX IF NOT EXISTS IX_QuantityCorrections_Status_BranchId ON QuantityCorrections (Status, BranchId)");
        await Sql(db, "CREATE INDEX IF NOT EXISTS IX_QuantityCorrections_Status_WarehouseId ON QuantityCorrections (Status, WarehouseId)");
        await Sql(db, "CREATE INDEX IF NOT EXISTS IX_QuantityCorrections_WarehouseId ON QuantityCorrections (WarehouseId)");

        if (!await Table(conn, "NewPartRequests"))
        {
            await Sql(db, """
                CREATE TABLE NewPartRequests (
                    Id INTEGER NOT NULL CONSTRAINT PK_NewPartRequests PRIMARY KEY AUTOINCREMENT,
                    PartNumber TEXT NOT NULL,
                    NormalizedPartNumber TEXT NOT NULL,
                    Description TEXT NOT NULL,
                    Quantity INTEGER NOT NULL,
                    Location TEXT NOT NULL,
                    WarehouseId INTEGER NOT NULL,
                    BranchId INTEGER NOT NULL,
                    SessionId INTEGER NOT NULL,
                    RequestedByUserId INTEGER NOT NULL,
                    Latitude REAL NOT NULL,
                    Longitude REAL NOT NULL,
                    Status INTEGER NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    SparePartsApprovedByAdminId INTEGER NULL,
                    SparePartsApprovedAt TEXT NULL,
                    AccountantApprovedByAdminId INTEGER NULL,
                    AccountantApprovedAt TEXT NULL,
                    ReturnReason TEXT NULL,
                    CancelledAt TEXT NULL,
                    InventoryPartId INTEGER NULL,
                    CreatedAt TEXT NOT NULL,
                    CONSTRAINT FK_NewPartRequests_Warehouses_WarehouseId FOREIGN KEY (WarehouseId) REFERENCES Warehouses (Id) ON DELETE RESTRICT,
                    CONSTRAINT FK_NewPartRequests_Branches_BranchId FOREIGN KEY (BranchId) REFERENCES Branches (Id) ON DELETE RESTRICT,
                    CONSTRAINT FK_NewPartRequests_Sessions_SessionId FOREIGN KEY (SessionId) REFERENCES Sessions (Id) ON DELETE RESTRICT,
                    CONSTRAINT FK_NewPartRequests_AppUsers_RequestedByUserId FOREIGN KEY (RequestedByUserId) REFERENCES AppUsers (Id) ON DELETE RESTRICT,
                    CONSTRAINT FK_NewPartRequests_InventoryParts_InventoryPartId FOREIGN KEY (InventoryPartId) REFERENCES InventoryParts (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_NewPartRequests_RequestedByUserId_CreatedAt ON NewPartRequests (RequestedByUserId, CreatedAt)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_NewPartRequests_Status_BranchId_CreatedAt ON NewPartRequests (Status, BranchId, CreatedAt)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_NewPartRequests_SessionId_Status ON NewPartRequests (SessionId, Status)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_NewPartRequests_WarehouseId ON NewPartRequests (WarehouseId)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_NewPartRequests_BranchId ON NewPartRequests (BranchId)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_NewPartRequests_SessionId ON NewPartRequests (SessionId)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_NewPartRequests_InventoryPartId ON NewPartRequests (InventoryPartId)");
            await Sql(db, """
                CREATE UNIQUE INDEX IF NOT EXISTS IX_NewPartRequests_SessionId_WarehouseId_NormalizedPartNumber
                ON NewPartRequests (SessionId, WarehouseId, NormalizedPartNumber)
                WHERE "Status" IN (0, 1, 2)
                """);
        }

        if (!await Table(conn, "WorkflowAudits"))
        {
            await Sql(db, """
                CREATE TABLE WorkflowAudits (
                    Id INTEGER NOT NULL CONSTRAINT PK_WorkflowAudits PRIMARY KEY AUTOINCREMENT,
                    Subject TEXT NOT NULL,
                    SubjectId INTEGER NOT NULL,
                    Action TEXT NOT NULL,
                    FromStatus TEXT NULL,
                    ToStatus TEXT NOT NULL,
                    ActorAdminId INTEGER NULL,
                    ActorUserId INTEGER NULL,
                    ActorRole TEXT NOT NULL,
                    Reason TEXT NULL,
                    SessionId INTEGER NULL,
                    WarehouseId INTEGER NULL,
                    BranchId INTEGER NULL,
                    InventoryPartId INTEGER NULL,
                    NewPartRequestId INTEGER NULL,
                    CreatedAt TEXT NOT NULL,
                    CONSTRAINT FK_WorkflowAudits_Admins_ActorAdminId FOREIGN KEY (ActorAdminId) REFERENCES Admins (Id) ON DELETE RESTRICT,
                    CONSTRAINT FK_WorkflowAudits_AppUsers_ActorUserId FOREIGN KEY (ActorUserId) REFERENCES AppUsers (Id) ON DELETE RESTRICT,
                    CONSTRAINT FK_WorkflowAudits_NewPartRequests_NewPartRequestId FOREIGN KEY (NewPartRequestId) REFERENCES NewPartRequests (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_WorkflowAudits_Subject_SubjectId_CreatedAt ON WorkflowAudits (Subject, SubjectId, CreatedAt)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_WorkflowAudits_ActorAdminId ON WorkflowAudits (ActorAdminId)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_WorkflowAudits_ActorUserId ON WorkflowAudits (ActorUserId)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_WorkflowAudits_NewPartRequestId ON WorkflowAudits (NewPartRequestId)");
        }

        await Column(conn, db, "Admins", "AllBranches", "AllBranches INTEGER NOT NULL DEFAULT 0");
        await Column(conn, db, "ExpectedVins", "Dealer", "Dealer TEXT NULL");
        await Column(conn, db, "AppUsers", "CanPickDuplicateRow", "CanPickDuplicateRow INTEGER NOT NULL DEFAULT 0");
        await Column(conn, db, "AppUsers", "CountType", "CountType INTEGER NOT NULL DEFAULT 3");
        await Column(conn, db, "AppUsers", "IsGuest", "IsGuest INTEGER NOT NULL DEFAULT 0");
        await Column(conn, db, "AppUsers", "DeletedAt", "DeletedAt TEXT NULL");
        await Column(conn, db, "ExpectedVins", "ManufactureYear", "ManufactureYear INTEGER NULL");
        await Column(conn, db, "Sessions", "Kind", "Kind INTEGER NOT NULL DEFAULT 0");
        await Column(conn, db, "Sessions", "Month", "Month INTEGER NULL");
        await Column(conn, db, "Sessions", "Name", "Name TEXT NOT NULL DEFAULT ''");
        await Sql(db, "UPDATE Sessions SET Name = 'جرد سنوي ' || Year WHERE Name = '' AND Kind = 0");
        await Sql(db, "CREATE INDEX IF NOT EXISTS IX_Sessions_Year_Kind_Month ON Sessions (Year, Kind, Month)");
        // A session counts everything, one branch, or one warehouse. The old index allowed one open session in all; replace it with one per scope.
        await Column(conn, db, "Sessions", "BranchId", "BranchId INTEGER NULL REFERENCES Branches (Id)");
        await Column(conn, db, "Sessions", "WarehouseId", "WarehouseId INTEGER NULL REFERENCES Warehouses (Id)");
        await Sql(db, "CREATE INDEX IF NOT EXISTS IX_Sessions_BranchId ON Sessions (BranchId)");
        await Sql(db, "CREATE INDEX IF NOT EXISTS IX_Sessions_WarehouseId ON Sessions (WarehouseId)");
        await Sql(db, "DROP INDEX IF EXISTS IX_Sessions_Status");
        // SQLite treats NULLs as distinct in a unique index, so the scope columns are folded to 0 to keep one open session per scope, as SQL Server does.
        // The index EnsureCreated builds from the model has the same name and plain columns: replace it.
        await Sql(db, "DROP INDEX IF EXISTS IX_Sessions_Status_BranchId_WarehouseId");
        // Skipped when an old dev database already holds two open sessions of the same scope, so startup never fails.
        var open = await db.Sessions.Where(x => x.Status == HyundaiStock.Domain.SessionStatus.InProgress).Select(x => new { x.BranchId, x.WarehouseId }).ToListAsync();
        if (open.Distinct().Count() == open.Count)
            await Sql(db, "CREATE UNIQUE INDEX IF NOT EXISTS IX_Sessions_Status_BranchId_WarehouseId ON Sessions (Status, IFNULL(BranchId, 0), IFNULL(WarehouseId, 0)) WHERE Status = 0");
        if (!await Table(conn, "ShipmentBatches"))
        {
            await Sql(db, """
                CREATE TABLE ShipmentBatches (
                    Id INTEGER NOT NULL CONSTRAINT PK_ShipmentBatches PRIMARY KEY AUTOINCREMENT,
                    FileName TEXT NOT NULL,
                    StoredFileName TEXT NOT NULL,
                    ImportedByAdminId INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    CONSTRAINT FK_ShipmentBatches_Admins_ImportedByAdminId FOREIGN KEY (ImportedByAdminId) REFERENCES Admins (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_ShipmentBatches_ImportedByAdminId ON ShipmentBatches (ImportedByAdminId)");
        }
        if (!await Table(conn, "ShipmentLines"))
        {
            await Sql(db, """
                CREATE TABLE ShipmentLines (
                    Id INTEGER NOT NULL CONSTRAINT PK_ShipmentLines PRIMARY KEY AUTOINCREMENT,
                    BatchId INTEGER NOT NULL,
                    InvoiceNo TEXT NOT NULL,
                    CaseNo TEXT NOT NULL,
                    PartNumber TEXT NOT NULL,
                    Description TEXT NOT NULL,
                    ShipQuantity INTEGER NOT NULL,
                    UnitPrice TEXT NULL,
                    CountedQuantity INTEGER NULL,
                    CountedByUserId INTEGER NULL,
                    CountedAt TEXT NULL,
                    Latitude REAL NULL,
                    Longitude REAL NULL,
                    CreatedAt TEXT NOT NULL,
                    CONSTRAINT FK_ShipmentLines_ShipmentBatches_BatchId FOREIGN KEY (BatchId) REFERENCES ShipmentBatches (Id) ON DELETE CASCADE,
                    CONSTRAINT FK_ShipmentLines_AppUsers_CountedByUserId FOREIGN KEY (CountedByUserId) REFERENCES AppUsers (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE UNIQUE INDEX IF NOT EXISTS IX_ShipmentLines_InvoiceNo_CaseNo_PartNumber ON ShipmentLines (InvoiceNo, CaseNo, PartNumber)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_ShipmentLines_BatchId_InvoiceNo ON ShipmentLines (BatchId, InvoiceNo)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_ShipmentLines_PartNumber ON ShipmentLines (PartNumber)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_ShipmentLines_CountedByUserId ON ShipmentLines (CountedByUserId)");
        }
        if (!await Table(conn, "AppReleases"))
        {
            await Sql(db, """
                CREATE TABLE AppReleases (
                    Id INTEGER NOT NULL CONSTRAINT PK_AppReleases PRIMARY KEY AUTOINCREMENT,
                    Platform TEXT NOT NULL,
                    VersionName TEXT NOT NULL,
                    BuildNumber INTEGER NOT NULL,
                    DownloadUrl TEXT NOT NULL,
                    Notes TEXT NULL,
                    IsRequired INTEGER NOT NULL,
                    IsActive INTEGER NOT NULL,
                    PublishedByAdminId INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    CONSTRAINT FK_AppReleases_Admins_PublishedByAdminId FOREIGN KEY (PublishedByAdminId) REFERENCES Admins (Id) ON DELETE RESTRICT
                )
                """);
            await Sql(db, "CREATE UNIQUE INDEX IF NOT EXISTS IX_AppReleases_Platform_BuildNumber ON AppReleases (Platform, BuildNumber)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_AppReleases_PublishedByAdminId ON AppReleases (PublishedByAdminId)");
        }
        if (!await Table(conn, "DeviceRegistrations"))
        {
            await Sql(db, """
                CREATE TABLE DeviceRegistrations (
                    Id INTEGER NOT NULL CONSTRAINT PK_DeviceRegistrations PRIMARY KEY AUTOINCREMENT,
                    AppUserId INTEGER NOT NULL,
                    Token TEXT NOT NULL,
                    Platform TEXT NOT NULL,
                    IsActive INTEGER NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    CONSTRAINT FK_DeviceRegistrations_AppUsers_AppUserId FOREIGN KEY (AppUserId) REFERENCES AppUsers (Id) ON DELETE CASCADE
                )
                """);
            await Sql(db, "CREATE UNIQUE INDEX IF NOT EXISTS IX_DeviceRegistrations_Token ON DeviceRegistrations (Token)");
            await Sql(db, "CREATE INDEX IF NOT EXISTS IX_DeviceRegistrations_AppUserId ON DeviceRegistrations (AppUserId)");
        }
    }

    private static async Task<bool> Table(System.Data.Common.DbConnection conn, string name)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n";
        var p = cmd.CreateParameter();
        p.ParameterName = "$n";
        p.Value = name;
        cmd.Parameters.Add(p);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
    }

    private static async Task Column(System.Data.Common.DbConnection conn, AppDbContext db, string table, string column, string definition)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $n";
        var p = cmd.CreateParameter();
        p.ParameterName = "$n";
        p.Value = column;
        cmd.Parameters.Add(p);
        if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 0)
            await Sql(db, $"ALTER TABLE {table} ADD COLUMN {definition}");
    }

    private static Task Sql(AppDbContext db, string sql) => db.Database.ExecuteSqlRawAsync(sql);
}
