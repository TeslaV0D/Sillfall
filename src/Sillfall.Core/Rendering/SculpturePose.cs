using Sillfall.Core.SnowPlay;
using Sillfall.Core.Visitors;

namespace Sillfall.Core.Rendering;

/// <summary>
/// One snow sculpture as the renderer draws it: kind, anchor, part radii, tilt, melt and decor flags.
/// Data only, so Direct2D and the overlay host need no simulation code (ADR-0020).
/// </summary>
public struct SculpturePose
{
    public int Id { get; set; }

    public SculptureKind Kind { get; set; }

    /// <summary>Feet / base centre, in desktop pixels.</summary>
    public float X { get; set; }

    public float Y { get; set; }

    /// <summary>Radii of up to four disc parts, bottom to top, in pixels. Unused slots are 0.</summary>
    public float Radius0 { get; set; }

    public float Radius1 { get; set; }

    public float Radius2 { get; set; }

    public float Radius3 { get; set; }

    /// <summary>Half-width of a profile (igloo, castle, wall, sleigh), in pixels.</summary>
    public float HalfWidth { get; set; }

    /// <summary>Height of a profile, in pixels.</summary>
    public float Height { get; set; }

    /// <summary>Lean in radians (melt, tipping).</summary>
    public float Tilt { get; set; }

    /// <summary>0 intact to 1 fully melted.</summary>
    public float Melt { get; set; }

    /// <summary>Cap thickness on the top, in pixels.</summary>
    public float Cap { get; set; }

    /// <summary>Opacity, 0 to 1.</summary>
    public float Alpha { get; set; }

    /// <summary>Carrot, coal eyes, twig arms, hat (snowman family).</summary>
    public bool HasDecor { get; set; }

    /// <summary>Carrot still attached (falls off below 35 % volume).</summary>
    public bool HasCarrot { get; set; }

    /// <summary>Hat still attached.</summary>
    public bool HasHat { get; set; }

    /// <summary>Which visitor an <see cref="SculptureKind.Effigy"/> copies.</summary>
    public VisitorKind EffigyOf { get; set; }

    /// <summary>Window the sculpture belongs to, for occlusion. 0 = floor / in flight.</summary>
    public long HomeWindow { get; set; }

    /// <summary>Thrown or falling: drawn over every window, like shed clumps.</summary>
    public bool InFlight { get; set; }
}
