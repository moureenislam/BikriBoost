using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 16 · automatic safety-stock lockout (StockLockout).</summary>
public class Feature16LockoutTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature16LockoutTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    private Task<ProductVariant> Variant(string sku) =>
        _s.Db.ProductVariants.AsNoTracking().FirstAsync(v => v.Sku == sku);

    [Fact]
    public async Task Reserving_the_last_units_locks_the_variant_and_logs_it()
    {
        var order = await _s.NewOrderAsync(sku: "KURTI-RED-M", qty: 2); // stock 2, threshold 0
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1);

        var v = await Variant("KURTI-RED-M");
        Assert.Equal(0, v.Available);
        Assert.True(v.IsLockedOut);
        var history = await _s.Products.HistoryAsync(v.Id);
        Assert.Contains(history, h => h.Type == StockEventType.LockedOut && h.Note!.StartsWith(StockLockout.AutoPrefix));
    }

    [Fact]
    public async Task A_locked_out_variant_cannot_be_ordered_or_confirmed()
    {
        var pending = await _s.NewOrderAsync(sku: "KURTI-RED-M", qty: 1, phone: "01712000201"); // created while still open
        var first = await _s.NewOrderAsync(sku: "KURTI-RED-M", qty: 2, phone: "01712000202");
        await _s.Lifecycle.ConfirmAsync(first.Id, TestDb.Owner1); // locks KURTI-RED-M

        var confirm = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Lifecycle.ConfirmAsync(pending.Id, TestDb.Owner1));
        Assert.Contains("locked out", confirm.Message);

        var create = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.NewOrderAsync(sku: "KURTI-RED-M", qty: 1, phone: "01712000203"));
        Assert.Contains("out of stock", create.Message);
    }

    [Fact]
    public async Task Cancelling_frees_the_units_and_unlocks_automatically()
    {
        var order = await _s.NewOrderAsync(sku: "KURTI-RED-M", qty: 2);
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1);
        await _s.Lifecycle.CancelAsync(order.Id, TestDb.Owner1, "customer changed mind");

        var v = await Variant("KURTI-RED-M");
        Assert.Equal(2, v.Available);
        Assert.False(v.IsLockedOut);
        Assert.Contains(await _s.Products.HistoryAsync(v.Id), h => h.Type == StockEventType.Unlocked);
    }

    [Fact]
    public async Task A_safety_threshold_locks_before_zero()
    {
        var id = await _s.VariantId("KURTI-RED-L"); // stock 5
        await _s.Products.UpdateVariantAsync(id, 1000m, 500m, safetyThreshold: 3, TestDb.Owner1);
        Assert.False((await Variant("KURTI-RED-L")).IsLockedOut);

        var order = await _s.NewOrderAsync(sku: "KURTI-RED-L", qty: 2);
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1); // available 3 = threshold

        Assert.True((await Variant("KURTI-RED-L")).IsLockedOut);
    }

    [Fact]
    public async Task Restocking_by_hand_unlocks_an_automatic_lock()
    {
        var id = await _s.VariantId("KURTI-RED-M");
        await _s.Products.AdjustStockAsync(id, -2, "stock count found none", TestDb.Owner1); // 0 left → locks
        Assert.True((await Variant("KURTI-RED-M")).IsLockedOut);

        await _s.Products.AdjustStockAsync(id, 4, "new batch", TestDb.Owner1);
        var v = await Variant("KURTI-RED-M");
        Assert.Equal(4, v.Stock);
        Assert.False(v.IsLockedOut);
    }

    [Fact]
    public async Task A_manual_lock_is_not_lifted_by_restocking_and_cannot_be_lifted_while_at_the_threshold()
    {
        var id = await _s.VariantId("FROCK-KIDS"); // stock 6
        await _s.Products.SetLockAsync(id, true, "recounting", TestDb.Owner1);
        await _s.Products.AdjustStockAsync(id, 2, "found two more", TestDb.Owner1);
        Assert.True((await Variant("FROCK-KIDS")).IsLockedOut); // manual lock stays

        var m = await _s.VariantId("KURTI-RED-M");
        await _s.Products.AdjustStockAsync(m, -2, "none left", TestDb.Owner1); // automatic lock at 0
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Products.SetLockAsync(m, false, null, TestDb.Owner1));
        Assert.Contains("Cannot unlock", e.Message);
    }

    [Fact]
    public async Task A_QC_pass_restock_unlocks_the_variant()
    {
        var order = await _s.NewOrderAsync(sku: "KURTI-RED-M", qty: 2);
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1); // locked
        await _s.Lifecycle.DispatchAsync(order.Id, (await _s.Db.Couriers.FirstAsync()).Id, "CN-LK-1", 70m, TestDb.Owner1);
        await _s.Lifecycle.MarkReturnedAsync(order.Id, TestDb.Owner1, isOwner: true, "refused");
        Assert.True((await Variant("KURTI-RED-M")).IsLockedOut);

        var returnCase = await _s.Returns.OpenAsync(order.Id, ReturnType.Return, "refused", TestDb.Owner1);
        await _s.Returns.ReceiveAsync(returnCase.Id);
        await _s.Returns.InspectAsync(returnCase.Id, QcGrade.Pass, null, 0, TestDb.Owner1);

        var v = await Variant("KURTI-RED-M");
        Assert.Equal(2, v.Stock);
        Assert.False(v.IsLockedOut);
    }
}
