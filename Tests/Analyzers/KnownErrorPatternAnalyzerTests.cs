using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class KnownErrorPatternAnalyzerTests
{
    [Fact]
    public void DetectsOutOfMemoryWithSuggestedFix()
    {
        var results = AnalyzerHarness.Run(new KnownErrorPatternAnalyzer(),
            "2026-01-01 10:00:00 ERROR OutOfMemoryException: cannot allocate memory\n");

        var r = Assert.Single(results);
        Assert.Equal("Known Error Patterns", r.AnalyzerName);
        Assert.Contains("Out of Memory", r.Title);
        Assert.Equal(LogLevel.Critical, r.Severity);
        Assert.NotNull(r.SuggestedFix);
        Assert.Single(r.RelatedEntryIds);
    }

    [Fact]
    public void ReturnsNothingWhenNoPatternMatches()
        => Assert.Empty(AnalyzerHarness.Run(new KnownErrorPatternAnalyzer(),
               "2026-01-01 10:00:00 INFO Server started successfully\n"));

    [Fact]
    public void CapsRelatedEntryIdsAtFifty()
    {
        var results = AnalyzerHarness.Run(new KnownErrorPatternAnalyzer(),
            AnalyzerHarness.Lines(80, "ERROR", _ => "Connection refused"));

        var r = Assert.Single(results, x => x.Title.StartsWith("Connection Refused"));
        Assert.Equal(50, r.RelatedEntryIds.Count);
        Assert.Contains("80x", r.Title);
    }

    [Fact]
    public void CountsEveryMatchEvenBeyondTheIdCap()
    {
        var results = AnalyzerHarness.Run(new KnownErrorPatternAnalyzer(),
            AnalyzerHarness.Lines(60, "ERROR", _ => "segmentation fault"));

        Assert.Contains("60x", Assert.Single(results).Title);
    }

    /// <summary>
    /// Regression: Der Byte-Vorfilter darf keinen Treffer verschlucken. Jede Alternative jedes
    /// Musters muss von mindestens einem Literal abgedeckt sein — sonst faellt genau die
    /// Formulierung durch, die im Feld vorkommt, und niemand merkt es. Die Faelle mit doppelten
    /// Leerzeichen sind kein Zufall: die Regexe erlauben dort \s+, ein mehrwortiges Literal
    /// wuerde sie verfehlen.
    /// </summary>
    [Theory]
    [InlineData("out of memory",                        "Out of Memory")]
    [InlineData("OutOfMemoryException",                 "Out of Memory")]
    [InlineData("cannot allocate memory",               "Out of Memory")]
    [InlineData("no space left on device",              "Disk Full")]
    [InlineData("disk full",                            "Disk Full")]
    [InlineData("ENOSPC",                               "Disk Full")]
    [InlineData("not enough disk space",                "Disk Full")]
    [InlineData("connection refused",                   "Connection Refused")]
    [InlineData("ECONNREFUSED",                         "Connection Refused")]
    [InlineData("Connection reset by peer",             "Connection Refused")]
    [InlineData("authentication failed",                "Authentication Failure")]
    [InlineData("invalid credentials",                  "Authentication Failure")]
    [InlineData("access denied",                        "Authentication Failure")]
    [InlineData("logon failure",                        "Authentication Failure")]
    [InlineData("incorrect password",                   "Authentication Failure")]
    [InlineData("timed out",                            "Timeout")]
    [InlineData("timeout",                              "Timeout")]
    [InlineData("time  out",                            "Timeout")]
    [InlineData("operation timed out",                  "Timeout")]
    [InlineData("request timeout",                      "Timeout")]
    [InlineData("NullPointerException",                 "NullPointerException")]
    [InlineData("NullReferenceException",               "NullPointerException")]
    [InlineData("null  pointer",                        "NullPointerException")]
    [InlineData("object  reference  not  set",          "NullPointerException")]
    [InlineData("SSL error",                            "SSL/TLS Error")]
    [InlineData("TLS handshake",                        "SSL/TLS Error")]
    [InlineData("certificate verify failed",            "SSL/TLS Error")]
    [InlineData("self-signed cert",                     "SSL/TLS Error")]
    [InlineData("SSL_ERROR",                            "SSL/TLS Error")]
    [InlineData("cannot connect to the database",       "Database Connection")]
    [InlineData("database connection failed",           "Database Connection")]
    [InlineData("SQL  Server  does  not  exist",        "Database Connection")]
    [InlineData("unable to open database",              "Database Connection")]
    [InlineData("permission denied",                    "Permission Denied")]
    [InlineData("access is denied",                     "Permission Denied")]
    [InlineData("EPERM",                                "Permission Denied")]
    [InlineData("EACCES",                               "Permission Denied")]
    [InlineData("insufficient privileges",              "Permission Denied")]
    [InlineData("segmentation fault",                   "Crash / Segfault")]
    [InlineData("SIGSEGV",                              "Crash / Segfault")]
    [InlineData("core dumped",                          "Crash / Segfault")]
    [InlineData("fatal signal 11",                      "Crash / Segfault")]
    [InlineData("process crash",                        "Crash / Segfault")]
    public void EveryAlternativeSurvivesTheByteFilter(string text, string expectedPattern)
    {
        var results = AnalyzerHarness.Run(new KnownErrorPatternAnalyzer(),
            $"2026-01-01 10:00:00 ERROR {text}\n");

        Assert.Contains(results, r => r.Title.StartsWith(expectedPattern));
    }

    [Fact]
    public void ByteFilterIsCaseInsensitive()
        => Assert.Contains(
               AnalyzerHarness.Run(new KnownErrorPatternAnalyzer(),
                   "2026-01-01 10:00:00 ERROR PERMISSION DENIED\n"),
               r => r.Title.StartsWith("Permission Denied"));
}
