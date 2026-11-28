using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Simulation;

namespace Sillfall.Core.Tests.Effects.Snow;

public class SnowFieldTests
{
    private const float Tolerance = 1e-3f;

    [Fact]
    public void Add_RaisesTheBinUnderThePosition()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 28, maxSlope: 2);

        field.Add(localX: 11, volume: 6);

        field.Heights[5].Should().Be(3f, "6 square pixels on a 2 px bin are 3 px high");
        field.Volume.Should().Be(6f);
    }

    [Fact]
    public void Add_AboveTheMaximumHeight_SpillsIntoTheNeighbours()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 10, maxSlope: 2);

        field.Add(localX: 10, volume: 30);

        field.Peak.Should().BeLessThanOrEqualTo(10f);
        field.Heights[5].Should().BePositive();
        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(30f, Tolerance);
    }

    [Fact]
    public void Add_WhenEverythingNearIsFull_ShedsTheRestAtTheNearerEnd()
    {
        var left = new SnowField(width: 8, binWidth: 2, maxHeight: 10, maxSlope: 2);
        var right = new SnowField(width: 8, binWidth: 2, maxHeight: 10, maxSlope: 2);

        left.Add(localX: 2, volume: 100);
        right.Add(localX: 7, volume: 90);

        left.Peak.Should().BeLessThanOrEqualTo(10f);
        (left.Volume + left.LeftShed + left.RightShed).Should().BeApproximately(100f, Tolerance);
        (right.Volume + right.LeftShed + right.RightShed).Should().BeApproximately(90f, Tolerance);
        (left.LeftShed + left.RightShed).Should().BePositive("overflow must leave the short field");
    }

    [Fact]
    public void Relax_KeepsTheAngleOfRepose()
    {
        var field = new SnowField(width: 200, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(localX: 100, volume: 56);

        for (int i = 0; i < 400; i++)
        {
            field.Relax();
        }

        ReadOnlySpan<float> h = field.Heights;
        ReadOnlySpan<float> slopes = field.Slopes;
        for (int i = 0; i < h.Length - 1; i++)
        {
            float allowed = (0.5f * (slopes[i] + slopes[i + 1])) + Tolerance;
            MathF.Abs(h[i] - h[i + 1]).Should().BeLessThanOrEqualTo(allowed, $"bins {i} and {i + 1}");
        }

        field.Peak.Should().BeLessThan(28f, "the spike spread into a heap");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(123)]
    public void Snow_IsConservedThroughEveryOperation(ulong seed)
    {
        // PLAN.md, section 4.2: volume before = volume after + what fell off (+ what melted).
        var random = new Pcg32(seed);
        var field = new SnowField(width: 157, binWidth: 2, maxHeight: 28, maxSlope: 2);
        double added = 0;
        double removed = 0;

        for (int step = 0; step < 3000; step++)
        {
            float volume = random.NextFloat(0f, 12f);
            field.Add(random.NextFloat(-10f, 170f), volume);
            added += volume;
            field.Relax();

            switch (step % 500)
            {
                case 100:
                    field.Resize(90 + random.NextInt(200));
                    break;
                case 200:
                    removed += field.Shed(random.NextInt(field.Count), 5, 0.6f);
                    break;
                case 300:
                    removed += field.Melt(dt: 0.5f, rate: 0.1f, linear: 0.2f);
                    break;
            }

            if (step % 50 == 0)
            {
                removed += field.LeftShed + field.RightShed;
                field.LeftShed = 0f;
                field.RightShed = 0f;
            }
        }

        double remaining = field.Volume + field.LeftShed + field.RightShed;
        (remaining + removed).Should().BeApproximately(added, added * 1e-4);
    }

    [Fact]
    public void Relax_AtTheEnds_PushesSnowOverTheEdge()
    {
        var field = new SnowField(width: 20, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(localX: 0, volume: 20);

        field.Relax();

        field.Heights[0].Should().BeLessThanOrEqualTo(2f);
        field.LeftShed.Should().BePositive();
    }

    [Fact]
    public void Melt_ReturnsWhatItTookAndEmptiesTheFieldOverTime()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Fill(20);
        float before = field.Volume;

        float melted = field.Melt(dt: 1f, rate: 0.08f, linear: 0.15f);

        (field.Volume + melted).Should().BeApproximately(before, before * 1e-5f);
        for (int i = 0; i < 60; i++)
        {
            field.Melt(dt: 1f, rate: 0.08f, linear: 0.15f);
        }

        field.Volume.Should().Be(0f);
    }

    [Fact]
    public void Resize_KeepsTheVolume()
    {
        var field = new SnowField(width: 300, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Fill(12);
        float before = field.Volume;

        field.Resize(480);
        field.Volume.Should().BeApproximately(before, before * 1e-4f);
        field.Count.Should().Be(240);

        field.Resize(150);
        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(before, before * 1e-4f);
        field.Peak.Should().BeLessThanOrEqualTo(28f);
    }

    [Fact]
    public void Fill_IsAlreadyAtRest()
    {
        var field = new SnowField(width: 200, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.LeftEnd = SnowEndKind.Wall;
        field.RightEnd = SnowEndKind.Wall;
        field.Fill(16);
        float before = field.Volume;

        field.Relax();

        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(before, 1f);
        field.LeftShed.Should().Be(0f);
        field.RightShed.Should().Be(0f);
        field.Heights[field.Count / 2].Should().BeApproximately(MathF.Min(16f, field.EffectiveCapacity(field.Count / 2)), 0.5f);
    }

    [Fact]
    public void TakeAll_EmptiesEverything()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 10, maxSlope: 2);
        field.Add(10, 40);

        float taken = field.TakeAll();

        taken.Should().BeApproximately(40f, Tolerance);
        field.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Lift_RemovesAtMostWhatIsThere_AndReturnsVolume()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(localX: 10, volume: 10);
        field.IsBare.Should().BeFalse();

        float taken = field.Lift(5, height: 100);

        taken.Should().BeApproximately(10f, Tolerance);
        field.Heights[5].Should().Be(0f);
        field.IsBare.Should().BeFalse("lifting does not mark the field bare");
        field.Lift(5, height: 1f).Should().Be(0f);
    }

    [Fact]
    public void Lift_ThenAdd_RestoresTheOriginalVolume()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(localX: 20, volume: 16);
        float before = field.Volume;

        float lifted = field.Lift(field.BinAt(20), height: 3f);
        field.Add(20, lifted);

        field.Volume.Should().BeApproximately(before, Tolerance);
        lifted.Should().BeApproximately(6f, Tolerance, "3 px × 2 px bin");
    }

    [Fact]
    public void AddSpread_KeepsTheVolume()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.AddSpread(localX: 50, volume: 12);
        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(12f, Tolerance);
        field.Heights[field.BinAt(50)].Should().BeGreaterThan(field.Heights[field.BinAt(40)]);
    }

    [Fact]
    public void Creep_KeepsTheVolume()
    {
        var field = new SnowField(width: 40, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(10, 4);
        field.Add(12, 1);
        float before = field.Volume;
        field.Relax(passes: 4, dt: 0.5f);
        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(before, Tolerance);
    }

    [Fact]
    public void Advect_KeepsTheVolume()
    {
        var field = new SnowField(width: 80, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Fill(8);
        float before = field.Volume + field.LeftShed + field.RightShed;
        field.Advect(3f);
        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(before, before * 1e-4f);
    }

    [Fact]
    public void Capacity_IsStableForTheSameSurface_AndDiffersBetweenSurfaces()
    {
        var a = new SnowField(width: 400, binWidth: 2, maxHeight: 42, maxSlope: 2, seed: 11);
        var b = new SnowField(width: 400, binWidth: 2, maxHeight: 42, maxSlope: 2, seed: 11);
        var c = new SnowField(width: 400, binWidth: 2, maxHeight: 42, maxSlope: 2, seed: 99);
        a.Capacities.ToArray().Should().Equal(b.Capacities.ToArray());
        a.Capacities[10].Should().NotBe(c.Capacities[10]);
    }

    [Fact]
    public void SqueezeToCeiling_NeverExceedsTheGap()
    {
        var field = new SnowField(width: 40, binWidth: 2, maxHeight: 42, maxSlope: 2);
        field.Fill(30);
        float[] ceiling = new float[field.Count];
        float[] exposure = new float[field.Count];
        Array.Fill(ceiling, 19f);
        Array.Fill(exposure, 0.2f);
        float before = field.Volume;
        field.SetGeometry(ceiling, exposure, SnowEndKind.Open, SnowEndKind.Open);
        field.Peak.Should().BeLessThanOrEqualTo(19f + Tolerance);
        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(before, before * 1e-4f);
    }

    [Fact]
    public void ResizeAnchored_FromTheRight_KeepsSnowInPlace()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(20, 10);
        float h = field.Heights[10];
        field.ResizeAnchored(newLeft: 0, newRight: 60, oldLeft: 0, oldRight: 100);
        field.Width.Should().Be(60);
        field.Heights[10].Should().BeApproximately(h, Tolerance);
        (field.Volume + field.LeftShed + field.RightShed).Should().BeApproximately(10f, Tolerance);
    }
}
