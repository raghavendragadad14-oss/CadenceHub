using CadenceHub.Infrastructure.Imports;
using Hangfire;

namespace CadenceHub.Web.Infrastructure;

/// <summary>Hands work to the background job runner.</summary>
public interface IJobScheduler
{
    void EnqueueImport(Guid importJobId);
}

public sealed class HangfireJobScheduler(IBackgroundJobClient client) : IJobScheduler
{
    public void EnqueueImport(Guid importJobId) =>
        client.Enqueue<ImportJobRunner>(r => r.RunAsync(importJobId));
}

/// <summary>Runs jobs straight away in a new scope. Used in tests and when Hangfire is turned off.</summary>
public sealed class InlineJobScheduler(IServiceScopeFactory scopes) : IJobScheduler
{
    public void EnqueueImport(Guid importJobId)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ImportJobRunner>().RunAsync(importJobId).GetAwaiter().GetResult();
    }
}
