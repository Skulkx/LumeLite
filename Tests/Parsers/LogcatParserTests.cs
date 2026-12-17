using System;
using System.IO;
using System.Linq;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class LogcatParserTests
{
    private readonly LogcatParser _parser = new();

    private const string ThreadtimeLine = "01-15 10:30:45.123  1234  5678 E MyTag  : NullPointerException in MainActivity";
    private const string BriefLine      = "E/MyTag  (1234): NullPointerException in MainActivity";

    [Fact]
    public void CanParse_DetectsThreadtimeFormat()
        => Assert.True(_parser.CanParse(new[] { ThreadtimeLine }));

    [Fact]
    public void CanParse_DetectsBriefFormat()
        => Assert.True(_parser.CanParse(new[] { BriefLine }));

    [Fact]
    public void CanParse_ReturnsFalse_ForSyslog()
        => Assert.False(_parser.CanParse(new[] { "Jan 15 10:30:45 myhost sshd[1234]: accepted" }));

    [Fact]
    public void Parse_Threadtime_ExtractsAllFields()
    {
        var entry = _parser.Parse(new[] { ThreadtimeLine }, "logcat.log").Single();
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("MyTag", entry.Category);
        Assert.Equal("1234", entry.ProcessId);
        Assert.Equal("5678", entry.ThreadId);
        Assert.Equal("NullPointerException in MainActivity", entry.Message);
        Assert.Equal(1, entry.Timestamp!.Value.Month);
        Assert.Equal(15, entry.Timestamp!.Value.Day);
    }

    [Fact]
    public void Parse_Brief_ExtractsLevelTagAndMessage()
    {
        var entry = _parser.Parse(new[] { BriefLine }, "logcat.log").Single();
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("MyTag", entry.Category);
        Assert.Contains("NullPointerException", entry.Message);
    }

    [Theory]
    [InlineData('V', LogLevel.Trace)]
    [InlineData('D', LogLevel.Debug)]
    [InlineData('I', LogLevel.Info)]
    [InlineData('W', LogLevel.Warning)]
    [InlineData('E', LogLevel.Error)]
    [InlineData('F', LogLevel.Critical)]
    public void MapLevel_ConvertsLogcatCharToLogLevel(char logcatChar, LogLevel expected)
        => Assert.Equal(expected, LogcatParser.MapLevel(logcatChar));

    private static string LineOn(string monthDay, string time)
        => $"{monthDay} {time}  1234  5678 I MyTag  : hallo";

    /// <summary>
    /// Logcat traegt kein Jahr. Ein Datum, das vor dem Referenzzeitpunkt liegt, gehoert in
    /// dessen Jahr — der Referenzdump beginnt am 01-07 und endet am 08-10 desselben Jahres.
    /// </summary>
    [Fact]
    public void DateBeforeReferenceKeepsTheReferenceYear()
    {
        var parser = new LogcatParser(new DateTime(2026, 8, 10, 19, 50, 0));
        var entry  = parser.Parse(new[] { LineOn("01-07", "01:36:17.822") }, "logcat.log").Single();

        Assert.Equal(2026, entry.Timestamp!.Value.Year);
        Assert.Equal(1,    entry.Timestamp!.Value.Month);
        Assert.Equal(7,    entry.Timestamp!.Value.Day);
    }

    /// <summary>
    /// Regression: Bis zum 10.08.2026 nahm der Parser stumpf DateTime.Now.Year. Ein Dump vom
    /// Dezember, im Januar geoeffnet, lag damit elf Monate in der Zukunft.
    /// </summary>
    [Fact]
    public void DateAfterReferenceFallsBackToThePreviousYear()
    {
        var parser = new LogcatParser(new DateTime(2026, 1, 15, 10, 0, 0));
        var entry  = parser.Parse(new[] { LineOn("12-24", "23:59:59.000") }, "logcat.log").Single();

        Assert.Equal(2025, entry.Timestamp!.Value.Year);
        Assert.Equal(12,   entry.Timestamp!.Value.Month);
    }

    /// <summary>
    /// Der 29.02. existiert nur im Schaltjahr. Faellt der Referenzzeitpunkt in ein
    /// Nicht-Schaltjahr, kommt nur das Vorjahr in Frage — sonst wuerde DateTime werfen.
    /// </summary>
    [Fact]
    public void LeapDayFallsBackToTheLeapYear()
    {
        var parser = new LogcatParser(new DateTime(2025, 6, 1, 0, 0, 0));
        var entry  = parser.Parse(new[] { LineOn("02-29", "12:00:00.000") }, "logcat.log").Single();

        Assert.Equal(2024, entry.Timestamp!.Value.Year);
        Assert.Equal(29,   entry.Timestamp!.Value.Day);
    }

    /// <summary>
    /// Regression: `File.GetLastWriteTime` wirft für eine fehlende Datei nicht, sondern gibt
    /// 1601-01-01 zurück. Würde der Sentinel als Referenzzeitpunkt durchgereicht, bekäme jeder
    /// Eintrag ein Jahr um 1600 — still falsch statt sichtbar falsch.
    /// </summary>
    [Fact]
    public void ForFileFallsBackToItselfWhenTheFileIsMissing()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"gibtesnicht-{Guid.NewGuid():N}.log");
        var    parser  = new LogcatParser(new DateTime(2026, 8, 10, 19, 50, 0));

        var result = parser.ForFile(missing);

        Assert.Same(parser, result);
    }

    [Fact]
    public void ForFileTakesTheReferenceTimeFromTheFilesLastWriteTime()
    {
        string path = Path.Combine(Path.GetTempPath(), $"logcat-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, LineOn("12-24", "23:59:59.000"));
        File.SetLastWriteTime(path, new DateTime(2026, 1, 15, 10, 0, 0));
        try
        {
            var parser = (LogcatParser)new LogcatParser().ForFile(path);
            var entry  = parser.Parse(File.ReadAllLines(path), path).Single();

            Assert.Equal(2025, entry.Timestamp!.Value.Year);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// Regression: Der Referenzzeitpunkt ist die Aenderungszeit der Datei (Uhr des PCs), die
    /// Zeitstempel stammen von der RTC des Telefons. samples/real-S20fe-logcat.log endet
    /// 811 ms nach seiner eigenen mtime; ohne Kulanzspanne rutschten dessen letzte zehn Zeilen
    /// ins Vorjahr und sortierten sich zwoelf Monate vor den Rest.
    /// </summary>
    [Fact]
    public void SmallClockSkewDoesNotPushEntriesIntoThePreviousYear()
    {
        var parser = new LogcatParser(new DateTime(2026, 8, 10, 19, 50, 16, 785));
        var entry  = parser.Parse(new[] { LineOn("08-10", "19:50:17.596") }, "logcat.log").Single();

        Assert.Equal(2026, entry.Timestamp!.Value.Year);
    }
}
