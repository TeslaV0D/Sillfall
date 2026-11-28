using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sillfall.Core.Previews;

/// <summary>
/// A reproducible scene for previews and golden images: one monitor, some windows, effect settings,
/// wind, scripted window moves and the times at which frames are captured. Stored as JSON.
/// </summary>
public sealed record PreviewScene
{
    public string Name { get; set; } = "scene";

    public uint Seed { get; set; } = 1;

    public PreviewMonitor Monitor { get; set; } = new();

    /// <summary>Windows in z-order, topmost first.</summary>
    public IReadOnlyList<PreviewWindow> Windows { get; set; } = [];

    public PreviewEffects Effects { get; set; } = new();

    public PreviewWind Wind { get; set; } = new();

    /// <summary>Draws the surface debug layer on top.</summary>
    public bool ShowSurfaces { get; set; }

    /// <summary>Simulated frames per second. Frames are spaced evenly, independent of the real time.</summary>
    public int FrameRate { get; set; } = 60;

    /// <summary>Simulated times in seconds at which a frame is captured.</summary>
    public IReadOnlyList<double> Captures { get; set; } = [];

    /// <summary>Window moves at given times, for example to shake a window or close it.</summary>
    public IReadOnlyList<PreviewEvent> Events { get; set; } = [];

    /// <summary>Length of the scene: the last capture.</summary>
    [JsonIgnore]
    public double Duration => Captures.Count == 0 ? 0 : Captures.Max();

    public static PreviewScene Parse(string json) =>
        JsonSerializer.Deserialize(json, PreviewSceneJsonContext.Default.PreviewScene)
        ?? throw new JsonException("The scene file is empty.");

    public string ToJson() => JsonSerializer.Serialize(this, PreviewSceneJsonContext.Default.PreviewScene);
}

public sealed record PreviewMonitor
{
    public int Width { get; set; } = 960;

    public int Height { get; set; } = 540;

    /// <summary>Height of a taskbar at the bottom. The floor lies on top of it.</summary>
    public int Taskbar { get; set; } = 40;

    /// <summary>DPI scale, 1 for 100 %.</summary>
    public float Scale { get; set; } = 1f;
}

public sealed record PreviewWindow
{
    public long Id { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public bool Maximized { get; set; }
}

public sealed record PreviewEffects
{
    /// <summary>Calibration drops, 0 to 1.</summary>
    public float TestDrops { get; set; }

    /// <summary>Rain intensity, 0 to 1.</summary>
    public float Rain { get; set; }

    /// <summary>Share of rain drops that interact with windows, 0 to 1.</summary>
    public float RainDepth { get; set; } = 0.5f;

    /// <summary>Snow intensity, 0 to 1.</summary>
    public float Snow { get; set; }

    /// <summary>Snow already lying on every window and the floor at the start, in pixels at 100 %.</summary>
    public float SnowFill { get; set; }

    /// <summary>Frost: lying snow stays when intensity is zero (see <c>SnowEffect.Frozen</c>).</summary>
    public bool SnowFrozen { get; set; }

    /// <summary>Leaf intensity, 0 to 1.</summary>
    public float Leaves { get; set; }

    /// <summary>Leaves already lying on every window and the floor at the start, per 100 px.</summary>
    public float LeavesScatter { get; set; }

    /// <summary>Fog intensity, 0 to 1.</summary>
    public float Fog { get; set; }

    /// <summary>Sunlight intensity, 0 to 1.</summary>
    public float Sun { get; set; }

    /// <summary>Grass intensity, 0 to 1.</summary>
    public float Grass { get; set; }

    /// <summary>Share of its full height the grass already has at the start, 0 to 1.</summary>
    public float GrassGrown { get; set; }

    /// <summary>Upper corner the sun stands above: "right" (default) or "left".</summary>
    public string SunSide { get; set; } = "right";

    /// <summary>
    /// Starts fog and sun at full strength instead of letting them fade in, so a capture at 0 s shows them.
    /// </summary>
    public bool SkipFadeIn { get; set; }

    /// <summary>Places a snowman on the largest pile after <see cref="SnowFill"/>.</summary>
    public bool BuildSnowman { get; set; }

    /// <summary>Sculpture kind to place after fill: snowman, igloo, snowSanta, effigy, …</summary>
    public string? Sculpture { get; set; }

    /// <summary>Snow guest to spawn: frostl, brockel, nordwin, tuck.</summary>
    public string? SnowGuest { get; set; }

    /// <summary>Shows the frost frame of snow mode.</summary>
    public bool SnowModeFrame { get; set; }
}

public sealed record PreviewWind
{
    /// <summary>Base wind in pixels per second, positive to the right.</summary>
    public float X { get; set; }

    public float Y { get; set; }

    public float Gustiness { get; set; } = 0.5f;
}

/// <summary>
/// At <see cref="At"/> seconds, window <see cref="Window"/> moves to (<see cref="X"/>, <see cref="Y"/>), or disappears,
/// or the cursor moves to (<see cref="CursorX"/>, <see cref="CursorY"/>).
/// </summary>
public sealed record PreviewEvent
{
    public double At { get; set; }

    public long Window { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    /// <summary>Closes the window instead of moving it.</summary>
    public bool Close { get; set; }

    /// <summary>Moves the cursor here instead of moving a window (with <see cref="CursorY"/>).</summary>
    public float? CursorX { get; set; }

    public float? CursorY { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(PreviewScene))]
internal sealed partial class PreviewSceneJsonContext : JsonSerializerContext;
