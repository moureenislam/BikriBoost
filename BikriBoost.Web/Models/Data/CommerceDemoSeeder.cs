using BikriBoost.Web.Jobs;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Data;

// Demo data for Features 1 and 10. Each section checks its own tables, so it is safe on every start
// and also fills in databases that were created before these features existed.
public static class CommerceDemoSeeder
{
    public static async Task Seed(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var root = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var merchant = await root.Merchants.SingleAsync(m => m.Slug == "demo-shop");
        await using var db = new AppDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), new JobMerchant(merchant.Id));
        await SeedInbox(db, scope.ServiceProvider.GetRequiredService<IConfiguration>());
        await SeedTracking(db);
    }

    // Opens at /t/DemoTrackingLink_000000000000001 in the local demo.
    public const string DemoTrackingToken = "DemoTrackingLink_000000000000001";

    private static async Task SeedTracking(AppDbContext db)
    {
        if (await db.ShipmentEvents.AnyAsync())
            return;
        var variant = await db.ProductVariants.OrderBy(v => v.Id).FirstOrDefaultAsync();
        if (variant == null)
            return;
        var now = DateTime.UtcNow;
        var chattogram = await db.Districts.Where(d => d.NameEn == "Chattogram").Select(d => (int?)d.Id).SingleOrDefaultAsync() ?? 1;
        (string Number, string Name, string Phone, int District, int Courier, string Consignment, ShipmentStatus[] Steps)[] parcels =
        [
            ("DEMO-D-001", "Nusrat Jahan", "01712000001", 1, 1, "PTH-DEMO-1001", [ShipmentStatus.PickedUp, ShipmentStatus.InTransit]),
            ("DEMO-D-002", "Tanvir Hasan", "01712345678", chattogram, 2, "SF-DEMO-2002", [ShipmentStatus.PickedUp]),
        ];
        var shipments = new List<Shipment>();
        foreach (var p in parcels)
        {
            var customer = new Customer { Name = p.Name, Phone = p.Phone, DistrictId = p.District, Address = "Demo address" };
            var order = new Order { OrderNumber = p.Number, Customer = customer, Status = OrderStatus.Dispatched, PaymentMethod = PaymentMethod.Cod, ShippingName = p.Name, ShippingPhone = p.Phone, ShippingAddress = "House 12, Road 4 (demo)", DistrictId = p.District, Subtotal = variant.Price, DeliveryCharge = 80, Total = variant.Price + 80, ConfirmedAt = now.AddDays(-2), DispatchedAt = now.AddDays(-1), CreatedAt = now.AddDays(-2), Items = [new() { ProductVariantId = variant.Id, Quantity = 1, UnitPrice = variant.Price, UnitCost = variant.CostPrice, LineTotal = variant.Price }] };
            var shipment = new Shipment { Order = order, CourierId = p.Courier, ConsignmentId = p.Consignment, Status = p.Steps[^1], CodAmount = order.Total, DeliveryCharge = 80, BookedAt = now.AddDays(-1).AddHours(-4) };
            shipment.Events.Add(new ShipmentEvent { Status = ShipmentStatus.Booked, RawStatus = "Booked", Description = "Parcel booked with the courier", Source = ShipmentEventSource.Manual, OccurredAt = shipment.BookedAt });
            var at = shipment.BookedAt;
            foreach (var step in p.Steps)
            {
                at = at.AddHours(6);
                shipment.Events.Add(new ShipmentEvent { Status = step, RawStatus = step.ToString(), Description = step == ShipmentStatus.PickedUp ? "Picked up from the shop" : "Arrived at Mirpur hub", Source = ShipmentEventSource.Webhook, OccurredAt = at });
            }
            db.Shipments.Add(shipment);
            shipments.Add(shipment);
        }
        await db.SaveChangesAsync();
        db.TrackingTokens.Add(new TrackingToken { ShipmentId = shipments[0].Id, TokenHash = TrackingService.Hash(DemoTrackingToken) });
        await db.SaveChangesAsync();
    }

    private static async Task SeedInbox(AppDbContext db, IConfiguration config)
    {
        if (await db.Channels.AnyAsync())
            return;
        var jobMerchant = new JobMerchant(db.CurrentMerchantId!.Value);
        var registry = new FraudRegistryService(db, jobMerchant, config);
        var inbox = new InboxService(db, new MarketingUnitOfWork(db), new OrderService(db, registry, new RiskScorer(db, registry), jobMerchant), TimeProvider.System);
        var now = DateTime.UtcNow;
        (ChannelType Type, string Channel, string Name, string Thread, string Sender, string? Phone, string Body, int MinutesAgo, string? Ref)[] messages =
        [
            (ChannelType.Messenger, "demo-page", "Demo Shop Page", "psid-1001", "Nusrat Jahan", null, "Assalamu alaikum, sage tote ta ki available?", 180, "demonewseason000000000001"),
            (ChannelType.Messenger, "demo-page", "Demo Shop Page", "psid-1001", "Nusrat Jahan", null, "Mirpur 10 e delivery charge koto?", 175, null),
            (ChannelType.WhatsApp, "demo-whatsapp", "Demo Shop WhatsApp", "8801712345678", "Tanvir Hasan", "+8801712345678", "Bhai 2ta tote nibo, Chattogram e pathate parben?", 95, null),
            (ChannelType.Instagram, "demo-instagram", "@demoshop", "igsid-2001", "Farhana Akter", null, "Is the tote water resistant? 😊", 40, null),
            (ChannelType.Messenger, "demo-page", "Demo Shop Page", "psid-1002", "Sabbir Ahmed", null, "Order ta kobe pabo? Order number DEMO-S-001", 12, null),
        ];
        var i = 0;
        foreach (var m in messages)
            await inbox.Ingest(new InboundMessage(m.Type, m.Channel, m.Name, m.Thread, m.Sender, m.Phone, m.Body, $"demo-msg-{++i}", now.AddMinutes(-m.MinutesAgo), m.Ref));
        await inbox.IngestComment(new InboundComment("demo-page", "Demo Shop Page", "demo-post-1", "demo-comment-1", "Mitu Rahman", null, "Price?", now.AddMinutes(-30)));
        await inbox.IngestComment(new InboundComment("demo-page", "Demo Shop Page", "demo-post-1", "demo-comment-2", "Arif Hossain", null, "Inbox please, Sylhet delivery hobe?", now.AddMinutes(-22)));
    }
}
