using BikriBoost.Web.Models.Entities;

namespace BikriBoost.Web.ViewModels;

public class ModeratorMetricsViewModel
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public List<ModeratorMetric> Rows { get; set; } = [];
}
