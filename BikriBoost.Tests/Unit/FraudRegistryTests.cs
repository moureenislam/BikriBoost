using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.Extensions.Configuration;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 7 · Shared Cross-Merchant Fraud Registry.</summary>
public class FraudRegistryTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public FraudRegistryTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    [Fact]
    public void Phones_are_stored_as_a_keyed_hash_never_the_number()
    {
        var hash = _s.Registry.Hash("01911000999");

        Assert.Equal(64, hash.Length);
        Assert.DoesNotContain("01911000999", hash);
        Assert.Equal(hash, _s.Registry.Hash("01911000999")); // same number, same hash: shops can match it

        var otherSecret = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["FraudRegistry:HmacSecret"] = "another-secret" }).Build();
        Assert.NotEqual(hash, new FraudRegistryService(_s.Db, _t.Merchant, otherSecret).Hash("01911000999"));
    }

    [Fact]
    public async Task Only_a_returned_or_cancelled_order_can_be_reported_and_only_once()
    {
        var order = await _s.NewOrderAsync(phone: "01999000111");
        await Assert.ThrowsAsync<RuleViolationException>(() => _s.Registry.ReportAsync(order.Id, FraudReason.FakeOrder)); // still Pending

        await _s.Lifecycle.CancelAsync(order.Id, TestDb.Owner1, "fake order");
        await _s.Registry.ReportAsync(order.Id, FraudReason.FakeOrder);

        var again = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Registry.ReportAsync(order.Id, FraudReason.FakeOrder));
        Assert.Contains("already been reported", again.Message);
    }

    [Fact]
    public async Task Another_shop_sees_only_counts_and_a_withdrawn_report_stops_counting()
    {
        var order = await _s.NewOrderAsync(phone: "01999000222");
        await _s.Lifecycle.CancelAsync(order.Id, TestDb.Owner1, null);
        var report = await _s.Registry.ReportAsync(order.Id, FraudReason.FakeOrder);

        _t.Merchant.MerchantId = TestDb.Shop2; // shop 2 looks the number up
        Assert.Equal(new RegistryLookup(1, 0, 1), await _s.Registry.LookupAsync("01999000222"));
        await Assert.ThrowsAsync<RuleViolationException>(() => _s.Registry.WithdrawAsync(report.Id)); // not shop 2's report

        _t.Merchant.MerchantId = TestDb.Shop1;
        await _s.Registry.WithdrawAsync(report.Id);
        Assert.Equal(new RegistryLookup(0, 0, 0), await _s.Registry.LookupAsync("01999000222"));
    }
}
