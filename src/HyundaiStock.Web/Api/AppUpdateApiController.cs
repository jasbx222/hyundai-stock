using HyundaiStock.Infrastructure.Common;
using HyundaiStock.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HyundaiStock.Web.Api;

/// <summary>
/// Update check for the field app. Anonymous on purpose: the app asks before login, so a forced update also stops an old build on the login screen.
/// It carries no user data, only the public link to the new version.
/// </summary>
[ApiController]
[Route("api/v1/app")]
[Produces("application/json")]
[AllowAnonymous]
[EnableRateLimiting("update")]
public sealed class AppUpdateApiController(AppReleaseService svc) : ControllerBase
{
    /// <summary>
    /// هل يوجد إصدار أحدث من التطبيق؟ platform = android | ios، وbuild = رقم البناء الحالي (الرقم بعد + بإصدار التطبيق).
    /// يرجع available وrequired (تحديث إجباري) وversionName وbuildNumber وnotes وdownloadUrl.
    /// </summary>
    [HttpGet("update")]
    [ProducesResponseType(typeof(ApiResponse), 200)]
    [ProducesResponseType(typeof(ApiResponse), 400)]
    public async Task<IActionResult> Update([FromQuery] string? platform, [FromQuery] int build, CancellationToken ct)
    {
        if (AppReleaseService.NormalizePlatform(platform) == null) return BadRequest(ApiResponse.Fail("platform يجب أن يكون android أو ios"));
        if (build < 0) return BadRequest(ApiResponse.Fail("build غير صحيح"));
        return Ok(ApiResponse.Ok(await svc.CheckAsync(platform, build, ct)));
    }
}
