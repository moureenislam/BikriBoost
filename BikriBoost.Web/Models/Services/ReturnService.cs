using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 11 · Returns &amp; Quality Check.
///
///   Opened ──► Received ──► Inspected ──► Closed
///
/// Stock is only ever restocked after a QC inspection grades the parcel Pass — never automatically
/// just because an order's status became Returned. This closes the gap OrderLifecycleService (5)
/// deliberately leaves open (see its MarkReturnedAsync comment: "stock comes back only after QC
/// inspection (Feature 11)").
///
/// An Exchange case gets its replacement order automatically when it is closed: a new Pending order
/// with the same customer, address and items, which then follows the normal order lifecycle (5).
/// </summary>
public class ReturnService(AppDbContext db, OrderService orders)
{
    public Task<List<ReturnCase>> ListAsync(ReturnStatus? status = null) =>
        db.ReturnCases.Include(r => r.Order).Include(r => r.Inspection)
            .Where(r => status == null || r.Status == status)
            .OrderByDescending(r => r.CreatedAt).ToListAsync();

    public Task<ReturnCase?> GetAsync(int id) =>
        db.ReturnCases
            .Include(r => r.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.ProductVariant)
            .Include(r => r.Inspection)
            .FirstOrDefaultAsync(r => r.Id == id);

    public async Task<ReturnCase> OpenAsync(int orderId, ReturnType type, string reason, string userId)
    {
        reason = (reason ?? "").Trim();
        if (reason == "") throw new RuleViolationException("Enter the reason for the return.");

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId)
            ?? throw new RuleViolationException("Order not found.");
        if (type == ReturnType.Return && order.Status != OrderStatus.Returned)
            throw new RuleViolationException("A return case can only be opened for an order already marked Returned.");
        if (type == ReturnType.Exchange && order.Status is not (OrderStatus.Returned or OrderStatus.Delivered))
            throw new RuleViolationException("An exchange can only be opened for a Delivered or Returned order.");
        if (await db.ReturnCases.AnyAsync(r => r.OrderId == orderId && r.Status != ReturnStatus.Closed))
            throw new RuleViolationException("There is already an open return case for this order.");

        var returnCase = new ReturnCase
        {
            OrderId = orderId, Type = type, Status = ReturnStatus.Opened, Reason = reason, OpenedByUserId = userId,
        };
        db.ReturnCases.Add(returnCase);
        await db.SaveChangesAsync();
        return returnCase;
    }

    public async Task ReceiveAsync(int returnCaseId)
    {
        var returnCase = await db.ReturnCases.FirstOrDefaultAsync(r => r.Id == returnCaseId)
            ?? throw new RuleViolationException("Return case not found.");
        if (returnCase.Status != ReturnStatus.Opened)
            throw new RuleViolationException("Only an Opened case can be marked Received.");

        returnCase.Status = ReturnStatus.Received;
        returnCase.ReceivedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    /// <summary>A Pass grade restocks every item on the order and writes a StockEvent per variant.</summary>
    public async Task InspectAsync(int returnCaseId, QcGrade grade, string? notes, decimal logisticsLoss, string userId)
    {
        if (logisticsLoss < 0) throw new RuleViolationException("Logistics loss cannot be negative.");
        var returnCase = await db.ReturnCases
            .Include(r => r.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.ProductVariant)
            .Include(r => r.Inspection)
            .FirstOrDefaultAsync(r => r.Id == returnCaseId)
            ?? throw new RuleViolationException("Return case not found.");
        if (returnCase.Status != ReturnStatus.Received)
            throw new RuleViolationException("The parcel must be marked Received before it can be inspected.");
        if (returnCase.Inspection is not null)
            throw new RuleViolationException("This return case has already been inspected.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var restocked = grade == QcGrade.Pass;
        if (restocked)
        {
            foreach (var item in returnCase.Order!.Items)
            {
                var v = item.ProductVariant!;
                v.Stock += item.Quantity;
                db.StockEvents.Add(new StockEvent
                {
                    ProductVariantId = v.Id, Type = StockEventType.Restocked, QuantityChange = item.Quantity,
                    StockAfter = v.Stock, OrderId = returnCase.OrderId, UserId = userId,
                    Note = $"Restocked after QC pass on return case #{returnCase.Id}.",
                });
                await StockLockout.ApplyAsync(db, v, userId, returnCase.OrderId); // Feature 16: unlock if back above the threshold
            }
        }

        db.QcInspections.Add(new QcInspection
        {
            ReturnCaseId = returnCase.Id, Grade = grade, Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            Restocked = restocked, InspectedByUserId = userId,
        });
        returnCase.Status = ReturnStatus.Inspected;
        returnCase.LogisticsLoss = logisticsLoss;
        returnCase.Order!.LogisticsLoss += logisticsLoss; // feeds the Realized ROI dashboard (22)
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>
    /// Closes an inspected case. For an Exchange, pass the replacement order's Id, or leave it null to
    /// have a new Pending replacement order created automatically from the original order.
    /// Returns the replacement order's Id for an exchange, otherwise null.
    /// </summary>
    public async Task<int?> CloseAsync(int returnCaseId, int? exchangeOrderId, string userId)
    {
        var returnCase = await db.ReturnCases
            .Include(r => r.Order).ThenInclude(o => o!.Items)
            .FirstOrDefaultAsync(r => r.Id == returnCaseId)
            ?? throw new RuleViolationException("Return case not found.");
        if (returnCase.Status != ReturnStatus.Inspected)
            throw new RuleViolationException("Only an Inspected case can be closed.");

        if (returnCase.Type == ReturnType.Exchange)
        {
            if (exchangeOrderId is int givenId)
            {
                if (givenId == returnCase.OrderId || !await db.Orders.AnyAsync(o => o.Id == givenId))
                    throw new RuleViolationException("That replacement order was not found.");
            }
            else
            {
                exchangeOrderId = await CreateReplacementOrderAsync(returnCase, userId);
            }
        }

        returnCase.Status = ReturnStatus.Closed;
        returnCase.ExchangeOrderId = returnCase.Type == ReturnType.Exchange ? exchangeOrderId : null;
        await db.SaveChangesAsync();
        return returnCase.ExchangeOrderId;
    }

    /// <summary>Copies the original order into a new Pending order. No commission is earned on a replacement.</summary>
    private async Task<int> CreateReplacementOrderAsync(ReturnCase returnCase, string userId)
    {
        var original = returnCase.Order!;
        var replacement = await orders.CreateAsync(new NewOrderInput
        {
            Name = original.ShippingName,
            Phone = original.ShippingPhone,
            Address = original.ShippingAddress,
            DistrictId = original.DistrictId,
            ThanaId = original.ThanaId,
            DeliveryCharge = original.DeliveryCharge,
            Items = original.Items.Select(i => new NewOrderLine { ProductVariantId = i.ProductVariantId, Quantity = i.Quantity }).ToList(),
        }, userId);

        replacement.AttributedModeratorUserId = null; // the sale was already counted on the original order
        await db.SaveChangesAsync();
        return replacement.Id;
    }
}
