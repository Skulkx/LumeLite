using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class AndroidResourceHealthAnalyzerTests
{
    private static List<AnalysisResult> Run(string body)
        => AnalyzerHarness.RunLogcat(new AndroidResourceHealthAnalyzer(), body);

    [Fact]
    public void ReportsOutOfMemory()
        => Assert.Contains(Run("01-01 10:00:00.000 5000 5000 E App: java.lang.OutOfMemoryError: Failed to allocate\n"),
                           x => x.Title.StartsWith("Low Memory"));

    [Fact]
    public void ReportsFilesystemErrors()
    {
        var r = Run("01-01 10:00:00.000  500  500 E kernel: EXT4-fs error (device sda12): ext4_find_entry\n");
        var f = Assert.Single(r, x => x.Title.StartsWith("Storage Media Alert"));
        Assert.Equal(LogLevel.Critical, f.Severity);
    }

    /// <summary>
    /// Spec 6.6 verlangt Indikatoren statt Diagnosen: „Speichermedium pruefen" statt
    /// „Speicher defekt". Am Referenzgeraet ist dieser Zweig gar nicht ausloesbar, also ist der
    /// Wortlaut das Einzige, was hier ueberhaupt pruefbar ist.
    /// </summary>
    [Fact]
    public void FilesystemFindingIsWordedAsAnIndicatorNotADiagnosis()
    {
        var f = Assert.Single(Run("01-01 10:00:00.000  500  500 E kernel: I/O error on dev sda12\n"),
                              x => x.Title.StartsWith("Storage Media Alert"));

        Assert.Contains("check", f.SuggestedFix!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("defective", f.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReportsGpuFaults()
        => Assert.Contains(Run("01-01 10:00:00.000  300  300 E Adreno-GSL: GPU HANG detected\n"),
                           x => x.Title.StartsWith("Graphics"));

    /// <summary>
    /// Regression: Der Referenzdump enthaelt 430 Zeilen mit Tag "Adreno" — durchweg
    /// Treiber-Geschwaetz ueber Build-Konfiguration. Wer den Tag zaehlt statt der Fehlermeldung,
    /// meldet einem gesunden Geraet 430 Grafikprobleme.
    /// </summary>
    [Fact]
    public void AdrenoDriverChatterIsNotAGpuFault()
    {
        var r = Run(
            "01-01 10:00:00.000  300  300 I Adreno: QUALCOMM build: 8bf1a2b6b8, I8bf1a2b6b8\n" +
            "01-01 10:00:01.000  300  300 I Adreno: Build Config: S P 10.0.7 AArch64\n");

        Assert.DoesNotContain(r, x => x.Title.StartsWith("Grafik"));
    }

    [Fact]
    public void HealthyDeviceProducesNoFindings()
        => Assert.Empty(Run("01-01 10:00:00.000  100  100 I Tag: alles im gruenen Bereich\n"));

    [Fact]
    public void IgnoresNonAndroidSources()
        => Assert.Empty(AnalyzerHarness.Run(new AndroidResourceHealthAnalyzer(),
               "2026-01-01 10:00:00 ERROR EXT4-fs error (device sda12)\n"));
}
