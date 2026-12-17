using System.Text.RegularExpressions;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Services;

public sealed record ComposerMedia(int Width, int Height);
public sealed record PlatformIssue(SocialPlatform? Platform, string Message);
public sealed record ComposeInput(int? PostId, string Caption, int[] AssetIds, SocialPlatform[] Platforms, int[] VariantIds, int? CampaignId);

// Feature 17: composes multi-image, multi-platform drafts and checks them against PlatformRule limits.
// Drafts then follow the Feature 18 approval workflow; this service never approves or publishes.
public sealed class PostComposer(AppDbContext db, MarketingUnitOfWork work)
{
    public const int MaxCaption = 63206;
    // A hashtag starts with # not preceded by a word character and contains a letter (#1 is not a tag).
    // Bangla letters and vowel signs count as word characters.
    private static readonly Regex Hashtag = new(@"(?<![\p{L}\p{M}\p{N}_])#(?=[\p{M}\p{N}_]*\p{L})[\p{L}\p{M}\p{N}_]+", RegexOptions.Compiled);

    public static int CountHashtags(string? caption) => string.IsNullOrEmpty(caption) ? 0 : Hashtag.Matches(caption).Count;

    public static List<PlatformIssue> Check(string? caption, IReadOnlyCollection<SocialPlatform> platforms, IReadOnlyList<ComposerMedia> media, IEnumerable<PlatformRule> rules)
    {
        var issues = new List<PlatformIssue>();
        caption ??= "";
        if (string.IsNullOrWhiteSpace(caption))
            issues.Add(new(null, "Add a caption."));
        if (platforms.Count == 0)
            issues.Add(new(null, "Choose at least one platform."));
        var tags = CountHashtags(caption);
        foreach (var platform in platforms.Distinct())
        {
            var rule = rules.SingleOrDefault(r => r.Platform == platform);
            if (rule == null)
            {
                issues.Add(new(platform, $"No publishing rules are configured for {platform}."));
                continue;
            }
            if (caption.Length > rule.MaxCaptionLength)
                issues.Add(new(platform, $"Caption has {caption.Length:N0} characters; {platform} allows {rule.MaxCaptionLength:N0}."));
            if (tags > rule.MaxHashtags)
                issues.Add(new(platform, $"Caption has {tags} hashtags; {platform} allows {rule.MaxHashtags}."));
            if (media.Count > rule.MaxMediaCount)
                issues.Add(new(platform, $"{media.Count} images selected; {platform} allows {rule.MaxMediaCount} per post."));
            if (platform == SocialPlatform.Instagram && media.Count == 0)
                issues.Add(new(platform, "Instagram posts need at least one image."));
            for (var i = 0; i < media.Count; i++)
            {
                var m = media[i];
                if (m.Width <= 0 || m.Height <= 0)
                {
                    issues.Add(new(platform, $"Image {i + 1} has unknown dimensions; re-upload it in Assets."));
                    continue;
                }
                var ratio = Math.Round((decimal)m.Width / m.Height, 3);
                if (ratio < rule.MinAspectRatio || ratio > rule.MaxAspectRatio)
                    issues.Add(new(platform, $"Image {i + 1} is {ratio:0.###}:1; {platform} accepts {rule.MinAspectRatio:0.###}:1 to {rule.MaxAspectRatio:0.###}:1."));
            }
        }
        return issues;
    }

    public async Task<List<PlatformIssue>> Check(string? caption, int[] assetIds, SocialPlatform[] platforms)
    {
        var assets = await LoadAssets(assetIds);
        return Check(caption, platforms.Where(Enum.IsDefined).Distinct().ToList(), assets.Select(a => new ComposerMedia(a.Width ?? 0, a.Height ?? 0)).ToList(), await db.PlatformRules.ToListAsync());
    }

    public Task<int> Save(ComposeInput input, string userId) => work.Run(async () =>
    {
        var caption = Rules.Text(input.Caption, MaxCaption, "Caption");
        Rules.Require(input.Platforms.All(Enum.IsDefined), "Unknown platform selected.");
        var platforms = input.Platforms.Distinct().ToList();
        var assets = await LoadAssets(input.AssetIds);
        Rules.Require(assets.Count == input.AssetIds.Distinct().Count(), "Select images that passed brand checks in this workspace.");
        var variants = await db.ProductVariants.Where(v => input.VariantIds.Contains(v.Id)).Select(v => v.Id).ToListAsync();
        Rules.Require(variants.Count == input.VariantIds.Distinct().Count(), "A selected SKU does not belong to this workspace.");
        Rules.Require(input.CampaignId == null || await db.Campaigns.AnyAsync(c => c.Id == input.CampaignId), "Campaign not found in your workspace.");
        var issues = Check(caption, platforms, assets.Select(a => new ComposerMedia(a.Width ?? 0, a.Height ?? 0)).ToList(), await db.PlatformRules.ToListAsync());
        Rules.Require(issues.Count == 0, string.Join(" ", issues.Select(i => i.Platform == null ? i.Message : $"{i.Platform}: {i.Message}")));

        Post post;
        if (input.PostId.HasValue)
        {
            post = await db.Posts.Include(p => p.Media).Include(p => p.Targets).Include(p => p.TaggedVariants).Include(p => p.Annotations)
                .SingleOrDefaultAsync(p => p.Id == input.PostId) ?? throw new BusinessRuleException("Post not found in your workspace.");
            Rules.Require(post.Status == PostStatus.Draft, "Only drafts can be edited. Request changes before revising a submitted post.");
        }
        else
        {
            post = new Post { CreatedByUserId = userId, Status = PostStatus.Draft };
            db.Posts.Add(post);
        }
        post.Caption = caption;
        post.CampaignId = input.CampaignId;

        // Existing media rows are kept so Feature 18 annotation coordinates stay attached to the same image.
        foreach (var media in post.Media.Where(m => m.AssetId == null || !input.AssetIds.Contains(m.AssetId.Value)).ToList())
        {
            Rules.Require(!post.Annotations.Any(a => a.PostMediaId == media.Id), "An image with review notes cannot be removed from the draft.");
            post.Media.Remove(media);
            db.PostMedia.Remove(media);
        }
        var order = input.AssetIds.Distinct().ToList();
        foreach (var asset in assets)
        {
            var media = post.Media.FirstOrDefault(m => m.AssetId == asset.Id);
            if (media == null)
                post.Media.Add(media = new PostMedia { AssetId = asset.Id, MediaType = MediaType.Image, Url = $"/Assets/File/{asset.Id}", Width = asset.Width ?? 0, Height = asset.Height ?? 0 });
            media.SortOrder = order.IndexOf(asset.Id);
        }

        foreach (var target in post.Targets.Where(t => !platforms.Contains(t.Platform)).ToList())
        {
            post.Targets.Remove(target);
            db.PostTargets.Remove(target);
        }
        foreach (var platform in platforms.Where(p => post.Targets.All(t => t.Platform != p)))
            post.Targets.Add(new PostTarget { Platform = platform });

        db.PostTaggedVariants.RemoveRange(post.TaggedVariants);
        post.TaggedVariants = variants.Select(v => new PostTaggedVariant { ProductVariantId = v }).ToList();
        await db.SaveChangesAsync();
        return post.Id;
    });

    private async Task<List<Asset>> LoadAssets(int[] ids)
    {
        var distinct = ids.Distinct().ToList();
        var assets = await db.Assets.Where(a => distinct.Contains(a.Id) && a.CheckResult == BrandCheckResult.Pass && (a.Type == AssetType.Image || a.Type == AssetType.Logo)).ToListAsync();
        return assets.OrderBy(a => distinct.IndexOf(a.Id)).ToList();
    }
}
