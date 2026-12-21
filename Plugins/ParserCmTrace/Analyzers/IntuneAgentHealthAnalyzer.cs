using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Detects agent-level reasons why Intune apps never reach a device: missing MDM enrollment,
/// failed policy refresh, authentication/certificate and connectivity failures, clock skew,
/// crashes and a restart loop of the Intune Management Extension.
/// </summary>
public sealed class IntuneAgentHealthAnalyzer : CmTraceAnalyzerBase
{
    public override string Name => "Intune Agent Health";

    private enum AgentIssue
    {
        NotEnrolled,
        ClockSkew,
        AuthenticationOrCertificate,
        ConnectivityFailure,
        PolicyRefreshFailed,
        AgentCrash,
    }

    private const int RestartThreshold = 3;
    private static readonly TimeSpan RestartWindow = TimeSpan.FromHours(1);

    private static readonly string[] PrefilterWords =
    [
        "enroll", "mdm", "policy", "refresh", "certificate", "cert", "ssl", "tls", "0x80072",
        "unauthorized", "forbidden", "authentication", "token", "connect", "network", "dns",
        "resolve", "host", "timeout", "timed out", "clock", "skew", "time difference",
        "started", "starting", "crash", "restart", "unhandled", "terminated", "proxy",
    ];

    private static readonly AsciiPattern[] PrefilterNeedles = Compile(PrefilterWords);

    private static readonly string[] NotEnrolledPhrases =
    [
        "not enrolled", "not enrolled in mdm", "device is not enrolled", "mdm enrollment failed",
        "enrollment failed", "failed to enroll", "enrollment not found",
    ];

    private static readonly string[] PolicyFailurePhrases =
    [
        "failed to refresh policy", "policy refresh failed", "failed to get policy",
        "failed to retrieve policy", "policy request failed", "failed to sync policy",
        "error refreshing policy", "failed to fetch policy",
    ];

    private static readonly string[] PolicyActionWords = ["refresh", "sync", "retrieve", "assignment", "get policy"];

    private static readonly string[] AuthenticationPhrases =
    [
        "authentication failed", "auth failed", "invalid token", "token expired",
        "access token failed", "unauthorized", "proxy authentication required", "0x80072f8f",
    ];

    private static readonly string[] CertificateWords = ["certificate", "ssl", "tls"];

    private static readonly string[] FailureWords =
        ["fail", "error", "invalid", "expired", "untrusted", "revoked", "denied", "mismatch", "handshake"];

    private static readonly string[] ConnectivityPhrases =
    [
        "failed to connect", "could not connect", "unable to connect", "connection failed",
        "connection reset", "network is unreachable", "no such host", "failed to resolve",
        "dns resolution failed", "name resolution failed", "0x80072ee2", "0x80072ee7",
        "0x80072efd", "0x80072f78",
    ];

    private static readonly string[] NegatedErrorPhrases =
        ["without error", "no error", "0 error"];

    private static readonly string[] ConnectivityContext =
        ["connect", "request", "network", "service", "intune", "proxy", "endpoint"];

    private static readonly string[] ClockSkewPhrases =
    [
        "clock skew", "time skew", "clock is not synchronized", "time difference",
        "clock difference", "incorrect system time", "time deviation",
    ];

    private static readonly string[] CrashPhrases =
    [
        "service crashed", "agent crashed", "process crashed", "crashed unexpectedly",
        "intune management extension crashed", "agent executor crashed", "unhandled exception",
        "terminated unexpectedly", "restarted unexpectedly",
    ];

    private sealed class Bucket
    {
        public Bucket(SignalCounter counter) => Counter = counter;
        public SignalCounter Counter { get; }
        public List<string> Examples { get; } = new();
    }

    private sealed record StartupEvent(long Ticks, long Id, int LineNumber);

    private readonly Dictionary<AgentIssue, Bucket> _buckets = new();
    private readonly List<StartupEvent> _starts = new();

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                                  LogScanContext ctx, int orderIndex)
    {
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (KindAt(ctx, orderIndex) != CmTraceLogKind.IntuneManagementExtension) return;
        if (!RawOrOverflowMayContain(rec, raw, PrefilterNeedles)) return;

        string msg = ctx.MessageString(orderIndex);
        long id = ctx.RowRefAt(orderIndex);

        if (IsStartupMarker(msg) && rec.HasTimestamp)
            _starts.Add(new StartupEvent(rec.TimestampUtcTicks, id, rec.LineNumber));

        if (!TryClassify(msg, out AgentIssue issue)) return;

        if (!_buckets.TryGetValue(issue, out Bucket? bucket))
            _buckets[issue] = bucket = new Bucket(new SignalCounter(TitleFor(issue)));

        bucket.Counter.Record(in rec, id);

        if (bucket.Examples.Count < 3)
        {
            string sample = Truncate(msg, 140);
            if (!bucket.Examples.Contains(sample, StringComparer.OrdinalIgnoreCase))
                bucket.Examples.Add(sample);
        }
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        foreach (AgentIssue issue in Enum.GetValues<AgentIssue>())
        {
            if (!_buckets.TryGetValue(issue, out Bucket? bucket)) continue;

            string description = Describe(issue);
            if (bucket.Examples.Count > 0)
                description += " Observed: \"" + string.Join("\"; \"", bucket.Examples) + "\".";

            yield return Finding(TitleFor(issue), description, FixFor(issue),
                                 SeverityFor(issue), bucket.Counter);
        }

        AnalysisResult? restart = DetectRestartLoop();
        if (restart is not null) yield return restart;
    }

    private AnalysisResult? DetectRestartLoop()
    {
        if (_starts.Count < RestartThreshold) return null;

        long windowTicks = RestartWindow.Ticks;
        int j = 0;
        for (int i = 0; i < _starts.Count; i++)
        {
            if (j < i) j = i;
            while (j < _starts.Count && _starts[j].Ticks - _starts[i].Ticks <= windowTicks) j++;

            int count = j - i;
            if (count < RestartThreshold) continue;

            var related = new List<long>(Math.Min(count, 10));
            foreach (StartupEvent start in _starts.GetRange(i, Math.Min(count, 10)))
                related.Add(start.Id);

            DateTime from = new DateTime(_starts[i].Ticks, DateTimeKind.Utc).ToLocalTime();
            DateTime to   = new DateTime(_starts[j - 1].Ticks, DateTimeKind.Utc).ToLocalTime();

            return Finding($"Intune Management Extension restart loop ({count} starts within 1h)",
                $"The Intune Management Extension started {count} times between {from:HH:mm:ss} " +
                $"and {to:HH:mm:ss}. Repeated restarts interrupt app processing and downloads.",
                "Check the Application event log and AgentExecutor.log/IntuneManagementExtension.log " +
                "for the exception or service recovery cause; repair/reinstall the IME if it repeats.",
                LogLevel.Error, related);
        }

        return null;
    }

    private static bool IsStartupMarker(string message)
    {
        bool namesIme = ContainsIgnoreCase(message, "intune management extension")
                        || ContainsIgnoreCase(message, "intunemanagementextension");
        bool starts = ContainsIgnoreCase(message, "started")
                      || ContainsIgnoreCase(message, "starting");
        return (namesIme && starts)
               || ContainsIgnoreCase(message, "agent executor started");
    }

    private static bool TryClassify(string message, out AgentIssue issue)
    {
        if (ContainsAny(message, ["download", "downloading", ".intunewin"])
            && !ContainsAny(message, ["policy", "enroll", "mdm", "agent executor",
                                      "intune management extension"]))
        {
            issue = default;
            return false;
        }

        if (ContainsAny(message, NotEnrolledPhrases))
        {
            issue = AgentIssue.NotEnrolled;
            return true;
        }

        if (ContainsAny(message, ClockSkewPhrases)
            || (ContainsIgnoreCase(message, "system time")
                && ContainsAny(message, ["too large", "invalid", "incorrect", "skew", "different"])))
        {
            issue = AgentIssue.ClockSkew;
            return true;
        }

        if (ContainsAny(message, AuthenticationPhrases)
            || (ContainsAny(message, CertificateWords) && HasFailureWord(message)))
        {
            issue = AgentIssue.AuthenticationOrCertificate;
            return true;
        }

        if (ContainsAny(message, ConnectivityPhrases)
            || (ContainsIgnoreCase(message, "proxy") && ContainsAny(message, ["fail", "error", "denied",
                    "unreachable", "timeout", "407 proxy"]))
            || ((ContainsIgnoreCase(message, "timed out")
                 || (ContainsIgnoreCase(message, "timeout")
                     && (ContainsAny(message, ["fail", "error", "exceeded", "expired"])
                         || ContainsIgnoreCase(message, "timed out"))))
                && ContainsAny(message, ConnectivityContext)))
        {
            issue = AgentIssue.ConnectivityFailure;
            return true;
        }

        if (ContainsAny(message, PolicyFailurePhrases)
            || (ContainsIgnoreCase(message, "policy")
                && ContainsAny(message, PolicyActionWords)
                && HasFailureWord(message)))
        {
            issue = AgentIssue.PolicyRefreshFailed;
            return true;
        }

        if (ContainsAny(message, CrashPhrases))
        {
            issue = AgentIssue.AgentCrash;
            return true;
        }

        issue = default;
        return false;
    }

    private static bool HasFailureWord(string message)
        => !ContainsAny(message, NegatedErrorPhrases)
           && ContainsAny(message, FailureWords);

    private static string TitleFor(AgentIssue issue) => issue switch
    {
        AgentIssue.NotEnrolled                => "Device is not enrolled in MDM",
        AgentIssue.ClockSkew                  => "Intune device clock skew",
        AgentIssue.AuthenticationOrCertificate => "Intune authentication or certificate failure",
        AgentIssue.ConnectivityFailure        => "Intune connectivity failure",
        AgentIssue.PolicyRefreshFailed        => "Intune policy refresh failed",
        _                                     => "Intune Management Extension crash or unexpected restart",
    };

    private static string Describe(AgentIssue issue) => issue switch
    {
        AgentIssue.NotEnrolled =>
            "The Intune Management Extension reports that the device is not enrolled in MDM " +
            "or that enrollment failed.",
        AgentIssue.ClockSkew =>
            "The device clock differs too much from Intune service time; authentication and " +
            "certificate validation can fail as a result.",
        AgentIssue.AuthenticationOrCertificate =>
            "Authentication, token or certificate validation failed while contacting Intune.",
        AgentIssue.ConnectivityFailure =>
            "The Intune Management Extension could not connect to the Intune service or " +
            "resolve the endpoint.",
        AgentIssue.PolicyRefreshFailed =>
            "The Intune Management Extension failed to refresh or retrieve policy assignments.",
        _ =>
            "The Intune Management Extension or AgentExecutor crashed, terminated unexpectedly " +
            "or was restarted unexpectedly.",
    };

    private static string FixFor(AgentIssue issue) => issue switch
    {
        AgentIssue.NotEnrolled =>
            "Check MDM automatic enrollment (Intune/Autopilot/Group Policy), tenant and user " +
            "assignment and the device enrollment status; re-enroll if needed.",
        AgentIssue.ClockSkew =>
            "Enable automatic time synchronization (w32time) against a reliable source and " +
            "re-check the clock and time zone.",
        AgentIssue.AuthenticationOrCertificate =>
            "Check device/user credentials, certificates and trust chain, token/conditional " +
            "access and clock accuracy.",
        AgentIssue.ConnectivityFailure =>
            "Check proxies/firewall, DNS and network access to the Intune endpoints; verify " +
            "proxy authentication.",
        AgentIssue.PolicyRefreshFailed =>
            "Check connectivity and authentication to Intune, the device enrollment state and " +
            "the IME logs around the failure; verify policies are assigned to the device.",
        _ =>
            "Check the Application event log and AgentExecutor.log/IntuneManagementExtension.log " +
            "for the exception or service recovery cause; repair/reinstall the IME if it repeats.",
    };

    private static LogLevel SeverityFor(AgentIssue issue)
        => issue == AgentIssue.ClockSkew ? LogLevel.Warning : LogLevel.Error;

    private static AsciiPattern[] Compile(string[] words)
    {
        var patterns = new AsciiPattern[words.Length];
        for (int i = 0; i < words.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(words[i]));
        return patterns;
    }
}
