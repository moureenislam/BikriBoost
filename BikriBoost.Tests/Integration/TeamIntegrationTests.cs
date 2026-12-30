using System.Net;
using BikriBoost.Web.Jobs;
using BikriBoost.Web.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Integration;

public class TeamIntegrationTests
{
    [Theory]
    [InlineData("/Orders")]
    [InlineData("/Orders/Capture")]
    [InlineData("/Payments/Review")]
    public async Task ExistingTeamPagesRemainAvailableWithMarketingNavigation(string path)
    {
        using var factory = new MarketingFactory();
        await factory.Seed();
        using var client = factory.Client();
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Post approvals", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/Risk/Queue", "Owner", HttpStatusCode.OK)]
    [InlineData("/Risk/Queue", "Moderator", HttpStatusCode.OK)]
    [InlineData("/Risk/Queue", "WarehouseClerk", HttpStatusCode.Forbidden)]
    [InlineData("/Risk/Queue", "Marketer", HttpStatusCode.Forbidden)]
    [InlineData("/FraudRegistry?phone=01711000000", "Owner", HttpStatusCode.OK)]
    [InlineData("/FraudRegistry?phone=01711000000", "Moderator", HttpStatusCode.OK)]
    [InlineData("/FraudRegistry?phone=01711000000", "WarehouseClerk", HttpStatusCode.Forbidden)]
    [InlineData("/FraudRegistry?phone=01711000000", "Marketer", HttpStatusCode.Forbidden)]
    public async Task RiskAndFraudPagesAreForOwnersAndModeratorsOnly(string path, string role, HttpStatusCode expected)
    {
        using var factory = new MarketingFactory();
        await factory.Seed();
        using var client = factory.Client(role);
        Assert.Equal(expected, (await client.GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("Moderator", true)]
    [InlineData("Marketer", false)]
    public async Task SidebarShowsRiskAndFraudLinksOnlyToRolesThatCanOpenThem(string role, bool shown)
    {
        using var factory = new MarketingFactory();
        await factory.Seed();
        using var client = factory.Client(role);
        var html = await client.GetStringAsync("/Orders");
        Assert.Equal(shown, html.Contains("Risk queue"));
        Assert.Equal(shown, html.Contains("Fraud registry"));
    }

    [Fact]
    public void MigrationSnapshotMatchesTheCombinedTeamModel()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql("Server=localhost;Database=model_check;User=root;", new MariaDbServerVersion(new Version(10, 4, 32)))
            .Options;
        using var db = new AppDbContext(options, new JobMerchant(1));
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
