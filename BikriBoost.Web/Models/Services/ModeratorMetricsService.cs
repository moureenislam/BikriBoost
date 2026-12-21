using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 14 (second half) · Moderator Metrics.
///
/// One row per moderator per day (ModeratorMetric). Each counter is updated at the point in the
/// order lifecycle where it is actually known — see OrdersController for where each method is called:
///   - MessagesHandled: a chat message was turned into a saved draft.
///   - AvgResponseSeconds: a draft became a Pending order; the gap between the two timestamps is the
///     moderator's response time, rolled into a running average for that day.
///   - OrdersConfirmed: the order was confirmed.
///   - OrdersSettled: NOTE for the team — nothing in this repo currently marks an order Settled (the
///     same F9 gap documented in CommissionService). Once that code lands, call RecordOrderSettledAsync
///     right after it, the same way CommissionService.CreditForSettledOrderAsync should be called there.
/// </summary>
public class ModeratorMetricsService(AppDbContext db)
{
    public async Task RecordMessageHandledAsync(string userId, DateTime at)
    {
        var row = await GetOrCreateAsync(userId, DateOnly.FromDateTime(at));
        row.MessagesHandled++;
        await db.SaveChangesAsync();
    }

    public async Task RecordResponseAsync(string userId, DateTime at, TimeSpan responseTime)
    {
        var row = await GetOrCreateAsync(userId, DateOnly.FromDateTime(at));
        var sampleCount = Math.Max(row.MessagesHandled, 1);
        var priorTotal = (long)row.AvgResponseSeconds * Math.Max(sampleCount - 1, 0);
        var seconds = Math.Max(responseTime.TotalSeconds, 0);
        row.AvgResponseSeconds = (int)((priorTotal + (long)seconds) / sampleCount);
        await db.SaveChangesAsync();
    }

    public async Task RecordOrderConfirmedAsync(string userId, DateTime at)
    {
        var row = await GetOrCreateAsync(userId, DateOnly.FromDateTime(at));
        row.OrdersConfirmed++;
        await db.SaveChangesAsync();
    }

    public async Task RecordOrderSettledAsync(string userId, DateTime at)
    {
        var row = await GetOrCreateAsync(userId, DateOnly.FromDateTime(at));
        row.OrdersSettled++;
        await db.SaveChangesAsync();
    }

    public Task<List<ModeratorMetric>> ListAsync(DateOnly from, DateOnly to) =>
        db.ModeratorMetrics.Include(m => m.User)
            .Where(m => m.Date >= from && m.Date <= to)
            .OrderByDescending(m => m.Date).ThenBy(m => m.User!.FullName)
            .ToListAsync();

    private async Task<ModeratorMetric> GetOrCreateAsync(string userId, DateOnly date)
    {
        var row = await db.ModeratorMetrics.FirstOrDefaultAsync(m => m.UserId == userId && m.Date == date);
        if (row is not null) return row;
        row = new ModeratorMetric { UserId = userId, Date = date };
        db.ModeratorMetrics.Add(row);
        return row;
    }
}
