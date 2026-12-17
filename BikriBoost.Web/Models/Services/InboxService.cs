using System.Security.Cryptography;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Services;

public sealed record InboundMessage(ChannelType ChannelType, string ChannelExternalId, string ChannelName, string ThreadId, string SenderName, string? SenderPhone, string Body, string ExternalMessageId, DateTime SentAt, string? EntryRef = null);
public sealed record InboundComment(string PageExternalId, string PageName, string PostId, string CommentId, string AuthorName, string? AuthorId, string Body, DateTime PostedAt);
public sealed record ChatOrderInput(string Name, string Phone, string Address, int DistrictId, int? ThanaId, int VariantId, int Quantity, decimal DeliveryCharge, PaymentMethod PaymentMethod);

// Feature 1: one inbox per shop for Messenger, Instagram and WhatsApp chats and Facebook comments.
// Ingest methods are the integration point for platform webhooks; the local demo calls them from a simulator.
public sealed class InboxService(AppDbContext db, MarketingUnitOfWork work, OrderService orders, TimeProvider time)
{
    public const int MaxBody = 4000;

    public Task<int> Ingest(InboundMessage m) => work.Run(async () =>
    {
        Rules.Require(Enum.IsDefined(m.ChannelType) && m.ChannelType != ChannelType.FacebookComments, "Messages must come from Messenger, Instagram or WhatsApp.");
        var body = Rules.Text(m.Body, MaxBody, "Message");
        var externalId = Rules.Text(m.ExternalMessageId, 150, "Message ID");
        // Platforms retry webhooks; a message ID that was already stored is acknowledged without a duplicate.
        var existing = await db.Messages.Where(x => x.ExternalMessageId == externalId).Select(x => (int?)x.ConversationId).SingleOrDefaultAsync();
        if (existing.HasValue)
            return existing.Value;

        var channel = await Channel(m.ChannelType, m.ChannelExternalId, m.ChannelName);
        var threadId = Rules.Text(m.ThreadId, 150, "Thread ID");
        var conversation = await db.Conversations.Include(c => c.Customer).SingleOrDefaultAsync(c => c.ChannelId == channel.Id && c.ExternalThreadId == threadId);
        if (conversation == null)
        {
            conversation = new Conversation { Channel = channel, ExternalThreadId = threadId, EntryRef = Trim(m.EntryRef, 64) };
            db.Conversations.Add(conversation);
        }
        conversation.Customer ??= await Customer(Rules.Text(m.SenderName, 150, "Sender name"), m.SenderPhone ?? (m.ChannelType == ChannelType.WhatsApp ? threadId : null));
        var sentAt = m.SentAt == default ? Now : m.SentAt;
        conversation.Messages.Add(new Message { Direction = MessageDirection.Inbound, Body = body, ExternalMessageId = externalId, SentAt = sentAt });
        if (sentAt > conversation.LastMessageAt || conversation.Id == 0)
            conversation.LastMessageAt = sentAt;
        conversation.Status = ConversationStatus.Open;
        await db.SaveChangesAsync();
        return conversation.Id;
    });

    public Task<int> IngestComment(InboundComment c) => work.Run(async () =>
    {
        var channel = await Channel(ChannelType.FacebookComments, c.PageExternalId, c.PageName);
        var commentId = Rules.Text(c.CommentId, 150, "Comment ID");
        var existing = await db.CommentThreads.SingleOrDefaultAsync(t => t.ChannelId == channel.Id && t.ExternalCommentId == commentId);
        if (existing != null)
            return existing.Id;
        var thread = new CommentThread
        {
            Channel = channel,
            ExternalPostId = Rules.Text(c.PostId, 150, "Post ID"),
            ExternalCommentId = commentId,
            AuthorName = Rules.Text(c.AuthorName, 150, "Author"),
            AuthorExternalId = Trim(c.AuthorId, 100),
            Body = Rules.Text(c.Body, MaxBody, "Comment"),
            PostedAt = c.PostedAt == default ? Now : c.PostedAt
        };
        db.CommentThreads.Add(thread);
        await db.SaveChangesAsync();
        return thread.Id;
    });

    public Task<int> Reply(int conversationId, string body, string userId) => work.Run(async () =>
    {
        var conversation = await Get(conversationId);
        var text = Rules.Text(body, 2000, "Reply");
        conversation.Messages.Add(new Message { Direction = MessageDirection.Outbound, Body = text, SentByUserId = userId, SentAt = Now, ExternalMessageId = Simulated() });
        await MarkInboundRead(conversation.Id);
        conversation.LastMessageAt = Now;
        // Waiting for the customer; the next inbound message reopens it.
        conversation.Status = ConversationStatus.Pending;
        return conversation.Id;
    });

    public Task<int> MarkRead(int conversationId) => work.Run(async () =>
    {
        await Get(conversationId);
        await MarkInboundRead(conversationId);
        return conversationId;
    });

    public Task<int> SetStatus(int conversationId, ConversationStatus status) => work.Run(async () =>
    {
        Rules.Require(Enum.IsDefined(status), "Unknown status.");
        var conversation = await Get(conversationId);
        conversation.Status = status;
        return conversationId;
    });

    public Task<int> Assign(int conversationId, string? userId) => work.Run(async () =>
    {
        var conversation = await Get(conversationId);
        if (!string.IsNullOrEmpty(userId))
            Rules.Require(await db.Users.AnyAsync(u => u.Id == userId && u.MerchantId == db.CurrentMerchantId && u.IsActive), "Staff member not found in your shop.");
        conversation.AssignedToUserId = string.IsNullOrEmpty(userId) ? null : userId;
        return conversationId;
    });

    // Messenger's private reply turns a public comment into a one-to-one chat on the same Page.
    public Task<int> ConvertComment(int commentId, string reply, string userId) => work.Run(async () =>
    {
        var comment = await db.CommentThreads.Include(c => c.Channel).SingleOrDefaultAsync(c => c.Id == commentId) ?? throw new BusinessRuleException("Comment not found.");
        Rules.Require(comment.ConvertedConversationId == null, "This comment already has a private conversation.");
        var text = Rules.Text(reply, 2000, "Private reply");
        var messenger = await Channel(ChannelType.Messenger, comment.Channel!.ExternalId, comment.Channel.Name);
        var conversation = new Conversation { Channel = messenger, ExternalThreadId = $"comment-{comment.ExternalCommentId}", Status = ConversationStatus.Pending, LastMessageAt = Now };
        conversation.Customer = await Customer(comment.AuthorName, null);
        conversation.Messages.Add(new Message { Direction = MessageDirection.Inbound, Body = comment.Body, SentAt = comment.PostedAt, ReadAt = Now, ExternalMessageId = $"comment-{comment.ExternalCommentId}" });
        conversation.Messages.Add(new Message { Direction = MessageDirection.Outbound, Body = text, SentAt = Now, SentByUserId = userId, ExternalMessageId = Simulated() });
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        comment.ConvertedConversationId = conversation.Id;
        return conversation.Id;
    });

    public Task<int> ToggleHidden(int commentId) => work.Run(async () =>
    {
        var comment = await db.CommentThreads.SingleOrDefaultAsync(c => c.Id == commentId) ?? throw new BusinessRuleException("Comment not found.");
        comment.IsHidden = !comment.IsHidden;
        return commentId;
    });

    // Opens a Pending order from a chat through Feature 2's OrderService, so order numbers, customer matching,
    // pricing and history follow the same rules everywhere. Confirmation, stock reservation and payment stay with Features 4 and 5.
    public async Task<int> OpenOrder(int conversationId, ChatOrderInput input, string userId)
    {
        var conversation = await db.Conversations.Include(c => c.Channel).SingleOrDefaultAsync(c => c.Id == conversationId) ?? throw new BusinessRuleException("Conversation not found in your inbox.");
        Rules.Require(Enum.IsDefined(input.PaymentMethod), "Unknown payment method.");
        var variant = await db.ProductVariants.SingleOrDefaultAsync(v => v.Id == input.VariantId) ?? throw new BusinessRuleException("Product not found in your catalog.");
        Rules.Require(!variant.IsLockedOut && variant.Available >= input.Quantity, $"Only {Math.Max(0, variant.Available)} of {variant.Sku} available.");

        Order order;
        try
        {
            order = await orders.CreateAsync(new NewOrderInput
            {
                Name = input.Name, Phone = input.Phone, Address = input.Address, DistrictId = input.DistrictId, ThanaId = input.ThanaId,
                DeliveryCharge = input.DeliveryCharge, Items = [new NewOrderLine { ProductVariantId = input.VariantId, Quantity = input.Quantity }]
            }, userId);
        }
        catch (RuleViolationException e)
        {
            throw new BusinessRuleException(e.Message);
        }

        return await work.Run(async () =>
        {
            var created = await db.Orders.Include(o => o.StatusHistory).SingleAsync(o => o.Id == order.Id);
            created.ConversationId = conversation.Id;
            created.PaymentMethod = input.PaymentMethod;
            foreach (var h in created.StatusHistory)
                h.Note = $"Created from {conversation.Channel!.Type} conversation #{conversation.Id}";
            var chat = await db.Conversations.SingleAsync(c => c.Id == conversation.Id);
            chat.CustomerId ??= created.CustomerId;
            // A Messenger m.me ref that matches a Feature 21 tracked link credits that campaign.
            if (conversation.EntryRef != null && await db.TrackedLinks.SingleOrDefaultAsync(l => l.Code == conversation.EntryRef) is { } link)
                db.Attributions.Add(new Attribution { OrderId = created.Id, TrackedLinkId = link.Id, CampaignId = link.CampaignId, Source = AttributionSource.MessengerRef });
            return created.Id;
        });
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private static string Simulated() => "simulated-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    private static string? Trim(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(max, value.Trim().Length)];

    private async Task<Conversation> Get(int id) =>
        await db.Conversations.SingleOrDefaultAsync(c => c.Id == id) ?? throw new BusinessRuleException("Conversation not found in your inbox.");

    private Task MarkInboundRead(int conversationId) =>
        db.Messages.Where(m => m.ConversationId == conversationId && m.Direction == MessageDirection.Inbound && m.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ReadAt, Now));

    private async Task<Channel> Channel(ChannelType type, string externalId, string name)
    {
        externalId = Rules.Text(externalId, 100, "Channel ID");
        var channel = db.Channels.Local.SingleOrDefault(c => c.Type == type && c.ExternalId == externalId)
            ?? await db.Channels.SingleOrDefaultAsync(c => c.Type == type && c.ExternalId == externalId);
        if (channel == null)
        {
            channel = new Channel { Type = type, ExternalId = externalId, Name = Rules.Text(name, 150, "Channel name") };
            db.Channels.Add(channel);
        }
        Rules.Require(channel.IsActive, "This channel is disconnected.");
        return channel;
    }

    private async Task<Customer> Customer(string name, string? rawPhone)
    {
        string? phone = null;
        try { phone = rawPhone == null ? null : CampaignService.Phone(rawPhone); }
        catch (BusinessRuleException) { }
        if (phone != null && await db.Customers.FirstOrDefaultAsync(c => c.Phone == phone) is { } known)
            return known;
        var customer = new Customer { Name = name.Trim()[..Math.Min(150, name.Trim().Length)], Phone = phone };
        db.Customers.Add(customer);
        return customer;
    }
}
