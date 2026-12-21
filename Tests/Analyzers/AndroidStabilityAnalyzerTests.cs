using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class AndroidStabilityAnalyzerTests
{
    private static List<AnalysisResult> Run(string body)
        => AnalyzerHarness.RunLogcat(new AndroidStabilityAnalyzer(), body);

    [Fact]
    public void DetectsAnr()
    {
        var r = Run("01-01 10:00:00.000 1341 1341 E ActivityManager: ANR in com.example.app\n");
        Assert.Contains(r, x => x.Title.StartsWith("ANR") && x.Severity == LogLevel.Critical);
    }

    /// <summary>
    /// Regression: "ANR in" steht auch in Meldungen anderer Dienste ueber vergangene ANRs.
    /// Nur ActivityManager meldet ein tatsaechliches ANR.
    /// </summary>
    [Fact]
    public void AnrTextFromAnotherTagIsNotAnAnr()
    {
        var r = Run("01-01 10:00:00.000 1341 1341 I DropBoxManager: file ANR in history\n");
        Assert.DoesNotContain(r, x => x.Title.StartsWith("ANR"));
    }

    [Fact]
    public void DetectsJavaCrash()
    {
        var r = Run("01-01 10:00:00.000 5000 5000 E AndroidRuntime: FATAL EXCEPTION: main\n");
        Assert.Contains(r, x => x.Title.StartsWith("Java Crash"));
    }

    [Fact]
    public void DetectsNativeCrash()
    {
        var r = Run("01-01 10:00:00.000  900  900 F DEBUG: signal 11 (SIGSEGV), code 1, fault addr 0x0\n");
        Assert.Contains(r, x => x.Title.StartsWith("Native Crash"));
    }

    [Fact]
    public void DetectsWatchdogKill()
    {
        var r = Run("01-01 10:00:00.000 1341 1341 W Watchdog: *** WATCHDOG KILLING SYSTEM PROCESS: main\n");
        Assert.Contains(r, x => x.Title.StartsWith("Watchdog"));
    }

    [Fact]
    public void DetectsBlockedHandler()
    {
        var r = Run("01-01 10:00:00.000 1341 1341 W Watchdog: Blocked in handler on main thread\n");
        Assert.Contains(r, x => x.Title.StartsWith("Watchdog"));
    }

    /// <summary>
    /// Regression: Der Referenzdump enthaelt 24 Zeilen mit Tag "Watchdog", 13 davon auf Level E —
    /// allesamt Samsungs periodischer Heartbeat. Wer auf den Tag filtert statt auf die Meldung,
    /// meldet einem gesunden Geraet 24 Watchdog-Ereignisse, 13 davon als Fehler.
    /// </summary>
    [Fact]
    public void SamsungWatchdogHeartbeatIsNotAWatchdogEvent()
    {
        var r = Run(
            "01-01 10:00:00.000 1341 1651 E Watchdog: !@Sync: 9 heap: 96 / 96 FD: 1055 [2026-08-10 19:48:15.465]\n" +
            "01-01 10:00:01.000 1341 1341 I Watchdog: Pausing HandlerChecker: main thread for reason: dexopt\n");

        Assert.DoesNotContain(r, x => x.Title.StartsWith("Watchdog"));
    }

    /// <summary>
    /// Regression: "PackageWatchdog" ist die Health-Check-Buchhaltung des Paketmanagers und im
    /// Referenzdump 1.093-mal vertreten. Sie hat mit dem system_server-Watchdog nichts zu tun.
    /// </summary>
    [Fact]
    public void PackageWatchdogBookkeepingIsNotAWatchdogEvent()
    {
        var r = Run("01-01 10:00:00.000 1341 1341 I PackageWatchdog: Syncing health check requests\n");
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Watchdog"));
    }

    /// <summary>
    /// Regression: "NativeTombstoneManagerService" traegt "Tombstone" im Namen und taucht im
    /// Referenzdump 25-mal auf, ohne dass ein einziger Absturz vorliegt.
    /// </summary>
    [Fact]
    public void TombstoneServiceNameIsNotACrash()
    {
        var r = Run("01-01 10:00:00.000 1341 1663 D SystemServerTiming: ssm.onUnlockedUser-0_" +
                    "com.android.server.os.NativeTombstoneManagerService\n");
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Tombstone") || x.Title.StartsWith("Native"));
    }

    [Fact]
    public void DetectsProcessDeath()
    {
        var r = Run("01-01 10:00:00.000 1341 1908 I ActivityManager: Process com.x (pid 2572) has died: psvc\n");
        var f = Assert.Single(r, x => x.Title.StartsWith("Processes Terminated"));
        Assert.Equal(LogLevel.Info, f.Severity);
    }

    [Fact]
    public void DetectsMemoryKill()
    {
        var r = Run("01-01 10:00:00.000  627  627 I lmkd: Killing 'com.example' (12345), uid 10100\n");
        Assert.Contains(r, x => x.Title.StartsWith("Low-Memory Killer"));
    }

    /// <summary>
    /// Regression: Tag "lmkd" kommt im Referenzdump 10-mal vor, ausschliesslich mit
    /// "memory pressure events were..." und "check proc pid launching app" — kein Kill.
    /// </summary>
    [Fact]
    public void LmkdBookkeepingIsNotAKill()
    {
        var r = Run("01-01 10:00:00.000  627  627 I lmkd: 0(delay), 50(swap), 34(freelimit) " +
                    "memory pressure events were fired\n");
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Low-Memory Killer"));
    }

    /// <summary>
    /// Regression: TimedProcessReaper meldet "Scheduling killing of process" — im Referenzdump
    /// haeufig — und ist kein Low-Memory-Kill.
    /// </summary>
    [Fact]
    public void ProcessReaperIsNotAMemoryKill()
    {
        var r = Run("01-01 10:00:00.000 16104 23331 W TimedProcessReaper: Scheduling killing of proc 123\n");
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Low-Memory Killer"));
    }

    [Fact]
    public void HealthyLogProducesNoFindings()
        => Assert.Empty(Run("01-01 10:00:00.000  100  100 I Tag: alles gut\n"));

    [Fact]
    public void IgnoresNonAndroidSources()
        => Assert.Empty(AnalyzerHarness.Run(new AndroidStabilityAnalyzer(),
               "2026-01-01 10:00:00 ERROR ANR in com.example.app\n"));
}
