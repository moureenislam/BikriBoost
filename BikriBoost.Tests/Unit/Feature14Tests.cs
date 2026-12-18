using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>
/// Feature 14 · Commission Engine. NOTE: Feature 9 (settlement) is not in this checkout yet, so
/// these tests set Order.Status = Settled directly, the way the real settlement code will once it's merged.
/// </summary>
public class Feature14Tests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature14Tests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    private async Task<Order> SettledOrderAsync(string moderatorId = TestDb.Moderator1)
    {
        var order = await _s.NewOrderAsync(userId: moderatorId);
        var tracked = await _s.Db.Orders.FirstAsync(o => o.Id == order.Id);
        tracked.Status = OrderStatus.Settled;
        await _s.Db.SaveChangesAsync();
        return tracked;
    }

    [Fact]
    public async Task Commission_can_only_be_credited_for_a_Settled_order()
    {
        var order = await _s.NewOrderAsync(userId: TestDb.Moderator1); // still Pending
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Commissions.CreditForSettledOrderAsync(order.Id));
        Assert.Contains("Settled order", e.Message);
    }

    [Fact]
    public async Task No_commission_is_credited_without_an_active_salary_structure()
    {
        var order = await SettledOrderAsync();
        await _s.Commissions.CreditForSettledOrderAsync(order.Id); // no salary structure set up for this moderator
        Assert.Empty(await _s.Db.CommissionEntries.ToListAsync());
    }

    [Fact]
    public async Task Commission_amount_is_the_order_total_times_the_commission_percent()
    {
        await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 20000m, 150m, 26, 10m, new DateOnly(2026, 1, 1));
        var order = await SettledOrderAsync();
        await _s.Commissions.CreditForSettledOrderAsync(order.Id);

        var entry = await _s.Db.CommissionEntries.AsNoTracking().SingleAsync(c => c.OrderId == order.Id);
        Assert.Equal(Math.Round(order.Total * 0.10m, 2), entry.Amount);
        Assert.Equal(CommissionStatus.Credited, entry.Status);
    }

    [Fact]
    public async Task Crediting_the_same_order_twice_does_not_duplicate_it()
    {
        await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 20000m, 150m, 26, 10m, new DateOnly(2026, 1, 1));
        var order = await SettledOrderAsync();
        await _s.Commissions.CreditForSettledOrderAsync(order.Id);
        await _s.Commissions.CreditForSettledOrderAsync(order.Id); // called twice, e.g. by a retried job

        Assert.Single(await _s.Db.CommissionEntries.Where(c => c.OrderId == order.Id).ToListAsync());
    }

    [Fact]
    public async Task No_moderator_attribution_means_nothing_is_credited()
    {
        var order = await SettledOrderAsync();
        var tracked = await _s.Db.Orders.FirstAsync(o => o.Id == order.Id);
        tracked.AttributedModeratorUserId = null;
        await _s.Db.SaveChangesAsync();

        await _s.Commissions.CreditForSettledOrderAsync(order.Id); // should not throw, just skip
        Assert.Empty(await _s.Db.CommissionEntries.ToListAsync());
    }

    [Fact]
    public async Task The_ledger_totals_credited_and_paid_per_moderator()
    {
        await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 20000m, 150m, 26, 10m, new DateOnly(2026, 1, 1));
        var order = await SettledOrderAsync();
        await _s.Commissions.CreditForSettledOrderAsync(order.Id);

        var ledger = await _s.Commissions.LedgerAsync();
        var row = ledger.Single(r => r.UserId == TestDb.Moderator1);
        Assert.True(row.Credited > 0);
        Assert.Equal(0m, row.Paid);
    }
}
