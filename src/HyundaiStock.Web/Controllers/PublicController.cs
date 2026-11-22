using HyundaiStock.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HyundaiStock.Web.Controllers;

public sealed class DeleteAccountVm { public string? PhoneNumber { get; set; } public string? Password { get; set; } }

/// <summary>
/// Public pages the App Store and Google Play listings link to: the privacy policy and the web form to delete a mobile account.
/// No sign-in. The app shows the same privacy text (PrivacyScreen).
/// </summary>
[AllowAnonymous]
[AutoValidateAntiforgeryToken]
public sealed class PublicController(MobileService mobile) : Controller
{
    [HttpGet("/privacy")]
    public IActionResult Privacy() => View();

    [HttpGet("/delete-account")]
    public IActionResult DeleteAccount() => View(new DeleteAccountVm());

    /// <summary>Same effect as «حذف الحساب» in the app. One message for a wrong phone or password, so the form never tells which numbers exist.</summary>
    [HttpPost("/delete-account")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> DeleteAccount(DeleteAccountVm vm)
    {
        var u = await mobile.LoginAsync(vm.PhoneNumber, vm.Password);
        if (u == null || u.IsGuest)
        {
            ModelState.AddModelError("", "رقم الهاتف أو كلمة المرور غير صحيحة");
            return View(new DeleteAccountVm { PhoneNumber = vm.PhoneNumber });
        }
        var r = await mobile.DeleteAccountAsync(u.Id, vm.Password);
        if (r.Error != null)
        {
            ModelState.AddModelError("", r.Error);
            return View(new DeleteAccountVm { PhoneNumber = vm.PhoneNumber });
        }
        ViewData["Deleted"] = true;
        return View(new DeleteAccountVm());
    }
}
