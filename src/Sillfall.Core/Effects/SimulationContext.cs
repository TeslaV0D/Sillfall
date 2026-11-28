using System.Numerics;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
using Sillfall.Core.Simulation;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Effects;

/// <summary>
/// The world as the effects see it during a step: monitors, windows, surfaces, wind, cursor and time.
/// One instance is reused for the lifetime of the engine.
/// </summary>
public sealed class SimulationContext
{
    public SimulationContext(uint seed = 1)
    {
        Wind = new Wind(seed);
    }

    public IReadOnlyList<MonitorInfo> Monitors { get; internal set; } = [];

    /// <summary>Windows in z-order, topmost first.</summary>
    public WindowSnapshot Windows { get; } = new();

    /// <summary>Visible surfaces of <see cref="Windows"/> on <see cref="Monitors"/>.</summary>
    public SurfaceSet Surfaces { get; } = new();

    /// <summary>Lookup for "where does a falling particle land".</summary>
    public SurfaceIndex SurfaceIndex { get; } = new();

    public Wind Wind { get; }

    /// <summary>Cursor position in desktop pixels.</summary>
    public Vector2 Cursor { get; internal set; }

    /// <summary>
    /// Cursor position on the previous <see cref="SimulationEngine.SetCursor"/> sample. Brush paths sweep the
    /// capsule from here to <see cref="CursorPredicted"/> so a fast flick does not skip bins between frames.
    /// </summary>
    public Vector2 CursorPrevious { get; internal set; }

    /// <summary>
    /// Latency-compensated cursor for snow wake and brushing: <c>Cursor + Velocity * CursorLatency</c>, capped.
    /// Equals <see cref="Cursor"/> while the pointer is still. Tune <see cref="SimulationEngine.CursorLatency"/>
    /// on hardware (snow v2.1 estimate).
    /// </summary>
    public Vector2 CursorPredicted { get; internal set; }

    /// <summary>Cursor velocity in pixels per second.</summary>
    public Vector2 CursorVelocity { get; internal set; }

    /// <summary>
    /// Scale of the monitor that contains the cursor (<c>Dpi / 96</c>), or <see cref="PixelScale"/> when none does.
    /// Cursor radii and speed caps use this; other effect sizes stay on <see cref="PixelScale"/>.
    /// </summary>
    public float CursorScale { get; internal set; } = 1f;

    /// <summary>Simulated time in seconds.</summary>
    public double Time { get; internal set; }

    /// <summary>Union of all monitor bounds: where things can be seen at all.</summary>
    public Geometry.PixelRect DesktopBounds { get; internal set; }

    /// <summary>
    /// Physical pixels per device-independent pixel, from the primary monitor (1 at 100 %, 2 at 200 %).
    /// Effects multiply sizes, distances and speeds with it, so they look the same at every scaling.
    /// </summary>
    public float PixelScale { get; internal set; } = 1f;

    /// <summary>Per monitor (same order as <see cref="Monitors"/>): windows fill it completely.</summary>
    internal bool[] CoveredMonitors { get; set; } = [];

    /// <summary>Number of monitors that windows fill completely (<see cref="IsMonitorCovered"/>).</summary>
    public int CoveredMonitorCount { get; internal set; }

    /// <summary>
    /// Whether windows fill monitor <paramref name="index"/> completely: a maximized or full-screen window, or several
    /// windows without a free spot between them (<see cref="MonitorCoverage"/>). Such a monitor shows no weather.
    /// </summary>
    public bool IsMonitorCovered(int index) => index >= 0 && index < CoveredMonitors.Length && CoveredMonitors[index];

    /// <summary>Whether the point lies on a monitor that windows fill completely.</summary>
    public bool IsCoveredAt(float x, float y)
    {
        int px = (int)MathF.Floor(x);
        int py = (int)MathF.Floor(y);
        for (int i = 0; i < Monitors.Count; i++)
        {
            if (Monitors[i].Bounds.Contains(px, py))
            {
                return IsMonitorCovered(i);
            }
        }

        return false;
    }
}
