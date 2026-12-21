using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData;

namespace BikriBoost.Web.Models.Data;

/// <summary>
/// Loads shared demo data in Development. Reference data (roles, districts, couriers)
/// comes from the migration; this adds demo shops, logins, products and fraud reports.
/// Each part checks whether it already exists, so it is safe to run on every start.
/// Nobody is signed in while seeding, so every query uses IgnoreQueryFilters and sets MerchantId itself.
/// </summary>
public static class DbSeeder
{
    public const string DemoPassword = "Demo@12345";

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var registry = scope.ServiceProvider.GetRequiredService<FraudRegistryService>();

        var demo = await EnsureMerchantAsync(db, "Demo Shop", "demo-shop", "01711000000");
        await EnsureStaffAsync(users, demo);
        await EnsureProductsAsync(db, demo);
        await EnsureRegistryHistoryAsync(db, registry);
    }

    private static async Task<Merchant> EnsureMerchantAsync(AppDbContext db, string name, string slug, string phone)
    {
        var merchant = await db.Merchants.FirstOrDefaultAsync(m => m.Slug == slug);
        if (merchant is not null) return merchant;
        merchant = new Merchant { Name = name, Slug = slug, Phone = phone };
        db.Merchants.Add(merchant);
        await db.SaveChangesAsync();
        return merchant;
    }

    private static async Task EnsureStaffAsync(UserManager<AppUser> users, Merchant merchant)
    {
        (string Email, string Name, string Role)[] staff =
        [
            ("owner@demo.bikriboost.test", "Demo Owner", RoleNames.Owner),
            ("moderator@demo.bikriboost.test", "Demo Moderator", RoleNames.Moderator),
            ("warehouse@demo.bikriboost.test", "Demo Warehouse Clerk", RoleNames.WarehouseClerk),
            ("marketer@demo.bikriboost.test", "Demo Marketer", RoleNames.Marketer),
        ];

        foreach (var (email, name, role) in staff)
        {
            if (await users.FindByEmailAsync(email) is not null) continue;
            var user = new AppUser
            {
                UserName = email, Email = email, EmailConfirmed = true, FullName = name, MerchantId = merchant.Id,
            };
            var created = await users.CreateAsync(user, DemoPassword);
            if (!created.Succeeded)
                throw new InvalidOperationException(
                    $"Seeding {email} failed: {string.Join("; ", created.Errors.Select(e => e.Description))}");
            await users.AddToRoleAsync(user, role);
        }
    }

    private static async Task EnsureProductsAsync(AppDbContext db, Merchant merchant)
    {
        if (await db.Products.IgnoreQueryFilters().AnyAsync(p => p.MerchantId == merchant.Id)) return;

        Product P(string name, string category, decimal price, params (string Sku, string? Color, string? Size, int Stock, decimal Cost)[] variants)
        {
            var product = new Product { MerchantId = merchant.Id, Name = name, Category = category, BasePrice = price };
            foreach (var v in variants)
                product.Variants.Add(new ProductVariant
                {
                    MerchantId = merchant.Id, Sku = v.Sku, Color = v.Color, Size = v.Size,
                    Price = price, CostPrice = v.Cost, Stock = v.Stock,
                });
            return product;
        }

        db.Products.AddRange(
            P("Red cotton kurti", "Kurti", 1000m,
                ("KURTI-RED-S", "Red", "S", 10, 550m), ("KURTI-RED-M", "Red", "M", 2, 550m), ("KURTI-RED-L", "Red", "L", 5, 550m)),
            P("Black georgette abaya", "Abaya", 1800m, ("ABAYA-BLK", "Black", null, 8, 1000m)),
            P("Kids party frock", "Kids", 950m, ("FROCK-KIDS", null, null, 6, 500m)),
            P("Red silk saree", "Saree", 3200m, ("SAREE-RED-SILK", "Red", null, 3, 2100m)),
            P("Mango pickle 500g", "Food", 350m, ("ACHAR-AAM-500", null, "500g", 20, 180m)));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Two other shops with refused parcels, so the fraud registry (F7) and risk check (F6) have data:
    ///   01911000999 – reported by 2 shops → +50 risk points
    ///   01811000888 – 3 refusals          → cash on delivery disabled (limit 3)
    /// </summary>
    private static async Task EnsureRegistryHistoryAsync(AppDbContext db, FraudRegistryService registry)
    {
        if (await db.Merchants.AnyAsync(m => m.Slug == "nila-fashion")) return;

        var nila = await EnsureMerchantAsync(db, "Nila Fashion", "nila-fashion", "01722000000");
        var rongdhonu = await EnsureMerchantAsync(db, "Rongdhonu Crafts", "rongdhonu-crafts", "01733000000");
        var chattogram = await db.Districts.FirstAsync(d => d.NameEn == "Chattogram");

        (Merchant Shop, string Phone, string Name)[] refused =
        [
            (nila, "01911000999", "Rakib"), (nila, "01811000888", "Jamil"), (nila, "01811000888", "Jamil"),
            (rongdhonu, "01911000999", "Rakib H."), (rongdhonu, "01811000888", "J. Hasan"),
        ];

        var n = 0;
        foreach (var (shop, phone, name) in refused)
        {
            n++;
            var order = new Order
            {
                MerchantId = shop.Id,
                OrderNumber = $"BB-9{n:D4}",
                Customer = new Customer { MerchantId = shop.Id, Name = name, Phone = phone, PhoneHmac = registry.Hash(phone), DistrictId = chattogram.Id },
                Status = OrderStatus.Returned,
                ShippingName = name, ShippingPhone = phone, ShippingAddress = "Halishahar, Chattogram",
                DistrictId = chattogram.Id, Subtotal = 1500m, DeliveryCharge = 130m, Total = 1630m,
                CreatedAt = DateTime.UtcNow.AddDays(-20 - n), DispatchedAt = DateTime.UtcNow.AddDays(-18 - n),
            };
            db.Orders.Add(order);
            await db.SaveChangesAsync();

            db.FraudReports.Add(new FraudReport
            {
                MerchantId = shop.Id, OrderId = order.Id, PhoneHmac = registry.Hash(phone),
                Reason = FraudReason.CodRefused, Status = FraudReportStatus.Active,
                ReportedAt = DateTime.UtcNow.AddDays(-15 - n),
            });
        }
        await db.SaveChangesAsync();
    }
}
