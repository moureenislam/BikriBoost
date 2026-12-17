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
        await SeedInbox(db);
    }

    private static async Task SeedInbox(AppDbContext db)
    {
        if (await db.Channels.AnyAsync())
            return;
        var inbox = new InboxService(db, new MarketingUnitOfWork(db), new OrderService(db, new JobMerchant(db.CurrentMerchantId!.Value)), TimeProvider.System);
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
