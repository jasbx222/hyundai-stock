using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyundaiStock.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class SessionBranchWarehouse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The old index may be missing: OneActiveSession skipped it when a live database already held several open sessions.
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Sessions_Status' AND object_id = OBJECT_ID(N'[Sessions]')) DROP INDEX [IX_Sessions_Status] ON [Sessions]");

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Sessions",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(60)",
                oldMaxLength: 60);

            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "Sessions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WarehouseId",
                table: "Sessions",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_BranchId",
                table: "Sessions",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_WarehouseId",
                table: "Sessions",
                column: "WarehouseId");

            migrationBuilder.AddForeignKey(
                name: "FK_Sessions_Branches_BranchId",
                table: "Sessions",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Sessions_Warehouses_WarehouseId",
                table: "Sessions",
                column: "WarehouseId",
                principalTable: "Warehouses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // One open session per branch and warehouse (every existing session has neither). Skipped when a live database already holds several open sessions, so startup never fails.
            migrationBuilder.Sql(@"IF (SELECT COUNT(*) FROM Sessions WHERE [Status] = 0) <= 1
    EXEC(N'CREATE UNIQUE INDEX [IX_Sessions_Status_BranchId_WarehouseId] ON [Sessions] ([Status], [BranchId], [WarehouseId]) WHERE [Status] = 0')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Sessions_Branches_BranchId",
                table: "Sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_Sessions_Warehouses_WarehouseId",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_Sessions_BranchId",
                table: "Sessions");

            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Sessions_Status_BranchId_WarehouseId' AND object_id = OBJECT_ID(N'[Sessions]')) DROP INDEX [IX_Sessions_Status_BranchId_WarehouseId] ON [Sessions]");

            migrationBuilder.DropIndex(
                name: "IX_Sessions_WarehouseId",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "WarehouseId",
                table: "Sessions");

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Sessions",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200);

            migrationBuilder.Sql(@"IF (SELECT COUNT(*) FROM Sessions WHERE [Status] = 0) <= 1
    EXEC(N'CREATE UNIQUE INDEX [IX_Sessions_Status] ON [Sessions] ([Status]) WHERE [Status] = 0')");
        }
    }
}
