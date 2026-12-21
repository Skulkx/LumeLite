using System.IO;

namespace LumeLite.Plugins.Analyzers;

/// <summary>Which kind of Microsoft endpoint-management log a CMTrace file is.</summary>
public enum CmTraceLogKind
{
    Other,
    TaskSequence,
    ConfigMgrClient,
    IntuneManagementExtension,
}

/// <summary>
/// Classifies CMTrace logs by file name and, where the same file name exists on both sides,
/// by directory. The classifier only looks at the path; component and message filtering stays
/// with the individual analyzers.
/// </summary>
public static class CmTraceLogClassifier
{
    // AppEnforce.log and AppDiscovery.log exist under both CCM\Logs and
    // IntuneManagementExtension\Logs, so they are deliberately absent from the unique lists;
    // the directory check above resolves them when the full path is known.
    private static readonly string[] IntuneUniqueStems =
    [
        "intunemanagementextension",
        "appworkload",
        "appgroupprocessing",
        "appactionprocessor",
        "agentexecutor",
        "healthscripts",
        "win32appinventory",
        "clienthealth",
        "sensor",
    ];

    private static readonly string[] ConfigMgrUniqueStems =
    [
        "ccmexec",
        "policyagent",
        "cas",
        "contenttransfermanager",
        "datatransferservice",
        "locationservices",
        "updatesdeployment",
        "updateshandler",
        "updatesinstaller",
        "execmgr",
        "softwaredist",
    ];

    public static CmTraceLogKind Classify(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return CmTraceLogKind.Other;

        string stem = Path.GetFileNameWithoutExtension(filePath);
        if (MatchesKnownStem(stem, "smsts")) return CmTraceLogKind.TaskSequence;

        if (HasPathSegment(filePath, "IntuneManagementExtension"))
            return CmTraceLogKind.IntuneManagementExtension;
        if (HasPathSegment(filePath, "CCM"))
            return CmTraceLogKind.ConfigMgrClient;

        if (MatchesAnyKnownStem(stem, IntuneUniqueStems))
            return CmTraceLogKind.IntuneManagementExtension;
        if (MatchesAnyKnownStem(stem, ConfigMgrUniqueStems))
            return CmTraceLogKind.ConfigMgrClient;

        return CmTraceLogKind.Other;
    }

    private static bool HasPathSegment(string path, string segment)
    {
        foreach (string part in path.Split('\\', '/'))
            if (string.Equals(part, segment, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool MatchesAnyKnownStem(string stem, string[] known)
    {
        foreach (string name in known)
            if (MatchesKnownStem(stem, name)) return true;
        return false;
    }

    /// <summary>
    /// Matches the exact stem and rotated forms such as <c>AppWorkload-20261221</c> or
    /// <c>CAS_20261221</c>, without matching unrelated words that merely start with the name.
    /// </summary>
    private static bool MatchesKnownStem(string stem, string known)
    {
        if (stem.Equals(known, StringComparison.OrdinalIgnoreCase)) return true;
        if (stem.Length <= known.Length
            || !stem.StartsWith(known, StringComparison.OrdinalIgnoreCase))
            return false;

        char separator = stem[known.Length];
        return separator is '-' or '_' or '.';
    }
}
