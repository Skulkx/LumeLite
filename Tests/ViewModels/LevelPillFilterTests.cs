using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// Die sieben Toolbar-Pills sind der einzige Weg, wie ein Level aus der Ansicht verschwindet.
/// BuildSpec ist genau dafür public (MainViewModel.cs:898-902).
/// </summary>
public class LevelPillFilterTests
{
    [Fact]
    public void AllPillsOnByDefaultShowsEveryLevel()
    {
        using var bed = TestBed.Create();
        Assert.Equal(FilterSpec.AllLevels, bed.Vm.BuildSpec().LevelMask);
    }

    [Fact]
    public void TurningOffCriticalClearsOnlyThatBit()
    {
        using var bed = TestBed.Create();
        bed.Vm.ShowCritical = false;

        uint mask = bed.Vm.BuildSpec().LevelMask;

        Assert.Equal(0u, mask & (1u << (int)LogLevel.Critical));
        Assert.NotEqual(0u, mask & (1u << (int)LogLevel.Error));
    }

    /// <summary>
    /// Regression: Trace hing früher an der Debug-Checkbox. Bei Logcat sind das 9.516 von
    /// 221.953 Zeilen im Referenzdump, die man getrennt ausblenden können muss.
    /// </summary>
    [Fact]
    public void TurningOffTraceLeavesDebugVisible()
    {
        using var bed = TestBed.Create();
        bed.Vm.ShowTrace = false;

        uint mask = bed.Vm.BuildSpec().LevelMask;

        Assert.Equal(0u, mask & (1u << (int)LogLevel.Trace));
        Assert.NotEqual(0u, mask & (1u << (int)LogLevel.Debug));
    }

    /// <summary>
    /// Regression: Unknown hing früher an Info. Dort landen bei Logcat die Puffer-Trenner
    /// ("--------- beginning of main") und alles, was kein Format erkannt hat.
    /// </summary>
    [Fact]
    public void TurningOffUnknownLeavesInfoVisible()
    {
        using var bed = TestBed.Create();
        bed.Vm.ShowUnknown = false;

        uint mask = bed.Vm.BuildSpec().LevelMask;

        Assert.Equal(0u, mask & (1u << (int)LogLevel.Unknown));
        Assert.NotEqual(0u, mask & (1u << (int)LogLevel.Info));
    }
}
