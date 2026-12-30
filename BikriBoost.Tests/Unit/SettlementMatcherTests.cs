using System.Text;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 9 · COD Settlement Reconciliation. Cases ported from the old ModuleB tests.</summary>
public class SettlementMatcherTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public SettlementMatcherTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    private static MemoryStream Csv(string text) => new(Encoding.UTF8.GetBytes(text));

    private async Task<OrderStatus> StatusOf(int orderId)
    {
        using var fresh = _t.NewContext();
        return (await fresh.Orders.FirstAsync(o => o.Id == orderId)).Status;
    }

    [Fact]
    public async Task Each_problem_is_flagged_and_only_the_matched_order_is_settled()
    {
        // Each order: Tk 1,000 kurti + Tk 70 delivery = Tk 1,070 COD; agreed courier charge Tk 60.
        var o1 = await _s.DeliveredOrderAsync("SF-1");
        var o2 = await _s.DeliveredOrderAsync("SF-2");
        var o3 = await _s.DeliveredOrderAsync("SF-3");
        var o4 = await _s.DeliveredOrderAsync("SF-4");

        var batch = await _s.Settlements.ImportAsync(1, Csv(
            "consignment_id,collected_amount,charge,paid_amount\n" +
            "SF-1,1070,60,1010\n" +   // matched
            "SF-2,1070,60,910\n" +    // courier paid Tk 100 short
            "SF-3,1070,110,960\n" +   // charged Tk 50 more than agreed
            "SF-4,1000,60,940\n" +    // customer paid Tk 70 less than COD
            "SF-404,500,60,440\n"),   // no such parcel
            "sheet.csv", TestDb.Owner1);

        Assert.Equal(5, batch.TotalLines);
        Assert.Equal(1, batch.MatchedLines);
        var types = await _s.Db.Discrepancies.Where(d => d.SettlementBatchId == batch.Id)
            .OrderBy(d => d.SettlementLineId).Select(d => d.Type).ToListAsync();
        Assert.Equal([DiscrepancyType.ShortPayment, DiscrepancyType.FeeMismatch, DiscrepancyType.ShortCollected, DiscrepancyType.UnknownConsignment], types);

        Assert.Equal(OrderStatus.Settled, await StatusOf(o1.Id));   // only matched money counts
        Assert.Equal(OrderStatus.Delivered, await StatusOf(o2.Id));
        Assert.Equal(OrderStatus.Delivered, await StatusOf(o3.Id));
        Assert.Equal(OrderStatus.Delivered, await StatusOf(o4.Id));
    }

    [Fact]
    public async Task Boundary_the_charge_may_be_up_to_Tk_1_above_the_agreed_charge()
    {
        var within = await _s.DeliveredOrderAsync("SF-10");
        var over = await _s.DeliveredOrderAsync("SF-11");

        await _s.Settlements.ImportAsync(1, Csv(
            "consignment_id,collected_amount,charge,paid_amount\n" +
            "SF-10,1070,61,1009\n" +         // exactly Tk 1 above: allowed
            "SF-11,1070,61.01,1008.99\n"),    // 1 poisha more: flagged
            "sheet.csv", TestDb.Owner1);

        Assert.Equal(OrderStatus.Settled, await StatusOf(within.Id));
        Assert.Equal(OrderStatus.Delivered, await StatusOf(over.Id));
    }

    [Fact]
    public async Task A_parcel_cannot_be_settled_twice()
    {
        await _s.DeliveredOrderAsync("SF-20");
        const string sheet = "consignment_id,collected_amount,charge,paid_amount\nSF-20,1070,60,1010\n";
        await _s.Settlements.ImportAsync(1, Csv(sheet), "first.csv", TestDb.Owner1);

        var again = await _s.Settlements.ImportAsync(1, Csv(sheet), "again.csv", TestDb.Owner1);

        Assert.Equal(0, again.MatchedLines);
        Assert.Equal(DiscrepancyType.AlreadySettled,
            (await _s.Db.Discrepancies.FirstAsync(d => d.SettlementBatchId == again.Id)).Type);
    }

    [Fact]
    public async Task Boundary_collecting_even_one_poisha_too_much_is_flagged()
    {
        var order = await _s.DeliveredOrderAsync("SF-40");
        // The payout still equals collected minus charge, so only the over-collection is wrong.
        var batch = await _s.Settlements.ImportAsync(1, Csv(
            "consignment_id,collected_amount,charge,paid_amount\nSF-40,1070.01,60,1010.01\n"), "over.csv", TestDb.Owner1);

        Assert.Equal(0, batch.MatchedLines);
        var problem = await _s.Db.Discrepancies.SingleAsync(d => d.SettlementBatchId == batch.Id);
        Assert.Equal(DiscrepancyType.OverCollected, problem.Type);
        Assert.Equal(1070m, problem.ExpectedAmount);
        Assert.Equal(1070.01m, problem.ActualAmount);
        Assert.Equal(OrderStatus.Delivered, await StatusOf(order.Id));
    }

    [Fact]
    public async Task A_line_for_another_courier_is_unknown()
    {
        await _s.DeliveredOrderAsync("SF-30", courierId: 1);
        var batch = await _s.Settlements.ImportAsync(2, Csv("consignment_id,collected_amount,charge,paid_amount\nSF-30,1070,60,1010\n"),
            "redx.csv", TestDb.Owner1);
        Assert.Equal(0, batch.MatchedLines);
    }

    [Theory]
    [InlineData("id,amount\n1,2\n", "missing column")]
    [InlineData("consignment_id,collected_amount,charge,paid_amount\nSF-1,abc,60,10\n", "must be a number")]
    [InlineData("consignment_id,collected_amount,charge,paid_amount\nSF-1,-5,60,10\n", "must be a number of 0 or more")]
    [InlineData("consignment_id,collected_amount,charge,paid_amount\n", "no payment lines")]
    public void Bad_sheets_are_rejected_with_a_reason(string csv, string expected)
    {
        var e = Assert.Throws<RuleViolationException>(() => SettlementMatcher.ReadSheet(Csv(csv)));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void Column_names_are_matched_ignoring_case_and_spaces()
    {
        var rows = SettlementMatcher.ReadSheet(Csv(" Consignment_ID , Collected_Amount,CHARGE,paid_amount\nSF-1,1070,60,1010\n\n"));
        Assert.Equal(new SettlementMatcher.SheetRow("SF-1", 1070m, 60m, 1010m), Assert.Single(rows));
    }

    [Fact]
    public async Task Settling_an_order_credits_its_moderator_commission_once()
    {
        // Feature 14: the order was created by Owner1, who earns 2% commission.
        _s.Db.SalaryStructures.Add(new SalaryStructure
        {
            MerchantId = TestDb.Shop1, UserId = TestDb.Owner1, MonthlyBasePay = 15000m,
            CommissionPercent = 2m, EffectiveFrom = new DateOnly(2026, 1, 1),
        });
        await _s.Db.SaveChangesAsync();
        var order = await _s.DeliveredOrderAsync("SF-50");

        var sheet = await _s.Settlements.ExpectedSheetCsvAsync(1);
        await _s.Settlements.ImportAsync(1, Csv(sheet), "sheet.csv", TestDb.Owner1);

        var entry = Assert.Single(await _s.Db.CommissionEntries.Where(c => c.OrderId == order.Id).ToListAsync());
        Assert.Equal(Math.Round(order.Total * 0.02m, 2), entry.Amount);
        Assert.Equal(OrderStatus.Settled, await StatusOf(order.Id));
    }
}
