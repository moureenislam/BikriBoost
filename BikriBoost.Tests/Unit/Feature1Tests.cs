using Microsoft.Extensions.Configuration;
using System.Net;
using BikriBoost.Tests.Integration;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Tests.Unit;

public class Feature1Tests
{
    private static readonly Microsoft.Extensions.Configuration.IConfiguration Config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["FraudRegistry:HmacSecret"] = "test-only-fraud-registry-secret" })
        .Build();

    private static InboxService Inbox(AppDbContext db)
    {
        var merchant = new BikriBoost.Web.Jobs.JobMerchant(db.CurrentMerchantId!.Value);
        var registry = new FraudRegistryService(db, merchant, Config);
        return new(db, new MarketingUnitOfWork(db), new OrderService(db, registry, new RiskScorer(db, registry), merchant), TimeProvider.System);
    }
    private static InboundMessage Msg(string id, string thread = "psid-1", ChannelType type = ChannelType.Messenger, string? phone = null, string body = "Hello", string? entryRef = null) =>
        new(type, "page-1", "Shop Page", thread, "Rahim", phone, body, id, DateTime.UtcNow, entryRef);
    private static ChatOrderInput Order(string phone = "01711000099", int quantity = 1) => new("Rahim", phone, "House 1, Mirpur", 1, null, 1, quantity, 80, PaymentMethod.Cod);

    [Fact]
    public async Task RepeatedWebhookDeliveryIsStoredOnce()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var a = await Inbox(db).Ingest(Msg("m-1"));
        var b = await Inbox(db).Ingest(Msg("m-1"));
        Assert.Equal(a, b);
        Assert.Single(await db.Messages.ToListAsync());
        Assert.Single(await db.Channels.ToListAsync());
    }

    [Fact]
    public async Task SameThreadSharesConversationAndNewMessageReopensClosedChat()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var inbox = Inbox(db);
        var id = await inbox.Ingest(Msg("m-1"));
        await inbox.SetStatus(id, ConversationStatus.Closed);
        Assert.Equal(id, await inbox.Ingest(Msg("m-2")));
        var c = await db.Conversations.Include(x => x.Messages).SingleAsync();
        Assert.Equal(ConversationStatus.Open, c.Status);
        Assert.Equal(2, c.Messages.Count);
    }

    [Fact]
    public async Task WhatsAppNumberMatchesExistingCustomerInAnyFormat()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        // The seeded customer has phone 01711000000.
        var id = await Inbox(db).Ingest(Msg("w-1", "8801711000000", ChannelType.WhatsApp));
        Assert.Equal(1, (await db.Conversations.SingleAsync(c => c.Id == id)).CustomerId);
        Assert.Single(await db.Customers.ToListAsync());
    }

    [Fact]
    public async Task ReplyMarksMessagesReadAndWaitsForCustomer()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var inbox = Inbox(db);
        var id = await inbox.Ingest(Msg("m-1"));
        await inbox.Reply(id, "Yes, available!", "test-user");
        db.ChangeTracker.Clear();
        var messages = await db.Messages.OrderBy(m => m.Id).ToListAsync();
        Assert.NotNull(messages[0].ReadAt);
        Assert.Equal(MessageDirection.Outbound, messages[1].Direction);
        Assert.StartsWith("simulated-", messages[1].ExternalMessageId);
        Assert.Equal(ConversationStatus.Pending, (await db.Conversations.SingleAsync()).Status);
    }

    [Fact]
    public async Task CommentConvertsToPrivateChatOnlyOnce()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var inbox = Inbox(db);
        var commentId = await inbox.IngestComment(new InboundComment("page-1", "Shop Page", "post-1", "c-1", "Mitu", null, "Price?", DateTime.UtcNow));
        Assert.Equal(commentId, await inbox.IngestComment(new InboundComment("page-1", "Shop Page", "post-1", "c-1", "Mitu", null, "Price?", DateTime.UtcNow)));
        var conversationId = await inbox.ConvertComment(commentId, "Price sent in inbox!", "test-user");
        var conversation = await db.Conversations.Include(c => c.Channel).Include(c => c.Messages).SingleAsync(c => c.Id == conversationId);
        Assert.Equal(ChannelType.Messenger, conversation.Channel!.Type);
        Assert.Equal(2, conversation.Messages.Count);
        await Assert.ThrowsAsync<BusinessRuleException>(() => inbox.ConvertComment(commentId, "Again", "test-user"));
    }

    [Fact]
    public async Task OrderFromChatIsPendingWithTotalsHistoryAndConversationLink()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var inbox = Inbox(db);
        var id = await inbox.Ingest(Msg("m-1"));
        var orderId = await inbox.OpenOrder(id, Order("+880 1711-000099", 2), "test-user");
        var order = await db.Orders.Include(o => o.Items).Include(o => o.StatusHistory).Include(o => o.Customer).SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Equal(id, order.ConversationId);
        Assert.Equal("01711000099", order.ShippingPhone);
        Assert.Equal(200, order.Subtotal);
        Assert.Equal(280, order.Total);
        Assert.Equal(20, Assert.Single(order.Items).UnitCost);
        Assert.Equal(OrderStatus.Pending, Assert.Single(order.StatusHistory).ToStatus);
        Assert.Equal("01711000099", order.Customer!.Phone);
        Assert.StartsWith("BB-", order.OrderNumber);
    }

    [Theory]
    [InlineData("12345", 1)]       // not a Bangladeshi mobile number
    [InlineData("01711000099", 6)] // more than the 5 available
    public async Task InvalidOrdersAreRejectedWithoutSaving(string phone, int quantity)
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var inbox = Inbox(db);
        var id = await inbox.Ingest(Msg("m-1"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => inbox.OpenOrder(id, Order(phone, quantity), "test-user"));
        Assert.Single(await db.Orders.ToListAsync());
    }

    [Fact]
    public async Task MessengerRefMatchingTrackedLinkCreditsCampaign()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        db.TrackedLinks.Add(new TrackedLink { Id = 1, CampaignId = 1, Code = "abcdefabcdefabcdefabcdef" });
        await db.SaveChangesAsync();
        var inbox = Inbox(db);
        var id = await inbox.Ingest(Msg("m-1", entryRef: "abcdefabcdefabcdefabcdef"));
        var orderId = await inbox.OpenOrder(id, Order(), "test-user");
        var attribution = await db.Attributions.SingleAsync();
        Assert.Equal(orderId, attribution.OrderId);
        Assert.Equal(AttributionSource.MessengerRef, attribution.Source);
        Assert.Equal(1, attribution.CampaignId);
    }

    [Fact]
    public async Task AnotherShopCannotReplyToOrOrderFromConversation()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        int id;
        await using (var db = f.Db())
            id = await Inbox(db).Ingest(Msg("m-1"));
        await using var other = f.Db(2);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Inbox(other).Reply(id, "Hi", "test-user"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Inbox(other).OpenOrder(id, Order(), "test-user"));
    }

    [Fact]
    public async Task InboxIsForOwnersAndModeratorsOnly()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using (var db = f.Db())
            await Inbox(db).Ingest(Msg("m-1"));
        using var moderator = f.Client("Moderator");
        Assert.Equal(HttpStatusCode.OK, (await moderator.GetAsync("/Inbox?id=1")).StatusCode);
        using var marketer = f.Client("Marketer");
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.GetAsync("/Inbox")).StatusCode);
        using var otherShop = f.Client("Owner", 2);
        Assert.Equal(HttpStatusCode.NotFound, (await otherShop.GetAsync("/Inbox?id=1")).StatusCode);
    }
}
