using System.Security.Cryptography;
using System.Text;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 7 · Shared Cross-Merchant Fraud Registry.
/// Shops warn each other about numbers that refused parcels or placed fake orders.
///   - Phones are stored only as HMAC-SHA256 with a platform secret. A plain SHA-256 of an
///     11-digit number could be reversed by trying all numbers; without the secret it cannot.
///   - Other shops only ever see counts for a number, never names, orders or the number itself.
///   - Only a Returned or Cancelled order can be reported, and only once.
/// </summary>
public class FraudRegistryService(AppDbContext db, ICurrentMerchant currentMerchant, IConfiguration config)
{
    public static readonly IReadOnlyDictionary<FraudReason, string> ReasonLabels = new Dictionary<FraudReason, string>
    {
        [FraudReason.CodRefused] = "Refused the parcel at the door",
        [FraudReason.FakeOrder] = "Fake order or wrong address",
        [FraudReason.PaymentFraud] = "Fake payment / fake TrxID",
    };

    public string Hash(string phone)
    {
        var secret = config["FraudRegistry:HmacSecret"]
            ?? throw new InvalidOperationException("FraudRegistry:HmacSecret is not configured.");
        var bytes = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(phone));
        return Convert.ToHexStringLower(bytes);
    }

    public async Task<FraudReport> ReportAsync(int orderId, FraudReason reason)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId)
            ?? throw new RuleViolationException("Order not found.");
        if (order.Status is not (OrderStatus.Returned or OrderStatus.Cancelled))
            throw new RuleViolationException("Only an order that was returned or cancelled can be reported.");
        if (await db.FraudReports.AnyAsync(r => r.MerchantId == order.MerchantId && r.OrderId == order.Id))
            throw new RuleViolationException("This order has already been reported.");

        var report = new FraudReport
        {
            MerchantId = order.MerchantId,
            OrderId = order.Id,
            PhoneHmac = Hash(order.ShippingPhone),
            Reason = reason,
            Status = FraudReportStatus.Active,
        };
        db.FraudReports.Add(report);
        await db.SaveChangesAsync();
        return report;
    }

    /// <summary>A shop can withdraw its own report (e.g. reported by mistake); it then stops counting.</summary>
    public async Task WithdrawAsync(int reportId)
    {
        var report = await db.FraudReports.FirstOrDefaultAsync(r => r.Id == reportId && r.MerchantId == currentMerchant.MerchantId)
            ?? throw new RuleViolationException("Report not found.");
        if (report.Status == FraudReportStatus.Withdrawn)
            throw new RuleViolationException("This report is already withdrawn.");
        report.Status = FraudReportStatus.Withdrawn;
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// What any shop may see about a number. <paramref name="excludeMerchantId"/> leaves out one
    /// shop's own reports, so RiskScorer does not count a shop's own refusals twice.
    /// </summary>
    public async Task<RegistryLookup> LookupAsync(string phone, int? excludeMerchantId = null)
    {
        var hash = Hash(phone);
        var active = await db.FraudReports
            .Where(r => r.PhoneHmac == hash && r.Status == FraudReportStatus.Active)
            .Where(r => excludeMerchantId == null || r.MerchantId != excludeMerchantId)
            .Select(r => new { r.MerchantId, r.Reason })
            .ToListAsync();

        return new RegistryLookup(
            ActiveReports: active.Count,
            Refusals: active.Count(r => r.Reason == FraudReason.CodRefused),
            Shops: active.Select(r => r.MerchantId).Distinct().Count());
    }

    public Task<List<FraudReport>> MyReportsAsync() =>
        db.FraudReports.Where(r => r.MerchantId == currentMerchant.MerchantId)
            .OrderByDescending(r => r.ReportedAt).ToListAsync();
}

public record RegistryLookup(int ActiveReports, int Refusals, int Shops);
