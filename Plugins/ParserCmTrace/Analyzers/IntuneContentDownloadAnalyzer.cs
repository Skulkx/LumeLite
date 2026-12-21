using System.Text;
using System.Text.RegularExpressions;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Diagnoses failed Intune content downloads: .intunewin transfers, HTTP 404/401/403 from the
/// content service, SHA256/hash mismatches, proxy/TLS/network errors, Delivery Optimization
/// fallbacks, disk space, generic download failures and repeated retry loops.
/// </summary>
public sealed class IntuneContentDownloadAnalyzer : CmTraceAnalyzerBase
{
    public override string Name => "Intune Content Delivery";

    private enum ContentIssue
    {
        DeliveryOptimization,
        NotFound,
        AccessDenied,
        HashMismatch,
        NetworkOrProxy,
        DiskFull,
        RetryLoop,
        DownloadFailed,
    }

    private const int RetryLoopThreshold = 3;

    private static readonly string[] PrefilterWords =
    [
        "404", "401", "403", "407", "access", "unauthorized", "forbidden", "hash", "sha256",
        "0x800", "0x80091007", "disk", "space", "proxy", "timeout", "timed out", "connection",
        "certificate", "ssl", "tls", "delivery", "retry", "download", ".intunewin", "not found",
        "cancel", "failed", "error",
    ];

    private static readonly AsciiPattern[] PrefilterNeedles = Compile(PrefilterWords);

    private static readonly Regex Http404 = new(@"\b404\b", RegexOptions.Compiled);
    private static readonly Regex Http401Or403 = new(@"\b(?:401|403)\b", RegexOptions.Compiled);

    private static readonly string[] DownloadContext =
        ["download", "content", ".intunewin", "http", "url", "source", "transfer"];

    private static readonly string[] ScriptContextWords =
    [
        "detection script", "requirement script", "detection rule", "requirement rule",
        "scriptrunner", "powershell", "cmdlet",
    ];

    private static readonly string[] FailureWords =
        ["fail", "error", "invalid", "expired", "untrusted", "revoked", "denied", "mismatch", "handshake"];

    private static readonly string[] NetworkTimeoutContext =
        ["download", "content", ".intunewin", "transfer", "connection", "request", "proxy", "server"];

    private sealed class Bucket
    {
        public Bucket(SignalCounter counter) => Counter = counter;
        public SignalCounter Counter { get; }
        public List<string> Examples { get; } = new();
    }

    private readonly Dictionary<ContentIssue, Bucket> _buckets = new();

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                                  LogScanContext ctx, int orderIndex)
    {
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (KindAt(ctx, orderIndex) != CmTraceLogKind.IntuneManagementExtension) return;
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
            if (issue == ContentIssue.RetryLoop && bucket.Counter.Count < RetryLoopThreshold) continue;

            string description = Describe(issue);
            if (bucket.Examples.Count > 0)
                description += " Observed: " + string.Join("; ", bucket.Examples) + ".";

            yield return Finding(TitleFor(issue), description, FixFor(issue),
                                 SeverityFor(issue), bucket.Counter);
        }
    }

    private static bool TryClassify(string message, out ContentIssue issue)
    {
        if (ContainsAny(message, ScriptContextWords)
            && !ContainsAny(message, ["download", "content", ".intunewin"]))
        {
            issue = default;
            return false;
        }

        bool doFailure = ContainsAny(message, ["fail", "fallback", "falling back", "unable", "disabled"])
                         || (ContainsIgnoreCase(message, "error")
                             && !ContainsAny(message, ["without error", "no error", "0 error"]));
        if ((ContainsIgnoreCase(message, "delivery optimization")
             || ContainsIgnoreCase(message, "deliveryoptimization"))
            && doFailure)
        {
            issue = ContentIssue.DeliveryOptimization;
            return true;
        }

        if (ContainsIgnoreCase(message, "content not found")
            || ContainsIgnoreCase(message, "content was not found")
            || ContainsIgnoreCase(message, "requested url was not found")
            || (Http404.IsMatch(message) && ContainsAny(message, DownloadContext))
            || (ContainsIgnoreCase(message, "not found")
                && ContainsAny(message, ["download", "content", ".intunewin"])))
        {
            issue = ContentIssue.NotFound;
            return true;
        }

        if (ContainsAny(message, ["access is denied", "access denied", "0x80070005",
                                  "unauthorized", "forbidden"])
            || (Http401Or403.IsMatch(message) && ContainsAny(message, DownloadContext)))
        {
            issue = ContentIssue.AccessDenied;
            return true;
        }

        if (ContainsIgnoreCase(message, "hash mismatch")
            || ContainsIgnoreCase(message, "hash does not match")
            || ContainsIgnoreCase(message, "hash doesn't match")
            || ContainsIgnoreCase(message, "hash value is not correct")
            || ContainsIgnoreCase(message, "content hash validation failed")
            || ContainsIgnoreCase(message, "hash validation failed")
            || ContainsIgnoreCase(message, "mismatched hash")
            || ContainsIgnoreCase(message, "0x80091007")
            || (ContainsIgnoreCase(message, "sha256") && ContainsAny(message, FailureWords)))
        {
            issue = ContentIssue.HashMismatch;
            return true;
        }

        if (ContainsAny(message, ["disk full", "not enough disk space", "insufficient disk space",
                                  "not enough space", "no space left", "0x80070070"]))
        {
            issue = ContentIssue.DiskFull;
            return true;
        }

        if (ContainsAny(message, ["0x80072ee2", "0x80072ee7", "0x80072efd", "0x80072f78", "0x80072f8f"])
            || (ContainsIgnoreCase(message, "proxy") && ContainsAny(message, ["fail", "error", "denied",
                    "authentication", "407", "timeout", "unreachable"]))
            || ((ContainsIgnoreCase(message, "timed out")
                 || (ContainsIgnoreCase(message, "timeout") && ContainsAny(message, FailureWords)))
                && ContainsAny(message, NetworkTimeoutContext))
            || ContainsAny(message, ["connection failed", "could not connect", "unable to connect",
                                     "failed to connect", "connection reset", "no such host",
                                     "name resolution", "network is unreachable"])
            || ((ContainsIgnoreCase(message, "certificate") || ContainsIgnoreCase(message, "ssl")
                 || ContainsIgnoreCase(message, "tls")) && ContainsAny(message, FailureWords)))
        {
            issue = ContentIssue.NetworkOrProxy;
            return true;
        }

        if (ContainsAny(message, ["retry", "retrying"])
            && ContainsAny(message, ["download", "content", ".intunewin", "transfer"]))
        {
            issue = ContentIssue.RetryLoop;
            return true;
        }

        if (ContainsAny(message, ["failed to download", "download failed", "error downloading",
                                  "failed downloading", "download error", "failed to retrieve content",
                                  "failed to fetch content", "download cancelled", "download canceled"])
            || (ContainsIgnoreCase(message, ".intunewin")
                && ContainsAny(message, ["fail", "error", "unable", "cancel"])))
        {
            issue = ContentIssue.DownloadFailed;
            return true;
        }

        issue = default;
        return false;
    }

    private static string DescribeHit(string message)
    {
        var parts = new List<string>(4);

        string? appId = IntuneSignals.ExtractAppId(message);
        if (appId is not null) parts.Add($"app {appId}");

        string? contentId = IntuneSignals.ExtractContentIdExcluding(message, appId);
        if (contentId is not null) parts.Add($"content {contentId}");

        string? package = IntuneSignals.ExtractIntuneWinName(message);
        if (package is not null) parts.Add($"package {package}");

        string? host = IntuneSignals.ExtractHost(message);
        if (host is not null) parts.Add($"source {host}");

        if (parts.Count == 0) return Truncate(message, 140);
        return string.Join(", ", parts);
    }

    private static string TitleFor(ContentIssue issue) => issue switch
    {
        ContentIssue.DeliveryOptimization => "Delivery Optimization download failed",
        ContentIssue.NotFound             => "Intune content not found",
        ContentIssue.AccessDenied         => "Intune content access denied",
        ContentIssue.HashMismatch         => "Intune content hash mismatch",
        ContentIssue.NetworkOrProxy       => "Intune content network or proxy error",
        ContentIssue.DiskFull             => "Insufficient disk space for Intune content",
        ContentIssue.RetryLoop            => "Repeated Intune content download retries",
        _                                 => "Intune content download failed",
    };

    private static string Describe(ContentIssue issue) => issue switch
    {
        ContentIssue.DeliveryOptimization =>
            "Delivery Optimization reported a failure or fallback while fetching Intune content; " +
            "the transfer may fall back to HTTP and become slower or fail.",
        ContentIssue.NotFound =>
            "The Intune content service or download source returned not found (for example " +
            "HTTP 404) for app content.",
        ContentIssue.AccessDenied =>
            "Access to the Intune content service or download source was denied (401/403 or " +
            "access denied).",
        ContentIssue.HashMismatch =>
            "Downloaded Intune content does not match the expected SHA256/hash; the download " +
            "is corrupt or the wrong package version was served.",
        ContentIssue.NetworkOrProxy =>
            "Downloading Intune content failed with a timeout, connection, DNS, proxy or TLS error.",
        ContentIssue.DiskFull =>
            "The client ran out of disk space while downloading or staging Intune content.",
        ContentIssue.RetryLoop =>
            "Intune repeatedly retried a content download; a retry loop usually means a " +
            "persistent network, proxy, hash or content-service failure.",
        _ =>
            "Downloading app content (.intunewin) failed without a more specific classified cause.",
    };

    private static string FixFor(ContentIssue issue) => issue switch
    {
        ContentIssue.DeliveryOptimization =>
            "Check Delivery Optimization configuration (peer cache, firewall, ports), client " +
            "network and content-service connectivity; if HTTP fallback is blocked, allow the Intune content endpoints.",
        ContentIssue.NotFound =>
            "Verify the app content/.intunewin was uploaded completely and the app is assigned " +
            "to this device; check the content URL and re-sync the app.",
        ContentIssue.AccessDenied =>
            "Check proxy authentication, conditional access/tenant token, device enrollment and " +
            "permissions on the content URL.",
        ContentIssue.HashMismatch =>
            "Retry the content download, clear Intune/Delivery Optimization cache if it persists " +
            "and verify the uploaded .intunewin and hash on the service.",
        ContentIssue.NetworkOrProxy =>
            "Check network connectivity, proxy settings/authentication, DNS, TLS inspection and " +
            "access to the Intune content endpoints.",
        ContentIssue.DiskFull =>
            "Free space on the client drive holding the Intune content cache and retry.",
        ContentIssue.RetryLoop =>
            "Identify the underlying error in the samples and fix connectivity, proxy or " +
            "content integrity instead of waiting for the retry limit.",
        _ =>
            "Inspect AppWorkload.log and IntuneManagementExtension.log around the first sample " +
            "for the HTTP/status error; verify content hash and connectivity.",
    };

    private static LogLevel SeverityFor(ContentIssue issue)
        => issue is ContentIssue.DeliveryOptimization or ContentIssue.RetryLoop
            ? LogLevel.Warning
            : LogLevel.Error;

    private static AsciiPattern[] Compile(string[] words)
    {
        var patterns = new AsciiPattern[words.Length];
        for (int i = 0; i < words.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(words[i]));
        return patterns;
    }
}
