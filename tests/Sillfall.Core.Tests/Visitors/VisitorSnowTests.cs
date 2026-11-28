using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Surfaces;
using Sillfall.Core.Visitors;

namespace Sillfall.Core.Tests.Visitors;

public class VisitorSnowTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(400, 300, 1000, 500));

    [Fact]
    public void Follow_SinksIntoThePile()
    {
        (SimulationEngine engine, SnowEffect snow, _, VisitorSystem visitors) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 20f);
        visitors.SpawnAt(VisitorKind.Pip, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 700);
        Run(engine, 0.3);
        visitors[0].Feet.Y.Should().BeLessThan(300f, "Pip sinks into the pile");
        visitors[0].Feet.Y.Should().BeGreaterThan(300f - 20f);
    }

    [Fact]
    public void Footprints_ConserveVolume()
    {
        (SimulationEngine engine, SnowEffect snow, _, VisitorSystem visitors) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 16f);
        float added = snow.Ledger.AddedVolume;
        visitors.SpawnAt(VisitorKind.Drift, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 500);
        Run(engine, 8);
        Accounted(snow).Should().BeApproximately(added, added * 0.005f);
    }

    [Fact]
    public void Frostl_Steal_MovesSnowIntoTheSack()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies, VisitorSystem visitors) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 18f);
        float added = snow.Ledger.AddedVolume;
        visitors.SpawnAt(VisitorKind.Frostl, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 700, VisitorTask.Steal);
        Run(engine, 4);
        visitors[0].SackFill.Should().BePositive();
        snow.Ledger.SackVolume.Should().BePositive();
        Accounted(snow).Should().BeApproximately(added, added * 0.005f);
        _ = bodies;
    }

    [Fact]
    public void Frostl_Leave_BooksCarriedAway()
    {
        (SimulationEngine engine, SnowEffect snow, _, VisitorSystem visitors) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 18f);
        float added = snow.Ledger.AddedVolume;
        visitors.SpawnAt(VisitorKind.Frostl, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 700, VisitorTask.Steal);
        Run(engine, VisitorSystem.MaxVisitSeconds + VisitorSystem.LeaveSeconds + 2);
        visitors.Count.Should().Be(0);
        snow.Ledger.CarriedAwayVolume.Should().BePositive();
        Accounted(snow).Should().BeApproximately(added, added * 0.005f);
    }

    [Fact]
    public void Tuck_ReturnThrow_IsRateLimited()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies, VisitorSystem visitors) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 16f);
        visitors.SpawnAt(VisitorKind.Tuck, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 700);
        Run(engine, 1);
        int id = visitors[0].Id;
        visitors.HitByBall(id, new Vector2(80, -40), engine.Context);
        int balls = bodies.BallCount;
        Run(engine, 0.7);
        bodies.BallCount.Should().BeGreaterThanOrEqualTo(balls);
        int after = bodies.BallCount;
        visitors.HitByBall(id, new Vector2(80, -40), engine.Context);
        Run(engine, 0.5);
        bodies.BallCount.Should().Be(after, "one return throw per 3 s");
    }

    private static float Accounted(SnowEffect snow) =>
        snow.LyingVolume + snow.FallingVolume + snow.PowderVolume + snow.BrushVolumeDebt + snow.Ledger.AirAndBooks;

    private static (SimulationEngine Engine, SnowEffect Snow, SnowBodySystem Bodies, VisitorSystem Visitors) Create()
    {
        var engine = new SimulationEngine(5);
        var snow = new SnowEffect(5) { Settings = new EffectSettings { Intensity = 0f } };
        var bodies = new SnowBodySystem(5) { SnowWorld = snow };
        var visitors = new VisitorSystem(5) { SnowWorld = snow, Bodies = bodies };
        bodies.Visitors = visitors;
        engine.Add(snow);
        engine.Add(bodies);
        engine.Add(visitors);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, snow, bodies, visitors);
    }

    private static void Run(SimulationEngine engine, double seconds)
    {
        int frames = Math.Max(1, (int)Math.Round(seconds / FrameTime));
        for (int i = 0; i < frames; i++)
        {
            engine.Advance(FrameTime);
        }
    }
}
