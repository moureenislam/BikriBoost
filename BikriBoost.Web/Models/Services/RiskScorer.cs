using System.Text.Json;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 6 · Fake-Order Scoring. Our own points system, not an imported package.
///
///   past returned orders from this phone at this shop    +30 each (max 60)
///   active registry reports from other shops (F7)         +25 each (max 50)
///   first order from this phone and outside Dhaka         +20
///   order value over Tk 3,000                             +15  (over Tk 6,000: +25)
///
///   0–29 Low · 30–59 Medium · 60+ High (the High limit is a merchant setting, default 60)
///
/// High → the order is locked until an advance (the delivery charge, at least Tk 100) is verified (F4),
/// or the owner overrides the lock with a written reason.
/// Registry refusals ≥ the merchant's COD refusal limit → cash on delivery is disabled: full advance required.
/// </summary>
public class RiskScorer(AppDbContext db, FraudRegistryService registry)
{
    public const int Medium = 30;
    public const decimal MinimumAdvance = 100m;

    public record Factor(string Reason, int Points);

    public static RiskLevel LevelFor(int score, int highLimit) =>
        score >= highLimit ? RiskLevel.High : score >= Medium ? RiskLevel.Medium : RiskLevel.Low;

    /// <summary>Scores a new order and sets its advance requirement. Call before the first SaveChanges.</summary>
    public async Task<RiskAssessment> AssessAsync(Order order)
    {
        var merchant = await db.Merchants.FirstAsync(m => m.Id == order.MerchantId);
        var factors = new List<Factor>();

        var samePhone = db.Orders.Where(o => o.ShippingPhone == order.ShippingPhone && o.Id != order.Id);

        var pastReturns = await samePhone.CountAsync(o => o.Status == OrderStatus.Returned);
        if (pastReturns > 0)
            factors.Add(new($"{pastReturns} earlier order(s) from this number were returned", Math.Min(60, pastReturns * 30)));

        var lookup = await registry.LookupAsync(order.ShippingPhone, excludeMerchantId: order.MerchantId);
        if (lookup.ActiveReports > 0)
            factors.Add(new($"Number matches {lookup.ActiveReports} fraud report(s) from {lookup.Shops} other shop(s)",
                Math.Min(50, lookup.ActiveReports * 25)));

        var district = await db.Districts.Where(d => d.Id == order.DistrictId).Select(d => d.NameEn).FirstOrDefaultAsync();
        if (!await samePhone.AnyAsync() && district != "Dhaka")
            factors.Add(new("First order from this number, delivery outside Dhaka", 20));

        if (order.Total > 6000) factors.Add(new("Order value over Tk 6,000", 25));
        else if (order.Total > 3000) factors.Add(new("Order value over Tk 3,000", 15));

        var score = factors.Sum(f => f.Points);
        var level = LevelFor(score, merchant.HighRiskScore);

        // Advance rules
        var codDisabled = lookup.Refusals >= merchant.CodRefusalLimit;
        if (codDisabled)
        {
            factors.Add(new($"COD disabled: {lookup.Refusals} refusals reported by other shops (limit {merchant.CodRefusalLimit})", 0));
            order.AdvanceRequired = order.Total;
        }
        else if (level == RiskLevel.High)
        {
            order.AdvanceRequired = Math.Max(MinimumAdvance, order.DeliveryCharge);
        }
        order.IsLockedForAdvance = order.AdvanceRequired > 0;

        var assessment = new RiskAssessment
        {
            MerchantId = order.MerchantId,
            Order = order,
            Score = score,
            Level = level,
            FactorsJson = JsonSerializer.Serialize(factors),
        };
        db.RiskAssessments.Add(assessment);
        return assessment;
    }

    /// <summary>The owner may unlock a risky order with a written reason (e.g. a known repeat buyer).</summary>
    public async Task OverrideAsync(int orderId, string reason, string userId)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10)
            throw new RuleViolationException("Write a reason of at least 10 characters to override the risk lock.");

        var assessment = await db.RiskAssessments.Include(r => r.Order).FirstOrDefaultAsync(r => r.OrderId == orderId)
            ?? throw new RuleViolationException("This order has no risk assessment.");
        if (assessment.Order!.Status is not (OrderStatus.Pending or OrderStatus.Confirmed))
            throw new RuleViolationException("Only an order that has not been dispatched can be overridden.");
        if (!assessment.Order.IsLockedForAdvance)
            throw new RuleViolationException("This order is not locked.");

        assessment.OverriddenByUserId = userId;
        assessment.OverrideReason = reason.Trim();
        assessment.Order.IsLockedForAdvance = false;
        await db.SaveChangesAsync();
    }

    /// <summary>The advance this assessment demands (0 when none, or when the owner overrode it).</summary>
    public static decimal RequiredAdvance(RiskAssessment a, Order order)
    {
        if (a.OverrideReason is not null) return 0;
        if (ReadFactors(a).Any(f => f.Reason.StartsWith("COD disabled"))) return order.Total;
        return a.Level == RiskLevel.High ? Math.Max(MinimumAdvance, order.DeliveryCharge) : 0;
    }

    public static List<Factor> ReadFactors(RiskAssessment a) =>
        JsonSerializer.Deserialize<List<Factor>>(a.FactorsJson) ?? [];
}
