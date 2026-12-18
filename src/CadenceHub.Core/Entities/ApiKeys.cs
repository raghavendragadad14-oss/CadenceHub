using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

public enum ApiKeyAccess
{
    /// <summary>Can only read.</summary>
    Read = 0,

    /// <summary>Can read, create and change records.</summary>
    ReadWrite = 1,
}

/// <summary>
/// A key another system uses to call the CadenceHub API. Only a hash of the secret is stored;
/// the full key is shown once when it's created.
/// </summary>
public class ApiKey : BaseEntity
{
    public string Name { get; set; } = string.Empty;

    /// <summary>The first characters of the key, shown so people can tell keys apart.</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>SHA-256 of the full key, hex.</summary>
    public string Hash { get; set; } = string.Empty;

    public ApiKeyAccess Access { get; set; }

    /// <summary>Records created through this key are owned by this user (an active admin picks them).</summary>
    public Guid ActsAsUserId { get; set; }

    public Guid CreatedById { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }

    public bool IsUsable(DateTime nowUtc) => RevokedAtUtc is null && (ExpiresAtUtc is null || ExpiresAtUtc > nowUtc);
}
