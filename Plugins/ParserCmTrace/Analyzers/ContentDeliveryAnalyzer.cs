using System.Text;
using System.Text.RegularExpressions;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Diagnoses content delivery failures in ConfigMgr client and task sequence logs: content
/// missing on the distribution point, access denied, network errors, hash mismatches,
/// cancelled transfers and disk space. Findings are grouped per cause across the scan.
/// </summary>
public sealed class ContentDeliveryAnalyzer : CmTraceAnalyzerBase
{
    public override string Name => "Content Delivery";

    private enum ContentIssue
    {
        NotFound,
        AccessDenied,
        Network,
        HashMismatch,
        DiskFull,
        Cancelled,
        DownloadFailed,
    }

    private static readonly HashSet<string> ContentComponents = new(StringComparer.OrdinalIgnoreCase)
    {
        "ContentTransferManager",
        "CAS",
        "DataTransferService",
        "CIDownloader",
        "BITS",
    };

    private static readonly string[] ContentContext =
        ["content", "download", "distribution point", "bits", "transfer", "http", "url", "source"];

    private static readonly string[] NetworkContext =
        ["content", "download", "transfer", "bits", "http", "connection", "request", "server", "distribution point"];

    private static readonly string[] CancelContext =
        ["content", "download", "transfer", "bits", "job", "contenttransfermanager"];

    private static readonly string[] TimeoutFailureWords =
        ["fail", "error", "expired", "exceeded", "occurred", "reached"];

    private static readonly string[] PrefilterWords =
    [
        "404", "401", "403", "access", "unauthorized", "forbidden", "0x800", "0x80091007",
        "hash", "cancel", "disk", "space", "timed out", "timeout", "download", "not found",
    ];

    private static readonly AsciiPattern[] PrefilterNeedles = Compile(PrefilterWords);

    private static readonly Regex Http404 = new(@"\b404\b", RegexOptions.Compiled);
    private static readonly Regex HttpAuth = new(@"\b(?:401|403)\b", RegexOptions.Compiled);

    private static readonly Regex LabeledContentId = new(
        @"\b(?:content|package)(?:\s+id)?\s*[:=]?\s*" +
        @"(?<id>\{[0-9a-fA-F-]{36}\}|[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}|[A-Za-z0-9]{8})(?!\w)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex GuidPattern = new(
        @"\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UrlHost = new(
        @"https?://(?<host>[^/\s""'<>]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed class Bucket
    {
        public Bucket(SignalCounter counter) => Counter = counter;
        public SignalCounter Counter { get; }
        public List<string> Examples { get; } = new();
    }

    private readonly Dictionary<ContentIssue, Bucket> _buckets = new();
    private readonly Dictionary<int, Dictionary<int, bool>> _contentScopeBySlice = new();

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (!InContentScope(ctx, orderIndex, in rec)) return;
        if (!RawOrOverflowMayContain(rec, raw, PrefilterNeedles)) return;

        string msg = ctx.MessageString(orderIndex);
        if (!TryClassify(msg, out ContentIssue issue)) return;

        if (!_buckets.TryGetValue(issue, out Bucket? bucket))
            _buckets[issue] = bucket = new Bucket(new SignalCounter(TitleFor(issue)));

        bucket.Counter.Record(in rec, ctx.RowRefAt(orderIndex));

        if (bucket.Examples.Count < 3)
        {
            string detail = DescribeHit(msg);
            if (!bucket.Examples.Contains(detail, StringComparer.OrdinalIgnoreCase))
                bucket.Examples.Add(detail);
        }
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        foreach (ContentIssue issue in Enum.GetValues<ContentIssue>())
        {
            if (!_buckets.TryGetValue(issue, out Bucket? bucket)) continue;

            string description = Describe(issue);
            if (bucket.Examples.Count > 0)
                description += " Observed: " + string.Join("; ", bucket.Examples) + ".";

            yield return Finding(TitleFor(issue), description, FixFor(issue),
                                 SeverityFor(issue), bucket.Counter);
        }
    }

    private bool InContentScope(LogScanContext ctx, int orderIndex, in LogRecord rec)
    {
        CmTraceLogKind kind = KindAt(ctx, orderIndex);
        if (kind == CmTraceLogKind.TaskSequence) return true;
        if (kind != CmTraceLogKind.ConfigMgrClient) return false;

        var slice = ctx.SliceAt(orderIndex);
        if (!_contentScopeBySlice.TryGetValue(slice.SliceIndex, out var byCategory))
            _contentScopeBySlice[slice.SliceIndex] = byCategory = new Dictionary<int, bool>();

        if (!byCategory.TryGetValue(rec.CategoryId, out bool inScope))
        {
            inScope = ContentComponents.Contains(ComponentOf(ctx, orderIndex, in rec));
            byCategory[rec.CategoryId] = inScope;
        }
        return inScope;
    }

    private static bool TryClassify(string message, out ContentIssue issue)
    {
        if (LooksNotFound(message))
        {
            issue = ContentIssue.NotFound;
            return true;
        }
        if (ContainsIgnoreCase(message, "access is denied")
            || ContainsIgnoreCase(message, "access denied")
            || ContainsIgnoreCase(message, "0x80070005")
            || ContainsIgnoreCase(message, "unauthorized")
            || ContainsIgnoreCase(message, "forbidden")
            || (HttpAuth.IsMatch(message) && ContainsAny(message, ["unauthorized", "forbidden"])))
        {
            issue = ContentIssue.AccessDenied;
            return true;
        }
        if (ContainsIgnoreCase(message, "hash mismatch")
            || ContainsIgnoreCase(message, "hash does not match")
            || ContainsIgnoreCase(message, "hash doesn't match")
            || ContainsIgnoreCase(message, "hash value is not correct")
            || ContainsIgnoreCase(message, "mismatched hash")
            || ContainsIgnoreCase(message, "0x80091007"))
        {
            issue = ContentIssue.HashMismatch;
            return true;
        }
        if (ContainsIgnoreCase(message, "disk full")
            || ContainsIgnoreCase(message, "not enough disk space")
            || ContainsIgnoreCase(message, "insufficient disk space")
            || ContainsIgnoreCase(message, "not enough space")
            || ContainsIgnoreCase(message, "no space left")
            || ContainsIgnoreCase(message, "0x80070070"))
        {
            issue = ContentIssue.DiskFull;
            return true;
        }
        if (ContainsIgnoreCase(message, "0x80072ee2")
            || ContainsIgnoreCase(message, "0x80072ee7")
            || ContainsIgnoreCase(message, "0x80072efd")
            || ContainsIgnoreCase(message, "0x80072f78")
            || ContainsIgnoreCase(message, "0x80072f8f")
            || (ContainsIgnoreCase(message, "timed out") && ContainsAny(message, NetworkContext))
            || (ContainsIgnoreCase(message, "timeout")
                && ContainsAny(message, NetworkContext)
                && ContainsAny(message, TimeoutFailureWords)))
        {
            issue = ContentIssue.Network;
            return true;
        }
        if (ContainsIgnoreCase(message, "0x800704c7")
            || ContainsIgnoreCase(message, "0x80004004")
            || (ContainsIgnoreCase(message, "cancel") && ContainsAny(message, CancelContext)))
        {
            issue = ContentIssue.Cancelled;
            return true;
        }
        if (ContainsIgnoreCase(message, "failed to download")
            || ContainsIgnoreCase(message, "download failed")
            || ContainsIgnoreCase(message, "error downloading")
            || ContainsIgnoreCase(message, "failed downloading")
            || ContainsIgnoreCase(message, "download error"))
        {
            issue = ContentIssue.DownloadFailed;
            return true;
        }

        issue = default;
        return false;
    }

    private static bool LooksNotFound(string message)
    {
        if (ContainsIgnoreCase(message, "content not found")
            || ContainsIgnoreCase(message, "content was not found")
            || ContainsIgnoreCase(message, "not found on the distribution point")
            || ContainsIgnoreCase(message, "requested url was not found"))
            return true;

        return Http404.IsMatch(message) && ContainsAny(message, ContentContext);
    }

    private static string DescribeHit(string message)
    {
        string? contentId = ExtractContentId(message);
        string? host      = ExtractHost(message);

        if (contentId is not null && host is not null) return $"content {contentId} on {host}";
        if (contentId is not null) return $"content {contentId}";
        if (host is not null) return $"source {host}";
        return message.Replace('\r', ' ').Replace('\n', ' ').Trim() is { Length: > 120 } text
            ? text[..120] + "…"
            : message.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private static string? ExtractContentId(string message)
    {
        Match labeled = LabeledContentId.Match(message);
        if (labeled.Success) return labeled.Groups["id"].Value;

        Match guid = GuidPattern.Match(message);
        return guid.Success ? guid.Value : null;
    }

    private static string? ExtractHost(string message)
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

    private static string TitleFor(ContentIssue issue) => issue switch
    {
        ContentIssue.NotFound       => "Content not found on distribution point",
        ContentIssue.AccessDenied   => "Access denied delivering content",
        ContentIssue.Network        => "Network error delivering content",
        ContentIssue.HashMismatch   => "Content hash mismatch",
        ContentIssue.DiskFull       => "Insufficient disk space for content",
        ContentIssue.Cancelled      => "Content transfer cancelled",
        _                           => "Content download failed",
    };

    private static string Describe(ContentIssue issue) => issue switch
    {
        ContentIssue.NotFound =>
            "The distribution point reported the content as missing (for example HTTP 404). " +
            "The package is not distributed to a reachable DP or the content ID does not match.",
        ContentIssue.AccessDenied =>
            "Access to the content source or distribution point was denied.",
        ContentIssue.Network =>
            "Content delivery failed with a network timeout, name resolution or connection error.",
        ContentIssue.HashMismatch =>
            "Downloaded content does not match the expected hash; the copy on the DP or the " +
            "transfer is corrupt.",
        ContentIssue.DiskFull =>
            "The client ran out of disk space while downloading or staging content.",
        ContentIssue.Cancelled =>
            "A content transfer or BITS job was cancelled.",
        _ =>
            "A content download failed without a more specific recognized signature.",
    };

    private static string FixFor(ContentIssue issue) => issue switch
    {
        ContentIssue.NotFound =>
            "Check that the package/content is distributed to a distribution point in the " +
            "client's boundary group and that the content ID matches; redistribute the content and retry.",
        ContentIssue.AccessDenied =>
            "Verify share and NTFS permissions on the distribution point and content library, " +
            "and that the client can reach the source.",
        ContentIssue.Network =>
            "Check network connectivity, proxy/firewall, DNS and DP availability; raise the " +
            "download timeout if the link is slow.",
        ContentIssue.HashMismatch =>
            "Validate/redistribute the package on the distribution point and check proxy or " +
            "cache integrity; then retry the download.",
        ContentIssue.DiskFull =>
            "Free space on the client drive holding the content cache and retry; check disk usage policies.",
        ContentIssue.Cancelled =>
            "Check whether a reboot/shutdown, a newer deployment, BITS policy or manual action " +
            "cancelled the transfer; retry if unexpected.",
        _ =>
            "Inspect ContentTransferManager, CAS and DataTransferService around the first " +
            "occurrence for the underlying HTTP or network error.",
    };

    private static LogLevel SeverityFor(ContentIssue issue)
        => issue == ContentIssue.Cancelled ? LogLevel.Warning : LogLevel.Error;

    private static AsciiPattern[] Compile(string[] words)
    {
        var patterns = new AsciiPattern[words.Length];
        for (int i = 0; i < words.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(words[i]));
        return patterns;
    }
}
