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

/// <summary>
/// Feature 2 (Capture → Draft → Create)
/// and Feature 5 (Confirm, Dispatch, Delivered, Returned, Cancel)
/// for orders. The rules live in the Model-layer services; this class only routes.
/// </summary>
public class OrdersController(
    AppDbContext db,
    OrderTextParser parser,
    OrderLifecycleService lifecycle,
    OrderService orders, 
    ModeratorMetricsService metrics,
    FraudRegistryService registry) : AppController
{
    public async Task<IActionResult> Index(OrderStatus? status)
    {
        var counts = await db.Orders.GroupBy(o => o.Status).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);
        var rows = await db.Orders
            .Where(o => status == null || o.Status == status)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new OrderRow(o.Id, o.OrderNumber, o.ShippingName, o.ShippingPhone, o.District!.NameEn,
                o.Total, o.Status, o.RiskAssessment == null ? null : o.RiskAssessment.Level, o.IsLockedForAdvance, o.CreatedAt))
            .Take(200).ToListAsync();
        return View(new OrderListViewModel { Status = status, Counts = counts, Orders = rows });
    }

    public async Task<IActionResult> Details(int id)
    {
        var order = await db.Orders
            .Include(o => o.Items).ThenInclude(i => i.ProductVariant!).ThenInclude(v => v.Product)
            .Include(o => o.District).Include(o => o.Thana)
            .Include(o => o.StatusHistory).ThenInclude(h => h.ChangedByUser)
            .Include(o => o.Shipment!).ThenInclude(s => s.Courier)
            .Include(o => o.PaymentClaims)
            .Include(o => o.RiskAssessment)
            .FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();
        await AuditAsync(AuditAction.Read, nameof(Order), order.Id, new { order.OrderNumber, viewed = "customer name, phone and address" });

        var vm = new OrderDetailsViewModel
        {
            Order = order,
            DistrictName = order.District!.NameEn,
            ThanaName = order.Thana?.NameEn,
            Items = order.Items.Select(i => (i, $"{i.ProductVariant!.Product!.Name} ({OrderTextParser.VariantLabel(i.ProductVariant)}) · {i.ProductVariant.Sku}")).ToList(),
            History = order.StatusHistory.OrderBy(h => h.ChangedAt).ThenBy(h => h.Id).ToList(),
            NextSteps = OrderLifecycleService.NextStepsFor(order.Status, IsOwner).ToList(),
            Couriers = new SelectList(await db.Couriers.Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync(), "Id", "Name"),
            CourierName = order.Shipment?.Courier?.Name,
            Payments = order.PaymentClaims.OrderByDescending(p => p.CreatedAt).ToList(),
            IsOwner = IsOwner,
            Risk = order.RiskAssessment,
            RiskFactors = order.RiskAssessment is null ? [] : RiskScorer.ReadFactors(order.RiskAssessment),
            FraudReport = await db.FraudReports.FirstOrDefaultAsync(r => r.MerchantId == order.MerchantId && r.OrderId == order.Id),
            Registry = await registry.LookupAsync(order.ShippingPhone, excludeMerchantId: order.MerchantId),
        };
        return View(vm);
    }

    // ── Feature 2 · paste a chat message → parsed draft → order ──────────────

    [HttpGet, Authorize(Roles = $"{Owner},{Moderator}")]
    public IActionResult Capture() => View();

    [HttpPost, Authorize(Roles = $"{Owner},{Moderator}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Capture(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            TempData["Error"] = "Paste the customer's message first.";
            return View();
        }

        var parsed = await parser.ParseAsync(rawText);
        var draft = await orders.SaveDraftAsync(rawText, parsed, UserId);
        await metrics.RecordMessageHandledAsync(UserId, draft.CreatedAt);

        var form = new NewOrderInput
        {
            DraftId = draft.Id,
            Name = parsed.Name,
            Phone = parsed.Phone,
            Address = parsed.Address,
            DistrictId = parsed.DistrictId,
            ThanaId = parsed.ThanaId,
            DeliveryCharge = OrderService.DefaultDeliveryCharge(parsed.DistrictName),
            Items = parsed.Items.Select(i => new NewOrderLine
            {
                ProductVariantId = i.VariantUnclear ? null : i.ProductVariantId, // unclear size: the moderator picks it
                Quantity = i.Quantity,
            }).ToList(),
        };
        var notes = parsed.Items.Where(i => i.VariantUnclear)
            .Select(i => $"\"{i.ProductName}\" × {i.Quantity}: the message does not say which size/colour. Pick it below.").ToList();
        if (parsed.DistrictName is not null) notes.Insert(0, $"District detected: {parsed.DistrictName}{(parsed.ThanaName is null ? "" : $", thana {parsed.ThanaName}")}.");

        return View("Draft", await BuildDraftAsync(rawText, form, parsed.Missing, notes, parsed.UnmatchedItemsText));
    }

    [HttpPost, Authorize(Roles = $"{Owner},{Moderator}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([Bind(Prefix = "Form")] NewOrderInput form, string rawText)
    {
        try
        {
            var order = await orders.CreateAsync(form, UserId);
            if (form.DraftId is int draftId)
            {
                var draftCreatedAt = await db.OrderDrafts.Where(d =>d.Id == draftId)
                  .Select(d =>
               (DateTime?)d.CreatedAt).FirstOrDefaultAsync();
                      if (draftCreatedAt is { } dcat) await metrics.RecordResponseAsync(UserId, order.CreatedAt, order.CreatedAt- dcat);
            }
            await AuditAsync(AuditAction.Create, nameof(Order), order.Id, new { order.OrderNumber, order.Total, status = "Pending" });
            TempData["Success"] = $"Order {order.OrderNumber} created (Pending).";
            return RedirectToAction(nameof(Details), new { id = order.Id });
        
        }
        catch (RuleViolationException e)
        {
            ModelState.AddModelError("", e.Message);
            return View("Draft", await BuildDraftAsync(rawText, form, [], [], null));
        }
    }

    private async Task<DraftViewModel> BuildDraftAsync(string rawText, NewOrderInput form, List<string> missing, List<string> notes, string? unmatched)
    {
        while (form.Items.Count < 4) form.Items.Add(new NewOrderLine { Quantity = 1 }); // spare rows to add items by hand

        var variants = await db.ProductVariants.Include(v => v.Product)
            .Where(v => v.Product!.IsActive).OrderBy(v => v.Product!.Name).ThenBy(v => v.Id).ToListAsync();
        var thanas = await db.Thanas.Include(t => t.District).OrderBy(t => t.NameEn).ToListAsync();

        return new DraftViewModel
        {
            RawText = rawText,
            Form = form,
            Missing = missing,
            DetectedNotes = notes,
            UnmatchedItemsText = unmatched,
            Districts = new SelectList(await db.Districts.OrderBy(d => d.NameEn).ToListAsync(), "Id", "NameEn"),
            Thanas = new SelectList(thanas.Select(t => new { t.Id, Name = $"{t.NameEn} ({t.District!.NameEn})" }), "Id", "Name"),
            Variants = variants.Select(v => new SelectListItem(
                $"{v.Product!.Name} {OrderTextParser.VariantLabel(v)} · {v.Sku} · Tk {v.Price:N0} · " +
                (v.IsLockedOut ? "OUT OF STOCK (locked)" : $"{v.Available} available"),
                v.Id.ToString())).ToList(),
        };
    }

    // ── Feature 5 · lifecycle moves ──────────────────────────────────────────

    [HttpPost, Authorize(Roles = $"{Owner},{Moderator}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(int id)
    {
        var ok = await TryRunAsync(() => lifecycle.ConfirmAsync(id, UserId), "Order confirmed and stock reserved.");
        if (ok)
        {
            await AuditAsync(AuditAction.Update, nameof(Order), id, new { status = "Confirmed" });
            var modId = await db.Orders.Where(o => o.Id == id).Select(o => o.AttributedModeratorUserId).FirstOrDefaultAsync();
            if (modId is not null) await metrics.RecordOrderConfirmedAsync(modId, DateTime.UtcNow);
        }
        return RedirectToAction(nameof(Details), new { id });
    }
    

    [HttpPost, Authorize(Roles = $"{Owner},{Moderator}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? note)
    {
        if (await TryRunAsync(() => lifecycle.CancelAsync(id, UserId, note), "Order cancelled; any reserved stock was released."))
            await AuditAsync(AuditAction.Update, nameof(Order), id, new { status = "Cancelled", note });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = $"{Owner},{Moderator},{WarehouseClerk}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Dispatch(int id, int courierId, string consignmentId, decimal deliveryCharge)
    {
        if (await TryRunAsync(() => lifecycle.DispatchAsync(id, courierId, consignmentId, deliveryCharge, UserId),
            "Order dispatched; stock left the warehouse."))
            await AuditAsync(AuditAction.Update, nameof(Order), id, new { status = "Dispatched", courierId, consignmentId, deliveryCharge });
        return RedirectToAction(nameof(Details), new { id });
    }

    // Owner-only is a business rule, so the service enforces it; the role check here is a second guard.
    [HttpPost, Authorize(Roles = $"{Owner},{Moderator},{WarehouseClerk}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkDelivered(int id)
    {
        if (await TryRunAsync(() => lifecycle.MarkDeliveredAsync(id, UserId, IsOwner), "Order marked Delivered."))
            await AuditAsync(AuditAction.Update, nameof(Order), id, new { status = "Delivered" });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = $"{Owner},{Moderator},{WarehouseClerk}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkReturned(int id, string? note)
    {
        if (await TryRunAsync(() => lifecycle.MarkReturnedAsync(id, UserId, IsOwner, note), "Order marked Returned."))
            await AuditAsync(AuditAction.Update, nameof(Order), id, new { status = "Returned", note });
        return RedirectToAction(nameof(Details), new { id });
    }
}
