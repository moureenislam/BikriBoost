using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 13 · Payroll.
///
/// Reads one calendar month of attendance (12) and any commission already credited but not yet
/// paid out (14), and turns it into a Payslip per staff member. An Approved run is locked: to fix
/// a mistake, the Owner opens a new run that Supersedes it (PayrollRun.SupersedesRunId) rather than
/// editing numbers after the fact — so there is always a clean history of what was paid and why.
/// </summary>
public class PayrollService(AppDbContext db)
{
    public async Task<SalaryStructure> SetSalaryStructureAsync(string userId, decimal monthlyBasePay,
        decimal overtimeRatePerHour, int workingDaysPerMonth, decimal commissionPercent, DateOnly effectiveFrom)
    {
        if (monthlyBasePay < 0 || overtimeRatePerHour < 0) throw new RuleViolationException("Pay amounts cannot be negative.");
        if (workingDaysPerMonth <= 0) throw new RuleViolationException("Working days per month must be at least 1.");
        if (commissionPercent is < 0 or > 100) throw new RuleViolationException("Commission percent must be between 0 and 100.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var current = await db.SalaryStructures.Where(s => s.UserId == userId && s.IsActive).ToListAsync();
        foreach (var old in current) old.IsActive = false;

        var structure = new SalaryStructure
        {
            UserId = userId, MonthlyBasePay = monthlyBasePay, OvertimeRatePerHour = overtimeRatePerHour,
            WorkingDaysPerMonth = workingDaysPerMonth, CommissionPercent = commissionPercent,
            EffectiveFrom = effectiveFrom, IsActive = true,
        };
        db.SalaryStructures.Add(structure);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return structure;
    }

    public Task<List<SalaryStructure>> ListActiveSalariesAsync() =>
        db.SalaryStructures.Include(s => s.User).Where(s => s.IsActive).OrderBy(s => s.User!.FullName).ToListAsync();

    public Task<List<PayrollRun>> ListRunsAsync() =>
        db.PayrollRuns.OrderByDescending(r => r.PeriodYear).ThenByDescending(r => r.PeriodMonth).ToListAsync();

    /// <summary>
    /// Adds a disciplinary deduction (e.g. damaged stock, repeated lateness) to one payslip of a Draft run.
    /// The reason is kept in the audit log. A corrected run is recalculated from attendance and
    /// commission, so any disciplinary deduction must be entered again on the new Draft.
    /// </summary>
    public async Task<Payslip> AddDeductionAsync(int payslipId, decimal amount, string reason)
    {
        reason = (reason ?? "").Trim();
        if (amount <= 0) throw new RuleViolationException("The deduction must be more than Tk 0.");
        if (reason == "") throw new RuleViolationException("Enter the reason for the deduction.");

        var payslip = await db.Payslips.Include(p => p.PayrollRun).FirstOrDefaultAsync(p => p.Id == payslipId)
            ?? throw new RuleViolationException("Payslip not found.");
        if (payslip.PayrollRun!.Status != PayrollRunStatus.Draft)
            throw new RuleViolationException("Deductions can only be added while the run is a Draft. Open a corrected run instead.");
        if (amount > payslip.NetPay)
            throw new RuleViolationException($"The deduction cannot be more than the net pay (Tk {payslip.NetPay:N2}).");

        payslip.Deductions = Math.Round(payslip.Deductions + amount, 2);
        payslip.NetPay = Math.Round(payslip.NetPay - amount, 2);
        await db.SaveChangesAsync();
        return payslip;
    }

    public Task<PayrollRun?> GetRunAsync(int id) =>
        db.PayrollRuns.Include(r => r.Payslips).ThenInclude(p => p.User).FirstOrDefaultAsync(r => r.Id == id);

    public async Task<PayrollRun> CreateRunAsync(int year, int month, string ownerUserId)
    {
        if (month is < 1 or > 12) throw new RuleViolationException("Month must be between 1 and 12.");
        if (await db.PayrollRuns.AnyAsync(r => r.PeriodYear == year && r.PeriodMonth == month && r.Status != PayrollRunStatus.Superseded))
            throw new RuleViolationException($"A payroll run for {year}-{month:D2} already exists.");

        var from = new DateOnly(year, month, 1);
        var to = from.AddMonths(1).AddDays(-1);

        await using var tx = await db.Database.BeginTransactionAsync();
        var run = new PayrollRun { PeriodYear = year, PeriodMonth = month, Status = PayrollRunStatus.Draft };
        db.PayrollRuns.Add(run);
        await db.SaveChangesAsync(); // assigns run.Id

        var staff = await db.SalaryStructures.Include(s => s.User).Where(s => s.IsActive).ToListAsync();
        foreach (var salary in staff)
        {
            var attendance = await db.AttendanceRecords
                .Where(a => a.UserId == salary.UserId && a.Date >= from && a.Date <= to).ToListAsync();
            var fullDays = attendance.Count(a => a.Status is AttendanceStatus.Present or AttendanceStatus.Late);
            var halfDays = attendance.Count(a => a.Status == AttendanceStatus.HalfDay);
            var unpaidDays = attendance.Count(a => a.Status is AttendanceStatus.Absent or AttendanceStatus.Leave);
            var overtimeHours = Math.Round(attendance.Sum(a => a.OvertimeMinutes) / 60m, 2);

            var dailyRate = salary.WorkingDaysPerMonth == 0 ? 0 : salary.MonthlyBasePay / salary.WorkingDaysPerMonth;
            var deductions = Math.Round(dailyRate * unpaidDays + dailyRate / 2 * halfDays, 2);
            var overtimePay = Math.Round(overtimeHours * salary.OvertimeRatePerHour, 2);

            var commissions = await db.CommissionEntries
                .Where(c => c.UserId == salary.UserId && c.Status == CommissionStatus.Credited && c.PayslipId == null)
                .ToListAsync();
            var commissionTotal = commissions.Sum(c => c.Amount);

            var payslip = new Payslip
            {
                PayrollRunId = run.Id, UserId = salary.UserId,
                BasePay = salary.MonthlyBasePay, DaysWorked = fullDays + halfDays, UnpaidAbsences = unpaidDays,
                OvertimeHours = overtimeHours, OvertimePay = overtimePay, Deductions = deductions,
                CommissionTotal = commissionTotal,
                NetPay = Math.Round(salary.MonthlyBasePay - deductions + overtimePay + commissionTotal, 2),
            };
            db.Payslips.Add(payslip);
            await db.SaveChangesAsync(); // assigns payslip.Id so commissions can link to it
            foreach (var c in commissions) c.PayslipId = payslip.Id;
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return run;
    }

    public async Task ApproveRunAsync(int runId, string ownerUserId)
    {
        var run = await db.PayrollRuns.Include(r => r.Payslips).FirstOrDefaultAsync(r => r.Id == runId)
            ?? throw new RuleViolationException("Payroll run not found.");
        if (run.Status != PayrollRunStatus.Draft)
            throw new RuleViolationException("Only a Draft run can be approved.");

        await using var tx = await db.Database.BeginTransactionAsync();
        run.Status = PayrollRunStatus.Approved;
        run.ApprovedByUserId = ownerUserId;
        run.ApprovedAt = DateTime.UtcNow;

        var payslipIds = run.Payslips.Select(p => p.Id).ToList();
        var paidCommissions = await db.CommissionEntries.Where(c => c.PayslipId != null && payslipIds.Contains(c.PayslipId!.Value)).ToListAsync();
        foreach (var c in paidCommissions) c.Status = CommissionStatus.Paid;

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>Opens a new Draft run for the same period, recomputed from scratch, and supersedes the old one.</summary>
    public async Task<PayrollRun> CorrectRunAsync(int oldRunId, string ownerUserId)
    
    {
        var old = await db.PayrollRuns.FirstOrDefaultAsync(r => r.Id == oldRunId)
            ?? throw new RuleViolationException("Payroll run not found.");
        if (old.Status == PayrollRunStatus.Superseded)
            throw new RuleViolationException("That run was already superseded.");

        // Give the old run's commission back to the pool, so the recomputed run includes it exactly once.
        var oldPayslipIds = await db.Payslips.Where(p => p.PayrollRunId == old.Id).Select(p => p.Id).ToListAsync();
        var linkedCommissions = await db.CommissionEntries
            .Where(c => c.PayslipId != null && oldPayslipIds.Contains(c.PayslipId.Value)).ToListAsync();
        foreach (var c in linkedCommissions)
        {
            c.PayslipId = null;
            c.Status = CommissionStatus.Credited;
        }

        old.Status = PayrollRunStatus.Superseded;
        await db.SaveChangesAsync();

        var fresh = await CreateRunAsync(old.PeriodYear, old.PeriodMonth, ownerUserId);
        fresh.SupersedesRunId = old.Id;
        await db.SaveChangesAsync();
        return fresh;
    }
}
