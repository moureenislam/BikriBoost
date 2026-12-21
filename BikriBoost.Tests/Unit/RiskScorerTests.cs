using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 6 · Fake-Order Scoring (uses the Feature 7 registry for reports from other shops).</summary>
public class RiskScorerTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    private int _seeded;
    public RiskScorerTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    /// <summary>Another shop's refused order for this phone, reported to the registry.</summary>
    private async Task SeedReportAsync(int shop, string phone, OrderStatus status = OrderStatus.Returned, bool report = true)
    {
        using var db = _t.NewContext();
        var chattogram = await db.Districts.FirstAsync(d => d.NameEn == "Chattogram");
        var order = new Order
        {
            MerchantId = shop, OrderNumber = $"SEED-{++_seeded}", Status = status,
            Customer = new Customer { MerchantId = shop, Name = "X", Phone = phone },
            ShippingName = "X", ShippingPhone = phone, ShippingAddress = "Halishahar", DistrictId = chattogram.Id,
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        if (!report) return;
        db.FraudReports.Add(new FraudReport
        {
            MerchantId = shop, OrderId = order.Id, PhoneHmac = _s.Registry.Hash(phone),
            Reason = FraudReason.CodRefused, Status = FraudReportStatus.Active,
        });
        await db.SaveChangesAsync();
    }

    private async Task<RiskAssessment> RiskOf(Order o) => await _s.Db.RiskAssessments.FirstAsync(r => r.OrderId == o.Id);

    [Fact]
    public async Task Small_Dhaka_order_with_no_history_is_low_risk_and_unlocked()
    {
        var order = await _s.NewOrderAsync(district: "Dhaka");
        var risk = await RiskOf(order);
        Assert.Equal(0, risk.Score);
        Assert.Equal(RiskLevel.Low, risk.Level);
        Assert.False(order.IsLockedForAdvance);
        Assert.Equal(0, order.AdvanceRequired);
    }

    [Fact]
    public async Task Registry_matches_first_order_outside_Dhaka_and_high_value_add_up_to_High()
    {
        await SeedReportAsync(TestDb.Shop2, "01911000999");
        await SeedReportAsync(TestDb.Shop3, "01911000999");

        // 2 × Tk 3,200 saree + Tk 130 delivery = Tk 6,530
        var order = await _s.NewOrderAsync(phone: "01911000999", district: "Chattogram", sku: "SAREE-RED-SILK", qty: 2);
        var risk = await RiskOf(order);

        Assert.Equal(95, risk.Score); // 50 registry + 20 first/outside + 25 value
        Assert.Equal(RiskLevel.High, risk.Level);
        Assert.True(order.IsLockedForAdvance);
        Assert.Equal(130m, order.AdvanceRequired); // the delivery charge, at least Tk 100
    }

    [Fact]
    public async Task Boundary_a_score_of_exactly_60_is_High()
    {
        // Two earlier returned orders from this number at this shop: 2 × 30 = 60, nothing else.
        await SeedReportAsync(TestDb.Shop1, "01555000111", report: false);
        await SeedReportAsync(TestDb.Shop1, "01555000111", report: false);

        var order = await _s.NewOrderAsync(phone: "01555000111", district: "Dhaka");
        var risk = await RiskOf(order);

        Assert.Equal(60, risk.Score);
        Assert.Equal(RiskLevel.High, risk.Level);
        Assert.Equal(100m, order.AdvanceRequired); // Dhaka delivery is Tk 70, so the Tk 100 minimum applies
    }

    [Theory]
    [InlineData(29, RiskLevel.Low)]
    [InlineData(30, RiskLevel.Medium)]
    [InlineData(59, RiskLevel.Medium)]
    [InlineData(60, RiskLevel.High)]
    public void Level_limits(int score, RiskLevel expected) => Assert.Equal(expected, RiskScorer.LevelFor(score, 60));

    [Fact]
    public async Task Three_refusals_in_the_registry_disable_cash_on_delivery()
    {
        await SeedReportAsync(TestDb.Shop2, "01811000888");
        await SeedReportAsync(TestDb.Shop2, "01811000888");
        await SeedReportAsync(TestDb.Shop3, "01811000888");

        var order = await _s.NewOrderAsync(phone: "01811000888", district: "Dhaka");

        Assert.Equal(order.Total, order.AdvanceRequired); // full advance, no COD
        Assert.Contains(RiskScorer.ReadFactors(await RiskOf(order)), f => f.Reason.StartsWith("COD disabled"));
    }

    [Fact]
    public async Task Boundary_two_refusals_do_not_disable_cash_on_delivery()
    {
        await SeedReportAsync(TestDb.Shop2, "01811000777");
        await SeedReportAsync(TestDb.Shop3, "01811000777");

        var order = await _s.NewOrderAsync(phone: "01811000777", district: "Dhaka");

        Assert.Equal(RiskLevel.Medium, (await RiskOf(order)).Level); // 50 points
        Assert.Equal(0, order.AdvanceRequired);
    }

    [Fact]
    public async Task Locked_order_cannot_dispatch_until_the_owner_overrides_with_a_real_reason()
    {
        await SeedReportAsync(TestDb.Shop2, "01911000999");
        await SeedReportAsync(TestDb.Shop3, "01911000999");
        var order = await _s.NewOrderAsync(phone: "01911000999", district: "Chattogram", sku: "SAREE-RED-SILK", qty: 2);
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1);

        var blocked = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Lifecycle.DispatchAsync(order.Id, 1, "SF-1", 130m, TestDb.Owner1));
        Assert.Contains("advance", blocked.Message);

        await Assert.ThrowsAsync<RuleViolationException>(() => _s.Risk.OverrideAsync(order.Id, "ok", TestDb.Owner1)); // too short

        await _s.Risk.OverrideAsync(order.Id, "Known buyer from our Facebook group", TestDb.Owner1);
        await _s.Lifecycle.DispatchAsync(order.Id, 1, "SF-1", 130m, TestDb.Owner1);
        Assert.Equal(OrderStatus.Dispatched, (await _s.Db.Orders.AsNoTracking().FirstAsync(o => o.Id == order.Id)).Status);
    }

    [Fact]
    public async Task An_advance_demanded_by_the_risk_check_cannot_be_lowered_by_hand()
    {
        await SeedReportAsync(TestDb.Shop2, "01811000666");
        await SeedReportAsync(TestDb.Shop2, "01811000666");
        await SeedReportAsync(TestDb.Shop3, "01811000666");
        var order = await _s.NewOrderAsync(phone: "01811000666", district: "Dhaka"); // COD disabled: full Tk 1,070 due

        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Payments.RequestAdvanceAsync(order.Id, 100m));
        Assert.Contains("risk check requires", e.Message);

        await _s.Payments.RequestAdvanceAsync(order.Id, order.Total); // asking for the full amount is fine
    }
}
