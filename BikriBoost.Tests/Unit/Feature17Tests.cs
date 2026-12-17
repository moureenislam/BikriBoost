using BikriBoost.Tests.Integration;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Tests.Unit;

public class Feature17Tests
{
    private static readonly PlatformRule[] Rules =
    [
        new() { Platform = SocialPlatform.Facebook, MaxCaptionLength = 100, MaxHashtags = 3, MaxMediaCount = 2, MinAspectRatio = 0.8m, MaxAspectRatio = 1.91m },
        new() { Platform = SocialPlatform.Instagram, MaxCaptionLength = 50, MaxHashtags = 2, MaxMediaCount = 2, MinAspectRatio = 0.8m, MaxAspectRatio = 1.91m },
    ];
    private static readonly ComposerMedia Square = new(1080, 1080);

    [Theory]
    [InlineData("No tags here", 0)]
    [InlineData("#one #two and #three", 3)]
    [InlineData("email me@shop.bd is not a tag", 0)]
    [InlineData("বাংলা #নতুন_কালেকশন ট্যাগ", 1)]
    [InlineData("Price is #1 and##double", 1)]
    public void HashtagsAreCountedIncludingBangla(string caption, int expected) => Assert.Equal(expected, PostComposer.CountHashtags(caption));

    [Fact]
    public void ValidPostHasNoIssues() =>
        Assert.Empty(PostComposer.Check("Fresh #tote", [SocialPlatform.Facebook, SocialPlatform.Instagram], [Square], Rules));

    [Fact]
    public void EachPlatformAppliesItsOwnCaptionLimit()
    {
        var issues = PostComposer.Check(new string('a', 60), [SocialPlatform.Facebook, SocialPlatform.Instagram], [Square], Rules);
        Assert.Equal(SocialPlatform.Instagram, Assert.Single(issues).Platform);
    }

    [Fact]
    public void TooManyHashtagsAndImagesAreReported()
    {
        var issues = PostComposer.Check("#a #b #c #d", [SocialPlatform.Facebook], [Square, Square, Square], Rules);
        Assert.Contains(issues, i => i.Message.Contains("hashtags"));
        Assert.Contains(issues, i => i.Message.Contains("images selected"));
    }

    [Theory]
    [InlineData(1080, 1350, true)]   // 4:5 portrait is the minimum
    [InlineData(1910, 1000, true)]   // 1.91:1 landscape is the maximum
    [InlineData(1080, 1920, false)]  // 9:16 story is too tall for a feed post
    [InlineData(3000, 1000, false)]  // 3:1 banner is too wide
    public void AspectRatioBoundariesAreInclusive(int width, int height, bool ok) =>
        Assert.Equal(ok, PostComposer.Check("Caption", [SocialPlatform.Facebook], [new(width, height)], Rules).Count == 0);

    [Fact]
    public void InstagramNeedsAnImageButFacebookDoesNot()
    {
        Assert.Empty(PostComposer.Check("Text only", [SocialPlatform.Facebook], [], Rules));
        Assert.Contains(PostComposer.Check("Text only", [SocialPlatform.Instagram], [], Rules), i => i.Message.Contains("at least one image"));
    }

    [Fact]
    public void PlatformAndCaptionAreRequired()
    {
        var issues = PostComposer.Check(" ", [], [], Rules);
        Assert.Equal(2, issues.Count);
        Assert.All(issues, i => Assert.Null(i.Platform));
    }

    [Fact]
    public async Task ComposedDraftKeepsMediaOrderTargetsAndTagsThenFeedsApproval()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        db.Assets.AddRange(
            new Asset { Id = 1, Name = "A", Type = AssetType.Image, Width = 1080, Height = 1080, CheckResult = BrandCheckResult.Pass },
            new Asset { Id = 2, Name = "B", Type = AssetType.Image, Width = 1080, Height = 1350, CheckResult = BrandCheckResult.Pass });
        await db.SaveChangesAsync();
        var composer = new PostComposer(db, new MarketingUnitOfWork(db));
        var id = await composer.Save(new(null, "Two images #new", [2, 1], [SocialPlatform.Facebook, SocialPlatform.Instagram], [1], 1), "test-user");

        var post = await db.Posts.Include(p => p.Media).Include(p => p.Targets).Include(p => p.TaggedVariants).SingleAsync(p => p.Id == id);
        Assert.Equal(PostStatus.Draft, post.Status);
        Assert.Equal([2, 1], post.Media.OrderBy(m => m.SortOrder).Select(m => m.AssetId!.Value));
        Assert.Equal(2, post.Targets.Count);
        Assert.Equal(1, post.CampaignId);
        Assert.Single(post.TaggedVariants);

        await composer.Save(new(id, "Now Facebook only", [1], [SocialPlatform.Facebook], [], null), "test-user");
        db.ChangeTracker.Clear();
        post = await db.Posts.Include(p => p.Media).Include(p => p.Targets).Include(p => p.TaggedVariants).SingleAsync(p => p.Id == id);
        Assert.Equal(1, Assert.Single(post.Media).AssetId);
        Assert.Equal(SocialPlatform.Facebook, Assert.Single(post.Targets).Platform);
        Assert.Empty(post.TaggedVariants);

        await new ApprovalService(db, new MarketingUnitOfWork(db), TimeProvider.System).Submit(id, "test-user");
        await Assert.ThrowsAsync<BusinessRuleException>(() => composer.Save(new(id, "Edit after submit", [1], [SocialPlatform.Facebook], [], null), "test-user"));
    }

    [Fact]
    public async Task RuleViolationsAndUnapprovedAssetsAreNotSaved()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        db.Assets.AddRange(
            new Asset { Id = 1, Name = "Story", Type = AssetType.Image, Width = 1080, Height = 1920, CheckResult = BrandCheckResult.Pass },
            new Asset { Id = 2, Name = "Off brand", Type = AssetType.Image, Width = 1080, Height = 1080, CheckResult = BrandCheckResult.Fail });
        await db.SaveChangesAsync();
        var composer = new PostComposer(db, new MarketingUnitOfWork(db));
        await Assert.ThrowsAsync<BusinessRuleException>(() => composer.Save(new(null, "Tall", [1], [SocialPlatform.Facebook], [], null), "test-user"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => composer.Save(new(null, "Failed asset", [2], [SocialPlatform.Facebook], [], null), "test-user"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => composer.Save(new(null, "Other shop campaign", [], [SocialPlatform.Facebook], [], 2), "test-user"));
        Assert.Empty(await db.Posts.ToListAsync());
    }

    [Fact]
    public async Task AnnotatedImageCannotBeRemoved()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        db.Assets.Add(new Asset { Id = 1, Name = "A", Type = AssetType.Image, Width = 1080, Height = 1080, CheckResult = BrandCheckResult.Pass });
        await db.SaveChangesAsync();
        var composer = new PostComposer(db, new MarketingUnitOfWork(db));
        var id = await composer.Save(new(null, "With note", [1], [SocialPlatform.Facebook], [], null), "test-user");
        var media = await db.PostMedia.SingleAsync();
        db.Annotations.Add(new Annotation { PostId = id, PostMediaId = media.Id, Comment = "Brighter", XPercent = 10, YPercent = 10 });
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => composer.Save(new(id, "Remove image", [], [SocialPlatform.Facebook], [], null), "test-user"));
    }
}
