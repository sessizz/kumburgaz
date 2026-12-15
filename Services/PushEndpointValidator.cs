namespace Kumburgaz.Web.Services;

/// <summary>
/// Tarayıcı Web Push abonelik URL'lerini bilinen HTTPS Push sağlayıcılarına karşı doğrular;
/// iç ağ / metadata adreslerine yönelik Blind SSRF denemelerini engeller.
/// </summary>
public static class PushEndpointValidator
{
    private const int MaxEndpointLength = 500;

    private static readonly string[] AllowedExactHosts =
    [
        "fcm.googleapis.com",
        "android.googleapis.com",
        "updates.push.services.mozilla.com"
    ];

    private static readonly string[] AllowedHostSuffixes =
    [
        ".push.googleapis.com",
        ".push.services.mozilla.com",
        ".push.apple.com",
        ".notify.windows.com"
    ];

    public static bool IsValid(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > MaxEndpointLength)
        {
            return false;
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment)
            || uri.HostNameType != UriHostNameType.Dns)
        {
            return false;
        }

        var host = uri.IdnHost;
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        foreach (var exact in AllowedExactHosts)
        {
            if (string.Equals(host, exact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var suffix in AllowedHostSuffixes)
        {
            if (host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
