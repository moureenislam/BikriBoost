using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 15 · Roles &amp; Audit Log. Owner-only: browse the log and verify its hash chain.</summary>
[Authorize(Roles = Owner)]
public class AuditController(AuditService audit) : AppController
{
    public async Task<IActionResult> Index(string? entityType, DateTime? from, DateTime? to)
    {
        return View(new AuditIndexViewModel
        {
            EntityType = entityType, From = from, To = to,
            Events = await audit.ListAsync(entityType, null, from, to),
            UserNames = await audit.UserNamesAsync(),
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Verify()
    {
        var (intact, brokenAt) = await audit.VerifyChainAsync();
        TempData[intact ? "Success" : "Error"] = intact
            ? "Chain verified: every row matches its recorded hash. Nothing has been altered."
            : $"Chain broken at audit event #{brokenAt}. A row was changed, deleted, or inserted out of order.";
        return RedirectToAction(nameof(Index));
    }
}
