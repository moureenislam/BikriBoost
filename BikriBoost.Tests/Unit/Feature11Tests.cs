using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 11 · Returns &amp; Quality Check.</summary>
public class Feature11Tests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature11Tests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    private async Task<Order> ReturnedOrderAsync(string sku = "KURTI-RED-S", int qty = 2)
    {
        var order = await _s.NewOrderAsync(sku: sku, qty: qty);
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1);
        await _s.Lifecycle.DispatchAsync(order.Id, (await _s.Db.Couriers.FirstAsync()).Id, "CN-1", 100m, TestDb.Owner1);
        await _s.Lifecycle.MarkDeliveredAsync(order.Id, TestDb.Owner1, isOwner: true);
        await _s.Lifecycle.MarkReturnedAsync(order.Id, TestDb.Owner1, isOwner: true, "customer refused");
        return order;
    }

    [Fact]
    public async Task A_return_case_can_only_be_opened_for_a_Returned_order()
    {
        var order = await _s.NewOrderAsync(); // still Pending
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Returns.OpenAsync(order.Id, ReturnType.Return, "wrong size", TestDb.Owner1));
        Assert.Contains("already marked Returned", e.Message);
    }

    [Fact]
    public async Task Opening_a_second_case_while_one_is_already_open_is_refused()
    {
        var order = await ReturnedOrderAsync();
        await _s.Returns.OpenAsync(order.Id, ReturnType.Return, "wrong size", TestDb.Owner1);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Returns.OpenAsync(order.Id, ReturnType.Return, "wrong size again", TestDb.Owner1));
        Assert.Contains("already an open return case", e.Message);
    }

    [Fact]
    public async Task Inspecting_before_Received_is_refused()
    {
        var order = await ReturnedOrderAsync();
        var returnCase = await _s.Returns.OpenAsync(order.Id, ReturnType.Return, "damaged box", TestDb.Owner1);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Returns.InspectAsync(returnCase.Id, QcGrade.Pass, null, 0, TestDb.Owner1));
        Assert.Contains("must be marked Received", e.Message);
    }

    [Fact]
    public async Task A_Pass_grade_restocks_the_items_and_a_failing_grade_does_not()
    {
        var order = await ReturnedOrderAsync(sku: "KURTI-RED-S", qty: 2); // started at stock 10
        var stockBefore = (await _s.Db.ProductVariants.AsNoTracking().FirstAsync(v => v.Sku == "KURTI-RED-S")).Stock;

        var returnCase = await _s.Returns.OpenAsync(order.Id, ReturnType.Return, "wrong size", TestDb.Owner1);
        await _s.Returns.ReceiveAsync(returnCase.Id);
        await _s.Returns.InspectAsync(returnCase.Id, QcGrade.Pass, "looks new", 50m, TestDb.Owner1);

        var variant = await _s.Db.ProductVariants.AsNoTracking().FirstAsync(v => v.Sku == "KURTI-RED-S");
        Assert.Equal(stockBefore + 2, variant.Stock);
        var orderAfter = await _s.Db.Orders.AsNoTracking().FirstAsync(o => o.Id == order.Id);
        Assert.Equal(50m, orderAfter.LogisticsLoss);

        var history = await _s.Db.StockEvents.Where(e => e.ProductVariantId == variant.Id).ToListAsync();
        Assert.Contains(history, h => h.Type == StockEventType.Restocked && h.QuantityChange == 2);
    }

    [Fact]
    public async Task A_Damaged_grade_does_not_restock()
    {
        var order = await ReturnedOrderAsync(sku: "ABAYA-BLK", qty: 1); // stock 8
        var returnCase = await _s.Returns.OpenAsync(order.Id, ReturnType.Return, "torn seam", TestDb.Owner1);
        await _s.Returns.ReceiveAsync(returnCase.Id);
        await _s.Returns.InspectAsync(returnCase.Id, QcGrade.Damaged, "seam torn", 0, TestDb.Owner1);

        Assert.Equal(7, (await _s.Db.ProductVariants.AsNoTracking().FirstAsync(v => v.Sku == "ABAYA-BLK")).Stock);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Returns.InspectAsync(returnCase.Id, QcGrade.Pass, null, 0, TestDb.Owner1));
        Assert.Contains("must be marked Received", e.Message);
    }

    [Fact]
    public async Task Closing_before_inspection_is_refused_and_an_exchange_can_link_an_existing_replacement()
    {
        var order = await ReturnedOrderAsync();
        var returnCase = await _s.Returns.OpenAsync(order.Id, ReturnType.Exchange, "wrong colour", TestDb.Owner1);

        var e1 = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Returns.CloseAsync(returnCase.Id, null, TestDb.Owner1));
        Assert.Contains("Inspected case can be closed", e1.Message);

        await _s.Returns.ReceiveAsync(returnCase.Id);
        await _s.Returns.InspectAsync(returnCase.Id, QcGrade.Pass, null, 0, TestDb.Owner1);

        var e2 = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Returns.CloseAsync(returnCase.Id, 99999, TestDb.Owner1));
        Assert.Contains("replacement order was not found", e2.Message);

        var replacement = await _s.NewOrderAsync();
        var linked = await _s.Returns.CloseAsync(returnCase.Id, replacement.Id, TestDb.Owner1);
        Assert.Equal(replacement.Id, linked);
        Assert.Equal(ReturnStatus.Closed, (await _s.Db.ReturnCases.AsNoTracking().FirstAsync(r => r.Id == returnCase.Id)).Status);
    }
}
