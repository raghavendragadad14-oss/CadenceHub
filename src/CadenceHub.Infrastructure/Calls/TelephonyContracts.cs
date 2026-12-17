using CadenceHub.Core.Entities;

namespace CadenceHub.Infrastructure.Calls;

public class TelephonyOptions
{
    public const string Section = "Telephony";

    /// <summary>"Twilio", "Test" (simulated calls for demos) or empty for no calling.</summary>
    public string Provider { get; set; } = "";

    /// <summary>Record calls. Check local consent rules before turning this on.</summary>
    public bool RecordCalls { get; set; }

    /// <summary>Country code added to numbers typed without one, digits only.</summary>
    public string DefaultCountryCode { get; set; } = "91";

    /// <summary>Country codes reps may call, digits only (e.g. "91"). Empty allows any country.</summary>
    public string[] AllowedCountryCodes { get; set; } = [];
}

public class TwilioOptions
{
    public const string Section = "Twilio";

    public string AccountSid { get; set; } = "";
    public string AuthToken { get; set; } = "";

    /// <summary>The Twilio number calls come from (shown to the prospect), in +E.164 form.</summary>
    public string FromNumber { get; set; } = "";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(AccountSid) && !string.IsNullOrWhiteSpace(AuthToken) && !string.IsNullOrWhiteSpace(FromNumber);
}

/// <summary>Ring the rep first, then connect them to the prospect.</summary>
public record BridgeCallRequest(string AgentNumber, string ProspectNumber, bool Record);

public record ProviderCallStatus(CallStatus Status, int DurationSeconds, bool HasRecording);

public record RecordingStream(Stream Content, string ContentType);

public class TelephonyException(string message) : Exception(message);

/// <summary>
/// A calling provider. Twilio today; Exotel or Plivo for India can be added behind the same
/// interface because they all support "call the agent, then bridge to the customer".
/// </summary>
public interface ITelephonyProvider
{
    TelephonyProviderKind Kind { get; }

    /// <summary>Starts the call and returns the provider's call id.</summary>
    Task<string> StartBridgeCallAsync(BridgeCallRequest request, CancellationToken ct = default);

    Task<ProviderCallStatus> GetStatusAsync(string providerCallId, CancellationToken ct = default);

    Task HangUpAsync(string providerCallId, bool answered, CancellationToken ct = default);

    Task<RecordingStream?> OpenRecordingAsync(string providerCallId, CancellationToken ct = default);
}

public static class PhoneNumbers
{
    /// <summary>
    /// Turns what people type ("098200 77889", "+91 98200-77889") into +E.164.
    /// Returns null when it can't be a phone number.
    /// </summary>
    public static string? ToE164(string? input, string defaultCountryCode)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var trimmed = input.Trim();
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (digits.Length == 0) return null;

        string e164;
        if (trimmed.StartsWith('+'))
        {
            e164 = digits;
        }
        else if (digits.StartsWith("00"))
        {
            e164 = digits[2..];
        }
        else
        {
            var national = digits.TrimStart('0');
            e164 = digits.Length > 10 && digits.StartsWith(defaultCountryCode) && !digits.StartsWith('0')
                ? digits
                : defaultCountryCode + national;
        }

        return e164.Length is >= 8 and <= 15 ? "+" + e164 : null;
    }
}
