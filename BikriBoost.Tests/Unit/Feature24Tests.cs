using System.Net;
using BikriBoost.Tests.Integration;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
namespace BikriBoost.Tests.Unit;

public class Feature24Tests
{
    private sealed class TempEnvironment : IWebHostEnvironment, IDisposable
    {
        public string ContentRootPath { get; set; } = Directory.CreateTempSubdirectory("bikriboost-f24-").FullName;
        public string WebRootPath { get; set; } = "";
        public string ApplicationName { get; set; } = "BikriBoost.Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public void Dispose() => Directory.Delete(ContentRootPath, true);
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private static ReviewService Reviews(AppDbContext db, IWebHostEnvironment env, TimeProvider? time = null) => new(db, new MarketingUnitOfWork(db), time ?? TimeProvider.System, env);

    private static async Task Deliver(AppDbContext db, OrderStatus status = OrderStatus.Delivered)
    {
        var order = await db.Orders.SingleAsync();
        order.Status = status;
        order.ShippingName = "Rahima Khatun";
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(OrderStatus.Pending, false)]
    [InlineData(OrderStatus.Dispatched, false)]
    [InlineData(OrderStatus.Delivered, true)]
    [InlineData(OrderStatus.Settled, true)]
    [InlineData(OrderStatus.Returned, false)]
    public void OnlyDeliveredOrdersAreEligible(OrderStatus status, bool eligible) => Assert.Equal(eligible, ReviewService.Eligible(new Order { Status = status }));

    [Fact]
    public async Task UndeliveredOrderCannotBeInvited()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        using var env = new TempEnvironment();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Reviews(db, env).Invite(1));
    }

    [Fact]
    public async Task InviteWorksOnceAndStoresOnlyHash()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        using var env = new TempEnvironment();
        await Deliver(db);
        var s = Reviews(db, env);
        var token = await s.Invite(1);
        Assert.Equal(ReviewService.Hash(token), (await db.ReviewInvites.SingleAsync()).TokenHash);
        var form = await s.Form(token);
        Assert.Equal("Rahima K.", form!.SuggestedName);
        Assert.Contains("Test product", form.Items);

        var id = await s.Submit(token, 4, "  Good bag  ", null);
        var review = await db.Reviews.SingleAsync(r => r.Id == id);
        Assert.Equal(ReviewStatus.Pending, review.Status);
        Assert.Equal("Good bag", review.Comment);
        Assert.Equal("Rahima K.", review.CustomerDisplayName);
        Assert.Null(await s.Form(token));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Submit(token, 5, "Again", null));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Invite(1));
    }

    [Fact]
    public async Task NewLinkReplacesOldAndLinksExpire()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        using var env = new TempEnvironment();
        await Deliver(db, OrderStatus.Settled);
        var clock = new Clock(DateTimeOffset.UtcNow);
        var s = Reviews(db, env, clock);
        var first = await s.Invite(1);
        var second = await s.Invite(1);
        Assert.Null(await s.Form(first));
        Assert.NotNull(await s.Form(second));
        clock.Now = clock.Now.AddDays(ReviewService.InviteDays).AddMinutes(1);
        Assert.Null(await s.Form(second));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Submit(second, 5, null, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task RatingMustBeOneToFive(int rating)
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        using var env = new TempEnvironment();
        await Deliver(db);
        var s = Reviews(db, env);
        var token = await s.Invite(1);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Submit(token, rating, null, null));
        Assert.NotNull(await s.Form(token));
    }

    [Fact]
    public async Task ApprovalDrawsCardAndPublishesRejectionDoesNot()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        using var env = new TempEnvironment();
        await Deliver(db);
        var s = Reviews(db, env);
        var id = await s.Submit(await s.Invite(1), 5, "চমৎকার ব্যাগ, দ্রুত ডেলিভারি!", "Rahima");
        Assert.Empty((await s.Public("one"))!.Reviews);
        await s.Moderate(id, true, "test-user");
        var review = await db.Reviews.SingleAsync();
        var png = await File.ReadAllBytesAsync(s.CardPath(review)!);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        var page = await s.Public("one");
        Assert.Equal(5.0m, page!.Average);
        Assert.Single(page.Reviews);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Moderate(id, false, "test-user"));
    }

    [Fact]
    public async Task OtherShopCannotModerateOrInvite()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        using var env = new TempEnvironment();
        int id;
        await using (var db = f.Db())
        {
            await Deliver(db);
            var s = Reviews(db, env);
            id = await s.Submit(await s.Invite(1), 3, null, null);
        }
        await using var other = f.Db(2);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Reviews(other, env).Moderate(id, true, "x"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Reviews(other, env).Invite(1));
    }

    [Fact]
    public void CardTextWrapsWithinWidth()
    {
        using var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.Default, 50);
        var lines = ReviewService.Wrap(string.Join(' ', Enumerable.Repeat("delivery", 40)), s => font.MeasureText(s), 900).ToList();
        Assert.True(lines.Count > 1);
        Assert.All(lines, l => Assert.True(font.MeasureText(l) <= 900));
    }

    [Fact]
    public async Task CustomerCanReviewAnonymouslyButOnlyOwnerModerates()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        using var env = new TempEnvironment();
        string token;
        await using (var db = f.Db())
        {
            await Deliver(db);
            token = await Reviews(db, env).Invite(1);
        }
        using var anon = f.Client(null);
        var form = await MarketingFactory.Form(anon, $"/review/{token}", new() { { "rating", "5" }, { "comment", "Great" } });
        var post = await anon.PostAsync($"/review/{token}", form);
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Equal("/review/thanks", post.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"/review/{token}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/shop/one/reviews")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/shop/missing/reviews")).StatusCode);
        using var marketer = f.Client("Marketer");
        Assert.Equal(HttpStatusCode.OK, (await marketer.GetAsync("/Reviews")).StatusCode);
        var moderate = await MarketingFactory.Form(marketer, "/Composer", new() { { "id", "1" }, { "approve", "true" } });
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.PostAsync("/Reviews/Moderate", moderate)).StatusCode);
    }
}
