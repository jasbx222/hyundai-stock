using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyundaiStock.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShipmentCounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShipmentBatches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    StoredFileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    ImportedByAdminId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShipmentBatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShipmentBatches_Admins_ImportedByAdminId",
                        column: x => x.ImportedByAdminId,
                        principalTable: "Admins",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ShipmentLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BatchId = table.Column<int>(type: "int", nullable: false),
                    InvoiceNo = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CaseNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PartNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    ShipQuantity = table.Column<int>(type: "int", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    CountedQuantity = table.Column<int>(type: "int", nullable: true),
                    CountedByUserId = table.Column<int>(type: "int", nullable: true),
                    CountedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Latitude = table.Column<double>(type: "float", nullable: true),
                    Longitude = table.Column<double>(type: "float", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShipmentLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShipmentLines_AppUsers_CountedByUserId",
                        column: x => x.CountedByUserId,
                        principalTable: "AppUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShipmentLines_ShipmentBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "ShipmentBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShipmentBatches_ImportedByAdminId",
                table: "ShipmentBatches",
                column: "ImportedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_ShipmentLines_BatchId_InvoiceNo",
                table: "ShipmentLines",
                columns: new[] { "BatchId", "InvoiceNo" });

            migrationBuilder.CreateIndex(
                name: "IX_ShipmentLines_CountedByUserId",
                table: "ShipmentLines",
                column: "CountedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ShipmentLines_InvoiceNo_CaseNo_PartNumber",
                table: "ShipmentLines",
                columns: new[] { "InvoiceNo", "CaseNo", "PartNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShipmentLines_PartNumber",
                table: "ShipmentLines",
                column: "PartNumber");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShipmentLines");

            migrationBuilder.DropTable(
                name: "ShipmentBatches");
        }
    }
}
