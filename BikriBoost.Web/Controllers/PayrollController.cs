using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 13 · Payroll. Owner-only: salary structures and monthly payroll runs.</summary>
[Authorize(Roles = Owner)]
public class PayrollController(AppDbContext db, PayrollService payroll) : AppController
{
    public async Task<IActionResult> Index()
    {
        var staff = await db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName }).ToListAsync();
        return View(new PayrollIndexViewModel
        {
            Runs = await payroll.ListRunsAsync(),
            Salaries = await payroll.ListActiveSalariesAsync(),
            Staff = staff.Select(s => (s.Id, s.FullName)).ToList(),
        });
    }

    public async Task<IActionResult> Details(int id)
    {
        var run = await payroll.GetRunAsync(id);
        if (run is null) return NotFound();
        return View(run);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetSalary(string userId, decimal monthlyBasePay, decimal overtimeRatePerHour,
        int workingDaysPerMonth, decimal commissionPercent, DateOnly effectiveFrom)
    {
        if (await TryRunAsync(() => payroll.SetSalaryStructureAsync(userId, monthlyBasePay, overtimeRatePerHour,
            workingDaysPerMonth, commissionPercent, effectiveFrom), "Salary structure saved."))
            await AuditAsync(AuditAction.Create, "Salary", userId,
                new { monthlyBasePay, overtimeRatePerHour, workingDaysPerMonth, commissionPercent, effectiveFrom });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateRun(int year, int month)
    {
        var ok = await TryRunAsync(async () =>
        {
            var run = await payroll.CreateRunAsync(year, month, UserId);
            TempData["RunId"] = run.Id;
            await AuditAsync(AuditAction.Create, "PayrollRun", run.Id, new { year, month, status = "Draft" });
        }, "Payroll run created as Draft.");
        return ok ? RedirectToAction(nameof(Details), new { id = TempData["RunId"] }) : RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id)
    {
        if (await TryRunAsync(() => payroll.ApproveRunAsync(id, UserId), "Payroll run approved and locked."))
            await AuditAsync(AuditAction.Update, "PayrollRun", id, new { status = "Approved" });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Correct(int id)
    {
        var ok = await TryRunAsync(async () =>
        {
            var fresh = await payroll.CorrectRunAsync(id, UserId);
            TempData["RunId"] = fresh.Id;
            await AuditAsync(AuditAction.Update, "PayrollRun", id, new { status = "Superseded", replacedByRunId = fresh.Id });
        }, "A new corrected run was created; the old one is now Superseded. Re-enter any disciplinary deductions on it.");
        return ok ? RedirectToAction(nameof(Details), new { id = TempData["RunId"] }) : RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDeduction(int runId, int payslipId, decimal amount, string reason)
    {
        if (await TryRunAsync(() => payroll.AddDeductionAsync(payslipId, amount, reason), $"Deduction of Tk {amount:N2} added."))
            await AuditAsync(AuditAction.Update, "Payslip", payslipId, new { deduction = amount, reason });
        return RedirectToAction(nameof(Details), new { id = runId });
    }
}
