using HyundaiStock.Infrastructure.Services;

namespace HyundaiStock.Web.Api;

/// <summary>
/// Refuses the mobile API with 426 while a forced release is waiting for the caller's build. The message carries the download link in plain text,
/// because builds from before the update check show the server message as is and have no update button. <c>api/v1/app/*</c> stays open so a
/// new build can still ask what to install.
/// </summary>
public sealed class AppUpdateGate(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, AppReleaseService releases)
    {
        var path = ctx.Request.Path;
        if (path.StartsWithSegments("/api/v1") && !path.StartsWithSegments("/api/v1/app"))
        {
            var block = await releases.BlockingAsync(ctx.Request.Headers["X-App-Platform"], ctx.Request.Headers["X-App-Build"], ctx.RequestAborted);
            if (block != null)
            {
                ctx.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                var version = string.IsNullOrEmpty(block.VersionName) ? "" : $" {block.VersionName}";
                await ctx.Response.WriteAsJsonAsync(ApiResponse.Fail($"هذه النسخة قديمة. لازم تحدّث التطبيق قبل ما تكمل.\nافتح المتصفح واكتب: {ctx.Request.Host}/app\nواضغط «تنزيل النسخة{version}» وثبّتها.", data: block));
                return;
            }
        }
        await next(ctx);
    }
}
