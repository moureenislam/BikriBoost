using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Controllers;

[Authorize(Roles = "Owner,Moderator,WarehouseClerk")]
public class TrackingController(AppDbContext db, TrackingService tracking, AssetService assets) : MarketingController
{
    public async Task<IActionResult> Index(int? id)
    {
        var shipments = await db.Shipments.Include(s => s.Courier).Include(s => s.Order!).ThenInclude(o => o.District)
            .OrderByDescending(s => s.BookedAt).Take(200).ToListAsync();
        var active = await db.TrackingTokens.Where(t => t.RevokedAt == null).Select(t => t.ShipmentId).Distinct().ToListAsync();
        Shipment? selected = null;
        List<TrackingToken> tokens = [];
        if (id.HasValue)
        {
            selected = await db.Shipments.Include(s => s.Courier).Include(s => s.Events).Include(s => s.Order!).ThenInclude(o => o.District).SingleOrDefaultAsync(s => s.Id == id);
            if (selected == null)
                return NotFound();
            tokens = await db.TrackingTokens.Where(t => t.ShipmentId == id).OrderByDescending(t => t.CreatedAt).ToListAsync();
        }
        var merchant = await db.Merchants.SingleAsync(m => m.Id == db.CurrentMerchantId);
        return View(new TrackingIndex(shipments, active.ToHashSet(), selected, tokens, merchant));
    }

    [HttpPost]
    public async Task<IActionResult> Issue(int id)
    {
        var token = await tracking.Issue(id);
        return Json(new { label = "Customer tracking link", reveal = $"{Request.Scheme}://{Request.Host}/t/{token}", note = "Send this link to the customer by SMS or chat. It is shown only once; any earlier link for this parcel has been revoked." });
    }

    [HttpPost]
    public async Task<IActionResult> Revoke(int id)
    {
        await tracking.Revoke(id);
        return Ok();
    }

    [HttpPost]
    public async Task<IActionResult> Event(int shipmentId, ShipmentStatus status, string? description)
    {
        await tracking.AddEvent(shipmentId, status, description);
        return Ok();
    }

    [AllowAnonymous, HttpGet("/t/{token}")]
    public async Task<IActionResult> Public(string token)
    {
        // The token is in the URL: keep it out of caches, search engines and Referer headers.
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var page = await tracking.Lookup(token);
        if (page == null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return View("Unavailable");
        }
        ViewData["Token"] = token;
        return View(page);
    }

    [AllowAnonymous, HttpGet("/t/{token}/logo")]
    public async Task<IActionResult> Logo(string token)
    {
        var id = await tracking.LogoFor(token);
        var asset = id == null ? null : await db.Assets.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id);
        if (asset == null || !System.IO.File.Exists(assets.PathFor(asset)))
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        return PhysicalFile(assets.PathFor(asset), asset.ContentType);
    }
}
