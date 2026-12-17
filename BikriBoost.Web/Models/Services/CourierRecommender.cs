using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Services;

public enum EvidenceSource { District, ShopHistory, Division, NotEnough }
public sealed record CourierHistory(int Delivered, int Returned, decimal? AvgDeliveryHours)
{
    public int Parcels => Delivered + Returned;
    public decimal SuccessRate => Parcels == 0 ? 0 : (decimal)Delivered / Parcels;
}
public sealed record CourierOption(Courier Courier, EvidenceSource Source, CourierHistory? Evidence, CourierHistory Shop, string Reason);
public sealed record CourierAdvice(District District, int MinimumParcels, List<CourierOption> Ranked)
{
    public CourierOption? Best => Ranked.FirstOrDefault(o => o.Source != EvidenceSource.NotEnough);
}

// Feature 8: suggests a courier per district from delivered and returned parcels.
// Evidence, in order: platform-wide history for the district, this shop's own parcels there, then the whole division.
// A source counts only with at least the shop's MinParcelsForRecommendation parcels, so a lucky few deliveries do not win.
public sealed class CourierRecommender(AppDbContext db)
{
    public static List<CourierOption> Rank(IEnumerable<CourierOption> options) =>
        options.OrderBy(o => o.Source == EvidenceSource.NotEnough)
            .ThenByDescending(o => o.Evidence?.SuccessRate ?? 0)
            .ThenBy(o => o.Evidence?.AvgDeliveryHours ?? decimal.MaxValue)
            .ThenBy(o => o.Courier.Name).ToList();

    public static CourierOption Choose(Courier courier, CourierHistory? district, CourierHistory shop, CourierHistory? division, string divisionName, int minimum)
    {
        if (district != null && district.Parcels >= minimum)
            return new(courier, EvidenceSource.District, district, shop, Describe(district, "in this district across BikriBoost shops"));
        if (shop.Parcels >= minimum)
            return new(courier, EvidenceSource.ShopHistory, shop, shop, Describe(shop, "from your own shop in this district"));
        if (division != null && division.Parcels >= minimum)
            return new(courier, EvidenceSource.Division, division, shop, Describe(division, $"across {divisionName} division (not enough district data)"));
        var seen = Math.Max(district?.Parcels ?? 0, Math.Max(shop.Parcels, division?.Parcels ?? 0));
        return new(courier, EvidenceSource.NotEnough, null, shop, $"Only {seen} finished parcels on record; {minimum} are needed for a suggestion.");
    }

    private static string Describe(CourierHistory h, string scope) =>
        $"{h.SuccessRate:P0} delivered of {h.Parcels:N0} parcels {scope}" + (h.AvgDeliveryHours.HasValue ? $", about {h.AvgDeliveryHours:0} hours on average." : ".");

    public async Task<CourierAdvice> Recommend(int districtId)
    {
        var district = await db.Districts.SingleOrDefaultAsync(d => d.Id == districtId) ?? throw new BusinessRuleException("District not found.");
        var minimum = Math.Max(1, await db.Merchants.Where(m => m.Id == db.CurrentMerchantId).Select(m => m.MinParcelsForRecommendation).SingleOrDefaultAsync());
        var couriers = await db.Couriers.Where(c => c.IsActive).ToListAsync();
        var stats = await db.DeliveryStats.Where(s => s.District!.Division == district.Division).ToListAsync();
        // This shop's finished parcels in the district (tenant-filtered).
        var own = await db.Shipments.Where(s => s.Order!.DistrictId == districtId && (s.Status == ShipmentStatus.Delivered || s.Status == ShipmentStatus.Returned))
            .GroupBy(s => s.CourierId).Select(g => new { CourierId = g.Key, Delivered = g.Count(s => s.Status == ShipmentStatus.Delivered), Returned = g.Count(s => s.Status == ShipmentStatus.Returned) }).ToListAsync();

        var options = couriers.Select(c =>
        {
            var d = stats.SingleOrDefault(s => s.DistrictId == districtId && s.CourierId == c.Id);
            var inDivision = stats.Where(s => s.CourierId == c.Id).ToList();
            var divisionHistory = inDivision.Count == 0 ? null : new CourierHistory(inDivision.Sum(s => s.Delivered), inDivision.Sum(s => s.Returned),
                inDivision.Sum(s => s.Delivered) == 0 ? null : Math.Round(inDivision.Sum(s => s.AvgDeliveryHours * s.Delivered) / inDivision.Sum(s => s.Delivered), 1));
            var mine = own.SingleOrDefault(o => o.CourierId == c.Id);
            return Choose(c, d == null ? null : new CourierHistory(d.Delivered, d.Returned, d.AvgDeliveryHours),
                new CourierHistory(mine?.Delivered ?? 0, mine?.Returned ?? 0, null), divisionHistory, district.Division, minimum);
        });
        return new CourierAdvice(district, minimum, Rank(options));
    }
}
