using BikriBoost.Web.Models.Entities;

namespace BikriBoost.Web.ViewModels;

public class AttendanceIndexViewModel
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public List<AttendanceRecord> Records { get; set; } = [];
    public List<Shift> Shifts { get; set; } = [];
    public List<(string Id, string Name)> Staff { get; set; } = [];
    public bool HasCheckedInToday { get; set; }
    public bool HasCheckedOutToday { get; set; }
}
