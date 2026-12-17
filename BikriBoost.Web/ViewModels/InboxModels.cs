using BikriBoost.Web.Models.Entities;
namespace BikriBoost.Web.ViewModels;

public sealed record ConversationRow(int Id, ChannelType Channel, string Customer, string? Phone, ConversationStatus Status, DateTime LastMessageAt, int Unread, string? Preview, string? AssignedTo);
public sealed record InboxIndex(List<ConversationRow> Conversations, Conversation? Selected, List<Order> SelectedOrders, List<CommentThread> Comments,
    List<District> Districts, List<Thana> Thanas, List<ProductVariant> Variants, List<AppUser> Staff,
    ChannelType? Channel, ConversationStatus? Status, string? Query);
