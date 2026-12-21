using System.Text.RegularExpressions;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Shared extraction of Intune app/content identifiers and source hosts from IME log messages.
/// Only used on messages that already passed a byte prefilter.
/// </summary>
internal static class IntuneSignals
{
    private static readonly Regex AppIdPattern = new(
        @"\b(?:app(?:lication)?(?:\s+with)?\s+id|appid|applicationid)\b" +
        @"\s*[:=]?\s*\{?(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\}?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AppNameLabel = new(
        @"\b(?:app(?:lication)?\s+name|appname|display\s*name)\s*[:=]\s*(?<name>[^,;\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex QuotedAppName = new(
        @"\b(?:app|application)\s*[:=]\s*[""'](?<name>[^""']+)[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LabeledContentId = new(
        @"\b(?:content|package)(?:\s+id)?\s*[:=]?\s*" +
        @"(?<id>\{[0-9a-fA-F-]{36}\}|[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}|[A-Za-z0-9]{8})(?!\w)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex GuidPattern = new(
        @"\{?[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\}?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IntuneWinPattern = new(
        @"(?<name>[A-Za-z0-9_.\-]+\.intunewin)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UrlHost = new(
        @"https?://(?<host>[^/\s""'<>]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string? ExtractAppId(string message)
    {
        Match match = AppIdPattern.Match(message);
        return match.Success ? match.Groups["id"].Value : null;
    }

    public static string? ExtractAppName(string message)
    {
        Match match = AppNameLabel.Match(message);
        if (match.Success)
        {
            string name = match.Groups["name"].Value.Trim();
            return name.Length > 0 ? name : null;
        }

        match = QuotedAppName.Match(message);
        if (match.Success)
        {
            string name = match.Groups["name"].Value.Trim();
            return name.Length > 0 ? name : null;
        }
        return null;
    }

    public static string? ExtractContentId(string message)
    {
        Match labeled = LabeledContentId.Match(message);
        if (labeled.Success) return labeled.Groups["id"].Value;

        Match guid = GuidPattern.Match(message);
        return guid.Success ? guid.Value : null;
    }

    public static string? ExtractContentIdExcluding(string message, string? appId)
    {
        Match labeled = LabeledContentId.Match(message);
        if (labeled.Success)
        {
            string labeledId = labeled.Groups["id"].Value;
            if (!SameId(labeledId, appId)) return labeledId;
        }

        foreach (Match guid in GuidPattern.Matches(message))
            if (!SameId(guid.Value, appId)) return guid.Value;

        return null;
    }

    private static bool SameId(string candidate, string? appId)
        => appId is not null
           && string.Equals(candidate.Trim('{', '}'), appId.Trim('{', '}'),
                            StringComparison.OrdinalIgnoreCase);

    public static string? ExtractIntuneWinName(string message)
    {
        Match match = IntuneWinPattern.Match(message);
        return match.Success ? match.Groups["name"].Value : null;
    }

    public static string? ExtractHost(string message)
    {
        Match url = UrlHost.Match(message);
        if (url.Success) return url.Groups["host"].Value;

        int unc = message.IndexOf(@"\\", StringComparison.Ordinal);
        if (unc < 0) return null;

        int start = unc + 2;
        int end = start;
        while (end < message.Length)
        {
            char c = message[end];
            if (char.IsWhiteSpace(c) || c is '\\' or '/' or '"' or '\'' or '<' or '>') break;
            end++;
        }
        return end > start ? message[start..end] : null;
    }

    public static bool ContainsAny(string text, string[] words)
    {
        foreach (string word in words)
            if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool StemMatches(string stem, string[] known)
    {
        foreach (string name in known)
        {
            if (stem.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            if (stem.Length > name.Length
                && stem.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                && stem[name.Length] is '-' or '_')
                return true;
        }
        return false;
    }
}
