namespace CadenceHub.Core.Common;

/// <summary>
/// Base class for every business record (Lead, Contact, Cadence, ...).
/// Timestamps are filled in automatically when the record is saved.
/// </summary>
public abstract class BaseEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public Guid? CreatedById { get; set; }

    public Guid? UpdatedById { get; set; }
}
