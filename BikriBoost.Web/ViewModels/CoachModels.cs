using BikriBoost.Web.Models.Entities;
namespace BikriBoost.Web.ViewModels;

public sealed record CoachIndex(BusinessProfile? Profile, List<CoachChatMessage> History, bool AiConfigured);
