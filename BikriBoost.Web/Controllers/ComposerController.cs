using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Controllers;

[Authorize(Roles = "Owner,Marketer")]
public class ComposerController(AppDbContext db, PostComposer composer, ApprovalService approvals) : MarketingController
{
    public async Task<IActionResult> Index(int? id)
    {
        Post? editing = null;
        if (id.HasValue)
        {
            editing = await db.Posts.Include(p => p.Media).Include(p => p.Targets).Include(p => p.TaggedVariants).SingleOrDefaultAsync(p => p.Id == id);
            if (editing == null)
                return NotFound();
        }
        return View(new ComposerIndex(
            editing,
            await db.Posts.Include(p => p.Targets).Include(p => p.Media).Where(p => p.Status == PostStatus.Draft).OrderByDescending(p => p.CreatedAt).ToListAsync(),
            await db.Assets.Where(a => a.CheckResult == BrandCheckResult.Pass && (a.Type == AssetType.Image || a.Type == AssetType.Logo)).OrderByDescending(a => a.CreatedAt).ToListAsync(),
            await db.ProductVariants.Include(v => v.Product).OrderBy(v => v.Sku).ToListAsync(),
            await db.Campaigns.OrderByDescending(c => c.CreatedAt).ToListAsync(),
            await db.PlatformRules.OrderBy(r => r.Platform).ToListAsync()));
    }

    [HttpPost]
    public async Task<IActionResult> Check(string? caption, int[] assetIds, SocialPlatform[] platforms) =>
        Json((await composer.Check(caption, assetIds, platforms)).Select(i => new { platform = i.Platform?.ToString(), message = i.Message }));

    [HttpPost]
    public async Task<IActionResult> Save(int? id, string caption, int[] assetIds, SocialPlatform[] platforms, int[] variantIds, int? campaignId, bool submit)
    {
        var postId = await composer.Save(new ComposeInput(id, caption, assetIds, platforms, variantIds, campaignId), UserId);
        if (!submit)
            return RedirectToAction("Index", new { id = postId });
        await approvals.Submit(postId, UserId);
        return Redirect($"/Approvals/Review/{postId}");
    }
}
