using System.Diagnostics.CodeAnalysis;

namespace ExileCore.Core;

/// <summary>Only plain web links are handed to the system shell: no files, no commands, no other schemes.</summary>
public static class ExternalLinks
{
    public static bool TryNormalize(string? url, [NotNullWhen(true)] out string? safe)
    {
        safe = null;
        if (string.IsNullOrWhiteSpace(url) || url.Length > 8192) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        if (uri.Host.Length == 0 || uri.UserInfo.Length != 0) return false;
        safe = uri.AbsoluteUri; // escaped: it contains no quotes, spaces or line breaks
        return true;
    }
}
