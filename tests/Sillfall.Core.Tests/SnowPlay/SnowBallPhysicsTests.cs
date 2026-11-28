using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Tests.SnowPlay;

public class SnowBallPhysicsTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(200, 400, 1400, 400));

    [Fact]
    public void Rolling_GrowsRadiusMonotonicallyAndConservesMass()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 20f);
        float added = snow.Ledger.AddedVolume;
        var key = new SurfaceKey(s_window.Id, SurfaceEdge.Top);
        int id = bodies.SpawnBallOnPile(key, 200, 8f, user: true, engine.Context);
        id.Should().NotBe(0);
        int index = bodies.IndexOfBall(id);
        float r0 = bodies.BallAt(index).Radius;

        for (int i = 0; i < 90; i++)
        {
            bodies.PickUpBall(id);
            bodies.DragHeld(new Vector2(200 + (i * 8f), 390), new Vector2(400, 0), rolling: true, key, 200 + (i * 8f), (float)FrameTime);
            engine.Advance(FrameTime);
        }

        bodies.ReleaseHeld(throwIt: false, Vector2.Zero);
        float r1 = bodies.BallAt(bodies.IndexOfBall(id)).Radius;
        r1.Should().BeGreaterThan(r0);
        Accounted(snow).Should().BeApproximately(added, added * 0.005f);
    }

    [Fact]
    public void Burst_AboveBreakSpeed_Bounce_Below()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 8f);
        int soft = bodies.SpawnBall(new Vector2(900, 100), new Vector2(0, 200), 10f, s_window.Id, user: false);
        for (int i = 0; i < 180; i++)
        {
            engine.Advance(FrameTime);
        }

        bodies.BallCount.Should().BePositive("a slow drop bounces and rolls");
        bodies.Crumble(soft);
        int before = bodies.BallCount;
        bodies.SpawnBall(new Vector2(700, 50), new Vector2(0, 4000), 8f, s_window.Id, user: false);
        for (int i = 0; i < 90; i++)
        {
            engine.Advance(FrameTime);
        }

        bodies.BallCount.Should().BeLessThanOrEqualTo(before, "a fast impact bursts");
        snow.FallingVolume.Should().BeGreaterThanOrEqualTo(0f);
    }

    [Fact]
    public void Wind_MovesSmallBalls_NotBigOnes()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 16f);
        engine.Context.Wind.Base = new Vector2(220, 0);
        var key = new SurfaceKey(s_window.Id, SurfaceEdge.Top);
        int small = bodies.SpawnBallOnPile(key, 400, 6f, user: false, engine.Context);
        int big = bodies.SpawnBallOnPile(key, 800, 30f, user: false, engine.Context);
        float smallX = bodies.BallAt(bodies.IndexOfBall(small)).Position.X;
        float bigX = bodies.BallAt(bodies.IndexOfBall(big)).Position.X;
        for (int i = 0; i < 180; i++)
        {
            engine.Advance(FrameTime);
        }

        float smallMoved = MathF.Abs(bodies.BallAt(bodies.IndexOfBall(small)).Position.X - smallX);
        float bigMoved = MathF.Abs(bodies.BallAt(bodies.IndexOfBall(big)).Position.X - bigX);
        smallMoved.Should().BeGreaterThan(bigMoved);
    }

    [Fact]
    public void ThrownBall_LandsNearTheBallisticArc()
    {
        (SimulationEngine engine, _, SnowBodySystem bodies) = Create();
        float g = SnowPlayConstants.RigidGravity;
        float drag = SnowPlayConstants.BallAirDrag;
        var start = new Vector2(600, 80);
        var velocity = new Vector2(120, 40);
        float t = 0.45f;
        float expectedX = start.X + (velocity.X * (1f - MathF.Exp(-drag * t)) / drag);
        float expectedY = start.Y + (velocity.Y * t) + (0.5f * g * t * t);
        bodies.SpawnBall(start, velocity, 8f, 0, user: false);
        int frames = (int)Math.Round(t / FrameTime);
        for (int i = 0; i < frames; i++)
        {
            engine.Advance(FrameTime);
        }

        Vector2 pos = bodies.BallAt(0).Position;
        pos.X.Should().BeApproximately(expectedX, 2f);
        pos.Y.Should().BeApproximately(expectedY, 8f, "drag and landing trim Y a little");
    }

    private static float Accounted(SnowEffect snow) =>
        snow.LyingVolume + snow.FallingVolume + snow.PowderVolume + snow.BrushVolumeDebt + snow.Ledger.AirAndBooks;

    private static (SimulationEngine Engine, SnowEffect Snow, SnowBodySystem Bodies) Create()
    {
        var engine = new SimulationEngine(seed: 4);
        var snow = new SnowEffect(4) { Settings = new EffectSettings { Intensity = 0f } };
        var bodies = new SnowBodySystem(4) { SnowWorld = snow };
        engine.Add(snow);
        engine.Add(bodies);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, snow, bodies);
    }
}
