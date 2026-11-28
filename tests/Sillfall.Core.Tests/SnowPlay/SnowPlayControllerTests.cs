using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Tests.SnowPlay;

public class SnowPlayControllerTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(400, 300, 1000, 500));

    [Fact]
    public void IdleTimeout_TurnsOffAtSixtySeconds_StaysOnAtFiftyNine()
    {
        SnowPlayController play = Controller();
        play.TryEnter(now: 10).Should().Be(SnowPlayBlockReason.None);
        play.Tick(10 + 59.9);
        play.State.Should().Be(SnowPlayState.On);
        play.Tick(10 + 60);
        play.State.Should().Be(SnowPlayState.Off);
    }

    [Fact]
    public void InputAtFiftyNineSeconds_RestartsTheTimer()
    {
        SnowPlayController play = Controller();
        play.TryEnter(0);
        play.PointerMove(new Vector2(10, 10), Vector2.Zero, now: 59, dt: 1f / 60, context: null);
        play.Tick(60);
        play.State.Should().Be(SnowPlayState.On);
        play.Tick(59 + 60);
        play.State.Should().Be(SnowPlayState.Off);
    }

    [Fact]
    public void Toggle_WhenSnowIsOff_StaysOffAndReportsWhy()
    {
        SnowPlayController play = Controller();
        play.SnowEnabled = false;
        play.Toggle(1).Should().BeFalse();
        play.LastBlock.Should().Be(SnowPlayBlockReason.SnowOff);
        play.State.Should().Be(SnowPlayState.Off);
    }

    [Fact]
    public void Pause_ExitsImmediately()
    {
        SnowPlayController play = Controller();
        play.TryEnter(0);
        play.OverlayPaused = true;
        play.Tick(1);
        play.State.Should().Be(SnowPlayState.Off);
    }

    [Fact]
    public void Brush_IsPausedWhileOn()
    {
        (SimulationEngine _, SnowPlayController play, SnowEffect snow, SnowBodySystem _) = Full();
        snow.BrushPaused.Should().BeFalse();
        play.TryEnter(0);
        snow.BrushPaused.Should().BeTrue();
        play.Exit(1, immediate: true);
        snow.BrushPaused.Should().BeFalse();
    }

    [Fact]
    public void HeldBall_IsReleasedOnExit()
    {
        (SimulationEngine engine, SnowPlayController play, SnowEffect snow, SnowBodySystem bodies) = Full();
        snow.Frozen = true;
        snow.Fill(engine.Context, 16f);
        engine.Advance(FrameTime);
        var key = new SurfaceKey(s_window.Id, SurfaceEdge.Top);
        int id = bodies.SpawnBallOnPile(key, 500, 8f, user: true, engine.Context);
        id.Should().NotBe(0);
        bodies.PickUpBall(id).Should().BeTrue();
        bodies.HeldBallIndex.Should().BeGreaterThanOrEqualTo(0);
        play.TryEnter(0);
        play.Exit(1, immediate: true);
        bodies.HeldBallIndex.Should().Be(-1);
        bodies.BallAt(bodies.IndexOfBall(id)).Held.Should().BeFalse();
    }

    [Fact]
    public void Toggle_Hotkey_TurnsOnThenLeaves()
    {
        SnowPlayController play = Controller();
        play.Toggle(0).Should().BeTrue();
        play.State.Should().Be(SnowPlayState.On);
        play.Toggle(1).Should().BeFalse();
        play.State.Should().Be(SnowPlayState.Leaving);
    }

    private static SnowPlayController Controller()
    {
        var play = new SnowPlayController { SnowEnabled = true, OverlayPaused = false };
        play.Bodies = new SnowBodySystem();
        return play;
    }

    private static (SimulationEngine Engine, SnowPlayController Play, SnowEffect Snow, SnowBodySystem Bodies) Full()
    {
        var engine = new SimulationEngine(1);
        var snow = new SnowEffect(1) { Settings = new EffectSettings { Intensity = 0.5f } };
        var bodies = new SnowBodySystem(1) { SnowWorld = snow };
        var play = new SnowPlayController { Bodies = bodies, SnowWorld = snow, SnowEnabled = true };
        engine.Add(snow);
        engine.Add(bodies);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, play, snow, bodies);
    }
}
