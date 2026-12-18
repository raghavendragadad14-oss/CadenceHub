using System.Security.Cryptography;
using System.Text;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Infrastructure.Api;

/// <summary>Creates, checks and revokes API keys. Keys look like "chk_" followed by 43 random characters.</summary>
public class ApiKeyService(AppDbContext db, IClock clock)
{
    public const string KeyStart = "chk_";

    public async Task<(ApiKey Key, string Secret)> CreateAsync(
        string name, ApiKeyAccess access, Guid actsAsUserId, Guid createdById, DateTime? expiresAtUtc, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new BusinessRuleException("Name the key after the system that uses it.");
        if (expiresAtUtc is { } e && e <= clock.UtcNow) throw new BusinessRuleException("Pick an expiry date in the future.");

        var secret = KeyStart + Base64Url(RandomNumberGenerator.GetBytes(32));
        var key = new ApiKey
        {
            Name = name.Trim().Length > 100 ? name.Trim()[..100] : name.Trim(),
            Prefix = secret[..12],
            Hash = HashOf(secret),
            Access = access,
            ActsAsUserId = actsAsUserId,
            CreatedById = createdById,
            ExpiresAtUtc = expiresAtUtc,
        };
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct);
        return (key, secret);
    }

    /// <summary>Returns the key if the secret matches a usable key; records when it was last used.</summary>
    public async Task<ApiKey?> FindUsableAsync(string? secret, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(secret) || !secret.StartsWith(KeyStart, StringComparison.Ordinal) || secret.Length > 100)
        {
            return null;
        }

        var hash = HashOf(secret);
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Hash == hash, ct);
        var now = clock.UtcNow;
        if (key is null || !key.IsUsable(now)) return null;

        // Write at most once a minute per key, not on every request.
        if (key.LastUsedAtUtc is null || now - key.LastUsedAtUtc > TimeSpan.FromMinutes(1))
        {
            key.LastUsedAtUtc = now;
            await db.SaveChangesAsync(ct);
        }

        return key;
    }

    public async Task RevokeAsync(Guid id, CancellationToken ct = default)
    {
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct) ?? throw new BusinessRuleException("That key no longer exists.");
        key.RevokedAtUtc ??= clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public const string OutlookAddInKeyName = "Outlook add-in";

    /// <summary>
    /// A key for the user's own Outlook add-in: acts as them, expires in 180 days, and replaces the
    /// add-in key they had before (one per user, so reconnecting doesn't pile up keys).
    /// </summary>
    public async Task<string> CreateOutlookAddInKeyAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        foreach (var old in await db.ApiKeys.Where(k => k.ActsAsUserId == userId && k.Name == OutlookAddInKeyName && k.RevokedAtUtc == null).ToListAsync(ct))
        {
            old.RevokedAtUtc = now;
        }

        var (_, secret) = await CreateAsync(OutlookAddInKeyName, ApiKeyAccess.ReadWrite, userId, userId, now.AddDays(180), ct);
        return secret;
    }

    public static string HashOf(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
