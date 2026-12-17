namespace CadenceHub.Infrastructure.Cadences;

/// <summary>Background job (every minute) that finishes wait steps whose time is up.</summary>
public class WaitStepJob(CadenceEngine engine)
{
    public Task RunAsync() => engine.ProcessDueWaitsAsync();
}
