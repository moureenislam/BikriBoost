using BikriBoost.Web.Models.Entities;

namespace BikriBoost.Web.ViewModels;

public class ReturnListViewModel
{
    public ReturnStatus? Status { get; set; }
    public List<ReturnCase> Cases { get; set; } = [];
}
