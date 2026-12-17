using BikriBoost.Web.Jobs;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Data;

// Demo data for Features 8 and 24. Each section checks its own tables, so it is safe on every start.
public static class SalesDemoSeeder
{
    public static async Task Seed(IServiceProvider services, IWebHostEnvironment env)
    {
        using var scope = services.CreateScope();
        var root = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var merchant = await root.Merchants.SingleAsync(m => m.Slug == "demo-shop");
        await using var db = new AppDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), new JobMerchant(merchant.Id));
        await SeedDeliveryStats(db);
        await SeedReview(db, env);
    }

    // Platform-wide courier history (anonymous totals across shops). Gazipur is deliberately thin to show the division fallback.
    private static async Task SeedDeliveryStats(AppDbContext db)
    {
        if (await db.DeliveryStats.AnyAsync())
            return;
        (string District, int Courier, int Delivered, int Returned, decimal Hours)[] rows =
        [
            ("Dhaka", 1, 1840, 160, 26), ("Dhaka", 2, 2210, 140, 31), ("Dhaka", 3, 760, 90, 29),
            ("Gazipur", 1, 9, 1, 34), ("Gazipur", 2, 6, 2, 40),
            ("Narayanganj", 1, 310, 45, 30), ("Narayanganj", 2, 290, 22, 36), ("Narayanganj", 3, 140, 30, 33),
            ("Chattogram", 1, 640, 110, 52), ("Chattogram", 2, 905, 85, 49), ("Chattogram", 3, 260, 60, 58),
            ("Sylhet", 1, 210, 40, 61), ("Sylhet", 2, 180, 20, 66),
            ("Rajshahi", 2, 150, 25, 70), ("Rajshahi", 3, 120, 12, 64),
        ];
        var districts = await db.Districts.ToDictionaryAsync(d => d.NameEn, d => d.Id);
        foreach (var r in rows.Where(r => districts.ContainsKey(r.District)))
            db.DeliveryStats.Add(new DeliveryStat { DistrictId = districts[r.District], CourierId = r.Courier, Delivered = r.Delivered, Returned = r.Returned, Parcels = r.Delivered + r.Returned, AvgDeliveryHours = r.Hours });
        await db.SaveChangesAsync();
    }

    // One review waiting for the owner's approval, written through the same invite flow as a customer.
    private static async Task SeedReview(AppDbContext db, IWebHostEnvironment env)
    {
        if (await db.ReviewInvites.AnyAsync())
            return;
        var order = await db.Orders.Where(o => o.Status == OrderStatus.Settled).OrderBy(o => o.Id).FirstOrDefaultAsync();
        if (order == null)
            return;
        var reviews = new ReviewService(db, new MarketingUnitOfWork(db), TimeProvider.System, env);
        var token = await reviews.Invite(order.Id);
        await reviews.Submit(token, 5, "Tote ta khub sundor, stitching o bhalo. Delivery 2 diner moddhe peyechi!", null);
    }
}
