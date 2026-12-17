using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using SkiaSharp.HarfBuzz;
namespace BikriBoost.Web.Models.Services;

public sealed record ReviewForm(string ShopName, string OrderNumber, string SuggestedName, List<string> Items, DateTime ExpiresAt);
public sealed record ShopReviews(string ShopName, decimal? Average, List<Review> Reviews);

// Feature 24: only customers whose order was delivered can review, once per order, through a private link.
// Reviews stay hidden until the owner approves them; approval draws a shareable "verified purchase" card.
public sealed class ReviewService(AppDbContext db, MarketingUnitOfWork work, TimeProvider time, IWebHostEnvironment env)
{
    public const int InviteDays = 14;
    private static readonly Regex TokenShape = new("^[A-Za-z0-9_-]{32}$", RegexOptions.Compiled);

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    public static bool Eligible(Order o) => o.Status is OrderStatus.Delivered or OrderStatus.Settled;

    // A second request for the same unused invite replaces its token, so only the newest link works.
    public Task<string> Invite(int orderId) => work.Run(async () =>
    {
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == orderId) ?? throw new BusinessRuleException("Order not found in your shop.");
        Rules.Require(Eligible(order), "Only delivered orders can be invited to review.");
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');
        var invite = await db.ReviewInvites.SingleOrDefaultAsync(i => i.OrderId == orderId);
        if (invite == null)
            db.ReviewInvites.Add(invite = new ReviewInvite { OrderId = orderId });
        Rules.Require(invite.UsedAt == null, "This customer has already reviewed the order.");
        invite.TokenHash = Hash(token);
        invite.ExpiresAt = Now.AddDays(InviteDays);
        return token;
    });

    public async Task<ReviewForm?> Form(string? token)
    {
        var invite = await OpenInvite(token);
        if (invite == null)
            return null;
        var merchant = await db.Merchants.AsNoTracking().SingleAsync(m => m.Id == invite.MerchantId);
        var order = invite.Order!;
        return new ReviewForm(merchant.Name, order.OrderNumber, TrackingService.MaskName(order.ShippingName),
            order.Items.Select(i => i.ProductVariant?.Product?.Name ?? i.ProductVariant?.Sku ?? "Item").Distinct().ToList(), invite.ExpiresAt);
    }

    public Task<int> Submit(string? token, int rating, string? comment, string? displayName) => work.Run(async () =>
    {
        Rules.Require(rating is >= 1 and <= 5, "Choose 1 to 5 stars.");
        Rules.Require((comment?.Length ?? 0) <= 1000, "Comments can be at most 1,000 characters.");
        var invite = await OpenInvite(token, track: true) ?? throw new BusinessRuleException("This review link is not valid any more.");
        var name = string.IsNullOrWhiteSpace(displayName) ? TrackingService.MaskName(invite.Order!.ShippingName) : displayName.Trim();
        Rules.Require(name.Length <= 100, "Name can be at most 100 characters.");
        invite.UsedAt = Now;
        var review = new Review { MerchantId = invite.MerchantId, ReviewInvite = invite, OrderId = invite.OrderId, Rating = (byte)rating, Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), CustomerDisplayName = name, Status = ReviewStatus.Pending };
        db.Reviews.Add(review);
        await db.SaveChangesAsync();
        return review.Id;
    });

    public Task<int> Moderate(int reviewId, bool approve, string userId) => work.Run(async () =>
    {
        var review = await db.Reviews.Include(r => r.Order).SingleOrDefaultAsync(r => r.Id == reviewId) ?? throw new BusinessRuleException("Review not found.");
        Rules.Require(review.Status == ReviewStatus.Pending, "This review has already been moderated.");
        review.Status = approve ? ReviewStatus.Approved : ReviewStatus.Rejected;
        review.ModeratedByUserId = userId;
        review.ModeratedAt = Now;
        if (approve)
        {
            var merchant = await db.Merchants.SingleAsync(m => m.Id == review.MerchantId);
            var kit = await db.BrandKits.Where(k => k.IsActive).OrderByDescending(k => k.Id).FirstOrDefaultAsync();
            var file = $"review-{review.MerchantId}-{review.Id}.png";
            Directory.CreateDirectory(CardFolder);
            await File.WriteAllBytesAsync(Path.Combine(CardFolder, file), DrawCard(merchant.Name, review.Rating, review.Comment, review.CustomerDisplayName, kit?.Palette));
            review.CardImagePath = file;
        }
        return reviewId;
    });

    public string CardFolder => Path.Combine(env.ContentRootPath, "App_Data", "reviews");
    public string? CardPath(Review r) => r.CardImagePath == null ? null : Path.Combine(CardFolder, Path.GetFileName(r.CardImagePath));

    public async Task<ShopReviews?> Public(string slug)
    {
        var merchant = await db.Merchants.AsNoTracking().SingleOrDefaultAsync(m => m.Slug == slug && m.IsActive);
        if (merchant == null)
            return null;
        var reviews = await db.Reviews.IgnoreQueryFilters().AsNoTracking().Where(r => r.MerchantId == merchant.Id && r.Status == ReviewStatus.Approved)
            .OrderByDescending(r => r.ModeratedAt).Take(50).ToListAsync();
        return new ShopReviews(merchant.Name, reviews.Count == 0 ? null : Math.Round((decimal)reviews.Average(r => r.Rating), 1), reviews);
    }

    // 1080×1080 PNG for posting on Facebook or Instagram. Bangla comments use a font that has Bengali glyphs.
    public static byte[] DrawCard(string shop, int rating, string? comment, string name, string? palette)
    {
        var colours = (palette ?? "").Split(',').Select(c => c.Trim()).Where(c => Regex.IsMatch(c, "^#[0-9A-Fa-f]{6}$")).ToList();
        var background = SKColor.Parse(colours.ElementAtOrDefault(0) ?? "#195B43");
        var accent = SKColor.Parse(colours.ElementAtOrDefault(1) ?? "#D6F19A");
        var text = comment ?? "";
        // Bengali needs a font with Bengali glyphs and HarfBuzz shaping, or vowel signs and conjuncts come out in the wrong order.
        static SKTypeface Face(string s) => (s.Any(c => c is >= 'ঀ' and <= '৿') ? SKFontManager.Default.MatchCharacter('অ') : SKTypeface.FromFamilyName("Arial")) ?? SKTypeface.Default;
        using var bitmap = new SKBitmap(1080, 1080);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(background);
            using var paint = new SKPaint { Color = accent, IsAntialias = true };
            using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var stars = new SKFont(SKFontManager.Default.MatchCharacter('★') ?? SKTypeface.Default, 96);
            var bodyFace = Face(text);
            using var body = new SKFont(bodyFace, 50);
            using var bodyShaper = new SKShaper(bodyFace);
            var nameFace = Face(name);
            using var nameFont = new SKFont(nameFace, 34);
            using var nameShaper = new SKShaper(nameFace);
            using var small = new SKFont(SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default, 34);
            canvas.DrawText(new string('★', rating) + new string('☆', 5 - rating), 90, 230, stars, paint);
            var y = 360f;
            foreach (var line in Wrap($"“{text}”", s => bodyShaper.Shape(s, body).Width, 900).Take(9))
            {
                canvas.DrawShapedText(bodyShaper, line, 90, y, body, white);
                y += 66;
            }
            canvas.DrawShapedText(nameShaper, $"— {name}", 90, 900, nameFont, white);
            canvas.DrawText($"Verified purchase · {shop}", 90, 960, small, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static IEnumerable<string> Wrap(string text, Func<string, float> measure, float width)
    {
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && measure(next) > width)
            {
                yield return line;
                line = word;
            }
            else
                line = next;
        }
        if (line.Length > 0)
            yield return line;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private async Task<ReviewInvite?> OpenInvite(string? token, bool track = false)
    {
        if (token == null || !TokenShape.IsMatch(token))
            return null;
        var hash = Hash(token);
        var query = db.ReviewInvites.IgnoreQueryFilters().Include(i => i.Order!).ThenInclude(o => o.Items).ThenInclude(i => i.ProductVariant!).ThenInclude(v => v.Product).Where(i => i.TokenHash == hash);
        var invite = await (track ? query : query.AsNoTracking()).SingleOrDefaultAsync();
        if (invite == null || invite.UsedAt != null || invite.ExpiresAt <= Now || !Eligible(invite.Order!))
            return null;
        return await db.Merchants.AnyAsync(m => m.Id == invite.MerchantId && m.IsActive) ? invite : null;
    }
}
