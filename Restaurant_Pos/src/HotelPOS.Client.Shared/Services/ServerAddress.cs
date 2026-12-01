using HotelPOS.Contracts.Common;

namespace HotelPOS.Client.Services;

/// <summary>Validation of a typed server address, the same rules as the desktop's first-run screen. Sign-in sends the
/// password and every later call a bearer token, so plain http is accepted only for the restaurant's own network
/// (private/loopback/link-local IPs, single-label and .local/.lan names); any other host must use https.</summary>
public static class ServerAddress
{
    public static bool TryNormalize(string? input, out Uri uri, out string? error)
    {
        uri = null!;
        error = null;
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            error = "Enter the server address.";
            return false;
        }

        var schemeGiven = text.Contains("://", StringComparison.Ordinal);
        if (!schemeGiven)
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(parsed.Host))
        {
            error = "Use the form http://192.168.1.100:5000 or https://hotelpos-server:5001.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.Query) || !string.IsNullOrEmpty(parsed.Fragment))
        {
            error = "The address must not contain ? or #.";
            return false;
        }

        if (parsed.Scheme == Uri.UriSchemeHttp && !LocalNetwork.IsLocalNetworkHost(parsed.Host))
        {
            error = schemeGiven
                ? "Plain http is only allowed on the restaurant's own network. Use https:// for this address."
                : "This address is not on the restaurant's network, so https:// is required (e.g. https://" + parsed.Host + ":5001).";
            return false;
        }

        uri = new Uri(parsed.GetLeftPart(UriPartial.Authority) + "/");
        return true;
    }
}
