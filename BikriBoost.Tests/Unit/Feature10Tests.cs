using System.Net;
using BikriBoost.Tests.Integration;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Tests.Unit;

public class Feature10Tests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private static TrackingService Tracking(AppDbContext db, TimeProvider? time = null) => new(db, new MarketingUnitOfWork(db), time ?? TimeProvider.System);

    // Adds a Pathao shipment for the seeded order, shipped to "Rahima Khatun" at a private address.
    private static async Task<int> Shipment(AppDbContext db, ShipmentStatus status = ShipmentStatus.InTransit)
    {
        var order = await db.Orders.SingleAsync();
        order.ShippingName = "Rahima Khatun";
        order.ShippingAddress = "Flat 5B, House 9, Road 3, Dhanmondi";
        order.PaymentMethod = PaymentMethod.Cod;
        order.AdvancePaid = 100;
        var s = new Shipment { OrderId = order.Id, CourierId = 1, ConsignmentId = "PTH-1", Status = status, CodAmount = 450 };
        db.Shipments.Add(s);
        await db.SaveChangesAsync();
        return s.Id;
    }

    [Fact]
    public void TokensAreLongRandomAndUrlSafe()
    {
        var a = TrackingService.NewToken();
        Assert.Matches("^[A-Za-z0-9_-]{32}$", a);
        Assert.NotEqual(a, TrackingService.NewToken());
        Assert.Equal(64, TrackingService.Hash(a).Length);
        Assert.Equal(32, CommerceDemoSeeder.DemoTrackingToken.Length);
    }

    [Theory]
    [InlineData(ShipmentStatus.Booked, ShipmentStatus.PickedUp, true)]
    [InlineData(ShipmentStatus.PickedUp, ShipmentStatus.InTransit, true)]
    [InlineData(ShipmentStatus.InTransit, ShipmentStatus.InTransit, true)]
    [InlineData(ShipmentStatus.InTransit, ShipmentStatus.Delivered, true)]
    [InlineData(ShipmentStatus.InTransit, ShipmentStatus.Returned, true)]
    [InlineData(ShipmentStatus.Booked, ShipmentStatus.Delivered, false)]
    [InlineData(ShipmentStatus.InTransit, ShipmentStatus.PickedUp, false)]
    [InlineData(ShipmentStatus.Delivered, ShipmentStatus.Returned, false)]
    [InlineData(ShipmentStatus.Cancelled, ShipmentStatus.PickedUp, false)]
    public void CourierStatusOnlyMovesForward(ShipmentStatus from, ShipmentStatus to, bool allowed) => Assert.Equal(allowed, TrackingService.CanMove(from, to));

    [Theory]
    [InlineData("Rahima Khatun", "Rahima K.")]
    [InlineData("Md. Abdur Rahim", "Md. R.")]
    [InlineData("Mitu", "Mitu")]
    [InlineData("  ", "Customer")]
    public void PublicNameIsMasked(string name, string expected) => Assert.Equal(expected, TrackingService.MaskName(name));

    [Fact]
    public async Task PublicPageShowsProgressAndCashDueButNotAddressOrPhone()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var id = await Shipment(db);
        var token = await Tracking(db).Issue(id);
        Assert.DoesNotContain(await db.TrackingTokens.Select(t => t.TokenHash).ToListAsync(), h => h == token);

        var page = await Tracking(db).Lookup(token);
        Assert.NotNull(page);
        Assert.Equal("Shop One", page.ShopName);
        Assert.Equal("Rahima K.", page.CustomerName);
        Assert.Equal(ShipmentStatus.InTransit, page.Status);
        Assert.Equal(450, page.CashToCollect);
        var shown = string.Join("|", typeof(TrackingPage).GetProperties().Select(p => p.GetValue(page)?.ToString()));
        Assert.DoesNotContain("Dhanmondi", shown);
        Assert.DoesNotContain("01711000000", shown);
    }

    [Fact]
    public async Task NewLinkRevokesOldAndRevokedOrMalformedTokensFail()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var id = await Shipment(db);
        var s = Tracking(db);
        var first = await s.Issue(id);
        var second = await s.Issue(id);
        Assert.Null(await s.Lookup(first));
        Assert.NotNull(await s.Lookup(second));
        await s.Revoke((await db.TrackingTokens.SingleAsync(t => t.RevokedAt == null)).Id);
        Assert.Null(await s.Lookup(second));
        Assert.Null(await s.Lookup("short"));
        Assert.Null(await s.Lookup(null));
        Assert.Null(await s.Lookup(new string('A', 32)));
    }

    [Fact]
    public async Task LinkExpiresConfiguredDaysAfterDelivery()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var clock = new Clock(DateTimeOffset.UtcNow);
        var id = await Shipment(db);
        var s = Tracking(db, clock);
        var token = await s.Issue(id);
        await s.AddEvent(id, ShipmentStatus.Delivered, "Handed to customer");
        var page = await s.Lookup(token);
        Assert.Equal(0, page!.CashToCollect);
        Assert.Equal(ShipmentStatus.Delivered, (await db.Shipments.SingleAsync()).Status);
        clock.Now = clock.Now.AddDays(13);
        Assert.NotNull(await s.Lookup(token));
        clock.Now = clock.Now.AddDays(1).AddMinutes(1);
        Assert.Null(await s.Lookup(token));
    }

    [Fact]
    public async Task InvalidCourierMoveIsRejectedAndRecordsNothing()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var id = await Shipment(db, ShipmentStatus.Booked);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Tracking(db).AddEvent(id, ShipmentStatus.Delivered, null));
        Assert.Empty(await db.ShipmentEvents.ToListAsync());
    }

    [Fact]
    public async Task InactiveShopAndOtherTenantsCannotUseLinks()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        string token;
        int shipmentId;
        await using (var db = f.Db())
        {
            shipmentId = await Shipment(db);
            token = await Tracking(db).Issue(shipmentId);
        }
        await using (var other = f.Db(2))
        {
            await Assert.ThrowsAsync<BusinessRuleException>(() => Tracking(other).Issue(shipmentId));
            await Assert.ThrowsAsync<BusinessRuleException>(() => Tracking(other).Revoke(1));
            // The public lookup is tenant-independent: the token alone identifies the shop.
            Assert.Equal("Shop One", (await Tracking(other).Lookup(token))!.ShopName);
        }
        await using (var db = f.Db())
        {
            (await db.Merchants.SingleAsync(m => m.Id == 1)).IsActive = false;
            await db.SaveChangesAsync();
            Assert.Null(await Tracking(db).Lookup(token));
        }
    }

    [Fact]
    public async Task PublicRouteIsAnonymousUncachedAndHidesInvalidLinks()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        string token;
        await using (var db = f.Db())
            token = await Tracking(db).Issue(await Shipment(db));
        using var anon = f.Client(null);
        var ok = await anon.GetAsync($"/t/{token}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("no-store", ok.Headers.CacheControl!.ToString());
        Assert.Contains("noindex", string.Join(",", ok.Headers.GetValues("X-Robots-Tag")));
        var html = await ok.Content.ReadAsStringAsync();
        Assert.Contains("Shop One", html);
        Assert.DoesNotContain("Dhanmondi", html);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/t/" + new string('x', 32))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/Tracking")).StatusCode);
        using var marketer = f.Client("Marketer");
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.GetAsync("/Tracking")).StatusCode);
        using var clerk = f.Client("WarehouseClerk");
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync("/Tracking?id=1")).StatusCode);
    }
}
