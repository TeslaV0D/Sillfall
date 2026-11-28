using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Surfaces;
using Sillfall.Core.Visitors;

namespace Sillfall.Core.Tests.SnowPlay;

public class SnowBodyAllocationsTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(400, 300, 1000, 500));

    [Fact]
    public void FrameLoop_WithBallsSculpturesAndGuests_DoesNotAllocateOnceWarm()
    {
        var engine = new SimulationEngine(9);
        var snow = new SnowEffect(9) { Settings = new EffectSettings { Intensity = 0.2f } };
        var bodies = new SnowBodySystem(9) { SnowWorld = snow };
        var visitors = new VisitorSystem(9) { SnowWorld = snow, Bodies = bodies };
        bodies.Visitors = visitors;
        engine.Add(snow);
        engine.Add(bodies);
        engine.Add(visitors);
        engine.SetMonitors([s_monitor]);
        WindowSnapshot windows = WindowSnapshot.Of(0, s_window);
        engine.SetWindows(windows);
        snow.Frozen = true;
        snow.Fill(engine.Context, 20f);
        bodies.BuildSnowmanOnLargestPile(engine.Context, out _);
        for (int i = 0; i < 8; i++)
        {
            bodies.SpawnBallOnPile(new SurfaceKey(s_window.Id, SurfaceEdge.Top), 200 + (i * 80), 8f, user: true, engine.Context);
        }

        visitors.SpawnAt(VisitorKind.Frostl, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 500, VisitorTask.Steal);
        visitors.SpawnAt(VisitorKind.Brockel, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 800, VisitorTask.BuildIgloo);
        visitors.SpawnAt(VisitorKind.Tuck, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 650, VisitorTask.BuildSnowman);

        void Frame()
        {
            engine.SetWindows(windows);
            engine.Advance(FrameTime);
        }

        for (int i = 0; i < 600; i++)
        {
            Frame();
        }

        Allocations.Measure(() =>
        {
            for (int i = 0; i < 180; i++)
            {
                Frame();
            }
        }).Should().Be(0);
    }
}
