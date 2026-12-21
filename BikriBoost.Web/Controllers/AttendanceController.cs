using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 12 · Attendance &amp; Shifts. Every staff role checks itself in/out; only the Owner manages shifts and corrections.</summary>
public class AttendanceController(AppDbContext db, AttendanceService attendance) : AppController
{
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6));
        var rangeFrom = from ?? today.AddDays(-13);
        var rangeTo = to ?? today;

        var todayRecord = await db.AttendanceRecords.FirstOrDefaultAsync(r => r.UserId == UserId && r.Date == today);
        var staff = await db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName }).ToListAsync();

        return View(new AttendanceIndexViewModel
        {
            From = rangeFrom, To = rangeTo,
            Records = await attendance.ListAsync(rangeFrom, rangeTo, IsOwner ? null : UserId),
            Shifts = await attendance.ListShiftsAsync(),
            Staff = staff.Select(s => (s.Id, s.FullName)).ToList(),
            HasCheckedInToday = todayRecord is not null,
            HasCheckedOutToday = todayRecord?.CheckOutAt is not null,
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckIn()
    {
        if (await TryRunAsync(() => attendance.CheckInAsync(UserId), "Checked in."))
            await AuditAsync(AuditAction.Create, "Attendance", UserId, new { checkIn = DateTime.UtcNow.AddHours(6) });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckOut()
    {
        if (await TryRunAsync(() => attendance.CheckOutAsync(UserId), "Checked out."))
            await AuditAsync(AuditAction.Update, "Attendance", UserId, new { checkOut = DateTime.UtcNow.AddHours(6) });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, Authorize(Roles = Owner), ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateShift(string name, TimeOnly start, TimeOnly end)
    {
        await TryRunAsync(async () =>
        {
            var shift = await attendance.CreateShiftAsync(name, start, end);
            await AuditAsync(AuditAction.Create, "Shift", shift.Id, new { shift.Name, start, end });
        }, "Shift created.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, Authorize(Roles = Owner), ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignShift(string userId, int shiftId)
    {
        if (await TryRunAsync(() => attendance.AssignShiftAsync(userId, shiftId), "Shift assigned."))
            await AuditAsync(AuditAction.Update, "Staff", userId, new { shiftId });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, Authorize(Roles = Owner), ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkStatus(string userId, DateOnly date, AttendanceStatus status)
    {
        if (await TryRunAsync(() => attendance.MarkStatusAsync(userId, date, status, UserId), "Attendance recorded."))
            await AuditAsync(AuditAction.Create, "Attendance", userId, new { date, status });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, Authorize(Roles = Owner), ValidateAntiForgeryToken]
    public async Task<IActionResult> Correct(int id, AttendanceStatus status, DateTime? checkIn, DateTime? checkOut, string reason)
    {
        if (await TryRunAsync(() => attendance.CorrectAsync(id, status, checkIn, checkOut, reason, UserId), "Attendance corrected."))
            await AuditAsync(AuditAction.Update, "Attendance", id, new { status, checkIn, checkOut, reason });
        return RedirectToAction(nameof(Index));
    }
}
