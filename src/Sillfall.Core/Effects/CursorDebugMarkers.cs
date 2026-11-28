using System.Numerics;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Rendering;

namespace Sillfall.Core.Effects;

/// <summary>
/// Diagnostic sprites for cursor alignment (snow v2.1). Drawn only when the host opts in via
/// <c>SILLFALL_DEBUG_CURSOR=1</c>. Uses existing shapes — no new shader. Zero cost when not called.
/// </summary>
public static class CursorDebugMarkers
{
    /// <summary>Environment variable that enables the overlay/sandbox cursor markers.</summary>
    public const string EnvironmentVariable = "SILLFALL_DEBUG_CURSOR";

    private static readonly Vector3 s_crossColor = new(1f, 0.15f, 0.1f);
    private static readonly Vector3 s_predictedColor = new(1f, 0.9f, 0.15f);
    private static readonly Vector3 s_wakeColor = new(0.2f, 0.45f, 1f);
    private static readonly Vector3 s_brushColor = new(0.2f, 0.9f, 0.3f);

    /// <summary>True when <see cref="EnvironmentVariable"/> is set to a non-empty, non-"0" value.</summary>
    public static bool IsEnabledByEnvironment()
    {
        string? value = Environment.GetEnvironmentVariable(EnvironmentVariable);
        return !string.IsNullOrWhiteSpace(value)
            && !string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Appends a red crosshair at <see cref="SimulationContext.Cursor"/>, a yellow disc at
    /// <see cref="SimulationContext.CursorPredicted"/>, and rings for flake wake (blue) and brush (green) radii.
    /// </summary>
    public static void Emit(RenderFrame frame, SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(context);

        float scale = MathF.Max(context.CursorScale, 1e-6f);
        Vector2 cursor = context.Cursor;
        Vector2 predicted = context.CursorPredicted;
        float wakeRadius = SnowEffect.CursorReach * scale;
        float brushRadius = SnowEffect.BrushRadius * scale;

        EmitCross(frame, cursor, 10f * scale, s_crossColor);
        frame.Add(new Sprite(
            predicted,
            new Vector2(3.5f * scale, 3.5f * scale),
            0f,
            SpriteShape.Disc,
            Sprite.Premultiply(s_predictedColor, 0.95f)));
        frame.Add(new Sprite(
            predicted,
            new Vector2(wakeRadius, wakeRadius),
            0f,
            SpriteShape.Ring,
            Sprite.Premultiply(s_wakeColor, 0.55f)));
        frame.Add(new Sprite(
            predicted,
            new Vector2(brushRadius, brushRadius),
            0f,
            SpriteShape.Ring,
            Sprite.Premultiply(s_brushColor, 0.7f)));
    }

    private static void EmitCross(RenderFrame frame, Vector2 center, float halfArm, Vector3 color)
    {
        Vector4 tint = Sprite.Premultiply(color, 0.95f);
        float thickness = MathF.Max(1.2f, halfArm * 0.12f);
        frame.Add(new Sprite(center, new Vector2(halfArm, thickness), 0f, SpriteShape.Rectangle, tint));
        frame.Add(new Sprite(center, new Vector2(thickness, halfArm), 0f, SpriteShape.Rectangle, tint));
    }
}
