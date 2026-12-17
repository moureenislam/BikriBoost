using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using BikriBoost.Web.Models.Entities;
namespace BikriBoost.Web.Models.Services;

// Feature 25 chat through the Claude API. The key comes from configuration ("Coach:ApiKey" in user secrets)
// or the ANTHROPIC_API_KEY environment variable; it is never stored in source or the database.
public sealed class ClaudeCoachModel : ICoachModel
{
    private readonly AnthropicClient? client;
    private readonly string model;
    private readonly ILogger<ClaudeCoachModel> logger;

    public ClaudeCoachModel(IConfiguration config, ILogger<ClaudeCoachModel> logger)
    {
        this.logger = logger;
        model = config["Coach:Model"] is { Length: > 0 } m ? m : "claude-opus-5-5";
        var key = config["Coach:ApiKey"] is { Length: > 0 } k ? k : Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (!string.IsNullOrWhiteSpace(key) && config.GetValue("Coach:Enabled", true))
            client = new AnthropicClient { ApiKey = key, Timeout = TimeSpan.FromSeconds(60), MaxRetries = 2 };
    }

    public bool IsConfigured => client != null;

    public async Task<string?> Reply(string system, IReadOnlyList<CoachTurn> conversation, CancellationToken ct = default)
    {
        if (client == null)
            return null;
        var messages = Normalise(conversation);
        if (messages.Count == 0)
            return null;
        try
        {
            var response = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = model,
                MaxTokens = 4096,
                System = system,
                // Short coaching answers: low effort keeps replies quick without changing the model.
                OutputConfig = new BetaOutputConfig { Effort = Effort.Low },
                // If a safety classifier declines, the API retries on a suitable fallback model in the same call.
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
                Messages = messages,
            }, ct);
            if (response.StopReason == "refusal")
            {
                logger.LogInformation("Coach reply was declined ({Category}).", response.StopDetails?.Category);
                return null;
            }
            var text = string.Join("\n", response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text)).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (AnthropicRateLimitException e)
        {
            logger.LogWarning(e, "Coach rate limited.");
        }
        catch (AnthropicApiException e)
        {
            logger.LogWarning(e, "Coach API call failed.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Coach API unreachable.");
        }
        return null;
    }

    // The API expects the conversation to start with the user; consecutive turns by the same role are merged.
    private static List<BetaMessageParam> Normalise(IReadOnlyList<CoachTurn> turns)
    {
        var merged = new List<CoachTurn>();
        foreach (var t in turns.SkipWhile(t => t.Role != ChatRole.User))
        {
            if (merged.Count > 0 && merged[^1].Role == t.Role)
                merged[^1] = t with { Content = merged[^1].Content + "\n\n" + t.Content };
            else
                merged.Add(t);
        }
        return merged.Select(t => t.Role == ChatRole.User
            ? (BetaMessageParam)new BetaUserMessageParam { Content = t.Content }
            : new BetaAssistantMessageParam { Content = t.Content }).ToList();
    }
}
