namespace CadenceHub.Core.Abstractions;

/// <summary>Current time, behind an interface so cadence timing can be tested.</summary>
public interface IClock
{
    DateTime UtcNow { get; }
}
