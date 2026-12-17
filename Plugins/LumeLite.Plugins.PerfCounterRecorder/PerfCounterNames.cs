using Microsoft.Win32;

namespace LumeLite.Plugins.PerfCounterRecorder;

/// <summary>
/// Translates the English performance-counter names this code is written against into the
/// names of the running Windows language.
/// <para>
/// <c>PerformanceCounter</c> only accepts localized names. On a German Windows
/// "% Processor Time" is called "Prozessorzeit (%)" and "Available MBytes" is "Verfügbare MB",
/// so a hard-coded English path finds nothing at all — the recording would come back empty on
/// every non-English machine.
/// </para>
/// <para>
/// Windows keeps both lists in the registry as REG_MULTI_SZ with alternating index and name:
/// <c>Perflib\009</c> is always English, <c>Perflib\CurrentLanguage</c> follows the install.
/// Going through the index needs no P/Invoke into pdh.dll.
/// </para>
/// </summary>
public sealed class PerfCounterNames
{
    private const string PerflibPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Perflib";

    /// <summary>English name to its localized counterparts. One name can carry several indices.</summary>
    private readonly Dictionary<string, List<string>> _byEnglishName =
        new(StringComparer.OrdinalIgnoreCase);

    public PerfCounterNames(IReadOnlyList<string> englishPairs, IReadOnlyList<string> localizedPairs)
    {
        var localizedByIndex = ToMap(localizedPairs);
        var englishByIndex   = ToMap(englishPairs);

        // IsEnglishSystem must stay false unless at least one index was actually compared.
        // With zero overlap between the two tables -- e.g. CurrentLanguage denied while 009
        // stays readable -- the loop below never runs its comparison, and "true" would be a
        // guess dressed up as a fact rather than something derived from the registry.
        bool comparedAny = false;
        bool allEqual    = true;

        foreach (var (index, english) in englishByIndex)
        {
            if (!localizedByIndex.TryGetValue(index, out string? localized)) continue;

            comparedAny = true;
            if (!string.Equals(english, localized, StringComparison.Ordinal)) allEqual = false;

            if (!_byEnglishName.TryGetValue(english, out var list))
                _byEnglishName[english] = list = new List<string>();

            if (!list.Contains(localized, StringComparer.Ordinal)) list.Add(localized);
        }

        IsEnglishSystem = comparedAny && allEqual;
    }

    /// <summary>
    /// True when at least one index was compared and every comparison came back identical.
    /// False both when the system is genuinely localized and when nothing could be compared at
    /// all -- the two cases are indistinguishable from here, and "false" is the safe default for
    /// either.
    /// </summary>
    public bool IsEnglishSystem { get; }

    /// <summary>
    /// How many distinct English counter names carry an actual translation. Used to sanity-check
    /// <see cref="FromRegistry"/> against the real registry: on every Windows, Perflib\009\Counter
    /// lists thousands of names, so a near-zero count means the registry read went wrong (bad
    /// path, bad value name) rather than that the machine happens to have few counters.
    /// </summary>
    public int TranslatableNameCount => _byEnglishName.Count;

    /// <summary>
    /// True when <paramref name="englishName"/> was actually resolved through the registry
    /// tables, as opposed to falling back to pass-through in <see cref="Translate"/>. Pass-through
    /// alone cannot tell "found and happens to equal the input" (an English system) apart from
    /// "not found at all" (a broken table) -- this can.
    /// </summary>
    public bool IsKnown(string englishName) => _byEnglishName.ContainsKey(englishName);

    /// <summary>
    /// Candidate localized names, in index order. A list rather than one name because the same
    /// English counter name appears under several indices — "% Processor Time" has three on the
    /// target machine — and only the caller, who also knows the object, can tell which fits.
    /// An unknown name is returned unchanged: a name that might work beats none.
    /// </summary>
    public IReadOnlyList<string> Translate(string englishName)
        => _byEnglishName.TryGetValue(englishName, out var list) ? list : [englishName];

    public static PerfCounterNames FromRegistry()
    {
        string[] english   = ReadCounterList("009");
        string[] localized = ReadCounterList("CurrentLanguage");

        // Without the tables every name passes through unchanged — wrong on a localized system,
        // but the sampler then reports missing counters instead of failing to start.
        return new PerfCounterNames(english, localized);
    }

    private static string[] ReadCounterList(string language)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{PerflibPath}\{language}");
            return key?.GetValue("Counter") as string[] ?? [];
        }
        catch (Exception)
        {
            // A locked-down machine can deny this key. Pass-through is the safe degradation.
            return [];
        }
    }

    private static Dictionary<string, string> ToMap(IReadOnlyList<string> pairs)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        // Alternating index/name; a truncated list simply loses its last entry.
        for (int i = 0; i + 1 < pairs.Count; i += 2)
            map[pairs[i]] = pairs[i + 1];

        return map;
    }
}
