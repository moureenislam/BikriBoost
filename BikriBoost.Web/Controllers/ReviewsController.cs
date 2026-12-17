using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Controllers;

[Authorize(Roles = "Owner,Moderator,Marketer")]
public class ReviewsController(AppDbContext db, ReviewService reviews) : MarketingController
{
    public async Task<IActionResult> Index()
    {
        var delivered = await db.Orders.Where(o => o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Settled)
            .OrderByDescending(o => o.DeliveredAt ?? o.CreatedAt).Take(100).ToListAsync();
        var invites = await db.ReviewInvites.ToDictionaryAsync(i => i.OrderId);
        var all = await db.Reviews.Include(r => r.Order).OrderByDescending(r => r.CreatedAt).ToListAsync();
        var slug = await db.Merchants.Where(m => m.Id == db.CurrentMerchantId).Select(m => m.Slug).SingleAsync();
        return View(new ReviewIndex(delivered, invites, all, slug));
    }

    [HttpPost]
    public async Task<IActionResult> Invite(int orderId)
    {
        var token = await reviews.Invite(orderId);
        return Json(new { label = "Review invitation link", reveal = $"{Request.Scheme}://{Request.Host}/review/{token}", note = $"Send this to the customer. It works once, for {ReviewService.InviteDays} days, and replaces any earlier unused link for this order." });
    }

    [HttpPost, Authorize(Roles = "Owner")]
    public async Task<IActionResult> Moderate(int id, bool approve)
    {
        await reviews.Moderate(id, approve, UserId);
        return Ok();
    }

    public async Task<IActionResult> Card(int id)
    {
        var review = await db.Reviews.SingleOrDefaultAsync(r => r.Id == id && r.Status == ReviewStatus.Approved);
        var path = review == null ? null : reviews.CardPath(review);
        if (path == null || !System.IO.File.Exists(path))
            return NotFound();
        return PhysicalFile(path, "image/png", $"review-{review!.Id}.png");
    }

    [AllowAnonymous, HttpGet("/review/{token}")]
    public async Task<IActionResult> Write(string token)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var form = await reviews.Form(token);
        if (form == null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return View("Unavailable");
        }
        return View(form);
    }

    [AllowAnonymous, HttpPost("/review/{token}")]
    public async Task<IActionResult> Submit(string token, int rating, string? comment, string? displayName)
    {
        await reviews.Submit(token, rating, comment, displayName);
        return Redirect("/review/thanks");
    }

    [AllowAnonymous, HttpGet("/review/thanks")]
    public IActionResult Thanks() => View();

    [AllowAnonymous, HttpGet("/shop/{slug}/reviews")]
    public async Task<IActionResult> Shop(string slug)
    {
        var page = await reviews.Public(slug);
        return page == null ? NotFound() : View(page);
    }
}
