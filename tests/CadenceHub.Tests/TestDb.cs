using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CadenceHub.Tests;

public sealed class TestClock(DateTime utcNow) : IClock
{
    public DateTime UtcNow { get; set; } = utcNow;
}

public sealed class TestUser(Guid id) : ICurrentUser
{
    public Guid? UserId => id;
    public bool IsAuthenticated => true;
    public bool IsInRole(string role) => true;
}

/// <summary>An in-memory database plus the cadence engine, for unit tests.</summary>
public sealed class TestDb : IDisposable
{
    // A Monday, so business-day maths is easy to follow.
    public static readonly DateTime Monday = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    public TestDb()
    {
        Clock = new TestClock(Monday);
        Db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase("unit-" + Guid.NewGuid()).Options,
            Clock, new TestUser(UserId));
        Engine = new CadenceEngine(Db, Clock, NullLogger<CadenceEngine>.Instance);
    }

    public Guid UserId { get; } = Guid.NewGuid();
    public TestClock Clock { get; }
    public AppDbContext Db { get; }
    public CadenceEngine Engine { get; }

    public Lead AddLead(string last = "Sharma", string? email = null)
    {
        var lead = new Lead { FirstName = "Priya", LastName = last, Company = "Nexa", Email = email, OwnerId = UserId };
        Db.Leads.Add(lead);
        Db.SaveChanges();
        return lead;
    }

    public Cadence AddCadence(CadenceStatus status, params (StepType Type, int Delay)[] steps)
    {
        var cadence = new Cadence { Name = "Outbound", Status = status, OwnerId = UserId };
        var order = 1;
        foreach (var (type, delay) in steps)
        {
            cadence.Steps.Add(new CadenceStep { Order = order, Type = type, DelayDays = delay, Name = $"{type} {order}" });
            order++;
        }

        Db.Cadences.Add(cadence);
        Db.SaveChanges();
        return cadence;
    }

    public StepTask OpenTask(Guid enrollmentId) =>
        Db.StepTasks.Single(t => t.EnrollmentId == enrollmentId && t.Status == StepTaskStatus.Open);

    public void Dispose() => Db.Dispose();
}
