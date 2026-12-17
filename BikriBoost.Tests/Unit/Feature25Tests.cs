using System.Net;
using BikriBoost.Tests.Integration;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Tests.Unit;

public class Feature25Tests
{
    private sealed class FakeModel(string? reply) : ICoachModel
    {
        public string? LastSystem;
        public IReadOnlyList<CoachTurn>? LastConversation;
        public bool IsConfigured => reply != null;
        public Task<string?> Reply(string system, IReadOnlyList<CoachTurn> conversation, CancellationToken ct = default)
        {
            LastSystem = system;
            LastConversation = conversation;
            return Task.FromResult(reply);
        }
    }
    private static CoachProfileInput Input(decimal budget = 30000, int hours = 15, string? devices = "Smartphone", bool licence = true, string language = "en") =>
        new("Cotton tote bags", "Fashion", budget, hours, "Sewing", devices, licence, language);
    private static CoachService Coach(AppDbContext db, ICoachModel model) => new(db, new MarketingUnitOfWork(db), model, TimeProvider.System);

    [Theory]
    [InlineData(30000, 15, "Smartphone", ReadinessVerdict.StartNow)]
    [InlineData(20000, 10, "Smartphone", ReadinessVerdict.StartNow)]     // thresholds are inclusive
    [InlineData(19999, 15, "Smartphone", ReadinessVerdict.StartSmaller)]
    [InlineData(30000, 9, "Smartphone", ReadinessVerdict.StartSmaller)]
    [InlineData(4999, 15, "Smartphone", ReadinessVerdict.NeedFirst)]
    [InlineData(30000, 4, "Smartphone", ReadinessVerdict.NeedFirst)]
    [InlineData(30000, 15, " ", ReadinessVerdict.NeedFirst)]
    public void VerdictFollowsBudgetTimeAndDevices(decimal budget, int hours, string devices, ReadinessVerdict expected)
    {
        var (verdict, reasons) = CoachRules.Assess(Input(budget, hours, devices));
        Assert.Equal(expected, verdict);
        Assert.NotEmpty(reasons);
    }

    [Theory]
    [InlineData(30000, ReadinessVerdict.StartNow)]
    [InlineData(12345, ReadinessVerdict.StartSmaller)]
    [InlineData(3333, ReadinessVerdict.NeedFirst)]
    [InlineData(0, ReadinessVerdict.NeedFirst)]
    public void BudgetSplitIsWholeTakaAndAddsUpExactly(decimal budget, ReadinessVerdict verdict)
    {
        var s = CoachRules.Split(budget, verdict);
        Assert.Equal(budget, s.Stock + s.Packaging + s.Delivery + s.Boosting + s.Branding);
        Assert.All(new[] { s.Stock, s.Packaging, s.Delivery, s.Boosting, s.Branding }, v => Assert.Equal(Math.Floor(v), v));
    }

    [Fact]
    public void StartNowSplitMatchesPublishedShares()
    {
        var s = CoachRules.Split(30000, ReadinessVerdict.StartNow);
        Assert.Equal((15000m, 2400m, 3600m, 6000m, 3000m), s);
    }

    [Fact]
    public void RoadmapLinksFeaturesAndAddsLicenceAndGapSteps()
    {
        var input = Input(budget: 3000, licence: false);
        var (verdict, reasons) = CoachRules.Assess(input);
        var items = CoachRules.Roadmap(input, verdict, reasons, CoachRules.Split(3000, verdict).Boosting);
        Assert.Equal("Close the gaps before buying stock", items[0].Title);
        Assert.Contains(items, i => i.Title.Contains("trade licence"));
        Assert.Contains(items, i => i.FeatureNumber == 17 && i.LinkPath == "/Composer");
        Assert.Equal([1, 2, 3, 4], items.Select(i => i.Week).Distinct().Order());
        var noAds = CoachRules.Roadmap(Input(), ReadinessVerdict.StartNow, [], 0);
        Assert.DoesNotContain(noAds, i => i.FeatureNumber == 21);
    }

    [Fact]
    public async Task SavingProfileRecalculatesPlanAndKeepsChat()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var coach = Coach(db, new FakeModel("Start with 20 bags."));
        await coach.SaveProfile("test-user", Input());
        await coach.Ask("test-user", "How many bags first?");
        await coach.SaveProfile("test-user", Input(budget: 10000));
        db.ChangeTracker.Clear();
        var profile = await coach.Profile("test-user");
        Assert.Single(await db.BusinessProfiles.ToListAsync());
        Assert.Equal(ReadinessVerdict.StartSmaller, profile!.Plan!.Verdict);
        Assert.Equal(6000, profile.Plan.BudgetStock);
        Assert.Equal(2, (await coach.History(profile.Plan.Id)).Count);
        Assert.Equal(profile.Plan.RoadmapItems.Count, await db.RoadmapItems.CountAsync());
    }

    [Fact]
    public async Task ModelGetsPlanAndLanguageAndReplyIsStored()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var model = new FakeModel("২০টি ব্যাগ দিয়ে শুরু করুন।");
        var coach = Coach(db, model);
        await coach.SaveProfile("test-user", Input(language: "bn"));
        var answer = await coach.Ask("test-user", "Koyta bag diye shuru korbo?");
        Assert.False(answer.IsFallback);
        Assert.Equal("২০টি ব্যাগ দিয়ে শুরু করুন।", answer.Content);
        Assert.Contains("Answer in Bangla", model.LastSystem);
        Assert.Contains("stock BDT 15,000", model.LastSystem);
        Assert.Equal(ChatRole.User, Assert.Single(model.LastConversation!).Role);
    }

    [Fact]
    public async Task UnavailableModelGivesPlanSummaryMarkedAsFallback()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var coach = Coach(db, new FakeModel(null));
        await coach.SaveProfile("test-user", Input());
        var answer = await coach.Ask("test-user", "What next?");
        Assert.True(answer.IsFallback);
        Assert.StartsWith(CoachService.UnavailableReply, answer.Content);
        Assert.Contains("Add your products and stock", answer.Content);
    }

    [Fact]
    public async Task QuestionsNeedProfileAndAreLimitedPerDay()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var coach = Coach(db, new FakeModel("ok"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => coach.Ask("test-user", "Hi"));
        await coach.SaveProfile("test-user", Input());
        var plan = (await coach.Profile("test-user"))!.Plan!;
        db.CoachChatMessages.AddRange(Enumerable.Range(0, CoachService.DailyMessageLimit).Select(_ => new CoachChatMessage { CoachPlanId = plan.Id, Role = ChatRole.User, Content = "q" }));
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => coach.Ask("test-user", "One more"));
    }

    [Fact]
    public async Task InvalidProfileIsRejectedAndOthersStepsCannotBeToggled()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        db.Users.Add(new AppUser { Id = "other-user", UserName = "other", Email = "other@test.local" });
        await db.SaveChangesAsync();
        var coach = Coach(db, new FakeModel(null));
        await Assert.ThrowsAsync<BusinessRuleException>(() => coach.SaveProfile("test-user", Input(budget: -1)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => coach.SaveProfile("test-user", Input(language: "fr")));
        await coach.SaveProfile("other-user", Input());
        var step = await db.RoadmapItems.FirstAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => coach.ToggleStep("test-user", step.Id));
        await coach.ToggleStep("other-user", step.Id);
        Assert.True((await db.RoadmapItems.SingleAsync(i => i.Id == step.Id)).IsDone);
    }

    [Fact]
    public async Task CoachPageNeedsSignInButNoShopRole()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        using var anon = f.Client(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/Coach")).StatusCode);
        using var clerk = f.Client("WarehouseClerk");
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync("/Coach")).StatusCode);
    }
}
