using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 11 · Returns &amp; Quality Check. Owner and Warehouse Clerk handle the Opened → Received → Inspected → Closed flow.</summary>
[Authorize(Roles = $"{Owner},{WarehouseClerk}")]
public class ReturnsController(ReturnService returns, AuditService audit) : AppController
{
    public async Task<IActionResult> Index(ReturnStatus? status) =>
        View(new ReturnListViewModel { Status = status, Cases = await returns.ListAsync(status) });

    public async Task<IActionResult> Details(int id)
    {
        var returnCase = await returns.GetAsync(id);
        if (returnCase is null) return NotFound();
        return View(returnCase);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Open(int orderId, ReturnType type, string reason)
    {
        var ok = await TryRunAsync(async () =>
        {
            var created = await returns.OpenAsync(orderId, type, reason, UserId);
            TempData["CaseId"] = created.Id;
        }, "Return case opened.");
        return ok ? RedirectToAction(nameof(Details), new { id = TempData["CaseId"] }) : RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Receive(int id)
    {
        await TryRunAsync(() => returns.ReceiveAsync(id), "Parcel marked Received.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Inspect(int id, QcGrade grade, string? notes, decimal logisticsLoss)
    {
        var ok = await TryRunAsync(() => returns.InspectAsync(id, grade, notes, logisticsLoss, UserId),
            $"Inspection recorded: {grade}.");
        if (ok)
            await audit.LogAsync(UserId, AuditAction.Update, nameof(ReturnCase), id.ToString(),
                new { grade, notes, logisticsLoss }, HttpContext.Connection.RemoteIpAddress?.ToString());
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Close(int id, int? exchangeOrderId)
    {
        await TryRunAsync(() => returns.CloseAsync(id, exchangeOrderId), "Return case closed.");
        return RedirectToAction(nameof(Details), new { id });
    }
}
