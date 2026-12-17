using CadenceHub.Core.Abstractions;

namespace CadenceHub.Infrastructure.Services;

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
