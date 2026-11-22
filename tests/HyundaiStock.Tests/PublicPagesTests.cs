using System.Net;
using HyundaiStock.Domain;
using HyundaiStock.Infrastructure.Data;
using HyundaiStock.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyundaiStock.Tests;

/// <summary>The privacy policy and delete-account pages that the App Store and Google Play listings link to.</summary>
public sealed class PublicPagesTests
{
    private static string Token(string html) => WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

    [Fact]
    public async Task Privacy_and_delete_account_pages_open_without_sign_in()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var privacy = await client.GetAsync("/privacy");
        Assert.Equal(HttpStatusCode.OK, privacy.StatusCode);
        var html = await privacy.Content.ReadAsStringAsync();
        Assert.Contains("سياسة الخصوصية", html);
        Assert.Contains("/delete-account", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/delete-account")).StatusCode);
    }

    [Fact]
    public async Task Delete_account_form_needs_the_right_password_then_removes_the_login()
    {
        using var factory = new ApiFactory();
        var pw = new PasswordService();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AppUsers.Add(new AppUser { Name = "عداد", PhoneNumber = "07712345678", PasswordHash = pw.Hash("secret1"), IsActive = true });
            await db.SaveChangesAsync();
        }
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        async Task<string> Post(string password)
        {
            var form = await client.GetStringAsync("/delete-account");
            var r = await client.PostAsync("/delete-account", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["PhoneNumber"] = "07712345678", ["Password"] = password, ["__RequestVerificationToken"] = Token(form)
            }));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            return await r.Content.ReadAsStringAsync();
        }

        Assert.Contains("رقم الهاتف أو كلمة المرور غير صحيحة", await Post("wrong"));
        await using (var scope = factory.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppUsers.AnyAsync(x => x.PhoneNumber == "07712345678" && x.IsActive));

        Assert.Contains("تم حذف الحساب", await Post("secret1"));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var u = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppUsers.AsNoTracking().SingleAsync(x => x.Name == "عداد");
            Assert.False(u.IsActive);
            Assert.NotNull(u.DeletedAt);
            Assert.NotEqual("07712345678", u.PhoneNumber);
        }
    }
}
