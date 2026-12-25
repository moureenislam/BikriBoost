using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 12 · Attendance &amp; Shifts.
///
/// Any signed-in staff member checks themselves in/out once a day. Lateness and half-day status
/// are worked out automatically from the shop's Merchant.LateThresholdMinutes and
/// Merchant.HalfDayThresholdMinutes settings. Only the Owner may correct a record after the fact,
/// and a correction always keeps the reason (CorrectionReason) so it shows up in the audit trail (15).
/// </summary>
public class AttendanceService(AppDbContext db)
{
    public Task<List<Shift>> ListShiftsAsync() => db.Shifts.OrderBy(s => s.StartTime).ToListAsync();

    public async Task<Shift> CreateShiftAsync(string name, TimeOnly start, TimeOnly end)
    {
        name = (name ?? "").Trim();
        if (name == "") throw new RuleViolationException("Enter a shift name.");
        if (end <= start) throw new RuleViolationException("The shift's end time must be after its start time.");

        var shift = new Shift { Name = name, StartTime = start, EndTime = end };
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();
        return shift;
    }

    public async Task AssignShiftAsync(string userId, int shiftId)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId)
            ?? throw new RuleViolationException("Staff account not found.");
        if (!await db.Shifts.AnyAsync(s => s.Id == shiftId))
            throw new RuleViolationException("Shift not found.");
        user.ShiftId = shiftId;
        await db.SaveChangesAsync();
    }

    public Task<List<AttendanceRecord>> ListAsync(DateOnly from, DateOnly to, string? userId = null) =>
        db.AttendanceRecords.Include(r => r.User).Include(r => r.Shift)
            .Where(r => r.Date >= from && r.Date <= to)
            .Where(r => userId == null || r.UserId == userId)
            .OrderByDescending(r => r.Date).ThenBy(r => r.User!.FullName)
            .ToListAsync();

    public async Task CheckInAsync(string userId)
    {
        var user = await db.Users.Include(u => u.Shift).FirstOrDefaultAsync(u => u.Id == userId)
            ?? throw new RuleViolationException("Staff account not found.");
        if (user.ShiftId is null) throw new RuleViolationException("No shift is assigned to you yet; ask the Owner to assign one.");

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6)); // Bangladesh local date
        if (await db.AttendanceRecords.AnyAsync(r => r.UserId == userId && r.Date == today))
            throw new RuleViolationException("You already checked in today.");

        var merchant = await db.Merchants.FirstAsync(m => m.Id == user.MerchantId);
        var now = DateTime.UtcNow.AddHours(6);
        var shiftStart = now.Date.Add(user.Shift!.StartTime.ToTimeSpan());
        var minutesLate = Math.Max(0, (int)(now - shiftStart).TotalMinutes);

        db.AttendanceRecords.Add(new AttendanceRecord
        {
            UserId = userId, ShiftId = user.ShiftId, Date = today, CheckInAt = now,
            MinutesLate = minutesLate,
            Status = minutesLate > merchant.LateThresholdMinutes ? AttendanceStatus.Late : AttendanceStatus.Present,
        });
        await db.SaveChangesAsync();
    }

    public async Task CheckOutAsync(string userId)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6));
        var record = await db.AttendanceRecords.Include(r => r.Shift)
            .FirstOrDefaultAsync(r => r.UserId == userId && r.Date == today)
            ?? throw new RuleViolationException("You have not checked in today.");
        if (record.CheckOutAt is not null) throw new RuleViolationException("You already checked out today.");

        var merchant = await db.Merchants.FirstAsync(m => m.Id == record.MerchantId);
        var now = DateTime.UtcNow.AddHours(6);
        var workedMinutes = Math.Max(0, (int)(now - record.CheckInAt!.Value).TotalMinutes);
        var shiftMinutes = (int)(record.Shift!.EndTime - record.Shift.StartTime).TotalMinutes;

        record.CheckOutAt = now;
        record.OvertimeMinutes = Math.Max(0, workedMinutes - shiftMinutes);
        if (workedMinutes < merchant.HalfDayThresholdMinutes)
            record.Status = AttendanceStatus.HalfDay;
        await db.SaveChangesAsync();
    }

    /// <summary>Owner marks a day Absent or Leave for someone who never checked in (no CheckInAt).</summary>
    public async Task MarkStatusAsync(string userId, DateOnly date, AttendanceStatus status, string ownerUserId)
    {
        if (status is not (AttendanceStatus.Absent or AttendanceStatus.Leave))
            throw new RuleViolationException("Only Absent or Leave can be set without a check-in.");
        if (await db.AttendanceRecords.AnyAsync(r => r.UserId == userId && r.Date == date))
            throw new RuleViolationException("A record already exists for that day; use Correct instead.");

        db.AttendanceRecords.Add(new AttendanceRecord
        {
            UserId = userId, Date = date, Status = status,
            CorrectedByUserId = ownerUserId, CorrectionReason = $"Marked {status} by owner (no check-in).",
        });
        await db.SaveChangesAsync();
    }

    public async Task CorrectAsync(int recordId, AttendanceStatus status, DateTime? checkIn, DateTime? checkOut,
        string reason, string ownerUserId)
    {
        reason = (reason ?? "").Trim();
        if (reason == "") throw new RuleViolationException("Enter a reason for the correction.");
        var record = await db.AttendanceRecords.FirstOrDefaultAsync(r => r.Id == recordId)
            ?? throw new RuleViolationException("Attendance record not found.");
        if (checkOut is not null && checkIn is not null && checkOut <= checkIn)
            throw new RuleViolationException("Check-out must be after check-in.");

        record.Status = status;
        record.CheckInAt = checkIn;
        record.CheckOutAt = checkOut;
        record.CorrectedByUserId = ownerUserId;
        record.CorrectionReason = reason;
        await db.SaveChangesAsync();
    }
}
