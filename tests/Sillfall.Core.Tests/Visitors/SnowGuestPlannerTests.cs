using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Visitors;

namespace Sillfall.Core.Tests.Visitors;

public class SnowGuestPlannerTests
{
    private static readonly MonitorInfo s_monitor = new(
        @"\\.\DISPLAY1", PixelRect.FromSize(0, 0, 1920, 1080), PixelRect.FromSize(0, 0, 1920, 1032), MonitorInfo.DefaultDpi, IsPrimary: true);

    private static readonly TrackedWindow s_window = new(7, PixelRect.FromSize(200, 300, 1400, 500));

    [Fact]
    public void HasSnowLoad_NeedsATallFloorOrAWideWindowPile()
    {
        (SimulationEngine engine, SnowEffect snow) = World(fill: 0f);
        SnowGuestPlanner.HasSnowLoad(snow, engine.Context.PixelScale).Should().BeFalse();
        snow.Fill(engine.Context, 20f);
        SnowGuestPlanner.HasSnowLoad(snow, engine.Context.PixelScale).Should().BeTrue();
    }

    [Theory]
    [InlineData(11, 30, false)]
    [InlineData(12, 1, true)]
    [InlineData(12, 31, true)]
    [InlineData(1, 1, false)]
    public void Nordwin_OnlyInDecember(int month, int day, bool december)
    {
        var planner = new SnowGuestPlanner(seed: 11) { Today = new DateOnly(2026, month, day) };
        planner.IsDecember.Should().Be(december);
        (SimulationEngine engine, SnowEffect snow) = World(fill: 24f);
        bool sawNordwin = false;
        for (int i = 0; i < 400; i++)
        {
            (VisitorKind kind, _) = planner.Choose(snow, engine.Context.PixelScale, sculptures: 0, collected: null);
            if (kind == VisitorKind.Nordwin)
            {
                sawNordwin = true;
                break;
            }
        }

        sawNordwin.Should().Be(december);
    }

    [Fact]
    public void Cooldown_BlocksTheNextGuest()
    {
        var planner = new SnowGuestPlanner(seed: 3) { Today = new DateOnly(2026, 12, 15) };
        (SimulationEngine engine, SnowEffect snow) = World(fill: 24f);
        planner.NotifyGuestLeft(100);
        for (double t = 130; t < 100 + SnowGuestPlanner.Cooldown; t += SnowGuestPlanner.CheckInterval)
        {
            planner.IsDue(t, snow, engine.Context.PixelScale, sculptures: 0, visitors: 0, VisitorFrequency.Often).Should().BeFalse();
        }

        planner.ResetCooldown();
        bool due = false;
        for (double t = 400; t < 400 + (SnowGuestPlanner.CheckInterval * 40); t += SnowGuestPlanner.CheckInterval)
        {
            if (planner.IsDue(t, snow, engine.Context.PixelScale, sculptures: 0, visitors: 0, VisitorFrequency.Often))
            {
                due = true;
                break;
            }
        }

        due.Should().BeTrue("after the cooldown a guest is due within a few checks at Often");
    }

    [Fact]
    public void Never_AndDisabled_NeverPlan()
    {
        var planner = new SnowGuestPlanner();
        (SimulationEngine engine, SnowEffect snow) = World(fill: 24f);
        planner.IsDue(1e6, snow, engine.Context.PixelScale, 0, 0, VisitorFrequency.Never).Should().BeFalse();
        planner.SnowGuestsEnabled = false;
        planner.IsDue(1e6, snow, engine.Context.PixelScale, 0, 0, VisitorFrequency.Often).Should().BeFalse();
    }

    [Fact]
    public void Capacity_BlocksBuilders()
    {
        var planner = new SnowGuestPlanner(seed: 7) { Today = new DateOnly(2026, 12, 1) };
        (SimulationEngine engine, SnowEffect snow) = World(fill: 24f);
        bool sawBuilder = false;
        for (int i = 0; i < 200; i++)
        {
            (VisitorKind kind, VisitorTask task) = planner.Choose(snow, engine.Context.PixelScale, sculptures: SnowPlayConstants.MaxSculptures, collected: null);
            if (task is not (VisitorTask.None or VisitorTask.Steal) || kind is VisitorKind.Brockel or VisitorKind.Nordwin or VisitorKind.Tuck)
            {
                if (task != VisitorTask.Steal)
                {
                    sawBuilder = true;
                }
            }
        }

        sawBuilder.Should().BeFalse("full sculpture capacity only allows Frostl");
    }

    [Fact]
    public void NormalScheduler_NeverPicksSnowGuests()
    {
        var scheduler = new VisitorScheduler(seed: 9);
        var mood = new WeatherMood(0, 1, 0, 0, 0, 0, 0);
        for (int i = 0; i < 500; i++)
        {
            VisitorCatalog.IsSnowGuest(scheduler.Choose(mood)).Should().BeFalse();
        }
    }

    private static (SimulationEngine Engine, SnowEffect Snow) World(float fill)
    {
        var engine = new SimulationEngine(1);
        var snow = new SnowEffect(1) { Settings = new EffectSettings { Intensity = 0f } };
        engine.Add(snow);
        engine.SetMonitors([s_monitor]);
        engine.SetWindows(WindowSnapshot.Of(0, s_window));
        if (fill > 0f)
        {
            snow.Fill(engine.Context, fill);
        }

        return (engine, snow);
    }
}
