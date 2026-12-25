using BikriBoost.Web.Models.Entities;

namespace BikriBoost.Web.ViewModels;

public class PayrollIndexViewModel
{
    public List<PayrollRun> Runs { get; set; } = [];
    public List<SalaryStructure> Salaries { get; set; } = [];
    public List<(string Id, string Name)> Staff { get; set; } = [];
}
