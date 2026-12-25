using BikriBoost.Web.Models.Entities;

namespace BikriBoost.Web.ViewModels;

public class AuditIndexViewModel
{
    public string? EntityType { get; set; }
    public string? UserId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public List<AuditEvent> Events { get; set; } = [];
    public Dictionary<string, string> UserNames { get; set; } = [];
    public bool? ChainIntact { get; set; }
    public long? BrokenAtEventId { get; set; }
}
