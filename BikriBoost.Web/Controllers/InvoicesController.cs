using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Controllers;

[Authorize(Roles = "Owner,Moderator")]
public class InvoicesController(AppDbContext db, InvoiceService invoices) : MarketingController
{
    public async Task<IActionResult> Index(int? id)
    {
        await invoices.ExpireDue();
        var orders = await db.Orders.Where(o => o.Status != OrderStatus.Cancelled && o.Status != OrderStatus.Returned)
            .OrderByDescending(o => o.CreatedAt).Take(100).ToListAsync();
        var latest = await db.Invoices.Where(i => i.Status != InvoiceStatus.Cancelled).ToListAsync();
        Invoice? selected = null;
        List<PaymentClaim> claims = [];
        if (id.HasValue)
        {
            selected = await invoices.Find(id.Value);
            if (selected == null)
                return NotFound();
            var linkIds = selected.PaymentLinks.Select(l => l.Id).ToList();
            claims = await db.PaymentClaims.Where(c => c.PaymentLinkId != null && linkIds.Contains(c.PaymentLinkId.Value)).ToListAsync();
        }
        return View(new InvoiceIndex(orders, latest.GroupBy(i => i.OrderId).ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.Id).First()), selected, claims));
    }

    [HttpPost]
    public async Task<IActionResult> Generate(int orderId) => RedirectToAction("Index", new { id = await invoices.Generate(orderId) });

    [HttpPost]
    public async Task<IActionResult> Send(int id)
    {
        await invoices.Send(id, $"{Request.Scheme}://{Request.Host}", UserId);
        return Ok();
    }

    [HttpPost]
    public async Task<IActionResult> Link(int id, decimal? amount, PaymentProvider? provider)
    {
        var link = await invoices.CreateLink(id, amount, provider);
        return Json(new { label = $"Payment link for BDT {link.Amount:N0}", reveal = $"{Request.Scheme}://{Request.Host}/pay/{link.Token}", note = $"Valid until {BusinessTime.Local(link.ExpiresAt):dd MMM yyyy, h:mm tt} (Bangladesh time). Any earlier active link for this invoice was cancelled. Use Send to chat to post it in the order's conversation." });
    }

    [HttpPost]
    public async Task<IActionResult> CancelLink(int id)
    {
        await invoices.CancelLink(id);
        return Ok();
    }

    [AllowAnonymous, HttpGet("/pay/{token}")]
    public async Task<IActionResult> Pay(string token)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var page = await invoices.Public(token);
        if (page == null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return View("PayUnavailable");
        }
        ViewData["Trx"] = page.Link.Status == PaymentLinkStatus.Paid ? page.Link.GatewayPaymentId : null;
        return View(page);
    }

    [AllowAnonymous, HttpPost("/pay/{token}")]
    public async Task<IActionResult> PayPost(string token, PaymentProvider provider, string senderPhone)
    {
        await invoices.PaySimulated(token, provider, senderPhone);
        return Redirect($"/pay/{token}");
    }
}
