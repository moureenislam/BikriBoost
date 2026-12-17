using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Services;

public sealed record TrackingStep(ShipmentStatus Status, string? Description, DateTime OccurredAt);
public sealed record TrackingItem(string Name, int Quantity);
public sealed record TrackingPage(string ShopName, string? ShopPhone, string Accent, int? LogoAssetId, string OrderNumber, string CustomerName, string District,
    string Courier, string ConsignmentId, ShipmentStatus Status, decimal CashToCollect, List<TrackingItem> Items, List<TrackingStep> Events, DateTime? LinkExpiresAt);

// Feature 10: a public, shop-branded tracking page opened by an unguessable token.
// Only the token's SHA-256 hash is stored, and the page never shows the full address or phone.
public sealed class TrackingService(AppDbContext db, MarketingUnitOfWork work, TimeProvider time)
{
    public static readonly ShipmentStatus[] Journey = [ShipmentStatus.Booked, ShipmentStatus.PickedUp, ShipmentStatus.InTransit, ShipmentStatus.Delivered];
    private static readonly Regex TokenShape = new("^[A-Za-z0-9_-]{32}$", RegexOptions.Compiled);
    private static readonly Regex HexColour = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');

    // Allowed courier status moves. Delivered, Returned and Cancelled are final.
    public static bool CanMove(ShipmentStatus from, ShipmentStatus to) => from switch
    {
        ShipmentStatus.Booked => to is ShipmentStatus.PickedUp or ShipmentStatus.Cancelled,
        ShipmentStatus.PickedUp => to is ShipmentStatus.InTransit or ShipmentStatus.Returned,
        ShipmentStatus.InTransit => to is ShipmentStatus.InTransit or ShipmentStatus.Delivered or ShipmentStatus.Returned,
        _ => false
    };

    // "Rahima Khatun" becomes "Rahima K." so the public page confirms the parcel without exposing the full name.
    public static string MaskName(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch { 0 => "Customer", 1 => parts[0], _ => $"{parts[0]} {char.ToUpperInvariant(parts[^1][0])}." };
    }

    // Issuing a new link revokes the previous one, so only the latest link sent to the customer works.
    public Task<string> Issue(int shipmentId) => work.Run(async () =>
    {
        var shipment = await db.Shipments.SingleOrDefaultAsync(s => s.Id == shipmentId) ?? throw new BusinessRuleException("Shipment not found in your shop.");
        Rules.Require(shipment.Status is not ShipmentStatus.Cancelled, "Cancelled shipments cannot be tracked.");
        var now = Now;
        await db.TrackingTokens.Where(t => t.ShipmentId == shipmentId && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
        var token = NewToken();
        db.TrackingTokens.Add(new TrackingToken { ShipmentId = shipmentId, TokenHash = Hash(token) });
        return token;
    });

    public Task<int> Revoke(int tokenId) => work.Run(async () =>
    {
        var token = await db.TrackingTokens.SingleOrDefaultAsync(t => t.Id == tokenId) ?? throw new BusinessRuleException("Tracking link not found.");
        Rules.Require(token.RevokedAt == null, "This link is already revoked.");
        token.RevokedAt = Now;
        return tokenId;
    });

    // A manual courier update; webhooks and polling (Features 8/9) would call the same method with their own source.
    public Task<int> AddEvent(int shipmentId, ShipmentStatus status, string? description, ShipmentEventSource source = ShipmentEventSource.Manual) => work.Run(async () =>
    {
        Rules.Require(Enum.IsDefined(status) && Enum.IsDefined(source), "Unknown shipment status.");
        var shipment = await db.Shipments.SingleOrDefaultAsync(s => s.Id == shipmentId) ?? throw new BusinessRuleException("Shipment not found in your shop.");
        Rules.Require(CanMove(shipment.Status, status), $"A {shipment.Status} parcel cannot move to {status}.");
        Rules.Require((description?.Length ?? 0) <= 300, "Description must be at most 300 characters.");
        var now = Now;
        shipment.Status = status;
        if (status == ShipmentStatus.Delivered)
            shipment.DeliveredAt = now;
        db.ShipmentEvents.Add(new ShipmentEvent { ShipmentId = shipmentId, Status = status, RawStatus = status.ToString(), Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(), Source = source, OccurredAt = now });
        return shipmentId;
    });

    // Public lookup. Every failure returns null so an invalid, revoked or expired token looks the same.
    public async Task<TrackingPage?> Lookup(string? token)
    {
        if (token == null || !TokenShape.IsMatch(token))
            return null;
        var hash = Hash(token);
        var t = await db.TrackingTokens.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash);
        if (t == null || t.RevokedAt != null)
            return null;
        var merchant = await db.Merchants.AsNoTracking().SingleOrDefaultAsync(m => m.Id == t.MerchantId && m.IsActive);
        if (merchant == null)
            return null;
        var shipment = await db.Shipments.IgnoreQueryFilters().AsNoTracking()
            .Include(s => s.Courier).Include(s => s.Events)
            .Include(s => s.Order!).ThenInclude(o => o.District)
            .Include(s => s.Order!).ThenInclude(o => o.Items).ThenInclude(i => i.ProductVariant!).ThenInclude(v => v.Product)
            .SingleOrDefaultAsync(s => s.Id == t.ShipmentId && s.MerchantId == t.MerchantId);
        if (shipment?.Order == null)
            return null;
        var expires = ExpiresAt(t, shipment, merchant);
        if (expires.HasValue && expires <= Now)
            return null;
        var kit = await db.BrandKits.IgnoreQueryFilters().AsNoTracking().Include(k => k.LogoAsset)
            .Where(k => k.MerchantId == t.MerchantId && k.IsActive).OrderByDescending(k => k.Id).FirstOrDefaultAsync();
        var accent = kit?.Palette.Split(',').Select(c => c.Trim()).FirstOrDefault(c => HexColour.IsMatch(c)) ?? "#195B43";
        var logo = kit?.LogoAsset is { CheckResult: BrandCheckResult.Pass } l ? l.Id : (int?)null;
        var order = shipment.Order;
        var events = shipment.Events.OrderBy(e => e.OccurredAt).Select(e => new TrackingStep(e.Status, e.Description, e.OccurredAt)).ToList();
        if (events.Count == 0)
            events.Add(new TrackingStep(ShipmentStatus.Booked, "Parcel booked with the courier", shipment.BookedAt));
        var due = order.PaymentMethod == PaymentMethod.Cod && shipment.Status is not (ShipmentStatus.Delivered or ShipmentStatus.Returned or ShipmentStatus.Cancelled)
            ? Math.Max(0, order.Total - order.AdvancePaid) : 0;
        return new TrackingPage(merchant.Name, merchant.Phone, accent, logo, order.OrderNumber, MaskName(order.ShippingName), order.District?.NameEn ?? "",
            shipment.Courier?.Name ?? "Courier", shipment.ConsignmentId, shipment.Status, due,
            order.Items.Select(i => new TrackingItem(i.ProductVariant?.Product?.Name ?? i.ProductVariant?.Sku ?? "Item", i.Quantity)).ToList(), events, expires);
    }

    public async Task<int?> LogoFor(string? token) => (await Lookup(token))?.LogoAssetId;

    // Links work until the parcel is finished, then for the shop's configured number of days.
    public static DateTime? ExpiresAt(TrackingToken token, Shipment shipment, Merchant merchant)
    {
        DateTime? finished = shipment.Status switch
        {
            ShipmentStatus.Delivered => shipment.DeliveredAt ?? shipment.Events.Where(e => e.Status == ShipmentStatus.Delivered).Select(e => (DateTime?)e.OccurredAt).Max(),
            ShipmentStatus.Returned or ShipmentStatus.Cancelled => shipment.Events.Select(e => (DateTime?)e.OccurredAt).Max() ?? shipment.BookedAt,
            _ => null
        };
        var afterFinish = finished?.AddDays(merchant.TrackingLinkDaysAfterDelivery);
        if (token.ExpiresAt.HasValue && (afterFinish == null || token.ExpiresAt < afterFinish))
            return token.ExpiresAt;
        return afterFinish;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
