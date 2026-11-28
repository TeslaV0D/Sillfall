using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Geometry;
using Sillfall.Core.Rendering;

namespace Sillfall.Core.Tests.Effects;

public class SimulationEngineTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(400, 300, 1000, 500));

    [Fact]
    public void Drops_LandOnTheTopEdgeOfAWindow()
    {
        (SimulationEngine engine, TestDropsEffect drops) = Create();

        Run(engine, seconds: 3);

        drops.RestingCount.Should().BePositive();
        RestingOnWindow(engine).Should().NotBeEmpty();
        RestingOnWindow(engine).Should().OnlyContain(sprite => sprite.Center.Y == 297f, "a resting drop sits right on the edge row 300");
    }

    [Fact]
    public void Drops_NeverRestInsideAWindow()
    {
        (SimulationEngine engine, _) = Create();

        Run(engine, seconds: 5);

        // The lowest pixel row a drop covers is center + radius - 1 (the bottom edge itself is exclusive).
        engine.Frame.Sprites.ToArray()
            .Where(sprite => s_window.Bounds.Contains((int)sprite.Center.X, (int)MathF.Floor(sprite.Center.Y + 3f - 0.5f)))
            .Should().BeEmpty();
    }

    [Fact]
    public void RestingDrops_MoveWithTheirWindow()
    {
        (SimulationEngine engine, TestDropsEffect drops) = Create();
        Run(engine, seconds: 2);
        float[] before = [.. RestingOnWindow(engine).Select(sprite => sprite.Center.X)];
        drops.Intensity = 0f;

        var moved = s_window with { Bounds = PixelRect.FromSize(450, 320, 1000, 500) };
        engine.SetWindows(WindowSnapshot.Of(2.1, moved));
        engine.Advance(0);

        Sprite[] after = [.. engine.Frame.Sprites.ToArray().Where(sprite => sprite.Center.Y == 317f)];
        after.Length.Should().BeGreaterThanOrEqualTo(before.Length);
        after.Select(sprite => sprite.Center.X).Should().Contain(before.Select(x => x + 50f));
    }

    [Fact]
    public void Shaking_ReleasesTheRestingDrops()
    {
        (SimulationEngine engine, TestDropsEffect drops) = Create();
        Run(engine, seconds: 2);
        drops.Intensity = 0f;
        int restingBefore = drops.RestingCount;
        restingBefore.Should().BePositive();

        // Fast back and forth: three reversals well within 600 ms.
        int[] offsets = [60, -60, 60, -60];
        for (int i = 0; i < offsets.Length; i++)
        {
            var shaken = s_window with { Bounds = PixelRect.FromSize(400 + offsets[i], 300, 1000, 500) };
            engine.SetWindows(WindowSnapshot.Of(2.0 + (0.05 * (i + 1)), shaken));
        }

        engine.Advance(FrameTime);
        drops.RestingCount.Should().BeLessThan(restingBefore);
    }

    [Fact]
    public void ClosingTheWindow_DropsFallToTheFloor()
    {
        (SimulationEngine engine, TestDropsEffect drops) = Create();
        Run(engine, seconds: 2);
        drops.Intensity = 0f;

        engine.SetWindows(WindowSnapshot.Of(2.1));
        Run(engine, seconds: 1.2);

        engine.Frame.Sprites.ToArray().Should().Contain(sprite => sprite.Center.Y == 1029f, "the drops end up on the floor at row 1032");
    }

    [Fact]
    public void Engine_WithIntensityZero_BecomesIdleOnceAllDropsAreGone()
    {
        (SimulationEngine engine, TestDropsEffect drops) = Create();
        Run(engine, seconds: 1);
        engine.IsActive.Should().BeTrue();

        drops.Intensity = 0f;
        Run(engine, seconds: 6);

        drops.Count.Should().Be(0);
        engine.IsActive.Should().BeFalse();
    }

    [Fact]
    public void Engine_WithoutEffects_IsIdle()
    {
        new SimulationEngine().IsActive.Should().BeFalse();
    }

    [Fact]
    public void Simulation_IsDeterministicForTheSameSeed()
    {
        (SimulationEngine first, _) = Create(seed: 5);
        (SimulationEngine second, _) = Create(seed: 5);

        Run(first, seconds: 2);
        Run(second, seconds: 2);

        first.Frame.Sprites.ToArray().Should().Equal(second.Frame.Sprites.ToArray());
    }

    [Fact]
    public void Simulation_DoesNotDependOnTheFrameRate()
    {
        (SimulationEngine at60, _) = Create(seed: 5);
        (SimulationEngine at30, _) = Create(seed: 5);

        Run(at60, seconds: 2, frameTime: 1.0 / 60);
        Run(at30, seconds: 2, frameTime: 1.0 / 30);

        at30.Frame.Sprites.ToArray().Should().Equal(at60.Frame.Sprites.ToArray());
    }

    [Fact]
    public void Wind_DriftsTheDrops()
    {
        (SimulationEngine calm, _) = Create(seed: 3);
        (SimulationEngine windy, _) = Create(seed: 3);
        windy.Context.Wind.Base = new Vector2(300, 0);
        calm.SetWindows(WindowSnapshot.Of(0));
        windy.SetWindows(WindowSnapshot.Of(0));

        Run(calm, seconds: 0.8);
        Run(windy, seconds: 0.8);

        windy.Frame.Sprites.ToArray().Average(sprite => sprite.Center.X)
            .Should().BeGreaterThan(calm.Frame.Sprites.ToArray().Average(sprite => sprite.Center.X) + 50);
    }

    [Fact]
    public void FrameLoop_DoesNotAllocateOnceWarm()
    {
        (SimulationEngine engine, TestDropsEffect drops) = Create();
        drops.Intensity = 1f;
        WindowSnapshot windows = WindowSnapshot.Of(0, s_window);

        // The warm-up runs exactly the measured loop body: first uses (JIT, lazily created
        // equality comparers, buffer growth) must happen before the measurement, whatever ran before.
        void Frame(int frame)
        {
            engine.SetWindows(windows);
            engine.SetCursor(new Vector2(frame, frame), Vector2.Zero);
            engine.Advance(FrameTime);
        }

        for (int frame = 0; frame < 300; frame++)
        {
            Frame(frame);
        }

        Allocations.Measure(() =>
        {
            for (int frame = 0; frame < 600; frame++)
            {
                Frame(frame);
            }
        }).Should().Be(0);
        engine.Frame.SpriteCount.Should().BePositive();
    }

    [Fact]
    public void SetCursor_Stationary_PredictedEqualsCursor()
    {
        var engine = new SimulationEngine();
        engine.SetMonitors([s_monitor]);
        var position = new Vector2(400, 300);
        engine.SetCursor(position, Vector2.Zero);

        engine.Context.Cursor.Should().Be(position);
        engine.Context.CursorPredicted.Should().Be(position);
        engine.Context.CursorPrevious.Should().Be(position);
        engine.Context.CursorScale.Should().Be(1f);
    }

    [Fact]
    public void SetCursor_Moving_PredictedLeadsByLatencyTimesVelocity()
    {
        var engine = new SimulationEngine();
        engine.SetMonitors([s_monitor]);
        engine.SetCursor(new Vector2(100, 200), Vector2.Zero);
        var velocity = new Vector2(400, 0);
        engine.SetCursor(new Vector2(100, 200), velocity);

        engine.Context.CursorPredicted.X.Should().BeApproximately(100f + (400f * SimulationEngine.CursorLatency), 1e-3f);
        engine.Context.CursorPredicted.Y.Should().Be(200f);
        engine.Context.CursorPrevious.Should().Be(new Vector2(100, 200));
    }

    [Fact]
    public void SetCursor_FastMove_PredictionIsCapped()
    {
        var engine = new SimulationEngine();
        engine.SetMonitors([s_monitor]);
        engine.SetCursor(Vector2.Zero, Vector2.Zero);
        engine.SetCursor(Vector2.Zero, new Vector2(20_000, 0));

        float lead = engine.Context.CursorPredicted.X - engine.Context.Cursor.X;
        lead.Should().BeApproximately(SimulationEngine.MaxCursorPrediction, 1e-3f);
    }

    [Fact]
    public void SetCursor_OnSecondMonitor_UsesThatMonitorsScale()
    {
        var primary = new MonitorInfo(
            @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);
        var secondary = new MonitorInfo(
            @"\\.\DISPLAY2", PixelRect.FromSize(1920, 0, 1920, 1080), PixelRect.FromSize(1920, 0, 1920, 1032), MonitorInfo.DefaultDpi * 2, IsPrimary: false);
        var engine = new SimulationEngine();
        engine.SetMonitors([primary, secondary]);
        engine.SetCursor(new Vector2(2000, 100), new Vector2(100, 0));

        engine.Context.PixelScale.Should().Be(1f);
        engine.Context.CursorScale.Should().Be(2f);
    }

    [Fact]
    public void SetCursor_OutsideAllMonitors_FallsBackToPixelScale()
    {
        var engine = new SimulationEngine();
        engine.SetMonitors([s_monitor]);
        engine.SetCursor(new Vector2(-5000, -5000), new Vector2(50, 0));

        engine.Context.CursorScale.Should().Be(engine.Context.PixelScale);
    }

    private static (SimulationEngine Engine, TestDropsEffect Drops) Create(ulong seed = 1)
    {
        var engine = new SimulationEngine((uint)seed);
        var drops = new TestDropsEffect(seed: seed) { Intensity = 1f };
        engine.Add(drops);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, drops);
    }

    private static void Run(SimulationEngine engine, double seconds, double frameTime = FrameTime)
    {
        int frames = (int)Math.Round(seconds / frameTime);
        for (int i = 0; i < frames; i++)
        {
            engine.Advance(frameTime);
        }
    }

    private static List<Sprite> RestingOnWindow(SimulationEngine engine) =>
        [.. engine.Frame.Sprites.ToArray().Where(sprite =>
            sprite.Center.X >= s_window.Bounds.Left && sprite.Center.X < s_window.Bounds.Right && Math.Abs(sprite.Center.Y - 297f) < 0.01f)];
}
