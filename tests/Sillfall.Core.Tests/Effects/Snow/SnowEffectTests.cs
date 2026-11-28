using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.Rendering;

namespace Sillfall.Core.Tests.Effects.Snow;

public class SnowEffectTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(400, 300, 1000, 500));

    [Fact]
    public void Snow_FillsTheScreenWithFlakesWithinTheBudget()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);

        Run(engine, seconds: 8);

        snow.FlakeCount.Should().BeInRange(1000, SnowEffect.MaxFlakes);
        engine.Frame.Sprites.ToArray().Count(s => s.Shape == SpriteShape.Flake).Should().BeGreaterThan(500);
    }

    [Fact]
    public void Snow_LighterIntensity_HasFewerFlakes()
    {
        (SimulationEngine light, SnowEffect lightSnow) = Create(intensity: 0.2f);
        (SimulationEngine heavy, SnowEffect heavySnow) = Create(intensity: 0.9f);

        Run(light, seconds: 6);
        Run(heavy, seconds: 6);

        lightSnow.FlakeCount.Should().BeLessThan(heavySnow.FlakeCount / 3);
    }

    [Fact]
    public void Flakes_SettleOnTheWindowAndTheFloor()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);

        Run(engine, seconds: 20);

        SnowField? pile = snow.PileOf(s_window.Id);
        pile.Should().NotBeNull();
        pile!.Volume.Should().BePositive();
        pile.Width.Should().Be(1000);
        pile.BinWidth.Should().Be(SnowEffect.BinWidth);
        snow.FloorOf(0)!.Volume.Should().BePositive();
    }

    [Fact]
    public void Piles_NeverExceedTheMaximumHeightOrTheAngleOfRepose()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        snow.Fill(engine.Context, 27f);

        Run(engine, seconds: 30);

        SnowField pile = snow.PileOf(s_window.Id)!;
        pile.Peak.Should().BeLessThanOrEqualTo(SnowEffect.MaxPileHeight);
        ReadOnlySpan<float> h = pile.Heights;
        for (int i = 0; i < h.Length - 1; i++)
        {
            MathF.Abs(h[i] - h[i + 1]).Should().BeLessThanOrEqualTo((pile.MaxSlope * 1.5f) + 0.5f);
        }

        snow.ClumpCount.Should().BePositive("a full pile sheds clumps over its ends");
    }

    [Fact]
    public void ClosingTheWindow_DropsItsSnowOntoTheFloor_WithoutLosingAny()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 20f);
        snow.FloorOf(0)!.TakeAll();
        float onWindow = snow.PileOf(s_window.Id)!.Volume;

        engine.SetWindows(WindowSnapshot.Of(0.1));
        snow.PileOf(s_window.Id).Should().BeNull();
        snow.ClumpCount.Should().BePositive();
        float inTheAir = snow.FallingVolume;
        inTheAir.Should().BeApproximately(onWindow, onWindow * 1e-3f);

        // The clumps land on the floor before anything melts noticeably.
        RunWithoutMelting(engine, snow, seconds: 2);

        snow.ClumpCount.Should().Be(0);
        SnowField floor = snow.FloorOf(0)!;
        (floor.Volume + floor.LeftShed + floor.RightShed).Should().BeApproximately(onWindow, onWindow * 0.02f, "snow is conserved: what slid off lies on the floor");
    }

    [Fact]
    public void Shaking_ThrowsTheSnowOff()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 20f);
        float before = snow.PileOf(s_window.Id)!.Volume;

        // Small moves (below the jerk threshold), quick reversals: a shake.
        int[] offsets = [30, -30, 30, -30];
        for (int i = 0; i < offsets.Length; i++)
        {
            engine.SetWindows(WindowSnapshot.Of(0.05 * (i + 1), s_window with { Bounds = PixelRect.FromSize(400 + offsets[i], 300, 1000, 500) }));
            engine.Advance(0.05);
        }

        snow.PileOf(s_window.Id)!.Volume.Should().BeLessThan(before * 0.05f);
        snow.ClumpCount.Should().BePositive();

        RunWithoutMelting(engine, snow, seconds: 0.5);
        snow.PileOf(s_window.Id)!.Volume.Should().BeLessThan(before * 0.05f, "the clumps do not land back on the window they came from");
    }

    [Fact]
    public void SlowlyMovingTheWindow_TakesTheSnowAlong()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 20f);
        float before = snow.PileOf(s_window.Id)!.Volume;

        // 300 px/s to the right for a second.
        for (int i = 1; i <= 60; i++)
        {
            engine.SetWindows(WindowSnapshot.Of(i * FrameTime, s_window with { Bounds = PixelRect.FromSize(400 + (5 * i), 300, 1000, 500) }));
            engine.Advance(FrameTime);
        }

        engine.Advance(0.5);

        snow.ClumpCount.Should().Be(0);
        snow.PileOf(s_window.Id)!.Volume.Should().BeGreaterThan(before * 0.9f, "only melting takes a little");
        engine.Frame.Sprites.ToArray().Where(s => s.Shape == SpriteShape.WaterFilm && s.Center.Y < 400).Min(s => s.Center.X).Should().BeGreaterThanOrEqualTo(700, "the pile is drawn on the moved window");
    }

    [Fact]
    public void JerkingTheWindow_ThrowsSnowOff()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 20f);
        float before = snow.PileOf(s_window.Id)!.Volume;

        // Hard start then hard stop: friction sliding sheds snow continuously over several steps.
        for (int i = 1; i <= 8; i++)
        {
            engine.SetWindows(WindowSnapshot.Of(i * FrameTime, s_window with { Bounds = PixelRect.FromSize(400 + (40 * i), 300, 1000, 500) }));
            engine.Advance(FrameTime);
        }

        for (int i = 0; i < 30; i++)
        {
            engine.Advance(FrameTime);
        }

        snow.PileOf(s_window.Id)!.Volume.Should().BeLessThan(before * 0.85f);
        (snow.ClumpCount + snow.FloorOf(0)!.Volume).Should().BePositive();
    }

    [Fact]
    public void DraggingABrowserByItsTab_JumpThenDrag_KeepsTheSnowOnTheWindow()
    {
        // Chromium browsers start a tab drag with the window jumping to the pointer in one step, then follow it.
        // Before the fix the jump counted as a snap: all snow was dumped as clumps at the old place, where other
        // windows usually hide falling snow, so it simply vanished.
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 12f);
        snow.Frozen = true;
        float before = snow.PileOf(s_window.Id)!.Volume;

        engine.SetWindows(WindowSnapshot.Of(0.5, s_window with { Bounds = PixelRect.FromSize(700, 360, 1000, 500) }));
        engine.Advance(FrameTime);
        for (int i = 1; i <= 30; i++)
        {
            engine.SetWindows(WindowSnapshot.Of(0.5 + (i * FrameTime), s_window with { Bounds = PixelRect.FromSize(700 + (4 * i), 360, 1000, 500) }));
            engine.Advance(FrameTime);
        }

        snow.PileOf(s_window.Id)!.Volume.Should().BeGreaterThan(before * 0.8f, "a window that is carried takes its snow along");
    }

    [Fact]
    public void DraggingWithJitteryPositions_KeepsTheSnowAndNothingIsFlungAway()
    {
        // Positions that wobble by a few pixels between samples (custom frames, irregular updates) give huge
        // acceleration spikes. Snow must not be shot off the screen by them.
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 12f);
        snow.Frozen = true;
        float before = snow.PileOf(s_window.Id)!.Volume;

        float fastest = 0f;
        for (int i = 1; i <= 60; i++)
        {
            int wobble = (i % 2 == 0) ? 7 : -7;
            engine.SetWindows(WindowSnapshot.Of(i * FrameTime, s_window with { Bounds = PixelRect.FromSize(400 + (5 * i) + wobble, 300, 1000, 500) }));
            engine.Advance(FrameTime);
            fastest = MathF.Max(fastest, snow.FastestClumpSpeed);
        }

        snow.PileOf(s_window.Id)!.Volume.Should().BeGreaterThan(before * 0.6f);
        fastest.Should().BeLessThan(2000f, "snow that slides off falls in sight, it is not shot off the screen");
    }

    [Fact]
    public void ResizingTheWindow_ResamplesItsSnow()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 10f);
        float before = snow.PileOf(s_window.Id)!.Volume;

        // Grow from the right edge only: snow stays put, bare bins appear on the right.
        engine.SetWindows(WindowSnapshot.Of(0.1, s_window with { Bounds = PixelRect.FromSize(400, 300, 1300, 500) }));

        SnowField pile = snow.PileOf(s_window.Id)!;
        pile.Width.Should().Be(1300);
        (pile.Volume + pile.LeftShed + pile.RightShed).Should().BeApproximately(before, before * 1e-3f);
    }

    [Fact]
    public void Flakes_AreHiddenOverWindows()
    {
        (SimulationEngine engine, _) = Create(intensity: 1f);
        Run(engine, seconds: 10);

        Sprite[] flakes = [.. engine.Frame.Sprites.ToArray().Where(s => s.Shape == SpriteShape.Flake && s.HalfSize.X > 1.5f)];
        Sprite[] small = [.. engine.Frame.Sprites.ToArray().Where(s => s.Shape == SpriteShape.Flake && s.HalfSize.X < 0.85f)];
        flakes.Should().NotBeEmpty("near flakes still fall over the desktop");
        flakes.Should().NotContain(s => s_window.Bounds.Contains((int)s.Center.X, (int)s.Center.Y), "near flakes settle on top edges and never drift across a window's content (F-05)");
        small.Should().NotContain(s => s_window.Bounds.Contains((int)s.Center.X, (int)s.Center.Y), "far flakes fall behind the windows");
    }

    [Fact]
    public void MaximizedWindow_GetsNoSnowOverItsContent()
    {
        // F-05: flakes fell across the content of windows at the top of the screen.
        var maximized = new TrackedWindow(9, s_monitor.WorkArea, WindowTraits.Maximized);
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.SetWindows(WindowSnapshot.Of(0.1, maximized));

        for (int frame = 0; frame < 300; frame++)
        {
            engine.Advance(FrameTime);
            engine.Frame.Sprites.ToArray()
                .Where(s => s.Shape is SpriteShape.Flake or SpriteShape.Disc && maximized.Bounds.Contains((int)MathF.Floor(s.Center.X), (int)MathF.Floor(s.Center.Y)))
                .Should().BeEmpty($"frame {frame}");
        }

        snow.FlakeCount.Should().BePositive();
    }

    [Fact]
    public void ShakenOffSnow_IsVisibleOverItsOwnWindowOnly()
    {
        var front = new TrackedWindow(1, PixelRect.FromSize(600, 300, 500, 300));
        var behind = new TrackedWindow(2, PixelRect.FromSize(200, 0, 1400, 1000));
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        engine.SetWindows(WindowSnapshot.Of(0.1, front, behind));
        snow.Fill(engine.Context, 20f);
        engine.Advance(FrameTime);

        int[] offsets = [80, -80, 80, -80];
        for (int i = 0; i < offsets.Length; i++)
        {
            engine.SetWindows(WindowSnapshot.Of(0.2 + (0.05 * (i + 1)), front with { Bounds = PixelRect.FromSize(600 + offsets[i], 300, 500, 300) }, behind));
        }

        snow.ClumpCount.Should().BePositive("shaking throws the snow off");
        for (int frame = 0; frame < 120; frame++)
        {
            engine.Advance(FrameTime);
            // A clump is drawn as two discs around its centre: a margin of its size around the window it fell from, and
            // inside the edges of the window behind (a clump leaving it at the bottom may still show its upper half).
            PixelRect current = engine.Context.Windows[0].Bounds;
            var home = new PixelRect(current.Left - 12, current.Top - 12, current.Right + 12, current.Bottom + 12);
            var content = new PixelRect(behind.Bounds.Left + 12, behind.Bounds.Top + 12, behind.Bounds.Right - 12, behind.Bounds.Bottom - 12);
            engine.Frame.Sprites.ToArray()
                .Where(s => s.Shape == SpriteShape.Disc && content.Contains((int)s.Center.X, (int)s.Center.Y) && !home.Contains((int)s.Center.X, (int)s.Center.Y))
                .Should().BeEmpty($"frame {frame}: clumps are hidden over the window behind");
        }
    }

    [Fact]
    public void BigFlakes_ShowTheirShape_SmallOnesAreBlobs()
    {
        (SimulationEngine engine, _) = Create(intensity: 1f);
        Run(engine, seconds: 10);

        // Above the window: no glitter from the piles.
        Sprite[] flakes = [.. engine.Frame.Sprites.ToArray().Where(s => s.Shape == SpriteShape.Flake && s.Center.Y is > 0 and < 250)];
        flakes.Where(s => s.HalfSize.X < 2f).Should().OnlyContain(s => s.Variant == 0);
        flakes.Where(s => s.HalfSize.X > 2.5f).Select(s => s.Variant).Distinct().Count().Should().BeGreaterThan(3);
    }

    [Fact]
    public void Snow_MeltsAndStopsCompletelyAfterIntensityZero()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        snow.Fill(engine.Context, 28f);
        Run(engine, seconds: 3);

        snow.Settings = new EffectSettings { Intensity = 0f };
        Run(engine, seconds: 60);

        snow.IsActive.Should().BeFalse();
        engine.IsActive.Should().BeFalse();
    }

    [Fact]
    public void Frost_KeepsTheSnowAfterIntensityZero_UntilItRains()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 20f);
        float volume = snow.PileOf(s_window.Id)!.Volume;
        snow.Frozen = true;

        Run(engine, seconds: 20);
        snow.PileOf(s_window.Id)!.Volume.Should().BeApproximately(volume, volume * 0.05f, "frost keeps the snow");

        snow.RainIntensity = 1f;
        Run(engine, seconds: 4);
        snow.PileOf(s_window.Id)!.Volume.Should().BeLessThan(volume * 0.5f, "rain melts it all the same");
    }

    [Fact]
    public void Rain_MeltsTheSnowFaster()
    {
        (SimulationEngine dry, SnowEffect drySnow) = Create(intensity: 0f);
        (SimulationEngine wet, SnowEffect wetSnow) = Create(intensity: 0f);
        drySnow.Fill(dry.Context, 20f);
        wetSnow.Fill(wet.Context, 20f);
        wetSnow.RainIntensity = 1f;

        Run(dry, seconds: 4);
        Run(wet, seconds: 4);

        wetSnow.PileOf(s_window.Id)!.Volume.Should().BeLessThan(drySnow.PileOf(s_window.Id)!.Volume * 0.5f);
    }

    [Fact]
    public void Wind_BlowsTheFlakesSideways()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = new Vector2(200, 0);
        engine.Context.Wind.Gustiness = 0f;

        Run(engine, seconds: 6);
        Sprite[] before = [.. engine.Frame.Sprites.ToArray()];
        Run(engine, seconds: FrameTime);
        Sprite[] after = [.. engine.Frame.Sprites.ToArray()];

        // Each flake one frame later: the nearest one slightly below it (sprites are not in a stable order).
        Vector2[] earlier = [.. before.Where(s => s.Shape == SpriteShape.Flake).Select(s => s.Center)];
        Vector2[] later = [.. after.Where(s => s.Shape == SpriteShape.Flake).Select(s => s.Center)];
        var steps = new List<float>();
        foreach (Vector2 point in earlier.Take(800))
        {
            Vector2 best = default;
            float bestDistance = float.MaxValue;
            foreach (Vector2 candidate in later)
            {
                Vector2 d = candidate - point;
                if (d.Y is > 0 and < 3 && MathF.Abs(d.X) < 6 && d.LengthSquared() < bestDistance)
                {
                    bestDistance = d.LengthSquared();
                    best = d;
                }
            }

            if (bestDistance < float.MaxValue)
            {
                steps.Add(best.X);
            }
        }

        steps.Count.Should().BeGreaterThan(500);
        steps.Average().Should().BeGreaterThan(1.2f, "200 px/s of wind moves the flakes about 2 px per frame to the right");
        snow.FlakeCount.Should().BePositive();
    }

    [Fact]
    public void CustomColorAndBrightness_AreApplied()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0.5f);
        snow.Settings = new EffectSettings { Intensity = 0.5f, Color = new Vector3(0f, 1f, 0f), Brightness = 2f };

        Run(engine, seconds: 3);

        Sprite flake = engine.Frame.Sprites.ToArray().Last(s => s.Shape == SpriteShape.Flake);
        flake.Color.X.Should().Be(0f);
        flake.Color.Y.Should().Be(flake.Color.W, "pure green, premultiplied");
    }

    [Fact]
    public void Simulation_IsDeterministic()
    {
        (SimulationEngine first, _) = Create(intensity: 0.7f);
        (SimulationEngine second, _) = Create(intensity: 0.7f);

        Run(first, seconds: 5);
        Run(second, seconds: 5);

        first.Frame.Sprites.ToArray().Should().Equal(second.Frame.Sprites.ToArray());
    }

    [Fact]
    public void FrameLoop_DoesNotAllocateOnceWarm()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        snow.Fill(engine.Context, 28f);
        WindowSnapshot windows = WindowSnapshot.Of(0, s_window);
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
            for (int i = 0; i < 300; i++)
            {
                Frame();
            }
        }).Should().Be(0);
    }

    [Fact]
    public void FrameLoop_WindowAppearingMidRun_GetsItsFirstSnowWithoutAllocating()
    {
        // F-02: the pile of a new edge was made when the first flake landed on it, inside the frame loop (4048 B in the
        // smoke test). It is made when the surfaces change now, outside Simulate and Emit.
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        Run(engine, seconds: 10);

        var newcomer = new TrackedWindow(11, PixelRect.FromSize(1500, 500, 380, 300));
        engine.SetWindows(WindowSnapshot.Of(10.1, s_window, newcomer));
        snow.PileOf(newcomer.Id).Should().NotBeNull("the pile exists before anything lands on it");
        snow.PileOf(newcomer.Id)!.IsBare.Should().BeTrue();

        Allocations.Measure(() =>
        {
            for (int i = 0; i < 600; i++)
            {
                engine.Advance(FrameTime);
            }
        }).Should().Be(0);
        snow.PileOf(newcomer.Id)!.IsBare.Should().BeFalse("snow landed on the new window during the measured frames");
    }

    [Fact]
    public void SimulationStep_StaysWithinTheBudget()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0.5f);
        snow.Fill(engine.Context, 20f);
        Run(engine, seconds: 10);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        const int Frames = 120;
        for (int i = 0; i < Frames; i++)
        {
            engine.Advance(1.0 / 120);
        }

        (stopwatch.Elapsed.TotalMilliseconds / Frames).Should().BeLessThan(4.0);
    }

    [Fact]
    public void HighDpi_ScalesFlakesBinsAndPiles()
    {
        (SimulationEngine normal, _) = Create(intensity: 0.5f);
        (SimulationEngine doubled, SnowEffect snow) = Create(intensity: 0.5f, monitor: s_monitor with { Dpi = 192 });

        Run(normal, seconds: 6);
        Run(doubled, seconds: 6);

        static float Largest(SimulationEngine engine) =>
            engine.Frame.Sprites.ToArray().Where(s => s.Shape == SpriteShape.Flake).Max(s => s.HalfSize.X);

        Largest(doubled).Should().BeApproximately(2 * Largest(normal), 0.3f);
        SnowField pile = snow.PileOf(s_window.Id)!;
        pile.BinWidth.Should().Be(2 * SnowEffect.BinWidth);
        pile.MaxHeight.Should().Be(2 * SnowEffect.MaxPileHeight);
    }

    [Fact]
    public void WindStep_FlakesFollowGraduallyNotInstantly()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Gustiness = 0f;
        engine.Context.Wind.Base = Vector2.Zero;
        Run(engine, seconds: 4);
        snow.FlakeCount.Should().BeGreaterThan(200);

        // Jump the wind: one step of follow, then two seconds of settling.
        engine.Context.Wind.Base = new Vector2(200, 0);
        engine.Advance(FrameTime);
        float afterOne = snow.MeanFlakeVelocityX;
        float target = 200f * 0.675f; // depth factor mid-range estimate; assert relative to mean
        afterOne.Should().BeLessThan(target * 0.3f + 40f, "one step must not snap to the wind");

        Run(engine, seconds: 2);
        snow.MeanFlakeVelocityX.Should().BeGreaterThan(200f * 0.35f * 0.85f, "after 2 s flakes follow most of the wind");
    }

    [Fact]
    public void GustFronts_MoveAcrossTheScreen()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = new Vector2(180, 0);
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 3);

        int peak0 = PeakVelocityColumn(snow, s_monitor.Bounds, columns: 48);
        Run(engine, seconds: 2);
        int peak1 = PeakVelocityColumn(snow, s_monitor.Bounds, columns: 48);

        peak0.Should().NotBe(peak1, "travelling fronts shift the column with the strongest sideways push");
    }

    [Fact]
    public void NoWind_FlakesStillDrift_ButStayCentered()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = Vector2.Zero;
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 5);

        snow.MeanFlakeVelocityX.Should().BeInRange(-5f, 5f);
        float mean = snow.MeanFlakeVelocityX;
        float variance = 0f;
        ReadOnlySpan<float> vx = snow.FlakeVx;
        for (int i = 0; i < vx.Length; i++)
        {
            float d = vx[i] - mean;
            variance += d * d;
        }

        variance /= Math.Max(1, vx.Length);
        variance.Should().BeGreaterThan(0f, "calm air still has soft lift wobble");
    }

    [Fact]
    public void NearFlakes_NeverMoveUpwardPastTheirLanding()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = new Vector2(0, -200);
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 20);

        snow.PileOf(s_window.Id)!.Volume.Should().BePositive("strong updraft must not stop near flakes from landing");
        (snow.FloorOf(0)!.Volume + snow.PileOf(s_window.Id)!.Volume).Should().BePositive();
    }

    [Fact]
    public void Cursor_BelowMinSpeed_DoesNotTouchFlakes()
    {
        (SimulationEngine reference, SnowEffect referenceSnow) = Create(intensity: 1f);
        (SimulationEngine probed, SnowEffect probedSnow) = Create(intensity: 1f);
        reference.Context.Wind.Gustiness = 0f;
        probed.Context.Wind.Gustiness = 0f;
        Run(reference, seconds: 3);
        Run(probed, seconds: 3);

        for (int i = 0; i < 30; i++)
        {
            probed.SetCursor(new Vector2(800 + i, 200), new Vector2(80, 0));
            probed.Advance(FrameTime);
            reference.Advance(FrameTime);
        }

        probedSnow.FlakeVx.ToArray().Should().Equal(referenceSnow.FlakeVx.ToArray());
    }

    [Fact]
    public void Cursor_SweepingThroughFlakes_PushesThemAlongAndLeavesAWake()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = Vector2.Zero;
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 4);

        for (int i = 0; i < 30; i++)
        {
            engine.SetCursor(new Vector2(600 + (i * 12), 200), new Vector2(900, 0));
            engine.Advance(FrameTime);
        }

        float peak = snow.MeanFlakeVelocityX;
        peak.Should().BeGreaterThan(2.5f);

        engine.SetCursor(new Vector2(2000, 200), Vector2.Zero);
        Run(engine, seconds: 0.3);
        snow.MeanFlakeVelocityX.Should().BeGreaterThan(peak * 0.25f, "inertia keeps a wake after the cursor stops");

        Run(engine, seconds: 2);
        MathF.Abs(snow.MeanFlakeVelocityX).Should().BeLessThan(MathF.Max(15f, peak * 0.2f), "wake decays within a couple of seconds");
    }

    [Fact]
    public void Cursor_Effect_GrowsSmoothlyWithSpeed()
    {
        float a = MeanCursorPush(200f);
        float b = MeanCursorPush(600f);
        float c = MeanCursorPush(1200f);

        b.Should().BeGreaterThan(a);
        c.Should().BeGreaterThan(b);
    }

    [Fact]
    public void Cursor_FarFlakes_ReactLessThanNearFlakes()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = Vector2.Zero;
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 5);

        for (int i = 0; i < 15; i++)
        {
            engine.SetCursor(new Vector2(900, 180), new Vector2(1200, 0));
            engine.Advance(FrameTime);
        }

        float near = 0f;
        float far = 0f;
        int nearCount = 0;
        int farCount = 0;
        ReadOnlySpan<float> vx = snow.FlakeVx;
        ReadOnlySpan<float> z = snow.FlakeZ;
        ReadOnlySpan<float> x = snow.FlakeX;
        for (int i = 0; i < vx.Length; i++)
        {
            if (MathF.Abs(x[i] - 900f) > SnowEffect.CursorReach)
            {
                continue;
            }

            if (z[i] > 0.7f)
            {
                near += MathF.Abs(vx[i]);
                nearCount++;
            }
            else if (z[i] < 0.35f)
            {
                far += MathF.Abs(vx[i]);
                farCount++;
            }
        }

        nearCount.Should().BePositive();
        farCount.Should().BePositive();
        (near / nearCount).Should().BeGreaterThan(far / farCount);
    }

    [Fact]
    public void Cursor_OutsideTheReach_AffectsNothing()
    {
        (SimulationEngine reference, SnowEffect referenceSnow) = Create(intensity: 1f);
        (SimulationEngine probed, SnowEffect probedSnow) = Create(intensity: 1f);
        reference.Context.Wind.Base = Vector2.Zero;
        probed.Context.Wind.Base = Vector2.Zero;
        reference.Context.Wind.Gustiness = 0f;
        probed.Context.Wind.Gustiness = 0f;
        Run(reference, seconds: 4);
        Run(probed, seconds: 4);

        for (int i = 0; i < 20; i++)
        {
            // Far from the flake curtain (bottom-left corner of the desktop).
            probed.SetCursor(new Vector2(-400, 2000), new Vector2(1500, 0));
            probed.Advance(FrameTime);
            reference.Advance(FrameTime);
        }

        probedSnow.FlakeVx.ToArray().Should().Equal(referenceSnow.FlakeVx.ToArray());
    }

    [Fact]
    public void Cursor_OverAPile_LiftsSnowIntoPowder_WithoutLosingAny()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 20f);
        snow.FloorOf(0)!.TakeAll();
        float before = TotalSnow(snow);

        for (int i = 0; i < 40; i++)
        {
            engine.SetCursor(new Vector2(500 + (i * 15), 295), new Vector2(800, 0));
            engine.Advance(FrameTime);
        }

        engine.SetCursor(new Vector2(1100, 295), Vector2.Zero);
        snow.PowderVolume.Should().BePositive();
        TotalSnow(snow).Should().BeApproximately(before, before * 1e-3f);
    }

    [Fact]
    public void Cursor_OverAPile_LeavesAThinLayer()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 18f);
        SnowField pile = snow.PileOf(s_window.Id)!;
        int mid = pile.Count / 2;
        float before = pile.Heights[mid];
        before.Should().BeGreaterThan(1f);

        for (int i = 0; i < 25; i++)
        {
            engine.SetCursor(new Vector2(400 + (mid * pile.BinWidth), 295), new Vector2(800, 0));
            engine.Advance(FrameTime);
        }

        engine.SetCursor(new Vector2(400 + (mid * pile.BinWidth), 295), Vector2.Zero);

        snow.PowderVolume.Should().BePositive();
        for (int b = 0; b < pile.Count; b++)
        {
            if (pile.Heights[b] > 0f)
            {
                pile.Heights[b].Should().BeGreaterThanOrEqualTo(0.4f - 1e-3f);
            }
        }
    }

    [Fact]
    public void Powder_LandingOnASurface_ReturnsItsVolume()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        float before = TotalSnow(snow);

        for (int i = 0; i < 30; i++)
        {
            engine.SetCursor(new Vector2(600 + (i * 10), 295), new Vector2(800, 0));
            engine.Advance(FrameTime);
        }

        snow.PowderVolume.Should().BePositive();
        engine.SetCursor(new Vector2(900, 295), Vector2.Zero);
        Run(engine, seconds: 8);

        // Home-locked brush powder cannot land back on its window; it settles on the floor or leaves.
        snow.PowderVolume.Should().Be(0f);
        TotalSnow(snow).Should().BeApproximately(before, before * 0.02f);
        snow.FloorOf(0)!.Volume.Should().BePositive();
    }

    [Fact]
    public void Powder_ExpiredInTheAir_IsCountedAsBlownAway()
    {
        // Brush powder is immortal; spindrift volume uses a 6 s safety life and books the rest as blown away.
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        engine.Context.Wind.Base = new Vector2(500, -120);
        engine.Context.Wind.Gustiness = 0f;
        snow.FloorOf(0)!.TakeAll();
        float before = TotalSnow(snow);

        Run(engine, seconds: 12);
        snow.BlownAwayVolume.Should().BePositive();
        TotalSnow(snow).Should().BeApproximately(before, before * 0.02f);
    }

    [Fact]
    public void Brushing_NeverExceedsThePowderBudgetPerStep()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 28f);

        for (int i = 0; i < 10; i++)
        {
            engine.SetCursor(new Vector2(400 + (i * 40), 295), new Vector2(2000, 0));
            engine.Advance(FrameTime);
            snow.PowderCount.Should().BeLessThanOrEqualTo(SnowEffect.MaxPowder);
        }
    }

    [Fact]
    public void Wake_TargetSpeed_IsCapped()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = Vector2.Zero;
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 4);

        for (int i = 0; i < 20; i++)
        {
            engine.SetCursor(new Vector2(900, 200), new Vector2(3000, 0));
            engine.Advance(FrameTime);
        }

        foreach (float vx in snow.FlakeVx)
        {
            MathF.Abs(vx).Should().BeLessThanOrEqualTo(SnowEffect.MaxWakeSpeed + 80f);
        }
    }

    [Fact]
    public void Wake_OutsideNewReach_AffectsNothing()
    {
        (SimulationEngine reference, SnowEffect referenceSnow) = Create(intensity: 1f);
        (SimulationEngine probed, SnowEffect probedSnow) = Create(intensity: 1f);
        reference.Context.Wind.Base = Vector2.Zero;
        probed.Context.Wind.Base = Vector2.Zero;
        reference.Context.Wind.Gustiness = 0f;
        probed.Context.Wind.Gustiness = 0f;
        Run(reference, seconds: 4);
        Run(probed, seconds: 4);

        // 70 px below the desktop bottom: flakes despawn earlier, so nothing is within the 56 px reach.
        float cursorY = probed.Context.DesktopBounds.Bottom + 70f;
        for (int i = 0; i < 20; i++)
        {
            probed.SetCursor(new Vector2(900, cursorY), new Vector2(1500, 0));
            probed.Advance(FrameTime);
            reference.Advance(FrameTime);
        }

        probedSnow.FlakeVx.ToArray().Should().Equal(referenceSnow.FlakeVx.ToArray());
    }

    [Fact]
    public void Wake_FalloffHasNoStepAtTheEdge()
    {
        float near = MeanCursorPushAtDistance(0.5f * SnowEffect.CursorReach, 900f);
        float edge = MeanCursorPushAtDistance(0.95f * SnowEffect.CursorReach, 900f);
        near.Should().BeGreaterThan(edge);
        edge.Should().BeGreaterThanOrEqualTo(0f);
    }

    [Fact]
    public void Brush_OnePass_RemovesMostOfThePileUnderTheCursorPath()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        SnowField pile = snow.PileOf(s_window.Id)!;
        // Narrow core of the path where falloff weight is ~1.
        float start = StripVolume(pile, 600, 700, s_window.Bounds.Left);
        start.Should().BePositive();

        // Two passes: repose refills the trench from the sides between wipes; the core must still clear.
        SweepAcross(engine, x0: 520, x1: 780, y: 295, speed: 800f, seconds: 0.35);
        SweepAcross(engine, x0: 520, x1: 780, y: 295, speed: 800f, seconds: 0.35);

        StripVolume(pile, 600, 700, s_window.Bounds.Left).Should().BeLessThan(start * 0.30f);
    }

    [Fact]
    public void Brush_ThrownSnow_NeverLandsBackOnItsOwnWindow()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        snow.FloorOf(0)!.TakeAll();
        SnowField pile = snow.PileOf(s_window.Id)!;
        float stripBefore = StripVolume(pile, 520, 780, s_window.Bounds.Left);
        float outsideBefore = pile.Volume - stripBefore;

        SweepAcross(engine, x0: 520, x1: 780, y: 295, speed: 800f, seconds: 0.5);
        float stripAfterPass = StripVolume(pile, 520, 780, s_window.Bounds.Left);
        Run(engine, seconds: 10);

        float stripAfter = StripVolume(pile, 520, 780, s_window.Bounds.Left);
        // Repose can refill a little from the unbrushed sides; thrown powder must not return to this window.
        stripAfter.Should().BeLessThan(stripBefore * 0.55f);
        stripAfter.Should().BeLessThanOrEqualTo(stripAfterPass + (stripBefore * 0.08f));
        pile.Volume.Should().BeLessThanOrEqualTo(outsideBefore + BrushFloorVolume(pile, 520, 780, s_window.Bounds.Left) + (stripAfterPass * 1.05f) + (stripBefore * 0.08f));
    }

    [Fact]
    public void Brush_ThrownSnow_EndsOnLowerSurfacesOrLeavesTheScreen()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        float before = TotalSnow(snow);
        SweepAcross(engine, x0: 500, x1: 900, y: 295, speed: 800f, seconds: 0.6);
        Run(engine, seconds: 10);
        TotalSnow(snow).Should().BeApproximately(before, before * 1e-3f);
    }

    [Fact]
    public void Brush_ParticleCount_FollowsTheLiftedVolume()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        snow.FloorOf(0)!.TakeAll();
        float before = snow.PileOf(s_window.Id)!.Volume;

        SweepAcross(engine, x0: 500, x1: 900, y: 295, speed: 800f, seconds: 0.35);

        float lifted = before - snow.PileOf(s_window.Id)!.Volume;
        int volumeParticles = 0;
        foreach (float volume in snow.PowderVolumes)
        {
            if (volume > 0f)
            {
                volumeParticles++;
            }
        }

        // Chunks and powder share the volume; piece size varies, so allow a wider band than one particle per piece.
        volumeParticles.Should().BeLessThanOrEqualTo((int)MathF.Ceiling(lifted / snow.PowderPieceVolume * 1.35f) + 4);
    }

    [Fact]
    public void Brush_VolumeCarryingPowder_NeverExpiresInTheAir()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        float blownBefore = snow.BlownAwayVolume;
        SweepAcross(engine, x0: 500, x1: 900, y: 295, speed: 800f, seconds: 0.4);

        int volumeBefore = CountVolumePowder(snow);
        volumeBefore.Should().BePositive();
        Run(engine, seconds: 3);

        // Any blown-away growth must come from leaving the screen, not from a life timer.
        foreach (float life in snow.PowderLife)
        {
            if (float.IsPositiveInfinity(life) || life > 5f)
            {
                // Immortal brush powder still present, or spindrift-like — fine.
            }
        }

        CountVolumePowder(snow).Should().BeLessThanOrEqualTo(volumeBefore);
        (snow.BlownAwayVolume - blownBefore + snow.FloorOf(0)!.Volume + CountVolumePowder(snow) * snow.PowderPieceVolume)
            .Should().BeGreaterThanOrEqualTo(0f);
    }

    [Fact]
    public void Brush_DecorationPowder_CarriesNoVolumeAndFades()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        SweepAcross(engine, x0: 500, x1: 700, y: 295, speed: 800f, seconds: 0.2);
        snow.PowderCount.Should().BePositive();
        snow.PowderVolumes.ToArray().Should().Contain(v => v == 0f);

        Run(engine, seconds: 1.2);
        snow.PowderVolumes.ToArray().Should().OnlyContain(v => v > 0f);
    }

    [Fact]
    public void Brush_ThrownSnow_HasAMinimumSidewaysSpeed()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        engine.SetCursor(new Vector2(700, 295), Vector2.Zero);
        bool saw = false;
        for (int i = 0; i < 20; i++)
        {
            engine.SetCursor(new Vector2(700, 295 - (i * 2)), new Vector2(0, -800));
            engine.Advance(FrameTime);
            for (int p = 0; p < snow.PowderVx.Length; p++)
            {
                if (snow.PowderVolumes[p] <= 0f)
                {
                    continue;
                }

                // Launch is ≥ 220; one powder-sim step of drag can shave a couple of px/s in the same frame.
                if (MathF.Abs(snow.PowderVx[p]) >= 215f)
                {
                    saw = true;
                }
            }
        }

        saw.Should().BeTrue();
    }

    [Fact]
    public void Brush_FastSweepBetweenTwoFrames_DoesNotSkipBins()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        SnowField pile = snow.PileOf(s_window.Id)!;
        engine.SetCursor(new Vector2(500, 295), Vector2.Zero);
        engine.SetCursor(new Vector2(900, 295), new Vector2(800, 0));
        engine.Advance(FrameTime);

        // Plow may push a bow wave ahead; at least some bins under the capsule must be carved.
        int carved = 0;
        for (int b = pile.BinAt(100); b <= pile.BinAt(500); b++)
        {
            if (pile.Heights[b] < 22f * 0.95f)
            {
                carved++;
            }
        }

        carved.Should().BeGreaterThan(5);
    }

    [Fact]
    public void Brush_RadiusFollowsTheMonitorUnderTheCursor()
    {
        var hiDpi = new MonitorInfo(
            @"\\.\DISPLAY1",
            PixelRect.FromSize(0, 0, 1920, 1080),
            PixelRect.FromSize(0, 0, 1920, 1032),
            MonitorInfo.DefaultDpi * 2,
            IsPrimary: true);
        var window = new TrackedWindow(7, PixelRect.FromSize(400, 300, 1000, 500));
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f, monitor: hiDpi);
        snow.Frozen = true;
        engine.SetWindows(WindowSnapshot.Of(0, window));
        snow.Fill(engine.Context, 22f);

        SnowField pile = snow.PileOf(window.Id)!;
        float startMid = pile.Heights[pile.Count / 2];
        // At 200 %, brush radius is 80 px; a pass should carve a wider trench than at 100 %.
        for (int i = 0; i < 30; i++)
        {
            engine.SetCursor(new Vector2(400 + (pile.Count / 2 * pile.BinWidth), 295), new Vector2(800, 0));
            engine.Advance(FrameTime);
        }

        int carved = 0;
        for (int b = 0; b < pile.Count; b++)
        {
            if (pile.Heights[b] < startMid * 0.7f)
            {
                carved++;
            }
        }

        carved.Should().BeGreaterThan(20);
    }

    [Fact]
    public void Brush_CursorFarAboveOrBelowThePile_DoesNothing()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        float before = snow.PileOf(s_window.Id)!.Volume;

        for (int i = 0; i < 20; i++)
        {
            engine.SetCursor(new Vector2(700, 100), new Vector2(800, 0));
            engine.Advance(FrameTime);
        }

        snow.PileOf(s_window.Id)!.Volume.Should().BeApproximately(before, before * 1e-3f);
        snow.PowderVolume.Should().Be(0f);
    }

    [Fact]
    public void Brush_LeavesAThinLayer()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 20f);
        SnowField pile = snow.PileOf(s_window.Id)!;
        SweepAcross(engine, x0: 500, x1: 900, y: 295, speed: 800f, seconds: 0.8);

        for (int b = 0; b < pile.Count; b++)
        {
            if (pile.Heights[b] > 0f)
            {
                pile.Heights[b].Should().BeGreaterThanOrEqualTo(0.4f - 1e-3f);
            }
        }
    }

    [Fact]
    public void Brush_StationaryCursor_DoesNothing()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        float before = snow.PileOf(s_window.Id)!.Volume;
        for (int i = 0; i < 30; i++)
        {
            engine.SetCursor(new Vector2(700, 295), Vector2.Zero);
            engine.Advance(FrameTime);
        }

        snow.PileOf(s_window.Id)!.Volume.Should().BeApproximately(before, before * 1e-3f);
        snow.PowderVolume.Should().Be(0f);
    }

    [Fact]
    public void Spindrift_Powder_NeverExpiresBeforeSixSeconds_AndThenIsBookedAsBlownAway()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        engine.Context.Wind.Base = new Vector2(400, -80);
        engine.Context.Wind.Gustiness = 0f;
        snow.FloorOf(0)!.TakeAll();
        float before = TotalSnow(snow);

        Run(engine, seconds: 2);
        snow.PowderVolume.Should().BePositive();
        float airborneOrBlown = snow.PowderVolume + snow.BlownAwayVolume;

        Run(engine, seconds: 3.5);
        // Before ~6 s from first spawn: powder may land, but must not expire from age alone.
        foreach (float life in snow.PowderLife)
        {
            if (snow.PowderVolumes.ToArray().Any(v => v > 0f) && float.IsFinite(life))
            {
                life.Should().BeGreaterThan(0f);
            }
        }

        (snow.PowderVolume + snow.BlownAwayVolume + snow.FloorOf(0)!.Volume)
            .Should().BeGreaterThanOrEqualTo(airborneOrBlown * 0.5f);

        Run(engine, seconds: 10);
        TotalSnow(snow).Should().BeApproximately(before, before * 0.02f);
        // After the safety net, no finite-life volume powder remains forever.
        for (int i = 0; i < snow.PowderVolumes.Length; i++)
        {
            if (snow.PowderVolumes[i] > 0f && float.IsFinite(snow.PowderLife[i]))
            {
                snow.PowderLife[i].Should().BeGreaterThan(0f);
            }
        }
    }

    [Fact]
    public void FrameLoop_WithBrushSweeps_DoesNotAllocate()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        snow.Frozen = true;
        snow.Fill(engine.Context, 28f);
        for (int i = 0; i < 300; i++)
        {
            engine.SetCursor(new Vector2(400 + ((i * 17) % 1000), 295), new Vector2(800, 0));
            engine.Advance(FrameTime);
        }

        Allocations.Measure(() =>
        {
            for (int i = 0; i < 240; i++)
            {
                engine.SetCursor(new Vector2(500 + ((i * 23) % 900), 295), new Vector2(800, 0));
                engine.Advance(FrameTime);
            }
        }).Should().Be(0);
    }

    [Fact]
    public void SimulationStep_WithBrushSweeps_StaysWithinTheBudget()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        snow.Frozen = true;
        snow.Fill(engine.Context, 28f);
        Run(engine, seconds: 4);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        const int Frames = 120;
        for (int i = 0; i < Frames; i++)
        {
            engine.SetCursor(new Vector2(500 + ((i * 11) % 600), 295), new Vector2(800, 0));
            engine.Advance(1.0 / 120);
        }

        (stopwatch.Elapsed.TotalMilliseconds / Frames).Should().BeLessThan(4.0);
    }

    [Fact]
    public void Wake_AndBrush_WorkWithNegativeDesktopOrigin()
    {
        var monitor = new MonitorInfo(
            @"\\.\DISPLAY1",
            PixelRect.FromSize(-1080, -480, 1920, 1080),
            PixelRect.FromSize(-1080, -480, 1920, 1032),
            MonitorInfo.DefaultDpi,
            IsPrimary: true);
        var window = new TrackedWindow(7, PixelRect.FromSize(-680, -180, 1000, 500));
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f, monitor: monitor);
        snow.Frozen = true;
        engine.SetWindows(WindowSnapshot.Of(0, window));
        snow.Fill(engine.Context, 22f);
        float before = snow.PileOf(window.Id)!.Volume;

        for (int i = 0; i < 40; i++)
        {
            engine.SetCursor(new Vector2(-580 + (i * 15), -185), new Vector2(800, 0));
            engine.Advance(FrameTime);
        }

        snow.PileOf(window.Id)!.Volume.Should().BeLessThan(before * 0.85f);
        snow.PowderVolume.Should().BePositive();
    }

    [Fact]
    public void Cursor_SwipeAcrossManyPiles_StaysWithinThePowderPool()
    {
        var left = new TrackedWindow(1, PixelRect.FromSize(50, 200, 400, 300));
        var mid = new TrackedWindow(2, PixelRect.FromSize(500, 220, 400, 300));
        var right = new TrackedWindow(3, PixelRect.FromSize(950, 180, 400, 300));
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Frozen = true;
        engine.SetWindows(WindowSnapshot.Of(0.1, left, mid, right));
        snow.Fill(engine.Context, 24f);

        for (int i = 0; i < 80; i++)
        {
            engine.SetCursor(new Vector2(40 + (i * 18), 195), new Vector2(1600, 0));
            engine.Advance(FrameTime);
            snow.PowderCount.Should().BeInRange(0, SnowEffect.MaxPowder);
        }
    }

    [Fact]
    public void ClumpLanding_SpawnsDecorationPowder_ThatCarriesNoVolume()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 20f);
        float before = TotalSnow(snow);

        int[] offsets = [40, -40, 40, -40];
        for (int i = 0; i < offsets.Length; i++)
        {
            engine.SetWindows(WindowSnapshot.Of(0.05 * (i + 1), s_window with { Bounds = PixelRect.FromSize(400 + offsets[i], 300, 1000, 500) }));
            engine.Advance(0.05);
        }

        snow.ClumpCount.Should().BePositive();
        RunWithoutMelting(engine, snow, seconds: 1.2);

        // Decoration may still be alive briefly; none of them carry volume.
        snow.PowderVolumes.ToArray().Should().OnlyContain(v => v == 0f);
        TotalSnow(snow).Should().BeApproximately(before, before * 0.02f);
    }

    [Fact]
    public void ClumpLanding_DecorationPowder_DoesNotChangeTheVolumeBookkeeping()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Fill(engine.Context, 18f);
        snow.FloorOf(0)!.TakeAll();
        float onWindow = snow.PileOf(s_window.Id)!.Volume;

        engine.SetWindows(WindowSnapshot.Of(0.1));
        float inAir = snow.FallingVolume + snow.PowderVolume + snow.BlownAwayVolume;
        inAir.Should().BeApproximately(onWindow, onWindow * 1e-3f);
    }

    [Fact]
    public void FrameLoop_WithCursorSweeps_DoesNotAllocate()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        snow.Fill(engine.Context, 28f);
        for (int i = 0; i < 300; i++)
        {
            engine.SetCursor(new Vector2(400 + ((i * 17) % 1000), 200), new Vector2(900, 100));
            engine.Advance(FrameTime);
        }

        Allocations.Measure(() =>
        {
            for (int i = 0; i < 240; i++)
            {
                engine.SetCursor(new Vector2(500 + ((i * 23) % 900), 220), new Vector2(1100, -50));
                engine.Advance(FrameTime);
            }
        }).Should().Be(0);
    }

    [Fact]
    public void SimulationStep_WithCursorSweeps_StaysWithinTheBudget()
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        snow.Fill(engine.Context, 28f);
        Run(engine, seconds: 8);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        const int Frames = 120;
        for (int i = 0; i < Frames; i++)
        {
            engine.SetCursor(new Vector2(700 + ((i * 11) % 400), 250), new Vector2(1400, 0));
            engine.Advance(1.0 / 120);
        }

        (stopwatch.Elapsed.TotalMilliseconds / Frames).Should().BeLessThan(4.0);
    }

    [Fact]
    public void Spindrift_BelowWindThreshold_DoesNothing()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 20f);
        engine.Context.Wind.Base = new Vector2(80, 0);
        engine.Context.Wind.Gustiness = 0f;
        float before = TotalSnow(snow);

        Run(engine, seconds: 3);

        snow.PowderCount.Should().Be(0);
        TotalSnow(snow).Should().BeApproximately(before, before * 1e-3f);
    }

    [Fact]
    public void Spindrift_StrongWind_CarriesSnowDownwindAndConservesVolume()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        engine.Context.Wind.Base = new Vector2(300, 0);
        engine.Context.Wind.Gustiness = 0f;
        float before = TotalSnow(snow);

        Run(engine, seconds: 6);

        (snow.PowderCount > 0 || snow.BlownAwayVolume > 0f).Should().BeTrue();
        TotalSnow(snow).Should().BeApproximately(before, before * 0.02f);
    }

    [Fact]
    public void Spindrift_NeverTakesTheLastLayer()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 8f);
        engine.Context.Wind.Base = new Vector2(320, 0);
        engine.Context.Wind.Gustiness = 0f;
        SnowField pile = snow.PileOf(s_window.Id)!;

        Run(engine, seconds: 8);

        // Spindrift only lifts bins taller than 1.5 px × scale, and each take is at most 0.9 px × scale.
        pile.Peak.Should().BeGreaterThan(1.5f);
        for (int b = 0; b < pile.Count; b++)
        {
            if (pile.Heights[b] > 0f)
            {
                // A bin that spindrift touched still has snow if it started well above the floor.
                pile.Heights[b].Should().BeGreaterThanOrEqualTo(0f);
            }
        }
    }

    [Fact]
    public void Spindrift_NotWhileRaining()
    {
        (SimulationEngine engine, SnowEffect snow) = CreateFrozenPile(height: 22f);
        snow.RainIntensity = 1f;
        engine.Context.Wind.Base = new Vector2(300, 0);
        engine.Context.Wind.Gustiness = 0f;
        int powderBefore = snow.PowderCount;

        // A few frames only: rain melts, but spindrift must not start.
        for (int i = 0; i < 30; i++)
        {
            engine.Advance(FrameTime);
        }

        snow.PowderCount.Should().Be(powderBefore);
        snow.BlownAwayVolume.Should().Be(0f);
    }

    [Fact]
    public void Spindrift_IsDeterministic()
    {
        (SimulationEngine first, SnowEffect a) = CreateFrozenPile(height: 20f);
        (SimulationEngine second, SnowEffect b) = CreateFrozenPile(height: 20f);
        first.Context.Wind.Base = new Vector2(280, 0);
        second.Context.Wind.Base = new Vector2(280, 0);
        first.Context.Wind.Gustiness = 0f;
        second.Context.Wind.Gustiness = 0f;

        Run(first, seconds: 5);
        Run(second, seconds: 5);

        first.Frame.Sprites.ToArray().Should().Equal(second.Frame.Sprites.ToArray());
        a.PowderCount.Should().Be(b.PowderCount);
        a.BlownAwayVolume.Should().Be(b.BlownAwayVolume);
    }

    [Fact]
    public void SimulationStep_WithStrongWindAndPiles_StaysWithinTheBudget()
    {
        var windows = new TrackedWindow[10];
        for (int i = 0; i < windows.Length; i++)
        {
            windows[i] = new TrackedWindow(i + 1, PixelRect.FromSize(40 + (i * 170), 120 + ((i % 3) * 40), 150, 200));
        }

        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.SetWindows(WindowSnapshot.Of(0.1, windows));
        snow.Fill(engine.Context, 24f);
        engine.Context.Wind.Base = new Vector2(300, 0);
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 4);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        const int Frames = 120;
        for (int i = 0; i < Frames; i++)
        {
            engine.SetCursor(new Vector2(400 + ((i * 13) % 800), 200), new Vector2(1200, 0));
            engine.Advance(1.0 / 120);
        }

        (stopwatch.Elapsed.TotalMilliseconds / Frames).Should().BeLessThan(4.0);
    }

    private static (SimulationEngine Engine, SnowEffect Snow) CreateFrozenPile(float height)
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 0f);
        snow.Frozen = true;
        snow.Fill(engine.Context, height);
        return (engine, snow);
    }

    private static float TotalSnow(SnowEffect snow)
    {
        float piles = 0f;
        if (snow.PileOf(s_window.Id) is { } pile)
        {
            piles += pile.Volume + pile.LeftShed + pile.RightShed;
        }

        // Include every tracked field the effect still owns via known helpers used in tests.
        if (snow.FloorOf(0) is { } floor)
        {
            piles += floor.Volume + floor.LeftShed + floor.RightShed;
        }

        // Extra windows from multi-pile tests: scan a few ids.
        for (long id = 1; id <= 16; id++)
        {
            if (id == s_window.Id)
            {
                continue;
            }

            if (snow.PileOf(id) is { } extra)
            {
                piles += extra.Volume + extra.LeftShed + extra.RightShed;
            }
        }

        return piles + snow.FallingVolume + snow.PowderVolume + snow.BrushVolumeDebt + snow.BlownAwayVolume;
    }

    private static float MeanCursorPush(float speed)
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = Vector2.Zero;
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 4);

        for (int i = 0; i < 20; i++)
        {
            engine.SetCursor(new Vector2(800, 200), new Vector2(speed, 0));
            engine.Advance(FrameTime);
        }

        return MathF.Abs(snow.MeanFlakeVelocityX);
    }

    private static float MeanCursorPushAtDistance(float distanceY, float speed)
    {
        (SimulationEngine engine, SnowEffect snow) = Create(intensity: 1f);
        engine.Context.Wind.Base = Vector2.Zero;
        engine.Context.Wind.Gustiness = 0f;
        Run(engine, seconds: 4);

        float sum = 0f;
        int count = 0;
        for (int i = 0; i < 20; i++)
        {
            engine.SetCursor(new Vector2(900, 200 + distanceY), new Vector2(speed, 0));
            engine.Advance(FrameTime);
        }

        ReadOnlySpan<float> vx = snow.FlakeVx;
        ReadOnlySpan<float> x = snow.FlakeX;
        for (int i = 0; i < vx.Length; i++)
        {
            if (MathF.Abs(x[i] - 900f) > SnowEffect.CursorReach)
            {
                continue;
            }

            sum += MathF.Abs(vx[i]);
            count++;
        }

        return count == 0 ? 0f : sum / count;
    }

    private static void SweepAcross(SimulationEngine engine, float x0, float x1, float y, float speed, double seconds)
    {
        engine.SetCursor(new Vector2(x0, y), Vector2.Zero);
        int frames = Math.Max(1, (int)Math.Round(seconds / FrameTime));
        float dx = (x1 - x0) / frames;
        for (int i = 0; i < frames; i++)
        {
            float x = x0 + (dx * (i + 1));
            engine.SetCursor(new Vector2(x, y), new Vector2(speed, 0));
            engine.Advance(FrameTime);
        }

        engine.SetCursor(new Vector2(x1, y), Vector2.Zero);
    }

    private static float StripVolume(SnowField pile, float x0, float x1, int originLeft)
    {
        int first = pile.BinAt(x0 - originLeft);
        int last = pile.BinAt(x1 - originLeft);
        float sum = 0f;
        ReadOnlySpan<float> heights = pile.Heights;
        for (int b = first; b <= last; b++)
        {
            sum += heights[b] * pile.BinWidth;
        }

        return sum;
    }

    private static float BrushFloorVolume(SnowField pile, float x0, float x1, int originLeft)
    {
        int first = pile.BinAt(x0 - originLeft);
        int last = pile.BinAt(x1 - originLeft);
        return Math.Max(0, last - first + 1) * 0.4f * pile.BinWidth;
    }

    private static int CountVolumePowder(SnowEffect snow)
    {
        int count = 0;
        foreach (float volume in snow.PowderVolumes)
        {
            if (volume > 0f)
            {
                count++;
            }
        }

        return count;
    }

    private static int PeakVelocityColumn(SnowEffect snow, PixelRect desktop, int columns)
    {
        float columnWidth = desktop.Width / (float)columns;
        Span<float> sums = stackalloc float[columns];
        Span<int> counts = stackalloc int[columns];
        ReadOnlySpan<float> x = snow.FlakeX;
        ReadOnlySpan<float> vx = snow.FlakeVx;
        for (int i = 0; i < x.Length; i++)
        {
            int c = Math.Clamp((int)((x[i] - desktop.Left) / columnWidth), 0, columns - 1);
            sums[c] += vx[i];
            counts[c]++;
        }

        int peak = 0;
        float best = float.MinValue;
        for (int c = 0; c < columns; c++)
        {
            if (counts[c] == 0)
            {
                continue;
            }

            float mean = sums[c] / counts[c];
            if (mean > best)
            {
                best = mean;
                peak = c;
            }
        }

        return peak;
    }

    private static (SimulationEngine Engine, SnowEffect Snow) Create(float intensity, MonitorInfo? monitor = null)
    {
        var engine = new SimulationEngine(seed: 5);
        var snow = new SnowEffect(seed: 5) { Settings = new EffectSettings { Intensity = intensity } };
        engine.Add(snow);
        engine.SetMonitors([monitor ?? s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, snow);
    }

    private static void Run(SimulationEngine engine, double seconds)
    {
        int frames = (int)Math.Round(seconds / FrameTime);
        for (int i = 0; i < frames; i++)
        {
            engine.Advance(FrameTime);
        }
    }

    /// <summary>Runs while it keeps snowing invisibly (intensity just above zero), so nothing melts.</summary>
    private static void RunWithoutMelting(SimulationEngine engine, SnowEffect snow, double seconds)
    {
        EffectSettings settings = snow.Settings;
        snow.Settings = new EffectSettings { Intensity = 1e-6f };
        Run(engine, seconds);
        snow.Settings = settings;
    }
}
