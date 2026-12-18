using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 14 · Commission Engine. Owner sees the shop-wide ledger; a Moderator sees their own entries.</summary>
public class CommissionController(CommissionService commissions) : AppController
{
    [Authorize(Roles = Owner)]
    public async Task<IActionResult> Index() =>
        View(new CommissionLedgerViewModel { Rows = await commissions.LedgerAsync() });

    [Authorize(Roles = $"{Owner},{Moderator}")]
    public async Task<IActionResult> Mine() => View(await commissions.ListForUserAsync(UserId));
}
