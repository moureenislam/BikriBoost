using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 7 · this shop's reports, a phone lookup, report and withdraw. Rules in FraudRegistryService.</summary>
[Authorize(Roles = Owner + "," + Moderator)]
public class FraudRegistryController(AppDbContext db, FraudRegistryService registry) : AppController
{
    public async Task<IActionResult> Index(string? phone)
    {
        var reports = await registry.MyReportsAsync();
        var orderIds = reports.Select(r => r.OrderId).ToList();
        var orders = await db.Orders.Where(o => orderIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => (o.OrderNumber, o.ShippingPhone));

        var vm = new FraudRegistryViewModel
        {
            IsOwner = IsOwner,
            MyReports = reports.Select(r => (r,
                orders.TryGetValue(r.OrderId, out var o) ? o.OrderNumber : "?",
                orders.TryGetValue(r.OrderId, out var p) ? PhoneNumber.Mask(p.ShippingPhone) : "")).ToList(),
            LookupPhone = phone,
        };

        if (!string.IsNullOrWhiteSpace(phone))
        {
            var normalized = PhoneNumber.Normalize(phone);
            if (normalized is null) vm.LookupError = "That is not a valid Bangladeshi mobile number.";
            else vm.Lookup = await registry.LookupAsync(normalized);
        }
        return View(vm);
    }

    [HttpPost, Authorize(Roles = Owner), ValidateAntiForgeryToken]
    public async Task<IActionResult> Report(int orderId, FraudReason reason)
    {
        if (await TryRunAsync(() => registry.ReportAsync(orderId, reason),
            "Reported to the shared registry. Other shops will only see a count for this number."))
            await AuditAsync(AuditAction.Create, nameof(FraudReport), orderId, new { reason }); // Feature 15 audit log
        return RedirectToAction("Details", "Orders", new { id = orderId });
    }

    [HttpPost, Authorize(Roles = Owner), ValidateAntiForgeryToken]
    public async Task<IActionResult> Withdraw(int id)
    {
        if (await TryRunAsync(() => registry.WithdrawAsync(id), "Report withdrawn; it no longer counts."))
            await AuditAsync(AuditAction.Update, nameof(FraudReport), id, new { status = "Withdrawn" });
        return RedirectToAction(nameof(Index));
    }
}
