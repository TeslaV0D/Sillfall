using Sillfall.Core.Visitors;

namespace Sillfall.Platform.Overlay;

/// <summary>A visitor was collected: who, and the weather at that moment (for the points).</summary>
public sealed class VisitorCollectedEventArgs(VisitorKind kind, WeatherMood mood, float sackFill = 0f) : EventArgs
{
    public VisitorKind Kind { get; } = kind;

    public WeatherMood Mood { get; } = mood;

    /// <summary>Frostl's sack fill 0..1 at collect time.</summary>
    public float SackFill { get; } = sackFill;
}
