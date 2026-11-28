using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.Simulation;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Surfaces;
using Sillfall.Core.Visitors;

namespace Sillfall.Core.Tests.SnowPlay;

public class SnowLedgerTests
{
    private const double FrameTime = 1.0 / 60;

    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(400, 300, 1000, 500));

    [Theory]
    [InlineData(1UL)]
    [InlineData(7UL)]
    [InlineData(99UL)]
    public void Soak_RandomPlay_ConservesMassWithinHalfAPercent(ulong seed)
    {
        var random = new Pcg32(seed);
        (SimulationEngine engine, SnowEffect snow, SnowBodySystem bodies, VisitorSystem visitors) = Create(seed);
        snow.Frozen = true;
        snow.Fill(engine.Context, 18f);

        for (int step = 0; step < 5000; step++)
        {
            switch (random.NextInt(10))
            {
                case 0:
                    snow.Settings = new EffectSettings { Intensity = 0.4f };
                    break;
                case 1:
                    snow.Settings = new EffectSettings { Intensity = 0f };
                    break;
                case 2:
                    bodies.SpawnBallOnPile(new SurfaceKey(s_window.Id, SurfaceEdge.Top), random.NextFloat(40f, 960f), 8f, user: true, engine.Context);
                    break;
                case 3 when bodies.BallCount > 0:
                    int id = bodies.BallAt(0).Id;
                    if (random.NextFloat() < 0.5f)
                    {
                        bodies.Crumble(id);
                    }
                    else
                    {
                        bodies.PickUpBall(id);
                        bodies.ReleaseHeld(throwIt: true, new Vector2(random.NextFloat(-400f, 400f), random.NextFloat(-800f, -100f)));
                    }

                    break;
                case 4:
                    visitors.SpawnAt(VisitorKind.Frostl, engine.Context, new SurfaceKey(s_window.Id, SurfaceEdge.Top), 700, VisitorTask.Steal);
                    break;
                case 5:
                    engine.SetWindows(WindowSnapshot.Of(engine.Context.Time + 0.05, s_window with
                    {
                        Bounds = PixelRect.FromSize(400 + random.NextInt(40) - 20, 300, 1000, 500),
                    }));
                    break;
                case 6:
                    engine.SetWindows(WindowSnapshot.Of(engine.Context.Time + 0.05, s_window with
                    {
                        Bounds = PixelRect.FromSize(400, 300, 800 + random.NextInt(300), 500),
                    }));
                    engine.SetWindows(WindowSnapshot.Of(engine.Context.Time + 0.1, s_window));
                    break;
                case 7:
                    snow.Frozen = false;
                    snow.RainIntensity = 0.4f;
                    break;
                case 8:
                    snow.Frozen = true;
                    snow.RainIntensity = 0f;
                    break;
            }

            engine.Advance(FrameTime);

            if (step % 400 == 399)
            {
                engine.SetWindows(WindowSnapshot.Of(engine.Context.Time + 0.02));
                engine.Advance(FrameTime);
                engine.SetWindows(WindowSnapshot.Of(engine.Context.Time + 0.04, s_window));
            }
        }

        float accounted = Accounted(snow);
        float added = snow.Ledger.AddedVolume;
        added.Should().BePositive();
        accounted.Should().BeApproximately(added, added * 0.005f, "mass conservation is the M15 gate: 0.5 % of added");
    }

    [Fact]
    public void TakeThenDeposit_KeepsTheLedgerBalanced()
    {
        (SimulationEngine engine, SnowEffect snow, _, _) = Create(3);
        snow.Frozen = true;
        snow.Fill(engine.Context, 16f);
        float added = snow.Ledger.AddedVolume;
        var key = new SurfaceKey(s_window.Id, SurfaceEdge.Top);

        float taken = snow.Take(key, 500, 12, 8);
        snow.Deposit(key, 520, taken, spread: 1f);

        Accounted(snow).Should().BeApproximately(added, added * 0.005f);
        taken.Should().BePositive();
    }

    [Fact]
    public void Fill_BooksAddedVolume()
    {
        (SimulationEngine engine, SnowEffect snow, _, _) = Create(2);
        snow.Fill(engine.Context, 12f);
        snow.Ledger.AddedVolume.Should().BeApproximately(snow.LyingVolume, snow.LyingVolume * 0.01f);
    }

    private static float Accounted(SnowEffect snow) =>
        snow.LyingVolume + snow.FallingVolume + snow.PowderVolume + snow.BrushVolumeDebt + snow.Ledger.AirAndBooks;

    private static (SimulationEngine Engine, SnowEffect Snow, SnowBodySystem Bodies, VisitorSystem Visitors) Create(ulong seed)
    {
        var engine = new SimulationEngine(seed: (uint)seed);
        var snow = new SnowEffect(seed) { Settings = new EffectSettings { Intensity = 0f } };
        var bodies = new SnowBodySystem(seed) { SnowWorld = snow };
        var visitors = new VisitorSystem(seed) { SnowWorld = snow, Bodies = bodies };
        bodies.Visitors = visitors;
        engine.Add(snow);
        engine.Add(bodies);
        engine.Add(visitors);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        return (engine, snow, bodies, visitors);
    }
}
