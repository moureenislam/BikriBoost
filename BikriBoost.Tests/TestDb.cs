using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace BikriBoost.Tests;

/// <summary>Pretends a user of the given shop is signed in. Change MerchantId to "switch shops".</summary>
public sealed class FakeMerchant(int? merchantId) : ICurrentMerchant
{
    public int? MerchantId { get; set; } = merchantId;
}

/// <summary>
/// A fresh in-memory SQLite database per test, built from the same AppDbContext model as MariaDB
/// (including the reference data: roles, districts, couriers). Two shops, each with the demo catalogue.
/// </summary>
public sealed class TestDb : IDisposable
{
    public const string Owner1 = "owner-1", Moderator1 = "moderator-1", Owner2 = "owner-2";
    public const int Shop1 = 1, Shop2 = 2, Shop3 = 3;

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    public FakeMerchant Merchant { get; } = new(Shop1);
    public IConfiguration Config { get; } = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["FraudRegistry:HmacSecret"] = "test-secret" })
        .Build();

    public TestDb()
    {
        _connection.Open();
        using var db = NewContext();
        db.Database.EnsureCreated();

        db.Merchants.AddRange(
            new Merchant { Id = Shop1, Name = "Shop One", Slug = "one" },
            new Merchant { Id = Shop2, Name = "Shop Two", Slug = "two" },
            new Merchant { Id = Shop3, Name = "Shop Three", Slug = "three" });

        
        var dayShift = new Shift { Id = 1, MerchantId = Shop1, Name = "Day shift", StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(17, 0) };
        db.Shifts.Add(dayShift);
        db.Users.AddRange(
            new AppUser { Id = Owner1, UserName = "o1", MerchantId = Shop1, FullName = "Owner One", ShiftId = dayShift.Id },
            new AppUser { Id = Moderator1, UserName = "m1", MerchantId = Shop1, FullName = "Mod One", ShiftId = dayShift.Id },
            new AppUser { Id = Owner2, UserName = "o2", MerchantId = Shop2, FullName = "Owner Two" });
        
        foreach (var shop in new[] { Shop1, Shop2 })
        {
            db.Products.AddRange(
                Product(shop, "Red cotton kurti", 1000m, ("KURTI-RED-S", "Red", "S", 10), ("KURTI-RED-M", "Red", "M", 2), ("KURTI-RED-L", "Red", "L", 5)),
                Product(shop, "Black georgette abaya", 1800m, ("ABAYA-BLK", "Black", null, 8)),
                Product(shop, "Kids party frock", 950m, ("FROCK-KIDS", null, null, 6)),
                Product(shop, "Red silk saree", 3200m, ("SAREE-RED-SILK", "Red", null, 3)));
        }
        db.SaveChanges();
    }

    private static Product Product(int shop, string name, decimal price, params (string Sku, string? Color, string? Size, int Stock)[] variants)
    {
        var p = new Product { MerchantId = shop, Name = name, BasePrice = price };
        foreach (var v in variants)
            p.Variants.Add(new ProductVariant { MerchantId = shop, Sku = v.Sku, Color = v.Color, Size = v.Size, Price = price, CostPrice = price / 2, Stock = v.Stock });
        return p;
    }

    public AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options, Merchant);

    public void Dispose() => _connection.Dispose();
}

/// <summary>All Model-layer services wired to one context, the way ASP.NET's DI does it per request.</summary>
public sealed class Services
{
    public AppDbContext Db { get; }
    public OrderService Orders { get; }
    public OrderTextParser Parser { get; }
    public FraudRegistryService Registry { get; }
    public RiskScorer Risk { get; }
    public OrderLifecycleService Lifecycle { get; }
    public PaymentVerificationService Payments { get; }
    public ProductService Products { get; }
    public AttendanceService Attendance { get; }
    public PayrollService Payroll { get; }
    public CommissionService Commissions { get; }
    public ReturnService Returns { get; }
    public AuditService Audit { get; }
    public ModeratorMetricsService Metrics { get; }
    public StaffService Staff { get; }
    public SettlementMatcher Settlements { get; }

    public Services(TestDb t)
    {
        Db = t.NewContext();
        Registry = new FraudRegistryService(Db, t.Merchant, t.Config);
        Risk = new RiskScorer(Db, Registry);
        Orders = new OrderService(Db, Registry, Risk, t.Merchant);
        Parser = new OrderTextParser(Db, new DistrictDetector(Db));
        Lifecycle = new OrderLifecycleService(Db);
        Payments = new PaymentVerificationService(Db);
        Products = new ProductService(Db);
        Attendance = new AttendanceService(Db);
        Payroll = new PayrollService(Db);
        Commissions = new CommissionService(Db);
        Returns = new ReturnService(Db, Orders);
        Audit = new AuditService(Db);
        Metrics = new ModeratorMetricsService(Db);
        Staff = new StaffService(Db, t.Merchant, Audit);
        Settlements = new SettlementMatcher(Db, Lifecycle, Commissions, t.Merchant);
    }

    public async Task<int> VariantId(string sku) => (await Db.ProductVariants.FirstAsync(v => v.Sku == sku)).Id;

    /// <summary>Creates a Pending order through OrderService, exactly as the Draft page does.</summary>
    /// <summary>Pending → Confirmed → Dispatched → Delivered, overriding the risk lock if needed (Feature 9 tests).</summary>
    public async Task<Order> DeliveredOrderAsync(string consignmentId, string phone = "01712345678", string district = "Dhaka",
        int courierId = 1, decimal courierCharge = 60m)
    {
        var order = await NewOrderAsync(phone, district);
        if (order.IsLockedForAdvance) await Risk.OverrideAsync(order.Id, "Known buyer, test override", TestDb.Owner1);
        await Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1);
        await Lifecycle.DispatchAsync(order.Id, courierId, consignmentId, courierCharge, TestDb.Owner1);
        await Lifecycle.MarkDeliveredAsync(order.Id, TestDb.Owner1, isOwner: true);
        return order;
    }

    public async Task<Order> NewOrderAsync(string phone = "01712345678", string district = "Dhaka",
        string sku = "KURTI-RED-S", int qty = 1, string userId = TestDb.Owner1)
    {
        var districtId = (await Db.Districts.FirstAsync(d => d.NameEn == district)).Id;
        return await Orders.CreateAsync(new NewOrderInput
        {
            Name = "Test Customer", Phone = phone, Address = "House 1, Road 2", DistrictId = districtId,
            Items = [new NewOrderLine { ProductVariantId = await VariantId(sku), Quantity = qty }],
        }, userId);
    }
}
