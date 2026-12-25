using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 11 · Returns &amp; Quality Check. Owner and Warehouse Clerk handle the Opened → Received → Inspected → Closed flow.</summary>
[Authorize(Roles = $"{Owner},{WarehouseClerk}")]
public class ReturnsController(ReturnService returns) : AppController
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
            await AuditAsync(AuditAction.Create, nameof(ReturnCase), created.Id, new { orderId, type, reason });
        }, "Return case opened.");
        return ok ? RedirectToAction(nameof(Details), new { id = TempData["CaseId"] }) : RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Receive(int id)
    {
        if (await TryRunAsync(() => returns.ReceiveAsync(id), "Parcel marked Received."))
            await AuditAsync(AuditAction.Update, nameof(ReturnCase), id, new { status = "Received" });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Inspect(int id, QcGrade grade, string? notes, decimal logisticsLoss)
    {
        var ok = await TryRunAsync(() => returns.InspectAsync(id, grade, notes, logisticsLoss, UserId),
            $"Inspection recorded: {grade}.");
        if (ok)
            await AuditAsync(AuditAction.Update, nameof(ReturnCase), id, new { status = "Inspected", grade, notes, logisticsLoss });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Close(int id, int? exchangeOrderId)
    {
        await TryRunAsync(async () =>
        {
            var replacementId = await returns.CloseAsync(id, exchangeOrderId, UserId);
            await AuditAsync(AuditAction.Update, nameof(ReturnCase), id, new { status = "Closed", replacementOrderId = replacementId });
            if (replacementId is int rid) TempData["ReplacementId"] = rid;
        }, "Return case closed.");
        return RedirectToAction(nameof(Details), new { id });
    }
}
