using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 6 · the risk queue and the owner's written override. Scoring itself is in RiskScorer.</summary>
[Authorize(Roles = Owner + "," + Moderator)]
public class RiskController(AppDbContext db, RiskScorer risk) : AppController
{
    public async Task<IActionResult> Queue()
    {
        var assessments = await db.RiskAssessments.Include(r => r.Order)
            .Where(r => r.Level != RiskLevel.Low
                && (r.Order!.Status == OrderStatus.Pending || r.Order.Status == OrderStatus.Confirmed))
            .OrderByDescending(r => r.Score).ToListAsync();

        var rows = assessments.Select(r => new RiskQueueRow(r.OrderId, r.Order!.OrderNumber, r.Order.ShippingName,
            r.Order.Total, r.Score, r.Level, RiskScorer.ReadFactors(r), r.Order.IsLockedForAdvance, r.Order.AdvanceDue,
            r.OverrideReason, r.Order.Status)).ToList();
        return View(new RiskQueueViewModel { Rows = rows });
    }

    [HttpPost, Authorize(Roles = Owner), ValidateAntiForgeryToken]
    public async Task<IActionResult> Override(int orderId, string reason, string? returnTo)
    {
        if (await TryRunAsync(() => risk.OverrideAsync(orderId, reason, UserId), "Risk lock overridden; the reason is saved on the order."))
            await AuditAsync(AuditAction.Update, nameof(RiskAssessment), orderId, new { overrideReason = reason }); // Feature 15 audit log
        return returnTo == "details"
            ? RedirectToAction("Details", "Orders", new { id = orderId })
            : RedirectToAction(nameof(Queue));
    }
}
