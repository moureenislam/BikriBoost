using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace BikriBoost.Web.Controllers;

// Profiles belong to the signed-in person, not the shop, so a first-time seller can plan before a shop exists.
[Authorize]
public class CoachController(CoachService coach, ICoachModel model) : MarketingController
{
    public async Task<IActionResult> Index()
    {
        var profile = await coach.Profile(UserId);
        var history = profile?.Plan == null ? [] : await coach.History(profile.Plan.Id);
        return View(new CoachIndex(profile, history, model.IsConfigured));
    }

    [HttpPost]
    public async Task<IActionResult> Profile(string productIdea, string? category, decimal startingBudget, int hoursPerWeek, string? skills, string? devices, bool hasTradeLicense, string language)
    {
        await coach.SaveProfile(UserId, new CoachProfileInput(productIdea, category, startingBudget, hoursPerWeek, skills, devices, hasTradeLicense, language));
        return Ok();
    }

    [HttpPost]
    public async Task<IActionResult> Step(int id)
    {
        await coach.ToggleStep(UserId, id);
        return Ok();
    }

    [HttpPost]
    public async Task<IActionResult> Ask(string question)
    {
        await coach.Ask(UserId, question, HttpContext.RequestAborted);
        return Ok();
    }
}
