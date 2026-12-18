using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 16 · SKU Matrix &amp; Stock.</summary>
public class Feature16Tests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature16Tests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Creating_a_product_and_variant_logs_the_initial_stock()
    {
        var product = await _s.Products.CreateProductAsync("Blue denim jacket", null, "Jackets", 2500m);
        var variant = await _s.Products.CreateVariantAsync(product.Id, "jkt-blue-m", "M", "Blue", null,
            2500m, 1200m, initialStock: 15, safetyThreshold: 2, TestDb.Owner1);

        Assert.Equal("JKT-BLUE-M", variant.Sku); // normalised to upper-case
        Assert.Equal(15, variant.Stock);

        var history = await _s.Products.HistoryAsync(variant.Id);
        Assert.Single(history);
        Assert.Equal(StockEventType.Adjusted, history[0].Type);
        Assert.Equal(15, history[0].QuantityChange);
    }

    [Fact]
    public async Task A_duplicate_SKU_in_the_same_shop_is_refused()
    {
        var product = await _s.Products.CreateProductAsync("Another kurti", null, null, 1000m);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Products.CreateVariantAsync(product.Id, "kurti-red-s", null, null, null, 1000m, 500m, 1, 0, TestDb.Owner1));
        Assert.Contains("already used", e.Message);
    }

    [Fact]
    public async Task Stock_cannot_be_adjusted_below_zero()
    {
        var id = await _s.VariantId("ABAYA-BLK"); // stock 8
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Products.AdjustStockAsync(id, -20, "recount", TestDb.Owner1));
        Assert.Contains("below zero", e.Message);
    }

    [Fact]
    public async Task Stock_cannot_be_adjusted_below_what_is_reserved()
    {
        var order = await _s.NewOrderAsync(sku: "KURTI-RED-S", qty: 4); // stock 10
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1);       // reserves 4

        var id = await _s.VariantId("KURTI-RED-S");
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Products.AdjustStockAsync(id, -8, "recount", TestDb.Owner1)); // would leave 2, but 4 are reserved
        Assert.Contains("already reserved", e.Message);

        // Exactly down to the reserved amount is fine.
        await _s.Products.AdjustStockAsync(id, -6, "recount", TestDb.Owner1); // 10 -> 4
        Assert.Equal(4, (await _s.Db.ProductVariants.AsNoTracking().FirstAsync(v => v.Id == id)).Stock);
    }

    [Fact]
    public async Task Adjusting_stock_requires_a_reason()
    {
        var id = await _s.VariantId("ABAYA-BLK");
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Products.AdjustStockAsync(id, 5, "  ", TestDb.Owner1));
        Assert.Contains("Say why", e.Message);
    }

    [Fact]
    public async Task Locking_and_unlocking_a_variant_is_logged()
    {
        var id = await _s.VariantId("FROCK-KIDS");
        await _s.Products.SetLockAsync(id, true, "recounting", TestDb.Owner1);
        Assert.True((await _s.Db.ProductVariants.AsNoTracking().FirstAsync(v => v.Id == id)).IsLockedOut);

        await _s.Products.SetLockAsync(id, false, null, TestDb.Owner1);
        var variant = await _s.Db.ProductVariants.AsNoTracking().FirstAsync(v => v.Id == id);
        Assert.False(variant.IsLockedOut);

        var history = await _s.Products.HistoryAsync(id);
        Assert.Contains(history, h => h.Type == StockEventType.LockedOut);
        Assert.Contains(history, h => h.Type == StockEventType.Unlocked);
    }

    [Fact]
    public async Task Shop_two_cannot_see_shop_ones_products()
    {
        var mine = await _s.Products.ListAsync(null, null);
        Assert.All(mine, p => Assert.True(p.Variants.All(v => true))); // sanity: query succeeds
        Assert.DoesNotContain(mine, p => p.Name == "nonexistent-cross-shop-marker");

        _t.Merchant.MerchantId = TestDb.Shop2;
        using var otherDb = _t.NewContext();
        var otherProducts = new ProductService(otherDb);
        var theirs = await otherProducts.ListAsync(null, null);
        // Same seeded names exist per shop, but the row Ids differ — confirm isolation by Id, not just name.
        var mineIds = mine.Select(p => p.Id).ToHashSet();
        Assert.DoesNotContain(theirs, p => mineIds.Contains(p.Id));
    }
}
