using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Separates "the client never got the assignment or a DP" from "the action ran and failed":
/// missing boundary groups, no distribution point, unreachable management point, failed policy
/// retrieval and certificate/TLS problems in ConfigMgr client and task sequence logs.
/// </summary>
public sealed class PolicyLocationAnalyzer : CmTraceAnalyzerBase
{
    public override string Name => "Policy and Location Services";

    private enum LocationIssue
    {
        NoBoundaryGroup,
        NoDistributionPoint,
        ManagementPointUnavailable,
        PolicyRetrievalFailed,
        CertificateOrTlsFailure,
    }

    private static readonly string[] NoBoundaryGroupPhrases =
    [
        "no boundary group",
        "no boundary groups",
        "not in any boundary group",
        "boundary group not found",
        "no matching boundary group",
    ];

    private static readonly string[] NoDistributionPointPhrases =
    [
        "no distribution point",
        "no distribution points",
        "no dp found",
        "no valid distribution point",
        "no matching distribution point",
        "could not find a distribution point",
        "failed to find a distribution point",
        "unable to find a distribution point",
    ];

    private static readonly string[] PolicySignals =
    [
        "failed to get policy",
        "failed to retrieve policy",
        "failed to download policy",
        "policy request failed",
        "policy retrieval failed",
        "error retrieving policy",
        "unable to retrieve policy",
    ];

    private static readonly string[] FailureWords =
    [
        "fail", "error", "unable", "cannot", "could not", "not found", "timeout", "timed out",
        "unreachable", "exception", "denied",
    ];

    private static readonly string[] PolicyHttpWords =
        ["404", "401", "403", "500", "502", "503"];

    private static readonly string[] CertificateFailureWords =
    [
        "fail", "error", "invalid", "expired", "untrusted", "not trusted", "revoked",
        "denied", "mismatch", "handshake",
    ];

    private static readonly string[] PrefilterWords =
    [
        "boundary", "distribution point", "no dp", "management point", "policy",
        "certificate", "ssl", "tls", "0x80072f8f",
    ];

    private static readonly AsciiPattern[] PrefilterNeedles = Compile(PrefilterWords);

    private static readonly HashSet<string> PolicyComponents = new(StringComparer.OrdinalIgnoreCase)
    {
        "PolicyAgent",
        "LocationServices",
        "CcmExec",
        "DCMAgent",
        "PolicyEvaluator",
    };

    private sealed class Bucket
    {
        public Bucket(SignalCounter counter) => Counter = counter;
        public SignalCounter Counter { get; }
        public List<string> Examples { get; } = new();
    }

    private readonly Dictionary<LocationIssue, Bucket> _buckets = new();
    private readonly Dictionary<int, Dictionary<int, bool>> _policyScopeBySlice = new();

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (!InPolicyScope(ctx, orderIndex, in rec)) return;
        if (!RawOrOverflowMayContain(rec, raw, PrefilterNeedles)) return;

        string msg = ctx.MessageString(orderIndex);
        if (!TryClassify(msg, out LocationIssue issue)) return;

        if (!_buckets.TryGetValue(issue, out Bucket? bucket))
            _buckets[issue] = bucket = new Bucket(new SignalCounter(TitleFor(issue)));

        bucket.Counter.Record(in rec, ctx.RowRefAt(orderIndex));

        if (bucket.Examples.Count < 3)
        {
            string sample = Truncate(msg, 140);
            if (!bucket.Examples.Contains(sample, StringComparer.OrdinalIgnoreCase))
                bucket.Examples.Add(sample);
        }
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        foreach (LocationIssue issue in Enum.GetValues<LocationIssue>())
        {
            if (!_buckets.TryGetValue(issue, out Bucket? bucket)) continue;

            string description = Describe(issue);
            if (bucket.Examples.Count > 0)
                description += " Observed: \"" + string.Join("\"; \"", bucket.Examples) + "\".";

            yield return Finding(TitleFor(issue), description, FixFor(issue),
                                 LogLevel.Error, bucket.Counter);
        }
    }

    private bool InPolicyScope(LogScanContext ctx, int orderIndex, in LogRecord rec)
    {
        CmTraceLogKind kind = KindAt(ctx, orderIndex);
        if (kind == CmTraceLogKind.TaskSequence) return true;
        if (kind != CmTraceLogKind.ConfigMgrClient) return false;

        var slice = ctx.SliceAt(orderIndex);
        if (!_policyScopeBySlice.TryGetValue(slice.SliceIndex, out var byCategory))
            _policyScopeBySlice[slice.SliceIndex] = byCategory = new Dictionary<int, bool>();

        if (!byCategory.TryGetValue(rec.CategoryId, out bool inScope))
        {
            inScope = PolicyComponents.Contains(ComponentOf(ctx, orderIndex, in rec));
            byCategory[rec.CategoryId] = inScope;
        }
        return inScope;
    }

    private static bool TryClassify(string message, out LocationIssue issue)
    {
        if (ContainsAny(message, NoBoundaryGroupPhrases))
        {
            issue = LocationIssue.NoBoundaryGroup;
            return true;
        }
        if (ContainsAny(message, NoDistributionPointPhrases))
        {
            issue = LocationIssue.NoDistributionPoint;
            return true;
        }
        if (LooksLikeCertificateFailure(message))
        {
            issue = LocationIssue.CertificateOrTlsFailure;
            return true;
        }
        if (ContainsAny(message, PolicySignals)
            || (ContainsIgnoreCase(message, "policy")
                && (ContainsAny(message, FailureWords) || ContainsAny(message, PolicyHttpWords))))
        {
            issue = LocationIssue.PolicyRetrievalFailed;
            return true;
        }
        if (ContainsIgnoreCase(message, "management point")
            && (ContainsIgnoreCase(message, "no management point")
                || ContainsIgnoreCase(message, "not available")
                || ContainsIgnoreCase(message, "unavailable")
                || ContainsAny(message, FailureWords)))
        {
            issue = LocationIssue.ManagementPointUnavailable;
            return true;
        }

        issue = default;
        return false;
    }

    private static bool LooksLikeCertificateFailure(string message)
    {
        if (ContainsIgnoreCase(message, "0x80072f8f")) return true;
        if (!(ContainsIgnoreCase(message, "certificate")
              || ContainsIgnoreCase(message, "ssl")
              || ContainsIgnoreCase(message, "tls")))
            return false;

        return ContainsAny(message, CertificateFailureWords);
    }

    private static string TitleFor(LocationIssue issue) => issue switch
    {
        LocationIssue.NoBoundaryGroup            => "No boundary group matched the client",
        LocationIssue.NoDistributionPoint        => "No distribution point available",
        LocationIssue.ManagementPointUnavailable => "Management point unavailable",
        LocationIssue.PolicyRetrievalFailed      => "Policy retrieval failed",
        _                                        => "Certificate or TLS failure",
    };

    private static string Describe(LocationIssue issue) => issue switch
    {
        LocationIssue.NoBoundaryGroup =>
            "The client could not resolve a boundary group for content or policy lookup. " +
            "Deployments and content fail until boundary groups match this client.",
        LocationIssue.NoDistributionPoint =>
            "The client found no distribution point for the requested content. The package " +
            "may not be distributed to a DP in the client's boundary group, or boundary group " +
            "relationships and site assignment are incomplete.",
        LocationIssue.ManagementPointUnavailable =>
            "The client could not reach or find a management point. Policy, inventory and " +
            "deployment assignments cannot be retrieved in this state.",
        LocationIssue.PolicyRetrievalFailed =>
            "Policy retrieval or assignment failed. The client may be missing the deployment " +
            "policy or received an error response from the management point.",
        _ =>
            "A certificate or TLS failure interrupted management point communication.",
    };

    private static string FixFor(LocationIssue issue) => issue switch
    {
        LocationIssue.NoBoundaryGroup =>
            "Check boundary groups and boundary group relationships for this client's " +
            "network location, site assignment and IP ranges/subnets; include a DP in the boundary group.",
        LocationIssue.NoDistributionPoint =>
            "Distribute the package to a distribution point that belongs to a boundary group " +
            "covering the client, and verify the DP is healthy and reachable.",
        LocationIssue.ManagementPointUnavailable =>
            "Verify the management point URLs, network/firewall access, DNS and MP health; " +
            "check the client's assigned site and MP selection in LocationServices.log.",
        LocationIssue.PolicyRetrievalFailed =>
            "Check management point connectivity and the HTTP status in PolicyAgent.log; " +
            "verify the client certificate, site assignment and that the deployment is targeted to the client.",
        _ =>
            "Check the client certificate, management point certificate, certificate chain/CRL, " +
            "TLS protocol settings and any TLS-inspecting proxy in between.",
    };

    private static AsciiPattern[] Compile(string[] words)
    {
        var patterns = new AsciiPattern[words.Length];
        for (int i = 0; i < words.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(words[i]));
        return patterns;
    }
}
