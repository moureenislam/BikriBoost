using System.Text;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Web.Models.Services;

public sealed record CoachProfileInput(string ProductIdea, string? Category, decimal StartingBudget, int HoursPerWeek, string? Skills, string? Devices, bool HasTradeLicense, string Language);
public sealed record CoachTurn(ChatRole Role, string Content);

// The language model only explains a plan. It never sees anything it can change.
public interface ICoachModel
{
    bool IsConfigured { get; }
    /// <summary>Returns the reply, or null when the model is not configured or the call failed.</summary>
    Task<string?> Reply(string system, IReadOnlyList<CoachTurn> conversation, CancellationToken ct = default);
}

// Feature 25: the readiness verdict, budget split and roadmap are computed by fixed rules (versioned for reproducibility).
public static class CoachRules
{
    public const string Version = "1";
    public const decimal MinimumBudget = 5000, ComfortableBudget = 20000;
    public const int MinimumHours = 5, ComfortableHours = 10;

    public static (ReadinessVerdict Verdict, List<string> Reasons) Assess(CoachProfileInput p)
    {
        var blockers = new List<string>();
        if (p.StartingBudget < MinimumBudget)
            blockers.Add($"A budget under BDT {MinimumBudget:N0} cannot cover a first stock batch, packaging and delivery deposits.");
        if (p.HoursPerWeek < MinimumHours)
            blockers.Add($"Fewer than {MinimumHours} hours a week is not enough to answer chats and pack orders on time.");
        if (string.IsNullOrWhiteSpace(p.Devices))
            blockers.Add("You need at least a smartphone with a camera to post products and reply to customers.");
        if (blockers.Count > 0)
            return (ReadinessVerdict.NeedFirst, blockers);

        var cautions = new List<string>();
        if (p.StartingBudget < ComfortableBudget)
            cautions.Add($"With under BDT {ComfortableBudget:N0}, start with a small test batch and few designs.");
        if (p.HoursPerWeek < ComfortableHours)
            cautions.Add($"With under {ComfortableHours} hours a week, limit yourself to one channel and set reply hours.");
        if (cautions.Count > 0)
            return (ReadinessVerdict.StartSmaller, cautions);
        return (ReadinessVerdict.StartNow, ["Your budget and available time support a full first month."]);
    }

    // Percentages of the starting budget: stock, packaging, delivery reserve, boosting, branding.
    public static (int Stock, int Packaging, int Delivery, int Boosting, int Branding) Shares(ReadinessVerdict v) => v switch
    {
        ReadinessVerdict.StartNow => (50, 8, 12, 20, 10),
        ReadinessVerdict.StartSmaller => (60, 8, 12, 15, 5),
        _ => (70, 10, 15, 5, 0)
    };

    // Whole taka per line; rounding leftovers go to stock so the lines always add up to the budget.
    public static (decimal Stock, decimal Packaging, decimal Delivery, decimal Boosting, decimal Branding) Split(decimal budget, ReadinessVerdict v)
    {
        var s = Shares(v);
        decimal Part(int pct) => Math.Floor(budget * pct / 100m);
        var packaging = Part(s.Packaging);
        var delivery = Part(s.Delivery);
        var boosting = Part(s.Boosting);
        var branding = Part(s.Branding);
        return (budget - packaging - delivery - boosting - branding, packaging, delivery, boosting, branding);
    }

    public static List<RoadmapItem> Roadmap(CoachProfileInput p, ReadinessVerdict verdict, IReadOnlyList<string> reasons, decimal boosting)
    {
        var items = new List<RoadmapItem>();
        void Add(int week, string title, string description, int? feature = null, string? link = null) =>
            items.Add(new RoadmapItem { Week = week, SortOrder = items.Count(i => i.Week == week), Title = title, Description = description, FeatureNumber = feature, LinkPath = link });

        if (verdict == ReadinessVerdict.NeedFirst)
            Add(1, "Close the gaps before buying stock", string.Join(" ", reasons));
        Add(1, "Add your products and stock", $"List \"{p.ProductIdea}\" with sizes or colours and how many you have.", 16);
        Add(1, "Set up your brand kit", "Save your colours and logo so every post looks like the same shop.", 20, "/Assets");
        if (!p.HasTradeLicense)
            Add(1, "Apply for a trade licence", "You can start selling online first, but courier COD accounts and bank payouts usually ask for one.");
        Add(2, "Write your first three posts", "Show the product in use, the price, and how to order. Check them against platform rules.", 17, "/Composer");
        Add(2, "Get posts approved and scheduled", "Plan posts for the evenings when your customers are online.", 19, "/Calendar");
        Add(3, "Answer every chat from one inbox", "Reply within an hour and turn chats into orders without copying details by hand.", 1, "/Inbox");
        if (boosting > 0)
            Add(3, "Run a small starter campaign", $"Spend at most BDT {boosting:N0} this month. Use a coupon so you can see which posts bring orders.", 21, "/Campaigns");
        else
            Add(3, "Grow without paid ads", "Ask your first customers to share your page and post in local buy-and-sell groups.");
        Add(4, "Send tracking links to customers", "Fewer \"where is my parcel?\" calls and fewer refused deliveries.", 10, "/Tracking");
        Add(4, "Check what actually made money", "Look at settled revenue after product cost, delivery, returns and ads before you restock.", 22, "/Dashboard");
        return items;
    }
}

public sealed class CoachService(AppDbContext db, MarketingUnitOfWork work, ICoachModel model, TimeProvider time)
{
    public const int DailyMessageLimit = 30;
    public const string UnavailableReply = "The AI coach is not available right now, so here is your plan summary instead.";

    public Task<BusinessProfile?> Profile(string userId) =>
        db.BusinessProfiles.Include(p => p.Plan!).ThenInclude(p => p.RoadmapItems)
            .Where(p => p.UserId == userId).OrderByDescending(p => p.Id).FirstOrDefaultAsync();

    public static CoachProfileInput Validate(CoachProfileInput input)
    {
        Rules.Require(input.StartingBudget is >= 0 and <= 100_000_000, "Budget must be between 0 and 10 crore BDT.");
        Rules.Require(input.HoursPerWeek is >= 0 and <= 112, "Hours per week must be between 0 and 112.");
        Rules.Require(input.Language is "bn" or "en", "Choose Bangla or English.");
        Rules.Require((input.Category?.Length ?? 0) <= 100 && (input.Skills?.Length ?? 0) <= 300 && (input.Devices?.Length ?? 0) <= 200, "One of the fields is too long.");
        return input with { ProductIdea = Rules.Text(input.ProductIdea, 200, "Product idea"), Category = Clean(input.Category), Skills = Clean(input.Skills), Devices = Clean(input.Devices) };
    }

    // Saving the profile recomputes the plan and roadmap. Chat history is kept.
    public Task<int> SaveProfile(string userId, CoachProfileInput raw) => work.Run(async () =>
    {
        var input = Validate(raw);
        var profile = await Profile(userId);
        if (profile == null)
        {
            profile = new BusinessProfile { UserId = userId };
            db.BusinessProfiles.Add(profile);
        }
        profile.ProductIdea = input.ProductIdea;
        profile.Category = input.Category;
        profile.StartingBudget = input.StartingBudget;
        profile.HoursPerWeek = input.HoursPerWeek;
        profile.Skills = input.Skills;
        profile.Devices = input.Devices;
        profile.HasTradeLicense = input.HasTradeLicense;
        profile.Language = input.Language;

        var (verdict, reasons) = CoachRules.Assess(input);
        var split = CoachRules.Split(input.StartingBudget, verdict);
        var plan = profile.Plan ??= new CoachPlan();
        plan.Verdict = verdict;
        plan.VerdictReasons = string.Join(" ", reasons)[..Math.Min(1000, string.Join(" ", reasons).Length)];
        (plan.BudgetStock, plan.BudgetPackaging, plan.BudgetDelivery, plan.BudgetBoosting, plan.BudgetBranding) = split;
        plan.RulesVersion = CoachRules.Version;
        plan.GeneratedAt = Now;
        db.RoadmapItems.RemoveRange(plan.RoadmapItems);
        plan.RoadmapItems = CoachRules.Roadmap(input, verdict, reasons, split.Boosting);
        await db.SaveChangesAsync();
        return profile.Id;
    });

    public Task<int> ToggleStep(string userId, int itemId) => work.Run(async () =>
    {
        var item = await db.RoadmapItems.SingleOrDefaultAsync(i => i.Id == itemId && i.CoachPlan!.BusinessProfile!.UserId == userId)
            ?? throw new BusinessRuleException("Roadmap step not found.");
        item.IsDone = !item.IsDone;
        return itemId;
    });

    public async Task<List<CoachChatMessage>> History(int planId) =>
        await db.CoachChatMessages.Where(m => m.CoachPlanId == planId).OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync();

    // The question is stored before the model call, and the model call runs outside any database transaction.
    public async Task<CoachChatMessage> Ask(string userId, string question, CancellationToken ct = default)
    {
        var text = Rules.Text(question, 1000, "Question");
        var profile = await Profile(userId) ?? throw new BusinessRuleException("Save your business profile first.");
        var plan = profile.Plan!;
        var since = Now.AddDays(-1);
        var asked = await db.CoachChatMessages.CountAsync(m => m.CoachPlanId == plan.Id && m.Role == ChatRole.User && m.CreatedAt > since, ct);
        Rules.Require(asked < DailyMessageLimit, $"You have reached today's limit of {DailyMessageLimit} questions. Try again tomorrow.");

        db.CoachChatMessages.Add(new CoachChatMessage { CoachPlanId = plan.Id, Role = ChatRole.User, Content = text, CreatedAt = Now });
        await db.SaveChangesAsync(ct);

        var conversation = (await History(plan.Id)).TakeLast(20).Where(m => !m.IsFallback).Select(m => new CoachTurn(m.Role, m.Content)).ToList();
        var reply = await model.Reply(SystemPrompt(profile, plan), conversation, ct);
        var answer = new CoachChatMessage { CoachPlanId = plan.Id, Role = ChatRole.Assistant, Content = reply ?? Fallback(profile, plan), IsFallback = reply == null, CreatedAt = Now };
        db.CoachChatMessages.Add(answer);
        await db.SaveChangesAsync(ct);
        return answer;
    }

    public static string SystemPrompt(BusinessProfile p, CoachPlan plan) => Invariant(() =>
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are the BikriBoost business coach for first-time online sellers in Bangladesh who sell through Facebook, Instagram and WhatsApp, take Cash on Delivery or bKash/Nagad payments, and ship with couriers such as Pathao, Steadfast and RedX.");
        sb.AppendLine("The seller's readiness verdict, budget split and roadmap below were calculated by fixed rules. Explain them, help the seller act on them and answer questions about starting and running the shop. Do not change or recalculate the verdict or the taka amounts; if the seller wants different numbers, tell them to edit their profile so the plan is recalculated.");
        sb.AppendLine("Keep answers short and practical: a few sentences or a short list, with concrete next steps. For licences, tax or legal questions, give general guidance and tell them to confirm with the local city corporation, union parishad or a professional. Do not invent prices, laws or statistics.");
        sb.AppendLine(p.Language == "bn" ? "Answer in Bangla (Bengali script), using common English terms like COD, bKash or Facebook page where sellers normally do." : "Answer in English.");
        sb.AppendLine();
        sb.AppendLine("<seller_profile>");
        sb.AppendLine($"Product idea: {p.ProductIdea}");
        sb.AppendLine($"Category: {p.Category ?? "not given"}");
        sb.AppendLine($"Starting budget: BDT {p.StartingBudget:N0}");
        sb.AppendLine($"Hours per week: {p.HoursPerWeek}");
        sb.AppendLine($"Skills: {p.Skills ?? "not given"}");
        sb.AppendLine($"Devices: {p.Devices ?? "none listed"}");
        sb.AppendLine($"Trade licence: {(p.HasTradeLicense ? "yes" : "no")}");
        sb.AppendLine("</seller_profile>");
        sb.AppendLine("<plan>");
        sb.AppendLine($"Verdict: {plan.Verdict} ({plan.VerdictReasons})");
        sb.AppendLine($"Budget: stock BDT {plan.BudgetStock:N0}, packaging BDT {plan.BudgetPackaging:N0}, delivery reserve BDT {plan.BudgetDelivery:N0}, boosting BDT {plan.BudgetBoosting:N0}, branding BDT {plan.BudgetBranding:N0}");
        foreach (var i in plan.RoadmapItems.OrderBy(i => i.Week).ThenBy(i => i.SortOrder))
            sb.AppendLine($"Week {i.Week}: {i.Title}{(i.IsDone ? " (done)" : "")} - {i.Description}");
        sb.AppendLine("</plan>");
        return sb.ToString();
    });

    public static string Fallback(BusinessProfile p, CoachPlan plan) => Invariant(() =>
    {
        var next = plan.RoadmapItems.Where(i => !i.IsDone).OrderBy(i => i.Week).ThenBy(i => i.SortOrder).FirstOrDefault();
        return $"{UnavailableReply}\nVerdict: {plan.Verdict}. {plan.VerdictReasons}\nBudget: stock BDT {plan.BudgetStock:N0}, packaging BDT {plan.BudgetPackaging:N0}, delivery BDT {plan.BudgetDelivery:N0}, boosting BDT {plan.BudgetBoosting:N0}, branding BDT {plan.BudgetBranding:N0}."
            + (next == null ? "\nEvery roadmap step is done." : $"\nNext step (week {next.Week}): {next.Title}. {next.Description}");
    });

    // Taka amounts sent to the model and shown in fallback replies use the same format on every server locale.
    private static string Invariant(Func<string> build)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try { return build(); }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
