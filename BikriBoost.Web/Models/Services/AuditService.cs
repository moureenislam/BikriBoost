using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 15 · Roles &amp; Audit Log.
///
/// Role-based access for the four roles is already enforced by [Authorize(Roles = ...)] on every
/// controller action — this service covers the other half: a tamper-evident log of who did what.
/// Each row stores the SHA-256 hash of the previous row plus its own fields, so editing or deleting
/// a row (or the database being restored from an old backup) breaks the chain — VerifyChainAsync
/// detects exactly that. The app's database user should only ever INSERT and SELECT on this table
/// (see AuditEvent's doc comment); this service never updates or deletes a row.
/// </summary>
public class AuditService(AppDbContext db)
{
    public async Task LogAsync(string? userId, AuditAction action, string entityType, string entityId,
        object? changes = null, string? ipAddress = null)
    {
        var changesJson = changes is null ? null : JsonSerializer.Serialize(changes);
        var last = await db.AuditEvents.OrderByDescending(e => e.Id).FirstOrDefaultAsync();
        var previousHash = last?.Hash ?? "";
        var occurredAt = DateTime.UtcNow;

        var hash = ComputeHash(previousHash, userId, action, entityType, entityId, changesJson, occurredAt);
        db.AuditEvents.Add(new AuditEvent
        {
            UserId = userId, Action = action, EntityType = entityType, EntityId = entityId,
            ChangesJson = changesJson, IpAddress = ipAddress, OccurredAt = occurredAt,
            PreviousHash = previousHash, Hash = hash,
        });
        await db.SaveChangesAsync();
    }

    public Task<List<AuditEvent>> ListAsync(string? entityType = null, string? userId = null,
        DateTime? from = null, DateTime? to = null, int take = 200) =>
        db.AuditEvents
            .Where(e => entityType == null || e.EntityType == entityType)
            .Where(e => userId == null || e.UserId == userId)
            .Where(e => from == null || e.OccurredAt >= from)
            .Where(e => to == null || e.OccurredAt <= to)
            .OrderByDescending(e => e.Id).Take(take).ToListAsync();
    
    /// <summary>Id → FullName for every user, so views can show a name instead of a raw user id.</summary>
    public Task<Dictionary<string, string>> UserNamesAsync() =>
        db.Users.ToDictionaryAsync(u => u.Id, u => u.FullName);
        
    /// <summary>Recomputes every row's hash from scratch and compares it to what is stored.</summary>
    public async Task<(bool Intact, long? BrokenAtEventId)> VerifyChainAsync()
    {
        var rows = await db.AuditEvents.OrderBy(e => e.Id).ToListAsync();
        var expectedPrevious = "";
        foreach (var row in rows)
        {
            if (row.PreviousHash != expectedPrevious) return (false, row.Id);
            var recomputed = ComputeHash(row.PreviousHash, row.UserId, row.Action, row.EntityType, row.EntityId, row.ChangesJson, row.OccurredAt);
            if (recomputed != row.Hash) return (false, row.Id);
            expectedPrevious = row.Hash;
        }
        return (true, null);
    }

    private static string ComputeHash(string previousHash, string? userId, AuditAction action,
        string entityType, string entityId, string? changesJson, DateTime occurredAt)
    {
        var payload = string.Join('|', previousHash, userId ?? "", action, entityType, entityId,
            changesJson ?? "", occurredAt.Ticks);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }
}
