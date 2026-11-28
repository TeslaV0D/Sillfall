using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Tests.SnowPlay;

public class StackPhysicsTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(400, 400, 1000, 400));

    [Fact]
    public void Snap_PlacesTheUpperBallOnTheLower()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 14f);
        var key = new SurfaceKey(s_window.Id, SurfaceEdge.Top);
        int lower = bodies.SpawnBallOnPile(key, 500, 16f, user: true, engine.Context);
        int upper = bodies.SpawnBall(new Vector2(bodies.BallAt(bodies.IndexOfBall(lower)).Position.X, 200), Vector2.Zero, 10f, s_window.Id, user: true);
        for (int i = 0; i < 120; i++)
        {
            engine.Advance(FrameTime);
        }

        int ui = bodies.IndexOfBall(upper);
        int li = bodies.IndexOfBall(lower);
        if (ui >= 0 && li >= 0)
        {
            MathF.Abs(bodies.BallAt(ui).Position.X - bodies.BallAt(li).Position.X).Should().BeLessThan(8f);
        }
        else
        {
            bodies.SculptureCount.Should().BePositive("a 2-stack may already be a mini snowman");
        }
    }

    [Fact]
    public void UnstableRatio_RollsOff()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 14f);
        var key = new SurfaceKey(s_window.Id, SurfaceEdge.Top);
        int lower = bodies.SpawnBallOnPile(key, 500, 8f, user: true, engine.Context);
        float x = bodies.BallAt(bodies.IndexOfBall(lower)).Position.X;
        bodies.SpawnBall(new Vector2(x + 2f, 180), new Vector2(0, 80), 14f, s_window.Id, user: true);
        for (int i = 0; i < 90; i++)
        {
            engine.Advance(FrameTime);
        }

        bool stacked = false;
        for (int i = 0; i < bodies.SculptureCount; i++)
        {
            stacked |= bodies.SculptureAt(i).Kind is SculptureKind.Snowman or SculptureKind.MiniSnowman;
        }

        stacked.Should().BeFalse("a larger upper ball must not become a snowman");
    }

    [Fact]
    public void Shake_BreaksBodiesOnThatWindow()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 16f);
        bodies.SpawnBallOnPile(new SurfaceKey(s_window.Id, SurfaceEdge.Top), 500, 10f, user: true, engine.Context);
        int[] offsets = [30, -30, 30, -30];
        for (int i = 0; i < offsets.Length; i++)
        {
            engine.SetWindows(WindowSnapshot.Of(0.05 * (i + 1), s_window with { Bounds = PixelRect.FromSize(400 + offsets[i], 400, 1000, 400) }));
            engine.Advance(0.05);
        }

        (snow.FallingVolume > 0f || bodies.BallCount == 0 || !bodies.BallAt(0).OnSurface).Should().BeTrue();
    }

    [Fact]
    public void Close_TurnsBodiesIntoClumps()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 16f);
        bodies.SpawnBallOnPile(new SurfaceKey(s_window.Id, SurfaceEdge.Top), 500, 12f, user: true, engine.Context);
        engine.SetWindows(WindowSnapshot.Of(0.2));
        engine.Advance(FrameTime);
        bodies.BallCount.Should().Be(0);
        snow.FallingVolume.Should().BePositive();
    }

    private static (SimulationEngine Engine, SnowEffect Snow, SnowBodySystem Bodies) Create()
    {
        var engine = new SimulationEngine(seed: 6);
        var snow = new SnowEffect(6) { Settings = new EffectSettings { Intensity = 0f } };
        var bodies = new SnowBodySystem(6) { SnowWorld = snow };
        engine.Add(snow);
        engine.Add(bodies);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, snow, bodies);
    }
}
