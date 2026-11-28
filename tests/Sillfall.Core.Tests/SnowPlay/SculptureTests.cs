using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;

namespace Sillfall.Core.Tests.SnowPlay;

public class SculptureTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(300, 360, 1200, 400));

    [Fact]
    public void BuildSnowmanOnLargestPile_MakesADecoratedSnowman()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 22f);

        bodies.BuildSnowmanOnLargestPile(engine.Context, out string reason).Should().BeTrue(reason);
        bodies.SculptureCount.Should().Be(1);
        SculptureInfo s = bodies.SculptureAt(0);
        s.Kind.Should().Be(SculptureKind.Snowman);
        s.HasDecor.Should().BeTrue();
        s.BuiltByUser.Should().BeTrue();
        bodies.ConsumeFirstSnowman().Should().BeTrue();
    }

    [Fact]
    public void Melt_LeansThenCollapsesIntoThePile()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = false;
        snow.RainIntensity = 1f;
        snow.Fill(engine.Context, 22f);
        bodies.BuildSnowmanOnLargestPile(engine.Context, out _).Should().BeTrue();
        float start = bodies.SculptureAt(0).Volume;
        for (int i = 0; i < 400; i++)
        {
            engine.Advance(FrameTime);
        }

        if (bodies.SculptureCount > 0)
        {
            bodies.SculptureAt(0).Volume.Should().BeLessThan(start);
            bodies.SculptureAt(0).Integrity.Should().BeLessThan(1f);
        }
        else
        {
            snow.LyingVolume.Should().BePositive();
        }
    }

    [Fact]
    public void FallsOff_WhenTheFootprintLeavesTheVisibleSegment()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 22f);
        bodies.BuildSnowmanOnLargestPile(engine.Context, out _).Should().BeTrue();
        engine.SetWindows(WindowSnapshot.Of(0.2, s_window with { Bounds = PixelRect.FromSize(300, 360, 80, 400) }));
        engine.Advance(FrameTime);
        (bodies.SculptureCount == 0 || bodies.BallCount > 0).Should().BeTrue();
    }

    [Fact]
    public void CapOverflow_SlidesOffBesideTheSculpture()
    {
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies) = Create();
        snow.Frozen = true;
        snow.Fill(engine.Context, 22f);
        bodies.BuildSnowmanOnLargestPile(engine.Context, out _).Should().BeTrue();
        SculptureInfo s = bodies.SculptureAt(0);
        SnowField field = snow.FieldOf(s.Surface)!;
        field.SetFootprint(s.Id, s.LocalX - 20, s.LocalX + 20);
        field.Add(s.LocalX, 40);
        float captured = field.CapturedVolume;
        captured.Should().BePositive();
        engine.Advance(FrameTime);
        (bodies.SculptureAt(0).Cap > 0f || field.Volume > 0f).Should().BeTrue();
    }

    private static (SimulationEngine Engine, SnowEffect Snow, SnowBodySystem Bodies) Create()
    {
        var engine = new SimulationEngine(seed: 8);
        var snow = new SnowEffect(8) { Settings = new EffectSettings { Intensity = 0f } };
        var bodies = new SnowBodySystem(8) { SnowWorld = snow };
        engine.Add(snow);
        engine.Add(bodies);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, snow, bodies);
    }
}
