using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Services;
using HyundaiStock.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace HyundaiStock.Web.Controllers;

/// <summary>
/// جرد الشحنات: the accounts manager (or main admin) imports a shipment file; accounts and warehouse roles follow the count per shipment.
/// Prices are filtered in <see cref="ShipmentService"/>, not in the views.
/// </summary>
[Roles(AdminRole.MainAdmin, AdminRole.SuperAdmin, AdminRole.WarehouseManager, AdminRole.Accountant, AdminRole.AccountsManager)]
public sealed class ShipmentsController(ShipmentService svc) : DashboardController
{
    public async Task<IActionResult> Index(string? search, int page = 1) => View(await svc.ListAsync(new PageQuery(page, 10, search), Scope));

    public async Task<IActionResult> Report([FromQuery] ShipmentFilter f, int page = 1)
    {
        var (rows, summary) = await svc.ReportAsync(f, new PageQuery(page, 20), Scope);
        ViewBag.Filter = f;
        ViewBag.Summary = summary;
        ViewBag.Invoices = await svc.InvoiceNumbersAsync(Scope);
        return View(rows);
    }

    public async Task<IActionResult> Export([FromQuery] ShipmentFilter f) => Excel(await svc.ReportFileAsync(f, Scope));

    [HttpPost, Roles(AdminRole.MainAdmin, AdminRole.AccountsManager)]
    [RequestSizeLimit(25 * 1024 * 1024)]
    public async Task<IActionResult> Import(IFormFile? file)
    {
        if (file == null || file.Length == 0) return Done(OpResult.Fail("اختر ملف Excel"), "");
        await using var stream = file.OpenReadStream();
        return Done(await svc.ImportAsync(stream, file.FileName, file.Length, Scope), "تم استيراد الشحنة");
    }

    public async Task<IActionResult> Download(int id)
    {
        var f = await svc.FileAsync(id, Scope);
        if (f == null) return NotFoundPage();
        var ct = f.Value.path.EndsWith(".xls", StringComparison.OrdinalIgnoreCase) ? "application/vnd.ms-excel" : ExportFile.ContentType;
        return PhysicalFile(f.Value.path, ct, f.Value.name);
    }

    /// <summary>Sample workbook with the expected columns.</summary>
    public IActionResult Template() => File(ShipmentService.ImportTemplate(), ExportFile.ContentType, "shipment-import-template.xlsx");
}
