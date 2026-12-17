using System.Collections.Concurrent;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;

namespace CadenceHub.Infrastructure.Calls;

/// <summary>
/// Simulated calls for demos and tests; no phone rings. A call rings the rep for 3 seconds,
/// rings the prospect for 4 more, then connects. Numbers ending in 0000 don't answer,
/// 1111 are busy, and 2222 means the rep "missed" their own phone.
/// </summary>
public class TestTelephonyProvider(IClock clock) : ITelephonyProvider
{
    public static readonly TimeSpan RepRings = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan ProspectRings = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan GivesUpAfter = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(30);

    private sealed record SimCall(string To, bool Record, DateTime StartedUtc)
    {
        public DateTime? HungUpUtc { get; set; }
    }

    private readonly ConcurrentDictionary<string, SimCall> calls = new();

    public TelephonyProviderKind Kind => TelephonyProviderKind.Test;

    public Task<string> StartBridgeCallAsync(BridgeCallRequest request, CancellationToken ct = default)
    {
        if (request.ProspectNumber.EndsWith("9999"))
        {
            throw new TelephonyException("That phone number isn't valid.");
        }

        var id = "TEST" + Guid.NewGuid().ToString("N")[..28];
        calls[id] = new SimCall(request.ProspectNumber, request.Record, clock.UtcNow);
        return Task.FromResult(id);
    }

    public Task<ProviderCallStatus> GetStatusAsync(string providerCallId, CancellationToken ct = default)
    {
        if (!calls.TryGetValue(providerCallId, out var call))
        {
            // The app restarted and forgot the call: treat it as over.
            return Task.FromResult(new ProviderCallStatus(CallStatus.Completed, 0, false));
        }

        var now = call.HungUpUtc ?? clock.UtcNow;
        var elapsed = now - call.StartedUtc;
        var answerAt = RepRings + ProspectRings;
        var ended = call.HungUpUtc is not null;

        if (elapsed < RepRings)
        {
            return Status(ended ? CallStatus.RepMissed : CallStatus.CallingRep);
        }

        if (call.To.EndsWith("2222")) return Status(CallStatus.RepMissed);
        if (call.To.EndsWith("1111")) return Status(CallStatus.Busy);
        if (call.To.EndsWith("0000"))
        {
            return Status(elapsed >= RepRings + GivesUpAfter ? CallStatus.NoAnswer : ended ? CallStatus.RepMissed : CallStatus.Ringing);
        }

        if (elapsed < answerAt) return Status(ended ? CallStatus.RepMissed : CallStatus.Ringing);

        var talk = (int)Math.Min((elapsed - answerAt).TotalSeconds, MaxLength.TotalSeconds);
        return ended || elapsed - answerAt >= MaxLength
            ? Task.FromResult(new ProviderCallStatus(CallStatus.Completed, talk, call.Record))
            : Task.FromResult(new ProviderCallStatus(CallStatus.InProgress, talk, false));
    }

    public Task HangUpAsync(string providerCallId, bool answered, CancellationToken ct = default)
    {
        if (calls.TryGetValue(providerCallId, out var call)) call.HungUpUtc ??= clock.UtcNow;
        return Task.CompletedTask;
    }

    public Task<RecordingStream?> OpenRecordingAsync(string providerCallId, CancellationToken ct = default) =>
        Task.FromResult<RecordingStream?>(calls.TryGetValue(providerCallId, out var c) && c.Record
            ? new RecordingStream(new MemoryStream(Tone()), "audio/wav")
            : null);

    private static Task<ProviderCallStatus> Status(CallStatus s) => Task.FromResult(new ProviderCallStatus(s, 0, false));

    /// <summary>Two seconds of a soft tone, so the demo player has something to play.</summary>
    private static byte[] Tone()
    {
        const int rate = 8000, seconds = 2;
        var samples = rate * seconds;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + samples); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate); w.Write((short)1); w.Write((short)8);
        w.Write("data"u8); w.Write(samples);
        for (var i = 0; i < samples; i++) w.Write((byte)(128 + 40 * Math.Sin(2 * Math.PI * 440 * i / rate)));
        w.Flush();
        return ms.ToArray();
    }
}
