using System.Text;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 9 · upload a courier payment sheet and review what matched. Rules in SettlementMatcher.</summary>
[Authorize(Roles = Owner)]
public class SettlementsController(AppDbContext db, SettlementMatcher matcher) : AppController
{
    public const long MaxUploadBytes = 2 * 1024 * 1024;

    public async Task<IActionResult> Index() => View(new SettlementsIndexViewModel
    {
        Batches = await db.SettlementBatches.Include(b => b.Courier).OrderByDescending(b => b.CreatedAt).ToListAsync(),
        Couriers = new SelectList(await db.Couriers.Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync(), "Id", "Name"),
        MissingParcels = await matcher.MissingParcelsAsync(),
        IsOwner = IsOwner,
    });

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(MaxUploadBytes)]
    public async Task<IActionResult> Upload(int courierId, IFormFile? file)
    {
        if (file is null || file.Length == 0)
        {
            TempData["Error"] = "Choose the courier's CSV file.";
            return RedirectToAction(nameof(Index));
        }
        if (!file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            TempData["Error"] = "Upload a .csv file (export it from the courier's Excel sheet first).";
            return RedirectToAction(nameof(Index));
        }

        int? batchId = null;
        var ok = await TryRunAsync(async () =>
        {
            await using var stream = file.OpenReadStream();
            batchId = (await matcher.ImportAsync(courierId, stream, file.FileName, UserId)).Id;
        }, "Sheet reconciled. Matched delivered orders are now Settled.");
        if (ok && batchId is int uploaded)
            await AuditAsync(AuditAction.Create, nameof(SettlementBatch), uploaded, new { courierId, file = file.FileName }); // Feature 15

        return batchId is int id ? RedirectToAction(nameof(Review), new { id }) : RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Review(int id)
    {
        var batch = await db.SettlementBatches.Include(b => b.Courier)
            .Include(b => b.Lines).ThenInclude(l => l.Shipment!).ThenInclude(s => s.Order)
            .Include(b => b.Discrepancies)
            .FirstOrDefaultAsync(b => b.Id == id);
        if (batch is null) return NotFound();

        return View(new SettlementReviewViewModel
        {
            Batch = batch,
            Lines = batch.Lines.OrderBy(l => l.Id).Select(l => (l,
                batch.Discrepancies.FirstOrDefault(d => d.SettlementLineId == l.Id),
                l.Shipment?.Order?.OrderNumber, l.Shipment?.OrderId)).ToList(),
        });
    }

    /// <summary>Downloads what this courier should pay for each delivered, unsettled parcel.</summary>
    public async Task<IActionResult> ExpectedSheet(int courierId)
    {
        var csv = await matcher.ExpectedSheetCsvAsync(courierId);
        return File(Encoding.UTF8.GetBytes(csv), "text/csv", $"expected-settlement-courier{courierId}.csv");
    }
}
