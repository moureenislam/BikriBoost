using BikriBoost.Web.Models.Entities;
namespace BikriBoost.Web.ViewModels;

public sealed record ComposerIndex(Post? Editing, List<Post> Drafts, List<Asset> Assets, List<ProductVariant> Variants, List<Campaign> Campaigns, List<PlatformRule> Rules);
