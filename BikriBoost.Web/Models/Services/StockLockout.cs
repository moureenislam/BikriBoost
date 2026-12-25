using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 16 · automatic safety-stock lockout.
///
/// A variant is locked out of new orders as soon as its Available count (Stock − Reserved) falls to
/// or below its SafetyThreshold, and unlocked again as soon as it rises above it. Every service that
/// changes Stock, Reserved or the threshold calls <see cref="ApplyAsync"/> right after the change and
/// before SaveChanges, so the lock and its StockEvent are saved in the same transaction as the number.
///
/// Only locks this class made itself are lifted automatically. A lock a person set by hand
/// (e.g. "recount in progress") stays until a person removes it.
/// </summary>
public static class StockLockout
{
    /// <summary>Notes on automatic LockedOut/Unlocked events start with this, so manual locks can be told apart.</summary>
    public const string AutoPrefix = "Automatic:";

    public static async Task ApplyAsync(AppDbContext db, ProductVariant v, string? userId, int? orderId = null)
    {
        var atOrBelowThreshold = v.Available <= v.SafetyThreshold;

        if (atOrBelowThreshold && !v.IsLockedOut)
        {
            v.IsLockedOut = true;
            Log(db, v, StockEventType.LockedOut, userId, orderId,
                $"{AutoPrefix} only {v.Available} available, at or below the safety threshold of {v.SafetyThreshold}.");
            return;
        }

        if (!atOrBelowThreshold && v.IsLockedOut && v.Id != 0)
        {
            var lastLockNote = await db.StockEvents
                .Where(e => e.ProductVariantId == v.Id && e.Type == StockEventType.LockedOut)
                .OrderByDescending(e => e.Id)
                .Select(e => e.Note)
                .FirstOrDefaultAsync();
            if (lastLockNote is not null && lastLockNote.StartsWith(AutoPrefix))
            {
                v.IsLockedOut = false;
                Log(db, v, StockEventType.Unlocked, userId, orderId,
                    $"{AutoPrefix} {v.Available} available again, above the safety threshold of {v.SafetyThreshold}.");
            }
        }
    }

    private static void Log(AppDbContext db, ProductVariant v, StockEventType type, string? userId, int? orderId, string note) =>
        db.StockEvents.Add(new StockEvent
        {
            MerchantId = v.MerchantId,
            ProductVariant = v,
            Type = type,
            QuantityChange = 0,
            StockAfter = v.Stock,
            OrderId = orderId,
            UserId = userId,
            Note = note,
        });
}
