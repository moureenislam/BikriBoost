using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 14 · Commission Engine.
///
/// A moderator earns commission only on an order that reaches Settled (real, collected money) —
/// never on a Pending, Cancelled or Returned one. <see cref="CreditForSettledOrderAsync"/> is the
/// single entry point for this: it must be called exactly once, right after an order's Status is
/// set to Settled.
///
/// NOTE for the team: in this checkout, nothing currently sets Order.Status to Settled — Feature 9
/// (courier settlement reconciliation) is listed as Done in the SRS but its service/controller are
/// not present in this repository yet. Once that code lands, add one line right after it marks an
/// order Settled:
///     await commissions.CreditForSettledOrderAsync(order.Id);
/// Until then this service is fully implemented and unit-tested (tests set Status = Settled by hand),
/// but it has no real caller in the running app.
/// </summary>
public class CommissionService(AppDbContext db)
{
    public async Task CreditForSettledOrderAsync(int orderId)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId)
            ?? throw new RuleViolationException("Order not found.");
        if (order.Status != OrderStatus.Settled)
            throw new RuleViolationException("Commission can only be credited for a Settled order.");
        if (order.AttributedModeratorUserId is not { } moderatorId) return; // no one to credit
        if (await db.CommissionEntries.AnyAsync(c => c.OrderId == orderId && c.UserId == moderatorId))
            return; // already credited (unique index would also refuse a duplicate insert)

        var salary = await db.SalaryStructures
            .Where(s => s.UserId == moderatorId && s.IsActive)
            .OrderByDescending(s => s.EffectiveFrom).FirstOrDefaultAsync();
        if (salary is null || salary.CommissionPercent <= 0) return; // no commission plan for this person

        db.CommissionEntries.Add(new CommissionEntry
        {
            UserId = moderatorId,
            OrderId = orderId,
            Amount = Math.Round(order.Total * salary.CommissionPercent / 100m, 2),
            Status = CommissionStatus.Credited,
        });
        await db.SaveChangesAsync();
    }

    public Task<List<CommissionEntry>> ListForUserAsync(string userId, DateOnly? from = null, DateOnly? to = null) =>
        db.CommissionEntries.Include(c => c.Order)
            .Where(c => c.UserId == userId)
            .Where(c => from == null || c.CreditedAt >= from.Value.ToDateTime(TimeOnly.MinValue))
            .Where(c => to == null || c.CreditedAt < to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue))
            .OrderByDescending(c => c.CreditedAt).ToListAsync();

    /// <summary>Owner's shop-wide ledger: every moderator's Credited vs Paid totals.</summary>
    public async Task<List<(string UserId, string Name, decimal Credited, decimal Paid)>> LedgerAsync()
    {
        var rows = await db.CommissionEntries.Include(c => c.User)
            .GroupBy(c => new { c.UserId, Name = c.User!.FullName })
            .Select(g => new
            {
                g.Key.UserId,
                g.Key.Name,
                Credited = g.Where(c => c.Status == CommissionStatus.Credited).Sum(c => c.Amount),
                Paid = g.Where(c => c.Status == CommissionStatus.Paid).Sum(c => c.Amount),
            }).ToListAsync();
        return rows.Select(r => (r.UserId, r.Name, r.Credited, r.Paid)).ToList();
    }
}
