using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>
/// Feature 16 · SKU Matrix &amp; Stock. Owner and Warehouse Clerk manage products, their
/// size/colour variants, and stock on hand; every stock change is routed through ProductService
/// so it is logged as a StockEvent. Controllers stay thin: they only route and show rule violations.
/// </summary>
[Authorize(Roles = $"{Owner},{WarehouseClerk}")]
public class ProductsController(ProductService products) : AppController
{
    public async Task<IActionResult> Index(string? search, string? category)
    {
        var list = await products.ListAsync(search, category);
        var categories = list.Select(p => p.Category).Where(c => c != null).Distinct().OrderBy(c => c).ToList()!;
        return View(new ProductListViewModel
        {
            Search = search, Category = category, Categories = categories!, Products = list,
        });
    }

    public async Task<IActionResult> Details(int id)
    {
        var product = await products.GetAsync(id);
        if (product is null) return NotFound();
        return View(new ProductDetailsViewModel { Product = product });
    }

    [HttpGet]
    public IActionResult Create() => View(new NewProductInput());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(NewProductInput form)
    {
        if (!ModelState.IsValid) return View(form);
        var ok = await TryRunAsync(async () =>
        {
            var product = await products.CreateProductAsync(form.Name, form.Description, form.Category, form.BasePrice);
            TempData["NewProductId"] = product.Id;
            await AuditAsync(AuditAction.Create, nameof(Product), product.Id, new { product.Name, product.Category, product.BasePrice });
        }, "Product created. Add its first variant (size/colour) below.");
        if (!ok) return View(form);
        return RedirectToAction(nameof(Details), new { id = TempData["NewProductId"] });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddVariant(int productId, NewVariantInput form)
    {
        if (!ModelState.IsValid)
        {
            var product = await products.GetAsync(productId);
            if (product is null) return NotFound();
            return View("Details", new ProductDetailsViewModel { Product = product, NewVariant = form });
        }
        await TryRunAsync(async () =>
        {
            var v = await products.CreateVariantAsync(productId, form.Sku, form.Size, form.Color,
                form.Material, form.Price, form.CostPrice, form.InitialStock, form.SafetyThreshold, UserId);
            await AuditAsync(AuditAction.Create, nameof(ProductVariant), v.Id,
                new { v.Sku, v.Size, v.Color, v.Material, v.Price, v.CostPrice, v.Stock, v.SafetyThreshold });
        }, $"Variant {form.Sku.Trim().ToUpperInvariant()} added.");
        return RedirectToAction(nameof(Details), new { id = productId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditVariant(int id, int productId, EditVariantInput form)
    {
        if (await TryRunAsync(() => products.UpdateVariantAsync(id, form.Price, form.CostPrice, form.SafetyThreshold, UserId),
            "Variant updated."))
            await AuditAsync(AuditAction.Update, nameof(ProductVariant), id, new { form.Price, form.CostPrice, form.SafetyThreshold });
        return RedirectToAction(nameof(Details), new { id = productId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AdjustStock(int id, int productId, AdjustStockInput form)
    {
        if (await TryRunAsync(() => products.AdjustStockAsync(id, form.Delta, form.Note, UserId),
            "Stock updated."))
            await AuditAsync(AuditAction.Update, nameof(ProductVariant), id, new { stockChange = form.Delta, form.Note });
        return RedirectToAction(nameof(Details), new { id = productId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleLock(int id, int productId, bool locked, string? reason)
    {
        if (await TryRunAsync(() => products.SetLockAsync(id, locked, reason, UserId),
            locked ? "Variant locked out of new orders." : "Variant unlocked."))
            await AuditAsync(AuditAction.Update, nameof(ProductVariant), id, new { lockedOut = locked, reason });
        return RedirectToAction(nameof(Details), new { id = productId });
    }
}
