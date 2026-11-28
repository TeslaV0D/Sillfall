using Sillfall.Core.Desktop;
using Sillfall.Core.Geometry;

namespace Sillfall.Core.Surfaces;

/// <summary>
/// Decides whether windows fill a monitor completely: a maximized or full-screen window, or several windows that leave
/// no free pixel of the work area between them. The weather has no room there, so such a monitor shows none of it
/// (not even on the taskbar). Geometry only, every window counts whatever its z-order.
/// <para>
/// Slivers up to <see cref="Tolerance"/> pixels (at 100 %) between windows or along the edges still count as covered:
/// snapped windows and DWM frames leave them, and nothing can be seen in them anyway.
/// </para>
/// Reusable and allocation-free once its buffers have grown to the number of windows.
/// </summary>
public sealed class MonitorCoverage
{
    /// <summary>Widest gap in pixels at 100 % that still counts as covered.</summary>
    public const int Tolerance = 2;

    private int[] _edges = new int[32];
    private int[] _starts = new int[16];
    private int[] _ends = new int[16];

    /// <summary>Whether <paramref name="windows"/> leave no free spot in <paramref name="area"/>.</summary>
    /// <param name="area">The monitor's work area (or its bounds when it has none).</param>
    /// <param name="windows">The windows, in any order.</param>
    /// <param name="scale">The monitor's scale factor (1 at 100 %).</param>
    public bool IsCovered(PixelRect area, ReadOnlySpan<TrackedWindow> windows, float scale)
    {
        int tolerance = Math.Max(1, (int)MathF.Round(Tolerance * scale));
        var inner = new PixelRect(area.Left + tolerance, area.Top + tolerance, area.Right - tolerance, area.Bottom - tolerance);
        if (inner.IsEmpty || windows.IsEmpty)
        {
            return false;
        }

        // The common case: one window (maximized, full screen) covers it all.
        foreach (TrackedWindow window in windows)
        {
            PixelRect bounds = window.Bounds;
            if (bounds.Left <= inner.Left && bounds.Top <= inner.Top && bounds.Right >= inner.Right && bounds.Bottom >= inner.Bottom)
            {
                return true;
            }
        }

        // Otherwise sweep over vertical slabs between window edges: each slab must be covered from top to bottom.
        int edgeCount = 0;
        Push(ref _edges, ref edgeCount, inner.Left);
        Push(ref _edges, ref edgeCount, inner.Right);
        foreach (TrackedWindow window in windows)
        {
            PixelRect bounds = window.Bounds;
            if (!Overlaps(bounds, inner))
            {
                continue;
            }

            if (bounds.Left > inner.Left)
            {
                Push(ref _edges, ref edgeCount, bounds.Left);
            }

            if (bounds.Right < inner.Right)
            {
                Push(ref _edges, ref edgeCount, bounds.Right);
            }
        }

        Sort(_edges.AsSpan(0, edgeCount));
        for (int e = 0; e + 1 < edgeCount; e++)
        {
            int x0 = _edges[e];
            int x1 = _edges[e + 1];

            // Equal edges make empty slabs; a narrow slab is a sliver between two windows.
            if (x1 - x0 <= tolerance)
            {
                continue;
            }

            if (!IsSlabCovered(x0, x1, inner, windows, tolerance))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Overlaps(PixelRect a, PixelRect b) =>
        a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    private static void Push(ref int[] buffer, ref int count, int value)
    {
        if (count == buffer.Length)
        {
            Array.Resize(ref buffer, buffer.Length * 2);
        }

        buffer[count++] = value;
    }

    /// <summary>Insertion sort: a handful of values, no allocation, no comparer.</summary>
    private static void Sort(Span<int> values)
    {
        for (int i = 1; i < values.Length; i++)
        {
            int value = values[i];
            int j = i - 1;
            while (j >= 0 && values[j] > value)
            {
                values[j + 1] = values[j];
                j--;
            }

            values[j + 1] = value;
        }
    }

    private bool IsSlabCovered(int x0, int x1, PixelRect inner, ReadOnlySpan<TrackedWindow> windows, int tolerance)
    {
        int count = 0;
        foreach (TrackedWindow window in windows)
        {
            PixelRect bounds = window.Bounds;
            if (bounds.Left > x0 || bounds.Right < x1)
            {
                continue;
            }

            int start = Math.Max(bounds.Top, inner.Top);
            int end = Math.Min(bounds.Bottom, inner.Bottom);
            if (end <= start)
            {
                continue;
            }

            if (count == _starts.Length)
            {
                Array.Resize(ref _starts, _starts.Length * 2);
                Array.Resize(ref _ends, _ends.Length * 2);
            }

            // Insert sorted by start.
            int j = count - 1;
            while (j >= 0 && _starts[j] > start)
            {
                _starts[j + 1] = _starts[j];
                _ends[j + 1] = _ends[j];
                j--;
            }

            _starts[j + 1] = start;
            _ends[j + 1] = end;
            count++;
        }

        int reach = inner.Top;
        for (int i = 0; i < count; i++)
        {
            if (_starts[i] > reach + tolerance)
            {
                return false;
            }

            reach = Math.Max(reach, _ends[i]);
        }

        return reach >= inner.Bottom - tolerance;
    }
}
