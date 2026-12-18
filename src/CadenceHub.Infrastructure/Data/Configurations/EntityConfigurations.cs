using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CadenceHub.Infrastructure.Data.Configurations;

internal static class ProspectColumns
{
    /// <summary>Column sizes shared by leads and contacts.</summary>
    public static void Configure<T>(EntityTypeBuilder<T> b) where T : ProspectBase
    {
        b.Property(x => x.FirstName).HasMaxLength(100);
        b.Property(x => x.LastName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Title).HasMaxLength(150);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.Phone).HasMaxLength(40);
        b.Property(x => x.MobilePhone).HasMaxLength(40);
        b.Property(x => x.LinkedInUrl).HasMaxLength(300);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.Country).HasMaxLength(100);
        b.Property(x => x.TimeZoneId).HasMaxLength(64);
        b.Property(x => x.LeadSource).HasMaxLength(100);
        b.HasIndex(x => x.Email);
        b.HasIndex(x => x.OwnerId);
        b.HasIndex(x => new { x.LastName, x.FirstName });
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> b)
    {
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Website).HasMaxLength(300);
        b.Property(x => x.Industry).HasMaxLength(100);
        b.Property(x => x.Phone).HasMaxLength(40);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.Country).HasMaxLength(100);
        b.HasIndex(x => x.Name);
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class LeadConfiguration : IEntityTypeConfiguration<Lead>
{
    public void Configure(EntityTypeBuilder<Lead> b)
    {
        ProspectColumns.Configure(b);
        b.Property(x => x.Company).HasMaxLength(200).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(x => x.Company);
    }
}

public class ContactConfiguration : IEntityTypeConfiguration<Contact>
{
    public void Configure(EntityTypeBuilder<Contact> b)
    {
        ProspectColumns.Configure(b);
        b.HasOne(x => x.Account).WithMany(a => a.Contacts)
            .HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
    }
}

public class TemplateConfiguration : IEntityTypeConfiguration<Template>
{
    public void Configure(EntityTypeBuilder<Template> b)
    {
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Subject).HasMaxLength(300);
        b.Property(x => x.Folder).HasMaxLength(100);
        b.HasIndex(x => new { x.Kind, x.Name });
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class CadenceConfiguration : IEntityTypeConfiguration<Cadence>
{
    public void Configure(EntityTypeBuilder<Cadence> b)
    {
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.HasMany(x => x.Steps).WithOne(s => s.Cadence!).HasForeignKey(s => s.CadenceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class CadenceStepConfiguration : IEntityTypeConfiguration<CadenceStep>
{
    public void Configure(EntityTypeBuilder<CadenceStep> b)
    {
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Priority).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LinkedInAction).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Instructions).HasMaxLength(2000);
        b.HasIndex(x => new { x.CadenceId, x.Order });
        b.HasOne(x => x.Template).WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.SetNull);
    }
}

public class CadenceEnrollmentConfiguration : IEntityTypeConfiguration<CadenceEnrollment>
{
    public void Configure(EntityTypeBuilder<CadenceEnrollment> b)
    {
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.EndReason).HasMaxLength(200);
        b.HasOne(x => x.Cadence).WithMany(c => c.Enrollments).HasForeignKey(x => x.CadenceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.AssignedToId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Tasks).WithOne(t => t.Enrollment!).HasForeignKey(t => t.EnrollmentId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.LeadId, x.Status });
        b.HasIndex(x => new { x.ContactId, x.Status });
        b.ToTable(t => t.HasCheckConstraint(
            "CK_CadenceEnrollments_OneProspect",
            "([LeadId] IS NOT NULL AND [ContactId] IS NULL) OR ([LeadId] IS NULL AND [ContactId] IS NOT NULL)"));
    }
}

public class StepTaskConfiguration : IEntityTypeConfiguration<StepTask>
{
    public void Configure(EntityTypeBuilder<StepTask> b)
    {
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Notes).HasMaxLength(4000);
        b.HasOne(x => x.Step).WithMany().HasForeignKey(x => x.CadenceStepId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.AssignedToId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.AssignedToId, x.Status, x.DueAtUtc });
        b.HasIndex(x => new { x.Type, x.Status, x.DueAtUtc });
    }
}

public class ActivityConfiguration : IEntityTypeConfiguration<Activity>
{
    public void Configure(EntityTypeBuilder<Activity> b)
    {
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Subject).HasMaxLength(300).IsRequired();
        b.HasIndex(x => new { x.LeadId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.ContactId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.AccountId, x.OccurredAtUtc });
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class ImportJobConfiguration : IEntityTypeConfiguration<ImportJob>
{
    public void Configure(EntityTypeBuilder<ImportJob> b)
    {
        b.Property(x => x.FileName).HasMaxLength(260).IsRequired();
        b.Property(x => x.StoredFileName).HasMaxLength(260).IsRequired();
        b.Property(x => x.ErrorFileName).HasMaxLength(260);
        b.Property(x => x.LeadSource).HasMaxLength(100);
        b.Property(x => x.FailureMessage).HasMaxLength(2000);
        b.Property(x => x.Target).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.DuplicateHandling).HasConversion<string>().HasMaxLength(20);
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class MailboxConnectionConfiguration : IEntityTypeConfiguration<MailboxConnection>
{
    public void Configure(EntityTypeBuilder<MailboxConnection> b)
    {
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.EmailAddress).HasMaxLength(256).IsRequired();
        b.Property(x => x.DisplayName).HasMaxLength(200);
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.HasIndex(x => x.UserId).IsUnique();
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class EmailMessageConfiguration : IEntityTypeConfiguration<EmailMessage>
{
    public void Configure(EntityTypeBuilder<EmailMessage> b)
    {
        b.Property(x => x.Direction).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.FromAddress).HasMaxLength(256).IsRequired();
        b.Property(x => x.ToAddress).HasMaxLength(256).IsRequired();
        b.Property(x => x.Subject).HasMaxLength(300).IsRequired();
        b.Property(x => x.ProviderMessageId).HasMaxLength(400);
        b.Property(x => x.ConversationId).HasMaxLength(400);
        b.Property(x => x.InternetMessageId).HasMaxLength(400);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.HasIndex(x => new { x.MailboxId, x.ConversationId });
        b.HasIndex(x => new { x.MailboxId, x.ProviderMessageId });
        b.HasIndex(x => new { x.LeadId, x.SentAtUtc });
        b.HasIndex(x => new { x.ContactId, x.SentAtUtc });
        b.HasIndex(x => new { x.UserId, x.Status, x.SentAtUtc });
        b.HasOne<MailboxConnection>().WithMany().HasForeignKey(x => x.MailboxId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class PhoneCallConfiguration : IEntityTypeConfiguration<PhoneCall>
{
    public void Configure(EntityTypeBuilder<PhoneCall> b)
    {
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ProviderCallId).HasMaxLength(100);
        b.Property(x => x.AgentNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.ToNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.Notes).HasMaxLength(4000);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.HasIndex(x => new { x.UserId, x.StartedAtUtc });
        b.HasIndex(x => new { x.Status, x.StartedAtUtc });
        b.HasIndex(x => x.LeadId);
        b.HasIndex(x => x.ContactId);
        b.HasIndex(x => x.StepTaskId);
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class StepBranchConfiguration : IEntityTypeConfiguration<StepBranch>
{
    public void Configure(EntityTypeBuilder<StepBranch> b)
    {
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Action).HasConversion<string>().HasMaxLength(20);
        b.HasOne<CadenceStep>().WithMany(s => s.Branches).HasForeignKey(x => x.CadenceStepId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.CadenceStepId, x.Outcome }).IsUnique();

        // No foreign key on the target: SQL Server can't cascade two paths into the same table.
        // The app removes branches that point at a deleted or earlier step.
        b.HasIndex(x => x.TargetStepId);
    }
}

public class AssignmentRuleConfiguration : IEntityTypeConfiguration<AssignmentRule>
{
    public void Configure(EntityTypeBuilder<AssignmentRule> b)
    {
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.Mode).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RoundRobinUserIds).HasMaxLength(2000);
        b.Ignore(x => x.RoundRobinUsers);
        b.HasMany(x => x.Conditions).WithOne().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.IsActive, x.SortOrder });
    }
}

public class AssignmentConditionConfiguration : IEntityTypeConfiguration<AssignmentCondition>
{
    public void Configure(EntityTypeBuilder<AssignmentCondition> b)
    {
        b.Property(x => x.Field).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Operator).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Value).HasMaxLength(500);
    }
}

public class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> b)
    {
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Prefix).HasMaxLength(20).IsRequired();
        b.Property(x => x.Hash).HasMaxLength(64).IsRequired();
        b.Property(x => x.Access).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(x => x.Hash).IsUnique();
    }
}

public class BookingPageConfiguration : IEntityTypeConfiguration<BookingPage>
{
    public void Configure(EntityTypeBuilder<BookingPage> b)
    {
        b.Property(x => x.Slug).HasMaxLength(60).IsRequired();
        b.Property(x => x.Title).HasMaxLength(100).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.Location).HasMaxLength(200);
        b.HasIndex(x => x.Slug).IsUnique();
        b.HasIndex(x => x.OwnerId).IsUnique();
    }
}

public class MeetingConfiguration : IEntityTypeConfiguration<Meeting>
{
    public void Configure(EntityTypeBuilder<Meeting> b)
    {
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Email).HasMaxLength(256).IsRequired();
        b.Property(x => x.Company).HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.Property(x => x.TimeZoneId).HasMaxLength(64);
        b.Property(x => x.ProviderEventId).HasMaxLength(500);
        b.Property(x => x.ManageToken).HasMaxLength(64).IsRequired();
        b.Property(x => x.CancelReason).HasMaxLength(500);
        b.HasIndex(x => x.ManageToken).IsUnique();
        b.HasIndex(x => new { x.OwnerId, x.StartUtc });
        b.HasOne(x => x.BookingPage).WithMany().HasForeignKey(x => x.BookingPageId).OnDelete(DeleteBehavior.Restrict);
    }
}
