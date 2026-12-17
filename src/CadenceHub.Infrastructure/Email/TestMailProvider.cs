using CadenceHub.Core.Entities;

namespace CadenceHub.Infrastructure.Email;

/// <summary>
/// A pretend mailbox for demos and tests: "sent" emails are only stored in the app, and replies
/// are simulated from the Test outbox page. Nothing leaves the server.
/// </summary>
public class TestMailProvider : IMailProvider
{
    public MailProviderKind Kind => MailProviderKind.TestMailbox;

    public Task<SentMail> SendAsync(MailboxConnection mailbox, OutgoingMail mail, CancellationToken ct = default)
    {
        if (mail.ToAddress.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
        {
            throw new MailProviderException("The test mailbox can't send to .invalid addresses.");
        }

        var id = "test-" + Guid.NewGuid().ToString("N");
        return Task.FromResult(new SentMail(id, "conv-" + Guid.NewGuid().ToString("N"), $"<{id}@test.cadencehub.local>"));
    }

    public Task<IReadOnlyList<ReceivedMail>> GetReceivedAsync(MailboxConnection mailbox, DateTime sinceUtc, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ReceivedMail>>([]);

    public Task CreateEventAsync(MailboxConnection mailbox, OutgoingEvent ev, CancellationToken ct = default) => Task.CompletedTask;
}
