using LumeLite.Plugins.PerfCounterRecorder;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class PerfCounterNamesTests
{
    // Registry shape: alternating index and name, as REG_MULTI_SZ delivers it.
    private static readonly string[] English =
    [
        "1", "1847",
        "2", "System",
        "6", "% Processor Time",
        "2610", "Processor Information",
        "2612", "% Processor Time",
        "1382", "Available MBytes",
    ];

    private static readonly string[] German =
    [
        "1", "1847",
        "2", "System",
        "6", "Prozessorzeit (%)",
        "2610", "Prozessorinformationen",
        "2612", "Prozessorzeit (%)",
        "1382", "Verfügbare MB",
    ];

    [Fact]
    public void ANameIsTranslatedThroughItsIndex()
    {
        var names = new PerfCounterNames(English, German);

        Assert.Equal(["Prozessorinformationen"], names.Translate("Processor Information"));
        Assert.Equal(["Verfügbare MB"],          names.Translate("Available MBytes"));
    }

    [Fact]
    public void DuplicateTranslationsAreReturnedOnlyOnce()
    {
        // "% Processor Time" sits at index 6 and 2612, both translating to the same German
        // name on the target machine. Two identical candidates would make Task 3 probe twice.
        var names = new PerfCounterNames(English, German);

        Assert.Equal(["Prozessorzeit (%)"], names.Translate("% Processor Time"));
    }

    [Fact]
    public void SeveralDistinctTranslationsAreAllReturned()
    {
        string[] german =
        [
            "6", "Prozessorzeit (%)",
            "2612", "% Prozessorzeit",
        ];
        string[] english = ["6", "% Processor Time", "2612", "% Processor Time"];

        var names = new PerfCounterNames(english, german);

        Assert.Equal(["Prozessorzeit (%)", "% Prozessorzeit"], names.Translate("% Processor Time"));
    }

    [Fact]
    public void AnUnknownNameTranslatesToItself()
    {
        // Better a name that might work than none at all — the caller probes anyway.
        var names = new PerfCounterNames(English, German);

        Assert.Equal(["No Such Counter"], names.Translate("No Such Counter"));
    }

    [Fact]
    public void OnAnEnglishSystemTranslationIsAPassThrough()
    {
        var names = new PerfCounterNames(English, English);

        Assert.True(names.IsEnglishSystem);
        Assert.Equal(["% Processor Time"], names.Translate("% Processor Time"));
    }

    [Fact]
    public void AnIndexWithoutATranslationIsSkippedRatherThanGuessed()
    {
        string[] german = ["6", "Prozessorzeit (%)"];   // 1382 missing

        var names = new PerfCounterNames(English, german);

        Assert.Equal(["Available MBytes"], names.Translate("Available MBytes"));
    }

    [Fact]
    public void AMalformedListDoesNotThrow()
    {
        // A trailing index without a name, as a truncated REG_MULTI_SZ would give.
        var names = new PerfCounterNames(["6", "% Processor Time", "7"], ["6", "Prozessorzeit (%)", "7"]);

        Assert.Equal(["Prozessorzeit (%)"], names.Translate("% Processor Time"));
    }

    [Fact]
    public void EmptyListsDegradeToPassThrough()
    {
        var names = new PerfCounterNames([], []);

        Assert.Equal(["% Processor Time"], names.Translate("% Processor Time"));
    }

    [Fact]
    public void TheNameLookupIgnoresCase()
    {
        var names = new PerfCounterNames(English, German);

        Assert.Equal(["Verfügbare MB"], names.Translate("available mbytes"));
    }

    [Fact]
    public void WithNoOverlappingIndicesIsEnglishSystemIsFalse()
    {
        // Index 6 only exists on the English side, index 7 only on the localized side -- the
        // constructor's loop finds nothing to compare. Starting IsEnglishSystem at "true" and
        // only ever flipping it to "false" on a mismatch would leave it wrongly true here, since
        // no mismatch (and no match either) is ever observed.
        string[] english   = ["6", "% Processor Time"];
        string[] localized = ["7", "Prozessorzeit (%)"];

        var names = new PerfCounterNames(english, localized);

        Assert.False(names.IsEnglishSystem);
    }

    /// <summary>
    /// Reads the real registry. It is present on every Windows and read-only here, so this is
    /// safe — but it asserts only shape, never a particular language, or it would fail on an
    /// English machine.
    /// </summary>
    [Fact]
    public void TheRealRegistryYieldsAUsableTable()
    {
        var names = PerfCounterNames.FromRegistry();

        // Perflib\009\Counter carries several thousand entries on every Windows. A threshold of
        // 500 is far below that on any language, but well above zero -- so a wrong registry path
        // or value name (both tables reading back empty) still fails this, language-independent.
        Assert.True(names.TranslatableNameCount > 500,
            $"expected far more than 500 translatable names, got {names.TranslatableNameCount}");

        // NotEmpty alone would also pass for an *unknown* name, since Translate falls back to
        // pass-through. IsKnown proves the name was actually resolved through the table instead.
        Assert.True(names.IsKnown("% Processor Time"),
            "'% Processor Time' should be a known, translated counter name, not a pass-through guess");

        var cpu = names.Translate("% Processor Time");

        Assert.NotEmpty(cpu);
        Assert.All(cpu, n => Assert.False(string.IsNullOrWhiteSpace(n)));
    }
}
