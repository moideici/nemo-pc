namespace NemoPc.Core.Assistants;

/// <summary>Un bouton de l'assistant peut ouvrir une page de révision du serveur configuré, sans ouvrir un navigateur libre.</summary>
public static class ExerciseLink
{
    public static bool IsTrusted(string? url, string? serverUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var server) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var link) ||
            server.Scheme is not ("https" or "http") || link.Scheme != server.Scheme ||
            !string.Equals(link.Host, server.Host, StringComparison.OrdinalIgnoreCase) ||
            link.Port != server.Port || link.UserInfo.Length > 0) return false;

        var prefix = server.AbsolutePath.TrimEnd('/') + "/";
        if (!link.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var parts = link.AbsolutePath[prefix.Length..].Split('/');
        return parts.Length == 2 && parts[0] is "exercise" or "fiche" &&
            parts[1].Length == 16 && parts[1].All(c => char.IsAsciiHexDigit(c));
    }
}
