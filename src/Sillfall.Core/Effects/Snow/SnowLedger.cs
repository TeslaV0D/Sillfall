namespace Sillfall.Core.Effects.Snow;

/// <summary>
/// Mass books for snow play (ADR-0020). Every pixel² that guests or the user move must stay accounted for:
/// <c>Added == lying + falling + powder + brush debt + melted + blown away + bodies + sacks + carried away + sculpture melted</c>
/// (tolerance 0.5 % of added). Owned by <see cref="SnowEffect"/>; everyone writes through <see cref="ISnowWorld.Ledger"/>.
/// </summary>
public struct SnowLedger
{
    /// <summary>Snow introduced into the world (flake landings, <see cref="SnowEffect.Fill"/>), in square pixels.</summary>
    public float AddedVolume { get; set; }

    /// <summary>Volume melted off fields, in square pixels.</summary>
    public float MeltedVolume { get; set; }

    /// <summary>Volume that left the desktop or timed out as spindrift, in square pixels.</summary>
    public float BlownAwayVolume { get; set; }

    /// <summary>Loose balls, sculptures (body + cap) and the ball the user or a guest holds, in square pixels.</summary>
    public float BodyVolume { get; set; }

    /// <summary>Snow in Frostl's sack (on him or dropped as a sack body), in square pixels.</summary>
    public float SackVolume { get; set; }

    /// <summary>Snow Frostl left the desktop with, in square pixels.</summary>
    public float CarriedAwayVolume { get; set; }

    /// <summary>Volume melted off sculptures, in square pixels. May be booked into <see cref="MeltedVolume"/> instead.</summary>
    public float SculptureMeltedVolume { get; set; }

    /// <summary>
    /// Everything still in the books besides what lies on fields. Compare with <see cref="AddedVolume"/> plus
    /// lying volume (fields + sheds + captured).
    /// </summary>
    public readonly float AirAndBooks =>
        MeltedVolume + BlownAwayVolume + BodyVolume + SackVolume + CarriedAwayVolume + SculptureMeltedVolume;

    /// <summary>Clears every counter. Tests and <see cref="SnowEffect.Fill"/> after a reset.</summary>
    public void Clear()
    {
        AddedVolume = 0f;
        MeltedVolume = 0f;
        BlownAwayVolume = 0f;
        BodyVolume = 0f;
        SackVolume = 0f;
        CarriedAwayVolume = 0f;
        SculptureMeltedVolume = 0f;
    }
}
