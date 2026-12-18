using Microsoft.Extensions.Configuration;

namespace CadenceHub.Infrastructure;

/// <summary>
/// The app's public address, for links that leave the app (booking links in emails, the cancel link
/// on an invite). Set App:PublicUrl on a server; otherwise the first web request's address is used.
/// </summary>
public class AppUrl(IConfiguration config)
{
    private string? _base = Clean(config["App:PublicUrl"]);

    public string? Base => _base;

    /// <summary>Remembers the address the app is reached at, unless App:PublicUrl is set.</summary>
    public void Observe(string baseUrl) => _base ??= Clean(baseUrl);

    /// <summary>An absolute link, or the path alone when the address isn't known yet.</summary>
    public string To(string path) => (_base ?? "") + path;

    private static string? Clean(string? url) => string.IsNullOrWhiteSpace(url) ? null : url.Trim().TrimEnd('/');
}
