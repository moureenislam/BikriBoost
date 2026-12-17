using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Controllers;

[Authorize(Roles = "Owner,Moderator,WarehouseClerk")]
public class CouriersController(AppDbContext db, CourierRecommender recommender) : MarketingController
{
    public async Task<IActionResult> Index(int? districtId)
    {
        var waiting = await db.Orders.Include(o => o.District)
            .Where(o => (o.Status == OrderStatus.Pending || o.Status == OrderStatus.Confirmed) && o.Shipment == null)
            .OrderBy(o => o.CreatedAt).Take(50).ToListAsync();
        var byDistrict = new Dictionary<int, CourierAdvice>();
        foreach (var id in waiting.Select(o => o.DistrictId).Distinct())
            byDistrict[id] = await recommender.Recommend(id);
        var selectedId = districtId ?? waiting.FirstOrDefault()?.DistrictId ?? 1;
        var advice = byDistrict.TryGetValue(selectedId, out var known) ? known : await recommender.Recommend(selectedId);
        return View(new CourierIndex(await db.Districts.OrderBy(d => d.NameEn).ToListAsync(), advice, waiting, byDistrict));
    }
}
