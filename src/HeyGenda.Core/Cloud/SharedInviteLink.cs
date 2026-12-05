using System.Text.RegularExpressions;

namespace HeyGenda.Core.Cloud;

/// <summary>
/// Invitation links that open the app (shared lists spec V2.1 §3.3: "Route to the accepted list after authentication,
/// with a web fallback for native deep links"). The email always carries the Web link
/// (https://app…/shared/join#a1l_…); the Web join page offers "Open in the Windows app", which uses this app's own link
/// scheme: heygenda://shared/join#a1l_… (Dev: heygenda-dev://, so a Dev and a production installation never take each
/// other's links). Nothing is accepted from the link alone: the app shows the invitation and the person chooses.
/// </summary>
public static partial class SharedInviteLink
{
    /// <summary>The link scheme of this build; the installer registers it for the current Windows user.</summary>
    public static string Scheme => BuildEnvironment.IsDev ? "alondra1-dev" : "heygenda";

    [GeneratedRegex(@"^a1l_[A-Za-z0-9_-]{10,124}$")]
    private static partial Regex TokenPattern();

    /// <summary>
    /// The invitation code in a link this app opens: this build's scheme (shared/join with the code after # or as
    /// token=), or the Web link from the email pasted as an argument. Anything else is not an invitation.
    /// </summary>
    public static string? TokenFrom(string? argument)
    {
        if (string.IsNullOrWhiteSpace(argument) || !Uri.TryCreate(argument.Trim(), UriKind.Absolute, out var uri))
            return null;
        var path = (uri.Host + uri.AbsolutePath).TrimEnd('/');
        var ours = uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) && path.Equals("shared/join", StringComparison.OrdinalIgnoreCase);
        var web = uri.Scheme == Uri.UriSchemeHttps && uri.AbsolutePath.TrimEnd('/').Equals("/shared/join", StringComparison.Ordinal);
        if (!ours && !web)
            return null;
        var token = Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        if (token.Length == 0 && ours)
        {
            foreach (var pair in uri.Query.TrimStart('?').Split('&'))
            {
                if (pair.StartsWith("token=", StringComparison.Ordinal))
                    token = Uri.UnescapeDataString(pair["token=".Length..]);
            }
        }

        return TokenPattern().IsMatch(token) ? token : null;
    }
}
