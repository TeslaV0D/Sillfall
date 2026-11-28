using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Geometry;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Tests.Surfaces;

public class MonitorCoverageTests
{
    private static readonly PixelRect s_workArea = PixelRect.FromSize(0, 0, 2560, 1392);

    private static bool Covered(params TrackedWindow[] windows) => new MonitorCoverage().IsCovered(s_workArea, windows, 1f);

    [Fact]
    public void IsCovered_NoWindows_IsFalse()
    {
        Covered().Should().BeFalse();
    }

    [Fact]
    public void IsCovered_MaximizedWindow_IsTrue()
    {
        Covered(new TrackedWindow(1, s_workArea, WindowTraits.Maximized)).Should().BeTrue();
    }

    [Fact]
    public void IsCovered_FullScreenWindowLargerThanTheWorkArea_IsTrue()
    {
        Covered(new TrackedWindow(1, new PixelRect(-1, -1, 2561, 1441))).Should().BeTrue();
    }

    [Fact]
    public void IsCovered_OrdinaryWindow_IsFalse()
    {
        Covered(new TrackedWindow(1, PixelRect.FromSize(300, 200, 1000, 700))).Should().BeFalse();
    }

    [Fact]
    public void IsCovered_TwoWindowsSnappedSideBySide_IsTrue()
    {
        Covered(
            new TrackedWindow(1, new PixelRect(0, 0, 1280, 1392)),
            new TrackedWindow(2, new PixelRect(1280, 0, 2560, 1392))).Should().BeTrue();
    }

    [Fact]
    public void IsCovered_FourWindowsInAGrid_InAnyZOrder_IsTrue()
    {
        Covered(
            new TrackedWindow(4, new PixelRect(1280, 696, 2560, 1392)),
            new TrackedWindow(1, new PixelRect(0, 0, 1280, 696)),
            new TrackedWindow(3, new PixelRect(0, 696, 1280, 1392)),
            new TrackedWindow(2, new PixelRect(1280, 0, 2560, 696))).Should().BeTrue();
    }

    [Fact]
    public void IsCovered_SnappedWindowsWithSliversBetweenThem_IsTrue()
    {
        // DWM frames: a pixel between the windows and along the edges.
        Covered(
            new TrackedWindow(1, new PixelRect(1, 1, 1279, 1391)),
            new TrackedWindow(2, new PixelRect(1281, 0, 2559, 1392))).Should().BeTrue();
    }

    [Fact]
    public void IsCovered_OverlappingWindowsThatFillTheScreen_IsTrue()
    {
        Covered(
            new TrackedWindow(1, new PixelRect(0, 0, 1800, 1392)),
            new TrackedWindow(2, new PixelRect(900, 0, 2560, 900)),
            new TrackedWindow(3, new PixelRect(1500, 800, 2560, 1392))).Should().BeTrue();
    }

    [Fact]
    public void IsCovered_AGapWideEnoughToSee_IsFalse()
    {
        Covered(
            new TrackedWindow(1, new PixelRect(0, 0, 1270, 1392)),
            new TrackedWindow(2, new PixelRect(1280, 0, 2560, 1392))).Should().BeFalse();
    }

    [Fact]
    public void IsCovered_AHoleInTheMiddle_IsFalse()
    {
        // Four windows around an uncovered square in the centre.
        Covered(
            new TrackedWindow(1, new PixelRect(0, 0, 2560, 600)),
            new TrackedWindow(2, new PixelRect(0, 800, 2560, 1392)),
            new TrackedWindow(3, new PixelRect(0, 0, 1200, 1392)),
            new TrackedWindow(4, new PixelRect(1400, 0, 2560, 1392))).Should().BeFalse();
    }

    [Fact]
    public void IsCovered_StripLeftAtTheTop_IsFalse()
    {
        Covered(new TrackedWindow(1, new PixelRect(0, 40, 2560, 1392))).Should().BeFalse();
    }

    [Fact]
    public void IsCovered_SliverToleranceScalesWithTheMonitor()
    {
        var windows = new[]
        {
            new TrackedWindow(1, new PixelRect(0, 0, 1278, 1392)),
            new TrackedWindow(2, new PixelRect(1281, 0, 2560, 1392)),
        };

        new MonitorCoverage().IsCovered(s_workArea, windows, 1f).Should().BeFalse();
        new MonitorCoverage().IsCovered(s_workArea, windows, 2f).Should().BeTrue();
    }

    [Fact]
    public void IsCovered_ManyWindows_GrowsItsBuffers()
    {
        var windows = new TrackedWindow[64];
        for (int i = 0; i < windows.Length; i++)
        {
            windows[i] = new TrackedWindow(i + 1, new PixelRect(i * 40, 0, (i + 1) * 40, 1392));
        }

        Covered(windows).Should().BeTrue();
    }

    [Fact]
    public void Engine_MaximizedWindow_CoversOnlyItsMonitor()
    {
        var left = new MonitorInfo(@"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 2560, 1440), PixelRect.FromSize(0, 0, 2560, 1392), MonitorInfo.DefaultDpi, IsPrimary: true);
        var right = new MonitorInfo(@"\\.\DISPLAY2", PixelRect.FromSize(2560, -480, 1080, 1920), PixelRect.FromSize(2560, -480, 1080, 1872), MonitorInfo.DefaultDpi, IsPrimary: false);
        var engine = new SimulationEngine();
        engine.SetMonitors([left, right]);

        engine.SetWindows(WindowSnapshot.Of(0, new TrackedWindow(1, left.WorkArea, WindowTraits.Maximized)));

        engine.Context.IsMonitorCovered(0).Should().BeTrue();
        engine.Context.IsMonitorCovered(1).Should().BeFalse();
        engine.Context.CoveredMonitorCount.Should().Be(1);
        engine.Context.IsCoveredAt(100, 100).Should().BeTrue();
        engine.Context.IsCoveredAt(3000, -100).Should().BeFalse();
    }

    [Fact]
    public void Engine_RestoringTheWindow_UncoversTheMonitor()
    {
        var monitor = new MonitorInfo(@"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);
        var engine = new SimulationEngine();
        engine.SetMonitors([monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, new TrackedWindow(1, monitor.WorkArea, WindowTraits.Maximized)));

        engine.SetWindows(WindowSnapshot.Of(1, new TrackedWindow(1, PixelRect.FromSize(200, 150, 900, 600))));

        engine.Context.IsMonitorCovered(0).Should().BeFalse();
        engine.Context.CoveredMonitorCount.Should().Be(0);
    }

    [Fact]
    public void Engine_FullScreenMonitorFromTheShell_IsCoveredWithoutATrackedWindow()
    {
        var left = new MonitorInfo(@"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);
        var right = new MonitorInfo(@"\\.\DISPLAY2", PixelRect.FromSize(1920, 0, 1920, 1080), PixelRect.FromSize(1920, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: false);
        var engine = new SimulationEngine();
        engine.SetMonitors([left, right]);
        engine.SetWindows(WindowSnapshot.Of(0));

        engine.SetFullScreenMonitor(right.Bounds).Should().BeTrue();
        engine.Context.IsMonitorCovered(1).Should().BeTrue();
        engine.Context.IsMonitorCovered(0).Should().BeFalse();

        engine.SetFullScreenMonitor(default).Should().BeTrue();
        engine.Context.IsMonitorCovered(1).Should().BeFalse();
    }

    [Fact]
    public void Engine_Coverage_DoesNotAllocateOnceWarm()
    {
        var monitor = new MonitorInfo(@"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);
        var coverage = new MonitorCoverage();
        var windows = new[]
        {
            new TrackedWindow(1, new PixelRect(0, 0, 960, 1032)),
            new TrackedWindow(2, new PixelRect(960, 0, 1920, 500)),
            new TrackedWindow(3, new PixelRect(960, 520, 1920, 1032)),
        };
        coverage.IsCovered(monitor.WorkArea, windows, 1f);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            coverage.IsCovered(monitor.WorkArea, windows, 1f);
        }

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0);
    }
}
