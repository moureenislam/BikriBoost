using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 16 · SKU Matrix &amp; Stock.
///
/// A Product is the thing a shop sells ("Red cotton kurti"); a ProductVariant is one sellable
/// size/colour combination with its own SKU, price and stock count. Every change to a variant's
/// physical stock is written as a StockEvent, so the Owner can always see why a number changed.
///
/// Rules enforced here:
/// - A SKU is unique within the shop (also enforced by a unique database index as a last line of defence).
/// - Stock can never be adjusted below what is already Reserved for confirmed orders, and never below zero.
/// - Every stock change is logged as a StockEvent in the same transaction as the number itself.
/// - A variant locks out of new orders automatically when Available (Stock − Reserved) reaches its
///   SafetyThreshold, and unlocks automatically when it rises above it again (see StockLockout).
///   Order creation and confirmation refuse a locked-out variant.
/// - Staff can also lock a variant by hand (e.g. while a recount is in progress). A manual lock stays
///   until a person lifts it, and a variant cannot be unlocked by hand while it is still at or below its threshold.
/// </summary>
public class ProductService(AppDbContext db)
{
    public Task<List<Product>> ListAsync(string? search, string? category) =>
        db.Products
            .Include(p => p.Variants)
            .Where(p => search == null || p.Name.Contains(search) || p.Variants.Any(v => v.Sku.Contains(search)))
            .Where(p => category == null || p.Category == category)
            .OrderBy(p => p.Name)
            .ToListAsync();

    public Task<Product?> GetAsync(int productId) =>
        db.Products.Include(p => p.Variants).FirstOrDefaultAsync(p => p.Id == productId);

    public Task<ProductVariant?> GetVariantAsync(int variantId) =>
        db.ProductVariants.Include(v => v.Product).FirstOrDefaultAsync(v => v.Id == variantId);

    public Task<List<StockEvent>> HistoryAsync(int variantId, int take = 50) =>
        db.StockEvents.Where(e => e.ProductVariantId == variantId)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Take(take).ToListAsync();

    public async Task<Product> CreateProductAsync(string name, string? description, string? category, decimal basePrice)
    {
        name = (name ?? "").Trim();
        if (name == "") throw new RuleViolationException("Enter a product name.");
        if (basePrice < 0) throw new RuleViolationException("The base price cannot be negative.");

        var product = new Product
        {
            Name = name,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            BasePrice = basePrice,
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product;
    }

    public async Task<ProductVariant> CreateVariantAsync(int productId, string sku, string? size, string? color,
        string? material, decimal price, decimal costPrice, int initialStock, int safetyThreshold, string userId)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId)
            ?? throw new RuleViolationException("Product not found.");

        sku = (sku ?? "").Trim().ToUpperInvariant();
        if (sku == "") throw new RuleViolationException("Enter a SKU for this variant.");
        if (price < 0 || costPrice < 0) throw new RuleViolationException("Price and cost price cannot be negative.");
        if (initialStock < 0) throw new RuleViolationException("Initial stock cannot be negative.");
        if (safetyThreshold < 0) throw new RuleViolationException("The safety threshold cannot be negative.");
        if (await db.ProductVariants.AnyAsync(v => v.Sku == sku))
            throw new RuleViolationException($"SKU {sku} is already used by another variant in this shop.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var variant = new ProductVariant
        {
            ProductId = productId,
            Sku = sku,
            Size = string.IsNullOrWhiteSpace(size) ? null : size.Trim(),
            Color = string.IsNullOrWhiteSpace(color) ? null : color.Trim(),
            Material = string.IsNullOrWhiteSpace(material) ? null : material.Trim(),
            Price = price,
            CostPrice = costPrice,
            Stock = initialStock,
            SafetyThreshold = safetyThreshold,
        };
        db.ProductVariants.Add(variant);
        await db.SaveChangesAsync(); // assigns variant.Id

        if (initialStock > 0)
            db.StockEvents.Add(new StockEvent
            {
                ProductVariantId = variant.Id, Type = StockEventType.Adjusted,
                QuantityChange = initialStock, StockAfter = initialStock,
                UserId = userId, Note = "Initial stock when the variant was created.",
            });
        await StockLockout.ApplyAsync(db, variant, userId); // a variant created with nothing to sell starts locked
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return variant;
    }

    public async Task UpdateVariantAsync(int variantId, decimal price, decimal costPrice, int safetyThreshold, string? userId = null)
    {
        var variant = await db.ProductVariants.FirstOrDefaultAsync(v => v.Id == variantId)
            ?? throw new RuleViolationException("Variant not found.");
        if (price < 0 || costPrice < 0) throw new RuleViolationException("Price and cost price cannot be negative.");
        if (safetyThreshold < 0) throw new RuleViolationException("The safety threshold cannot be negative.");

        variant.Price = price;
        variant.CostPrice = costPrice;
        variant.SafetyThreshold = safetyThreshold;
        await StockLockout.ApplyAsync(db, variant, userId); // a new threshold can lock or unlock it
        await db.SaveChangesAsync(); // throws DbUpdateConcurrencyException if someone else changed stock first
    }

    /// <summary>
    /// Changes physical stock by <paramref name="delta"/> (positive = restock, negative = correction/shrinkage)
    /// and records why. The number on hand can never drop below what is already reserved for confirmed orders.
    /// </summary>
    public async Task AdjustStockAsync(int variantId, int delta, string note, string userId)
    {
        if (delta == 0) throw new RuleViolationException("Enter a non-zero quantity to adjust.");
        note = (note ?? "").Trim();
        if (note == "") throw new RuleViolationException("Say why the stock is changing (e.g. \"recount\", \"damaged in warehouse\").");

        var variant = await db.ProductVariants.FirstOrDefaultAsync(v => v.Id == variantId)
            ?? throw new RuleViolationException("Variant not found.");

        var newStock = variant.Stock + delta;
        if (newStock < 0)
            throw new RuleViolationException($"That would take stock below zero ({variant.Stock} on hand).");
        if (newStock < variant.Reserved)
            throw new RuleViolationException(
                $"Cannot go below {variant.Reserved} units: that many are already reserved for confirmed orders.");

        await using var tx = await db.Database.BeginTransactionAsync();
        variant.Stock = newStock;
        db.StockEvents.Add(new StockEvent
        {
            ProductVariantId = variant.Id,
            Type = delta > 0 ? StockEventType.Restocked : StockEventType.Adjusted,
            QuantityChange = delta, StockAfter = newStock, UserId = userId, Note = note,
        });
        await StockLockout.ApplyAsync(db, variant, userId);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task SetLockAsync(int variantId, bool locked, string? reason, string userId)
    {
        var variant = await db.ProductVariants.FirstOrDefaultAsync(v => v.Id == variantId)
            ?? throw new RuleViolationException("Variant not found.");
        if (variant.IsLockedOut == locked) return; // already in that state; nothing to log
        if (!locked && variant.Available <= variant.SafetyThreshold)
            throw new RuleViolationException(
                $"Cannot unlock {variant.Sku}: only {variant.Available} available, at or below its safety threshold of {variant.SafetyThreshold}. Add stock or lower the threshold first.");

        await using var tx = await db.Database.BeginTransactionAsync();
        variant.IsLockedOut = locked;
        db.StockEvents.Add(new StockEvent
        {
            ProductVariantId = variant.Id,
            Type = locked ? StockEventType.LockedOut : StockEventType.Unlocked,
            QuantityChange = 0, StockAfter = variant.Stock, UserId = userId,
            Note = string.IsNullOrWhiteSpace(reason) ? (locked ? "Locked by staff." : "Unlocked by staff.") : reason.Trim(),
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
}
