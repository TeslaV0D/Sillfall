using Sillfall.Core.Effects.Snow;

namespace Sillfall.Core.Tests.Effects.Snow;

public class SnowFieldOccupancyTests
{
    private const float Tolerance = 1e-3f;

    [Fact]
    public void Take_OverARange_LiftsSeveralBinsAndKeepsTheBooks()
    {
        var field = new SnowField(width: 100, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Fill(10);
        float before = field.Volume;

        float taken = field.Take(localX: 50, radius: 6, maxDepth: 4);

        taken.Should().BePositive();
        (field.Volume + taken).Should().BeApproximately(before, Tolerance);
        field.IsBare.Should().BeFalse();
    }

    [Fact]
    public void OccupiedBins_ActLikeAWall_ForRelax()
    {
        var field = new SnowField(width: 80, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(20, 20);
        field.SetFootprint(bodyId: 1, localLeft: 38, localRight: 42);
        float occupied = field.Heights[field.BinAt(40)];

        for (int i = 0; i < 40; i++)
        {
            field.Relax();
        }

        field.Heights[field.BinAt(40)].Should().BeApproximately(occupied, Tolerance, "snow does not flow under the footprint");
        field.IsOccupied(field.BinAt(40)).Should().BeTrue();
    }

    [Fact]
    public void DepositOntoOccupiedBin_GoesToCapturedVolume()
    {
        var field = new SnowField(width: 80, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.SetFootprint(bodyId: 3, localLeft: 18, localRight: 22);

        field.Add(20, 8);

        field.CapturedVolume.Should().BeApproximately(8f, Tolerance);
        field.Volume.Should().Be(0f);
        field.DrainCaptured().Should().BeApproximately(8f, Tolerance);
        field.CapturedVolume.Should().Be(0f);
    }

    [Fact]
    public void ClearFootprint_AllowsSnowToFlowAgain()
    {
        var field = new SnowField(width: 80, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.SetFootprint(1, 18, 22);
        field.Add(20, 6);
        field.DrainCaptured();
        field.ClearFootprint(1);

        field.Add(20, 6);
        field.Volume.Should().BeApproximately(6f, Tolerance);
        field.CapturedVolume.Should().Be(0f);
    }

    [Fact]
    public void PeakInRange_ReturnsTheHighestBin()
    {
        var field = new SnowField(width: 40, binWidth: 2, maxHeight: 28, maxSlope: 2);
        field.Add(10, 8);
        field.Add(20, 4);
        field.PeakInRange(8, 22).Should().BeGreaterThan(field.PeakInRange(18, 22) - Tolerance);
    }
}
