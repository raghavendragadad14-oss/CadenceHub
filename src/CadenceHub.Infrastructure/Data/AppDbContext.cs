using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Infrastructure.Data;

public class AppDbContext(
    DbContextOptions<AppDbContext> options,
    IClock clock,
    ICurrentUser currentUser)
    : IdentityDbContext<AppUser, AppRole, Guid>(options), IDataProtectionKeyContext
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Template> Templates => Set<Template>();
    public DbSet<Cadence> Cadences => Set<Cadence>();
    public DbSet<CadenceStep> CadenceSteps => Set<CadenceStep>();
    public DbSet<CadenceEnrollment> CadenceEnrollments => Set<CadenceEnrollment>();
    public DbSet<StepTask> StepTasks => Set<StepTask>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<ImportJob> ImportJobs => Set<ImportJob>();
    public DbSet<MailboxConnection> MailboxConnections => Set<MailboxConnection>();
    public DbSet<EmailMessage> EmailMessages => Set<EmailMessage>();
    public DbSet<PhoneCall> PhoneCalls => Set<PhoneCall>();
    public DbSet<StepBranch> StepBranches => Set<StepBranch>();
    public DbSet<AssignmentRule> AssignmentRules => Set<AssignmentRule>();
    public DbSet<AssignmentCondition> AssignmentConditions => Set<AssignmentCondition>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<BookingPage> BookingPages => Set<BookingPage>();
    public DbSet<Meeting> Meetings => Set<Meeting>();

    /// <summary>Data Protection keys, so encrypted tokens survive restarts and work on every server.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(u =>
        {
            u.Property(x => x.FirstName).HasMaxLength(100);
            u.Property(x => x.LastName).HasMaxLength(100);
            u.Property(x => x.TimeZoneId).HasMaxLength(64);
        });

        // Entity configurations for business tables (Leads, Cadences, ...) are
        // picked up automatically from this assembly as they are added.
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampAuditFields();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampAuditFields();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampAuditFields()
    {
        var now = clock.UtcNow;
        var userId = currentUser.UserId;

        foreach (var entry in ChangeTracker.Entries<BaseEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAtUtc = now;
                entry.Entity.CreatedById ??= userId;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAtUtc = now;
                entry.Entity.UpdatedById = userId;
            }
        }

        foreach (var entry in ChangeTracker.Entries<AppUser>().Where(e => e.State == EntityState.Added))
        {
            if (entry.Entity.CreatedAtUtc == default)
            {
                entry.Entity.CreatedAtUtc = now;
            }
        }
    }
}
