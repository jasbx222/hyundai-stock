using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Services;
using HyundaiStock.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace HyundaiStock.Web.Controllers;

/// <summary>
/// تحديثات التطبيق: the main admin publishes a new version of the field app by pasting the https link of the file.
/// The app shows «تنزيل النسخة الجديدة» to every phone with an older build.
/// </summary>
[Roles(AdminRole.MainAdmin)]
public sealed class AppReleasesController(AppReleaseService svc) : DashboardController
{
    public async Task<IActionResult> Index(string? search, int page = 1)
    {
        ViewBag.Current = await svc.CurrentAsync(Scope);
        ViewBag.Latest = await svc.LatestBuildsAsync(Scope);
        return View(await svc.ListAsync(new PageQuery(page, 10, search), Scope));
    }

    [HttpPost]
    public async Task<IActionResult> Publish(string? platform, string? versionName, int? buildNumber, string? downloadUrl, string? notes, bool isRequired, bool notify)
    {
        var input = new AppReleaseInput(platform, versionName, buildNumber, downloadUrl, notes, isRequired, notify);
        var r = await svc.PublishAsync(input, Scope, Request.Host.Value);
        if (!r.Ok) TempData["relForm"] = System.Text.Json.JsonSerializer.Serialize(input); // the form reopens with what was typed
        return Done(r, "تم نشر الإصدار. يظهر زر التحديث للموظفين عند فتح التطبيق");
    }

    [HttpPost]
    public async Task<IActionResult> Withdraw(int id, string? returnUrl) => Done(await svc.SetActiveAsync(id, false, Scope), "سُحب الإصدار، ما عاد يظهر للموظفين", returnUrl);

    [HttpPost]
    public async Task<IActionResult> Restore(int id, string? returnUrl) => Done(await svc.SetActiveAsync(id, true, Scope), "أُعيد عرض الإصدار للموظفين", returnUrl);
}
