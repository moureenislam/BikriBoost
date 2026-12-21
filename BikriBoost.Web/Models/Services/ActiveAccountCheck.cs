using System.Security.Claims;
using BikriBoost.Web.Models.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 15 · a switched-off account is signed out on its very next request, on every page
/// (orders, warehouse, marketing, home), even if its browser still holds a valid sign-in cookie.
/// Runs once per request, right after the sign-in cookie is read (see Program.cs).
/// </summary>
public static class ActiveAccountCheck
{
    public static IApplicationBuilder UseActiveAccountCheck(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            var isPageRequest = !Path.HasExtension(path); // skip css/js/images
            if (isPageRequest && context.User.Identity?.IsAuthenticated == true
                && !path.StartsWith("/Account", StringComparison.OrdinalIgnoreCase))
            {
                var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                var db = context.RequestServices.GetRequiredService<AppDbContext>();
                if (!await db.Users.AnyAsync(u => u.Id == userId && u.IsActive))
                {
                    await context.SignOutAsync(IdentityConstants.ApplicationScheme);
                    context.Response.Redirect("/Account/Login?switchedOff=true");
                    return;
                }
            }
            await next();
        });
}
