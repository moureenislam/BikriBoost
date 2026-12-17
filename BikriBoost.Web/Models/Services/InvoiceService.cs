using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Services;

public sealed record PayPage(PaymentLink Link, Invoice Invoice, string ShopName, string? ShopPhone, decimal PaidSoFar);

// Feature 3: invoices are snapshots of an order's lines and totals; pay links collect all or part of what is due.
// A paid link records a pending PaymentClaim; verifying the money and unlocking the order stay with Feature 4.
public sealed class InvoiceService(AppDbContext db, MarketingUnitOfWork work, TimeProvider time)
{
    private static readonly Regex TokenShape = new("^[A-Za-z0-9_-]{32}$", RegexOptions.Compiled);

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');

    // Reuses the open invoice while the order totals are unchanged; otherwise cancels it and issues a new one.
    public Task<int> Generate(int orderId) => work.Run(async () =>
    {
        var order = await db.Orders.Include(o => o.Items).ThenInclude(i => i.ProductVariant!).ThenInclude(v => v.Product)
            .SingleOrDefaultAsync(o => o.Id == orderId) ?? throw new BusinessRuleException("Order not found in your shop.");
        Rules.Require(order.Status is not (OrderStatus.Cancelled or OrderStatus.Returned), "Cancelled or returned orders cannot be invoiced.");
        Rules.Require(order.Items.Count > 0, "The order has no items.");
        var current = await db.Invoices.Include(i => i.PaymentLinks).Where(i => i.OrderId == orderId && i.Status != InvoiceStatus.Cancelled).OrderByDescending(i => i.Id).FirstOrDefaultAsync();
        if (current != null)
        {
            if (current.Total == order.Total && current.Subtotal == order.Subtotal && current.DeliveryCharge == order.DeliveryCharge && current.Discount == order.Discount)
                return current.Id;
            Rules.Require(current.Status != InvoiceStatus.Paid && current.PaymentLinks.All(l => l.Status != PaymentLinkStatus.Paid),
                "The order changed after a payment was made on its invoice. Settle the difference with the shop owner instead.");
            current.Status = InvoiceStatus.Cancelled;
            foreach (var l in current.PaymentLinks.Where(l => l.Status == PaymentLinkStatus.Active))
                l.Status = PaymentLinkStatus.Cancelled;
        }
        var invoice = new Invoice
        {
            OrderId = order.Id,
            InvoiceNumber = await NextNumber(),
            Status = InvoiceStatus.Draft,
            Subtotal = order.Subtotal,
            DeliveryCharge = order.DeliveryCharge,
            Discount = order.Discount,
            Total = order.Total,
            Lines = order.Items.Select(i => new InvoiceLine
            {
                Description = Describe(i.ProductVariant),
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice,
                LineTotal = i.LineTotal
            }).ToList()
        };
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice.Id;
    });

    // Sends the invoice into the order's chat (Feature 1) when there is one; otherwise it is just marked as sent.
    public Task<int> Send(int invoiceId, string baseUrl, string userId) => work.Run(async () =>
    {
        var invoice = await Get(invoiceId);
        Rules.Require(invoice.Status is InvoiceStatus.Draft or InvoiceStatus.Sent, $"A {invoice.Status} invoice cannot be sent.");
        var order = await db.Orders.SingleAsync(o => o.Id == invoice.OrderId);
        var link = invoice.PaymentLinks.Where(l => l.Status == PaymentLinkStatus.Active && l.ExpiresAt > Now).OrderByDescending(l => l.Id).FirstOrDefault();
        if (order.ConversationId.HasValue)
        {
            var body = $"Invoice {invoice.InvoiceNumber} for order {order.OrderNumber}\n"
                + string.Join("\n", invoice.Lines.Select(l => $"{l.Quantity} × {l.Description} = BDT {l.LineTotal:N0}"))
                + (invoice.DeliveryCharge > 0 ? $"\nDelivery: BDT {invoice.DeliveryCharge:N0}" : "")
                + (invoice.Discount > 0 ? $"\nDiscount: -BDT {invoice.Discount:N0}" : "")
                + $"\nTotal: BDT {invoice.Total:N0}"
                + (link != null ? $"\nPay BDT {link.Amount:N0} here: {baseUrl}/pay/{link.Token}" : "");
            var message = new Message { ConversationId = order.ConversationId.Value, Direction = MessageDirection.Outbound, Body = body, SentByUserId = userId, SentAt = Now, ExternalMessageId = "simulated-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() };
            db.Messages.Add(message);
            await db.SaveChangesAsync();
            invoice.SentInMessageId = message.Id;
        }
        invoice.Status = InvoiceStatus.Sent;
        return invoice.Id;
    });

    public static decimal Due(Invoice invoice) => Math.Max(0, invoice.Total - invoice.PaymentLinks.Where(l => l.Status == PaymentLinkStatus.Paid).Sum(l => l.Amount));

    // One active link per invoice. The amount defaults to everything still due; a smaller amount works as an advance.
    public Task<PaymentLink> CreateLink(int invoiceId, decimal? amount, PaymentProvider? provider) => work.Run(async () =>
    {
        var invoice = await Get(invoiceId);
        Rules.Require(invoice.Status is InvoiceStatus.Draft or InvoiceStatus.Sent, $"A {invoice.Status} invoice cannot take payments.");
        Rules.Require(provider == null || Enum.IsDefined(provider.Value), "Unknown payment provider.");
        var due = Due(invoice);
        var value = decimal.Round(amount ?? due, 2);
        Rules.Require(value > 0 && value <= due, $"Amount must be more than 0 and at most the BDT {due:N2} still due.");
        foreach (var old in invoice.PaymentLinks.Where(l => l.Status == PaymentLinkStatus.Active))
            old.Status = PaymentLinkStatus.Cancelled;
        var hours = await db.Merchants.Where(m => m.Id == invoice.MerchantId).Select(m => m.PaymentLinkValidHours).SingleAsync();
        var link = new PaymentLink { Invoice = invoice, Token = NewToken(), Provider = provider, Amount = value, Status = PaymentLinkStatus.Active, ExpiresAt = Now.AddHours(Math.Max(1, hours)) };
        db.PaymentLinks.Add(link);
        return link;
    });

    public Task<int> CancelLink(int linkId) => work.Run(async () =>
    {
        var link = await db.PaymentLinks.SingleOrDefaultAsync(l => l.Id == linkId) ?? throw new BusinessRuleException("Payment link not found.");
        Rules.Require(link.Status == PaymentLinkStatus.Active, $"A {link.Status} link cannot be cancelled.");
        link.Status = PaymentLinkStatus.Cancelled;
        return linkId;
    });

    // Lazy expiry, run whenever links are listed or opened.
    public Task<int> ExpireDue(bool allShops = false)
    {
        var now = Now;
        var links = allShops ? db.PaymentLinks.IgnoreQueryFilters() : db.PaymentLinks;
        return links.Where(l => l.Status == PaymentLinkStatus.Active && l.ExpiresAt <= now).ExecuteUpdateAsync(s => s.SetProperty(l => l.Status, PaymentLinkStatus.Expired));
    }

    public async Task<PayPage?> Public(string? token)
    {
        if (token == null || !TokenShape.IsMatch(token))
            return null;
        await ExpireDue(allShops: true);
        var link = await db.PaymentLinks.IgnoreQueryFilters().AsNoTrackingWithIdentityResolution()
            .Include(l => l.Invoice!).ThenInclude(i => i.Lines)
            .Include(l => l.Invoice!).ThenInclude(i => i.PaymentLinks)
            .Include(l => l.Invoice!).ThenInclude(i => i.Order)
            .SingleOrDefaultAsync(l => l.Token == token);
        if (link?.Invoice == null)
            return null;
        var merchant = await db.Merchants.AsNoTracking().SingleOrDefaultAsync(m => m.Id == link.MerchantId && m.IsActive);
        if (merchant == null)
            return null;
        return new PayPage(link, link.Invoice, merchant.Name, merchant.Phone, link.Invoice.PaymentLinks.Where(l => l.Status == PaymentLinkStatus.Paid).Sum(l => l.Amount));
    }

    // Local stand-in for the bKash/Nagad checkout callback. The claim stays Pending for the owner to verify (Feature 4).
    public Task<PaymentClaim> PaySimulated(string token, PaymentProvider provider, string senderPhone) => work.Run(async () =>
    {
        Rules.Require(TokenShape.IsMatch(token ?? ""), "Payment link not found.");
        Rules.Require(Enum.IsDefined(provider), "Choose bKash or Nagad.");
        var phone = CampaignService.Phone(senderPhone ?? "");
        var link = await db.PaymentLinks.IgnoreQueryFilters().Include(l => l.Invoice!).ThenInclude(i => i.PaymentLinks).SingleOrDefaultAsync(l => l.Token == token)
            ?? throw new BusinessRuleException("Payment link not found.");
        Rules.Require(await db.Merchants.AnyAsync(m => m.Id == link.MerchantId && m.IsActive), "Payment link not found.");
        Rules.Require(link.Status == PaymentLinkStatus.Active && link.ExpiresAt > Now, "This payment link is no longer active. Ask the shop for a new one.");
        Rules.Require(link.Provider == null || link.Provider == provider, $"This link only accepts {link.Provider}.");
        var invoice = link.Invoice!;
        Rules.Require(invoice.Status is InvoiceStatus.Draft or InvoiceStatus.Sent, "This invoice no longer accepts payments.");
        // Same rule as Feature 4: one payment per order waits for the owner's check at a time.
        Rules.Require(!await db.PaymentClaims.IgnoreQueryFilters().AnyAsync(c => c.MerchantId == link.MerchantId && c.OrderId == invoice.OrderId && c.Status == PaymentClaimStatus.Pending),
            "An earlier payment for this order is still being checked by the shop. Please try again after it is confirmed.");

        var trx = "SIM" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5));
        link.Status = PaymentLinkStatus.Paid;
        link.PaidAt = Now;
        link.Provider = provider;
        link.GatewayPaymentId = trx;
        var claim = new PaymentClaim { MerchantId = link.MerchantId, OrderId = invoice.OrderId, Provider = provider, TrxId = trx, Amount = link.Amount, Source = PaymentClaimSource.GatewayCallback, Status = PaymentClaimStatus.Pending, SenderPhone = phone, PaymentLink = link };
        db.PaymentClaims.Add(claim);
        if (Due(invoice) == 0)
            invoice.Status = InvoiceStatus.Paid;
        return claim;
    });

    public Task<Invoice?> Find(int id) => db.Invoices.Include(i => i.Lines).Include(i => i.PaymentLinks).Include(i => i.Order).SingleOrDefaultAsync(i => i.Id == id);

    private async Task<Invoice> Get(int id) => await Find(id) ?? throw new BusinessRuleException("Invoice not found in your shop.");

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private static string Describe(ProductVariant? v)
    {
        if (v == null)
            return "Item";
        var options = string.Join(" / ", new[] { v.Size, v.Color }.Where(o => !string.IsNullOrWhiteSpace(o)));
        var text = $"{v.Product?.Name ?? v.Sku}{(options.Length > 0 ? $" ({options})" : "")} · {v.Sku}";
        return text[..Math.Min(200, text.Length)];
    }

    // INV-yyMMdd-0001, numbered per shop per Bangladesh day.
    private async Task<string> NextNumber()
    {
        var prefix = $"INV-{BusinessTime.Local(Now):yyMMdd}-";
        var count = await db.Invoices.CountAsync(i => i.InvoiceNumber.StartsWith(prefix));
        while (true)
        {
            var number = prefix + (++count).ToString("0000");
            if (!await db.Invoices.AnyAsync(i => i.InvoiceNumber == number))
                return number;
        }
    }
}
