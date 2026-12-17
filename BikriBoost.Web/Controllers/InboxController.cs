using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Controllers;

[Authorize(Roles = "Owner,Moderator")]
public class InboxController(AppDbContext db, InboxService inbox, TimeProvider time) : MarketingController
{
    private const string DemoPageId = "demo-page";

    public async Task<IActionResult> Index(int? id, ChannelType? channel, ConversationStatus? status, string? q)
    {
        var query = db.Conversations.AsQueryable();
        if (channel.HasValue)
            query = query.Where(c => c.Channel!.Type == channel);
        if (status.HasValue)
            query = query.Where(c => c.Status == status);
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(c => c.Customer!.Name.Contains(q.Trim()) || (c.Customer.Phone != null && c.Customer.Phone.Contains(q.Trim())));
        var rows = await query.OrderByDescending(c => c.LastMessageAt).Take(100).Select(c => new ConversationRow(
            c.Id, c.Channel!.Type, c.Customer != null ? c.Customer.Name : "Unknown sender", c.Customer != null ? c.Customer.Phone : null, c.Status, c.LastMessageAt,
            c.Messages.Count(m => m.Direction == MessageDirection.Inbound && m.ReadAt == null),
            c.Messages.OrderByDescending(m => m.SentAt).Select(m => m.Body).FirstOrDefault(),
            c.AssignedToUser != null ? c.AssignedToUser.FullName : null)).ToListAsync();

        Conversation? selected = null;
        List<Order> orders = [];
        if (id.HasValue)
        {
            if (!await db.Conversations.AnyAsync(c => c.Id == id))
                return NotFound();
            await inbox.MarkRead(id.Value);
            selected = await db.Conversations.Include(c => c.Channel).Include(c => c.Customer).Include(c => c.AssignedToUser)
                .Include(c => c.Messages.OrderBy(m => m.SentAt)).ThenInclude(m => m.SentByUser).SingleAsync(c => c.Id == id);
            orders = await db.Orders.Where(o => o.ConversationId == id).OrderByDescending(o => o.CreatedAt).ToListAsync();
        }
        return View(new InboxIndex(rows, selected, orders,
            await db.CommentThreads.Include(c => c.Channel).OrderBy(c => c.ConvertedConversationId != null).ThenByDescending(c => c.PostedAt).Take(30).ToListAsync(),
            await db.Districts.OrderBy(d => d.NameEn).ToListAsync(),
            await db.Thanas.OrderBy(t => t.NameEn).ToListAsync(),
            await db.ProductVariants.Include(v => v.Product).OrderBy(v => v.Sku).ToListAsync(),
            await db.Users.Where(u => u.MerchantId == db.CurrentMerchantId && u.IsActive).OrderBy(u => u.FullName).ToListAsync(),
            channel, status, q));
    }

    [HttpPost]
    public async Task<IActionResult> Reply(int id, string body)
    {
        await inbox.Reply(id, body, UserId);
        return Ok();
    }
    [HttpPost]
    public async Task<IActionResult> Status(int id, ConversationStatus status)
    {
        await inbox.SetStatus(id, status);
        return Ok();
    }
    [HttpPost]
    public async Task<IActionResult> Assign(int id, string? userId)
    {
        await inbox.Assign(id, userId);
        return Ok();
    }
    [HttpPost]
    public async Task<IActionResult> OpenOrder(int id, string name, string phone, string address, int districtId, int? thanaId, int variantId, int quantity, decimal deliveryCharge, PaymentMethod paymentMethod)
    {
        var orderId = await inbox.OpenOrder(id, new ChatOrderInput(name, phone, address, districtId, thanaId, variantId, quantity, deliveryCharge, paymentMethod), UserId);
        var number = await db.Orders.Where(o => o.Id == orderId).Select(o => o.OrderNumber).SingleAsync();
        return Json(new { label = "Pending order created", reveal = number, note = "It is listed under Orders from this chat." });
    }
    [HttpPost]
    public async Task<IActionResult> ConvertComment(int id, string reply)
    {
        var conversationId = await inbox.ConvertComment(id, reply, UserId);
        return RedirectToAction("Index", new { id = conversationId });
    }
    [HttpPost]
    public async Task<IActionResult> HideComment(int id)
    {
        await inbox.ToggleHidden(id);
        return Ok();
    }

    // Local stand-in for platform webhooks: feeds a message or comment through the same ingest path.
    [HttpPost]
    public async Task<IActionResult> Simulate(ChannelType type, string sender, string? phone, string body)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var eventId = "sim-" + Guid.NewGuid().ToString("N");
        if (type == ChannelType.FacebookComments)
        {
            await inbox.IngestComment(new InboundComment(DemoPageId, "Demo Shop Page", "demo-post-1", eventId, sender, null, body, now));
            return Ok();
        }
        var thread = !string.IsNullOrWhiteSpace(phone) ? phone.Trim() : "sim-" + Rules.Text(sender, 150, "Sender name").ToLowerInvariant().Replace(' ', '-');
        var channelId = type == ChannelType.WhatsApp ? "demo-whatsapp" : type == ChannelType.Instagram ? "demo-instagram" : DemoPageId;
        var channelName = type switch { ChannelType.WhatsApp => "Demo Shop WhatsApp", ChannelType.Instagram => "@demoshop", _ => "Demo Shop Page" };
        var id = await inbox.Ingest(new InboundMessage(type, channelId, channelName, thread, sender, phone, body, eventId, now));
        return RedirectToAction("Index", new { id });
    }
}
