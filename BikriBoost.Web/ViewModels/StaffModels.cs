namespace BikriBoost.Web.ViewModels;

public class StaffIndexViewModel
{
    public List<(string Id, string FullName, string? Email, string? Role)> Staff { get; set; } = [];
    public string[] AssignableRoles { get; set; } = [];
}
