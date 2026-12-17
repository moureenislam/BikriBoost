using System.Net;
using BikriBoost.Tests.Integration;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Tests.Unit;

public class Feature3Tests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private static InvoiceService Invoices(AppDbContext db, TimeProvider? time = null) => new(db, new MarketingUnitOfWork(db), time ?? TimeProvider.System);

    // The seeded order: 5 × BDT 100 + BDT 50 delivery = BDT 550.
    [Fact]
    public async Task InvoiceSnapshotsOrderLinesAndTotals()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var id = await Invoices(db).Generate(1);
        var invoice = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == id);
        Assert.Matches(@"^INV-\d{6}-0001$", invoice.InvoiceNumber);
        Assert.Equal(InvoiceStatus.Draft, invoice.Status);
        Assert.Equal(550, invoice.Total);
        var line = Assert.Single(invoice.Lines);
        Assert.Equal(5, line.Quantity);
        Assert.Contains("TEST", line.Description);
    }

    [Fact]
    public async Task UnchangedOrderReusesInvoiceChangedOrderReplacesIt()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var s = Invoices(db);
        var first = await s.Generate(1);
        Assert.Equal(first, await s.Generate(1));
        var link = await s.CreateLink(first, null, null);
        var order = await db.Orders.SingleAsync();
        order.Discount = 50;
        order.Total = 500;
        await db.SaveChangesAsync();
        var second = await s.Generate(1);
        Assert.NotEqual(first, second);
        Assert.Equal(InvoiceStatus.Cancelled, (await db.Invoices.SingleAsync(i => i.Id == first)).Status);
        Assert.Equal(PaymentLinkStatus.Cancelled, (await db.PaymentLinks.SingleAsync(l => l.Id == link.Id)).Status);
        Assert.Equal(500, (await db.Invoices.SingleAsync(i => i.Id == second)).Total);
    }

    [Fact]
    public async Task PayingAdvanceThenBalanceMarksInvoicePaidWithPendingClaims()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var s = Invoices(db);
        var id = await s.Generate(1);
        var advance = await s.CreateLink(id, 50, PaymentProvider.Bkash);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.PaySimulated(advance.Token, PaymentProvider.Nagad, "01711000000"));
        var claim = await s.PaySimulated(advance.Token, PaymentProvider.Bkash, "+880 1711-000000");
        Assert.Equal(PaymentClaimStatus.Pending, claim.Status);
        Assert.Equal(PaymentClaimSource.GatewayCallback, claim.Source);
        Assert.Equal(50, claim.Amount);
        Assert.Equal("01711000000", claim.SenderPhone);
        Assert.NotEqual(InvoiceStatus.Paid, (await db.Invoices.SingleAsync()).Status);

        await Assert.ThrowsAsync<BusinessRuleException>(() => s.CreateLink(id, 501, null));
        var rest = await s.CreateLink(id, null, null);
        Assert.Equal(500, rest.Amount);
        // Like Feature 4, a second payment waits until the owner has checked the first one.
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.PaySimulated(rest.Token, PaymentProvider.Nagad, "01711000000"));
        await new PaymentVerificationService(db).ConfirmAsync(claim.Id, "test-user", isOwner: true);
        Assert.Equal(50, (await db.Orders.SingleAsync()).AdvancePaid);
        await s.PaySimulated(rest.Token, PaymentProvider.Nagad, "01711000000");
        Assert.Equal(InvoiceStatus.Paid, (await db.Invoices.SingleAsync()).Status);
        Assert.Equal(2, await db.PaymentClaims.CountAsync());
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.PaySimulated(rest.Token, PaymentProvider.Nagad, "01711000000"));
    }

    [Fact]
    public async Task NewLinkCancelsOldAndExpiredLinksCannotBePaid()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var clock = new Clock(DateTimeOffset.UtcNow);
        var s = Invoices(db, clock);
        var id = await s.Generate(1);
        var first = await s.CreateLink(id, null, null);
        var second = await s.CreateLink(id, null, null);
        Assert.Equal(PaymentLinkStatus.Cancelled, (await db.PaymentLinks.SingleAsync(l => l.Id == first.Id)).Status);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.PaySimulated(first.Token, PaymentProvider.Bkash, "01711000000"));
        clock.Now = clock.Now.AddHours(24).AddMinutes(1);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.PaySimulated(second.Token, PaymentProvider.Bkash, "01711000000"));
        db.ChangeTracker.Clear();
        Assert.Equal(PaymentLinkStatus.Expired, (await s.Public(second.Token))!.Link.Status);
        Assert.Empty(await db.PaymentClaims.ToListAsync());
    }

    [Fact]
    public async Task SendingPostsInvoiceAndLinkIntoOrderChat()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var conversation = new Conversation { Channel = new Channel { Type = ChannelType.Messenger, ExternalId = "p", Name = "Page" }, ExternalThreadId = "t" };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        (await db.Orders.SingleAsync()).ConversationId = conversation.Id;
        await db.SaveChangesAsync();
        var s = Invoices(db);
        var id = await s.Generate(1);
        var link = await s.CreateLink(id, null, null);
        await s.Send(id, "http://shop.test", "test-user");
        var invoice = await db.Invoices.SingleAsync();
        Assert.Equal(InvoiceStatus.Sent, invoice.Status);
        var message = await db.Messages.SingleAsync(m => m.Id == invoice.SentInMessageId);
        Assert.Equal(MessageDirection.Outbound, message.Direction);
        Assert.Contains("Total: BDT 550", message.Body);
        Assert.Contains($"http://shop.test/pay/{link.Token}", message.Body);
    }

    [Fact]
    public async Task OtherShopsCannotInvoiceAndCancelledOrdersAreRejected()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using (var other = f.Db(2))
            await Assert.ThrowsAsync<BusinessRuleException>(() => Invoices(other).Generate(1));
        await using var db = f.Db();
        (await db.Orders.SingleAsync()).Status = OrderStatus.Cancelled;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Invoices(db).Generate(1));
    }

    [Fact]
    public async Task PublicPayPageWorksAnonymouslyAndHidesBadTokens()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        string token;
        await using (var db = f.Db())
        {
            var s = Invoices(db);
            token = (await s.CreateLink(await s.Generate(1), null, null)).Token;
        }
        using var anon = f.Client(null);
        var page = await anon.GetAsync($"/pay/{token}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("no-store", page.Headers.CacheControl!.ToString());
        Assert.Contains("Pay BDT 550", await page.Content.ReadAsStringAsync());
        var form = await MarketingFactory.Form(anon, $"/pay/{token}", new() { { "provider", "Bkash" }, { "senderPhone", "01711000000" } });
        Assert.Equal(HttpStatusCode.Redirect, (await anon.PostAsync($"/pay/{token}", form)).StatusCode);
        Assert.Contains("Payment received", await anon.GetStringAsync($"/pay/{token}"));
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/pay/" + new string('z', 32))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/Invoices")).StatusCode);
        using var marketer = f.Client("Marketer");
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.GetAsync("/Invoices")).StatusCode);
    }
}
