using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 12 · Attendance &amp; Shifts.</summary>
public class Feature12Tests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature12Tests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Checking_in_without_an_assigned_shift_is_refused()
    {
        // Owner2 (shop 2) has no ShiftId in the seed data.
        _t.Merchant.MerchantId = TestDb.Shop2;
        using var db = _t.NewContext();
        var attendance = new AttendanceService(db);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => attendance.CheckInAsync(TestDb.Owner2));
        Assert.Contains("No shift is assigned", e.Message);
    }

    [Fact]
    public async Task Checking_in_twice_the_same_day_is_refused()
    {
        await _s.Attendance.CheckInAsync(TestDb.Moderator1);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Attendance.CheckInAsync(TestDb.Moderator1));
        Assert.Contains("already checked in", e.Message);
    }

    [Fact]
    public async Task Checking_out_without_checking_in_is_refused()
    {
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Attendance.CheckOutAsync(TestDb.Moderator1));
        Assert.Contains("have not checked in", e.Message);
    }

    [Fact]
    public async Task Check_in_then_check_out_records_a_full_cycle()
    {
        await _s.Attendance.CheckInAsync(TestDb.Moderator1);
        await _s.Attendance.CheckOutAsync(TestDb.Moderator1);

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6));
        var record = await _s.Db.AttendanceRecords.FirstAsync(r => r.UserId == TestDb.Moderator1 && r.Date == today);
        Assert.NotNull(record.CheckInAt);
        Assert.NotNull(record.CheckOutAt);

        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Attendance.CheckOutAsync(TestDb.Moderator1));
        Assert.Contains("already checked out", e.Message);
    }

    [Fact]
    public async Task Owner_can_mark_a_day_absent_without_a_check_in()
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6)).AddDays(-1);
        await _s.Attendance.MarkStatusAsync(TestDb.Moderator1, date, AttendanceStatus.Absent, TestDb.Owner1);

        var record = await _s.Db.AttendanceRecords.FirstAsync(r => r.UserId == TestDb.Moderator1 && r.Date == date);
        Assert.Equal(AttendanceStatus.Absent, record.Status);
        Assert.Equal(TestDb.Owner1, record.CorrectedByUserId);

        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Attendance.MarkStatusAsync(TestDb.Moderator1, date, AttendanceStatus.Leave, TestDb.Owner1));
        Assert.Contains("already exists", e.Message);
    }

    [Fact]
    public async Task A_correction_requires_a_reason_and_is_logged()
    {
        await _s.Attendance.CheckInAsync(TestDb.Moderator1);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6));
        var id = (await _s.Db.AttendanceRecords.FirstAsync(r => r.UserId == TestDb.Moderator1 && r.Date == today)).Id;

        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Attendance.CorrectAsync(id, AttendanceStatus.Present, null, null, "  ", TestDb.Owner1));
        Assert.Contains("reason", e.Message);

        await _s.Attendance.CorrectAsync(id, AttendanceStatus.HalfDay, null, null, "left early for a family emergency", TestDb.Owner1);
        var record = await _s.Db.AttendanceRecords.AsNoTracking().FirstAsync(r => r.Id == id);
        Assert.Equal(AttendanceStatus.HalfDay, record.Status);
        Assert.Equal(TestDb.Owner1, record.CorrectedByUserId);
    }
}
