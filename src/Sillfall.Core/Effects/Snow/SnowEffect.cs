using System.Numerics;
using System.Runtime.CompilerServices;
using Sillfall.Core.Desktop;
using Sillfall.Core.Geometry;
using Sillfall.Core.Rendering;
using Sillfall.Core.Simulation;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Effects.Snow;

/// <summary>
/// Snow (PLAN.md, section 4.2; ADR-0007 snow v2): flakes at different depths tumble with inertia toward the
/// wind and travelling gust fronts. A soft cursor wake pushes flakes and can brush piles into a powder pool;
/// strong wind spindrift lifts snow from tall bins. Near flakes settle on window top edges and on the floor,
/// where the snow piles up as a height field that keeps the angle of repose. Too much falls over the ends as
/// clumps. Closing, hiding, shaking or jerking a window throws its snow off, and the clumps pile up again
/// wherever they land. When it stops snowing (or rains), the snow melts. Struct-of-arrays with fixed
/// capacities: no allocation per frame, except a field the first time a surface gets snow.
/// </summary>
public sealed class SnowEffect : IEffectSystem
{
    public const int MaxFlakes = 8_000;

    public const int MaxClumps = 1_000;

    /// <summary>Width of a height-field bin in pixels at 100 % scaling (PLAN.md: 2 px x DPI).</summary>
    public const int BinWidth = 2;

    /// <summary>Highest pile in pixels at 100 % scaling (PLAN.md: 28 px x DPI).</summary>
    public const float MaxPileHeight = 28f;

    /// <summary>Share of the flakes that are near enough to land on windows. The others fall behind them.</summary>
    public const float NearShare = 0.65f;

    /// <summary>A window that changes speed by more than this (pixels per second at 100 %) in one move loses snow.</summary>
    public const float JerkThreshold = 2500f;

    /// <summary>Angle of repose: neighbouring bins differ by at most this share of the bin width (about 45 degrees).</summary>
    private const float ReposeSlope = 1f;

    /// <summary>Flakes per second per 1000 px of desktop width at intensity 1.</summary>
    private const float SpawnRatePer1000Pixels = 160f;

    /// <summary>Snow a landing flake adds, in square pixels at 100 % (scaled with nearness).</summary>
    private const float VolumePerFlake = 2.2f;

    /// <summary>Snow that makes one clump falling off an end, in square pixels at 100 %.</summary>
    private const float ClumpVolume = 14f;

    /// <summary>Width of the pieces a pile breaks into when it slides off, in pixels at 100 %.</summary>
    private const float SlideClumpWidth = 7f;

    private const float Gravity = 900f;

    /// <summary>Melting without rain: a share of the height per second plus a constant, about half a minute for a full pile.</summary>
    private const float MeltRate = 0.08f;

    private const float MeltLinear = 0.15f;

    /// <summary>Extra melting per unit of rain intensity (PLAN.md, section 4.7: rain on snow melts it faster).</summary>
    private const float RainMeltRate = 0.3f;

    /// <summary>Below this peak (pixels at 100 %) melting snow counts as gone.</summary>
    private const float GoneHeight = 0.3f;

    /// <summary>A move this long after the previous one starts from rest, and a window this long without a move has stopped.</summary>
    private const float MoveGap = 0.12f;

    /// <summary>Air follow rate at 100 % (1/s). Time constant ≈ 0.35 s; leaves use 2.4.</summary>
    private const float FlakeDragBase = 2.8f;

    /// <summary>Gust-front table size: noise evaluated once per column, not per flake.</summary>
    private const int GustColumns = 48;

    /// <summary>How fast gust fronts travel in noise units per second (estimate).</summary>
    private const float GustFrontSpeed = 0.35f;

    /// <summary>Sideways gust strength as a share of |wind.X| (estimate).</summary>
    private const float GustStrength = 0.6f;

    /// <summary>Vertical gust strength in px/s at 100 % (estimate).</summary>
    private const float GustLiftStrength = 25f;

    /// <summary>Cursor wake reach in pixels at 100 % (snow v2.1 estimate; uses <see cref="SimulationContext.CursorScale"/>).</summary>
    public const float CursorReach = 56f;

    /// <summary>Brush capsule half-width in pixels at 100 % (snow v2.1 estimate; independent of <see cref="CursorReach"/>).</summary>
    public const float BrushRadius = 40f;

    /// <summary>Cursor speed (px/s at 100 %) below which the cursor does nothing (estimate).</summary>
    private const float CursorMinSpeed = 120f;

    /// <summary>Cursor speed (px/s at 100 %) at which the wake is at full strength (snow v2.1 estimate).</summary>
    private const float CursorFullSpeed = 900f;

    /// <summary>Share of the cursor velocity a flake takes over at full strength (snow v2.1 estimate).</summary>
    private const float CursorCoupling = 0.35f;

    /// <summary>Sideways wake (vortex) share of the cursor speed (snow v2.1 estimate).</summary>
    private const float CursorSwirl = 0.18f;

    /// <summary>Outward push share of the cursor speed (snow v2.1 estimate).</summary>
    private const float CursorOutward = 0.06f;

    /// <summary>Cap on wake target speed in px/s at 100 % cursor scale (snow v2.1 estimate).</summary>
    public const float MaxWakeSpeed = 380f;

    /// <summary>How fast flakes approach the cursor wake target, 1/s (estimate ≈ 70 ms at w = 1).</summary>
    private const float CursorGain = 14f;

    /// <summary>Fixed powder pool capacity.</summary>
    public const int MaxPowder = 3_000;

    /// <summary>Most powder particles spawned from brushing in one step.</summary>
    private const int MaxPowderPerStep = 24;

    /// <summary>How fast brushing lifts pile height, 1/s (snow v2.1 estimate).</summary>
    private const float BrushRate = 14f;

    /// <summary>Thin layer left after brushing, in px at 100 % (estimate).</summary>
    private const float BrushFloor = 0.4f;

    /// <summary>Air drag for volume-carrying brush powder, 1/s (snow v2.1 estimate).</summary>
    private const float PowderVolumeDrag = 1.2f;

    /// <summary>Air drag for decoration powder and legacy soft puffs, 1/s.</summary>
    private const float PowderDecorationDrag = 4f;

    /// <summary>Safety lifetime for spindrift volume powder before it is booked as blown away (seconds).</summary>
    private const float SpindriftMaxLife = 6f;

    /// <summary>Minimum sideways launch speed for brushed volume powder, px/s at 100 % (snow v2.1 estimate).</summary>
    private const float BrushMinSideSpeed = 220f;

    /// <summary>|wind.X| in px/s at 100 % below which spindrift does nothing (estimate).</summary>
    private const float SpindriftWindThreshold = 110f;

    /// <summary>|wind.X| in px/s at 100 % for full spindrift strength (estimate).</summary>
    private const float SpindriftWindFull = 260f;

    /// <summary>Spindrift attempts per 100 px of field width per second at full strength (estimate).</summary>
    private const float SpindriftRate = 0.35f;

    private static readonly Vector3 s_snowColor = new(0.97f, 0.98f, 1f);
    private static readonly Vector3 s_shadowColor = new(0.55f, 0.64f, 0.85f);

    private readonly Dictionary<SurfaceKey, SnowField> _fields = [];
    private readonly Dictionary<long, Motion> _motion = [];
    private readonly List<SurfaceKey> _staleFields = [];
    private readonly List<long> _staleMotion = [];
    private Pcg32 _random;
    private float _spawnDebt;
    private float _scale = 1f;

    // Falling flakes.
    private readonly float[] _flakeX = new float[MaxFlakes];
    private readonly float[] _flakeY = new float[MaxFlakes];
    private readonly float[] _flakeVy = new float[MaxFlakes];
    private readonly float[] _flakeVx = new float[MaxFlakes];
    private readonly float[] _flakeVyExtra = new float[MaxFlakes];
    private readonly float[] _flakeDrag = new float[MaxFlakes];
    private readonly float[] _flakeZ = new float[MaxFlakes];
    private readonly float[] _flakePhase = new float[MaxFlakes];
    private readonly float[] _flakeRotation = new float[MaxFlakes];
    private readonly float[] _flakeSpin = new float[MaxFlakes];
    private readonly byte[] _flakeVariant = new byte[MaxFlakes];
    private int _flakes;

    // Clumps of snow falling off windows. They carry their volume and leave it where they land.
    private readonly float[] _clumpX = new float[MaxClumps];
    private readonly float[] _clumpY = new float[MaxClumps];
    private readonly float[] _clumpVx = new float[MaxClumps];
    private readonly float[] _clumpVy = new float[MaxClumps];
    private readonly float[] _clumpVolume = new float[MaxClumps];
    private readonly float[] _clumpRotation = new float[MaxClumps];

    /// <summary>Row a clump must pass before it can land: it never lands back on the window it fell from.</summary>
    private readonly float[] _clumpFloor = new float[MaxClumps];

    /// <summary>Window a clump fell from: drawn over it, hidden over any other window (<see cref="WindowOcclusion"/>).</summary>
    private readonly long[] _clumpHome = new long[MaxClumps];
    private int _clumps;

    // Powder: brushed / spindrift snow and decoration puffs. Struct-of-arrays, fixed capacity.
    private readonly float[] _powderX = new float[MaxPowder];
    private readonly float[] _powderY = new float[MaxPowder];
    private readonly float[] _powderVx = new float[MaxPowder];
    private readonly float[] _powderVy = new float[MaxPowder];
    private readonly float[] _powderVolume = new float[MaxPowder];
    private readonly float[] _powderLife = new float[MaxPowder];
    private readonly float[] _powderSize = new float[MaxPowder];
    private readonly long[] _powderHome = new long[MaxPowder];

    /// <summary>Row a volume-carrying brush powder must pass before it can land (home lock), like clumps.</summary>
    private readonly float[] _powderFloor = new float[MaxPowder];

    /// <summary>
    /// Whether this powder may land back on its home surface. Brush powder is locked out; spindrift is not.
    /// </summary>
    private readonly bool[] _powderHomeLocked = new bool[MaxPowder];
    private int _powder;
    private int _powderSpawnedThisStep;

    /// <summary>Volume lifted by the brush that still needs a volume-carrying powder particle (square pixels).</summary>
    private float _brushVolumeDebt;

    private float _brushDebtX;
    private float _brushDebtY;
    private float _brushDebtFloor;
    private long _brushDebtHome = WindowOcclusion.NoHome;
    private float _brushDebtPileMid;

    public SnowEffect(ulong seed = 1)
    {
        _random = new Pcg32(seed);
    }

    public string Name => "snow";

    public EffectSettings Settings { get; set; } = new();

    /// <summary>Rain intensity of the rain effect, 0 to 1. Rain melts the snow (PLAN.md, section 4.7).</summary>
    public float RainIntensity { get; set; }

    /// <summary>
    /// Frost (weather sync, at most 2 °C): lying snow stays when it stops snowing. Rain still melts it. Without frost
    /// the snow melts as soon as the intensity is zero.
    /// </summary>
    public bool Frozen { get; set; }

    public bool IsActive => Settings.ClampedIntensity > 0f || _flakes > 0 || _clumps > 0 || _powder > 0 || HasSnow();

    public int FlakeCount => _flakes;

    public int ClumpCount => _clumps;

    public int PowderCount => _powder;

    /// <summary>Volume of powder particles that carry snow (decoration puffs report 0), in square pixels.</summary>
    public float PowderVolume
    {
        get
        {
            float sum = 0f;
            for (int i = 0; i < _powder; i++)
            {
                sum += _powderVolume[i];
            }

            return sum;
        }
    }

    /// <summary>Volume one brush powder particle carries at the current pixel scale, in square pixels.</summary>
    public float PowderPieceVolume => 3f * _scale * _scale;

    /// <summary>Brush volume waiting for a powder particle (square pixels). Counts toward mass balance.</summary>
    public float BrushVolumeDebt => _brushVolumeDebt;

    /// <summary>Snow volume that left the screen or timed out as spindrift, in square pixels. For mass-balance tests.</summary>
    public float BlownAwayVolume { get; private set; }

    /// <summary>Mean horizontal flake velocity in px/s. For inertia / gust tests.</summary>
    public float MeanFlakeVelocityX
    {
        get
        {
            if (_flakes == 0)
            {
                return 0f;
            }

            float sum = 0f;
            for (int i = 0; i < _flakes; i++)
            {
                sum += _flakeVx[i];
            }

            return sum / _flakes;
        }
    }

    /// <summary>Horizontal flake velocities for tests (read-only slice of the live SoA).</summary>
    internal ReadOnlySpan<float> FlakeVx => _flakeVx.AsSpan(0, _flakes);

    /// <summary>Flake X positions for tests.</summary>
    internal ReadOnlySpan<float> FlakeX => _flakeX.AsSpan(0, _flakes);

    /// <summary>Flake Y positions for tests.</summary>
    internal ReadOnlySpan<float> FlakeY => _flakeY.AsSpan(0, _flakes);

    /// <summary>Flake depths for tests.</summary>
    internal ReadOnlySpan<float> FlakeZ => _flakeZ.AsSpan(0, _flakes);

    /// <summary>Powder volumes for tests.</summary>
    internal ReadOnlySpan<float> PowderVolumes => _powderVolume.AsSpan(0, _powder);

    /// <summary>Powder horizontal velocities for tests.</summary>
    internal ReadOnlySpan<float> PowderVx => _powderVx.AsSpan(0, _powder);

    /// <summary>Powder remaining lifetimes for tests.</summary>
    internal ReadOnlySpan<float> PowderLife => _powderLife.AsSpan(0, _powder);

    /// <summary>Volume of all clumps in the air, in square pixels.</summary>
    public float FallingVolume
    {
        get
        {
            float sum = 0f;
            for (int i = 0; i < _clumps; i++)
            {
                sum += _clumpVolume[i];
            }

            return sum;
        }
    }

    /// <summary>Snow on the top edge of a window (<see cref="SnowField.IsBare"/> until the first flake), or <see langword="null"/> while the edge is not exposed.</summary>
    public SnowField? PileOf(long windowId) => _fields.GetValueOrDefault(new SurfaceKey(windowId, SurfaceEdge.Top));

    /// <summary>Snow on the floor of a monitor (index into the monitor list).</summary>
    public SnowField? FloorOf(int monitorIndex) => _fields.GetValueOrDefault(new SurfaceKey(monitorIndex, SurfaceEdge.Floor));

    /// <summary>
    /// Covers every visible window top edge and floor with <paramref name="height"/> pixels of snow (at 100 %),
    /// sloped at the angle of repose. For previews and the sandbox.
    /// </summary>
    public void Fill(SimulationContext context, float height)
    {
        ArgumentNullException.ThrowIfNull(context);
        _scale = context.PixelScale;
        _brushVolumeDebt = 0f;
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (segment.IsHorizontal && FieldFor(segment, context) is { } field)
            {
                field.Fill(height * _scale);
            }
        }
    }

    public void Simulate(float dt, SimulationContext context)
    {
        float intensity = Settings.ClampedIntensity;
        _scale = context.PixelScale;
        _powderSpawnedThisStep = 0;
        Spawn(dt, intensity, context);
        float cursorPower = CursorPower(context);
        ApplyCursorWake(dt, context, cursorPower);
        if (cursorPower > 0f)
        {
            BrushPiles(dt, context, cursorPower);
        }
        else if (_brushVolumeDebt > 0f)
        {
            // Finish emitting powder for volume already lifted once the pointer slows down.
            float piece = PowderPieceVolume;
            SpawnBrushDebt(context.CursorVelocity, context.CursorScale, piece, maxDebt: 20f * piece);
        }

        SimulateFlakes(dt, context);
        SimulateClumps(dt, context);
        SimulatePowder(dt, context);
        SimulateFields(dt, intensity, context);
        Spindrift(dt, intensity, context);
        DetectStops(context);
    }

    public void OnWindowEvent(in WindowEvent windowEvent, SimulationContext context)
    {
        long id = windowEvent.WindowId;
        var key = new SurfaceKey(id, SurfaceEdge.Top);
        _scale = context.PixelScale;
        switch (windowEvent.Kind)
        {
            case WindowEventKind.Moved:
                OnMoved(id, windowEvent, context);
                break;

            case WindowEventKind.Resized:
                if (_fields.TryGetValue(key, out SnowField? resized))
                {
                    resized.Resize(windowEvent.Bounds.Width);
                }

                break;

            case WindowEventKind.Shaken:
                // Tossed up and off to both sides.
                SlideOff(key, windowEvent.Bounds, 1f, windowEvent.Velocity * 0.3f, toss: true);
                break;

            case WindowEventKind.Disappeared:
                SlideOff(key, windowEvent.Bounds, 1f, Vector2.Zero, toss: false);
                _fields.Remove(key);
                _motion.Remove(id);
                break;
        }
    }

    /// <summary>Every surface gets its pile now, not when the first flake lands on it in the frame loop (F-02).</summary>
    public void OnSurfacesChanged(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _scale = context.PixelScale;
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (segment.IsHorizontal)
            {
                FieldFor(segment, context);
            }
        }
    }

    public void Emit(RenderFrame frame, SimulationContext context)
    {
        float brightness = Settings.ClampedBrightness;
        _scale = context.PixelScale;
        Vector3 color = Settings.Color ?? s_snowColor;

        ReadOnlySpan<TrackedWindow> windows = context.Windows.Windows;
        EmitPiles(frame, context, color, brightness);
        EmitClumps(frame, windows, color, brightness);
        EmitPowder(frame, windows, color, brightness);
        EmitFlakes(frame, windows, color, brightness);
    }

    private static float FallSpeed(float z) => 38f + (70f * z);

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static float CursorPower(SimulationContext context)
    {
        float speed = context.CursorVelocity.Length();
        float scale = context.CursorScale;
        return Smoothstep(CursorMinSpeed * scale, CursorFullSpeed * scale, speed);
    }

    /// <summary>Squared distance from point (<paramref name="px"/>, <paramref name="py"/>) to segment AB.</summary>
    private static float DistanceToSegmentSquared(float px, float py, float ax, float ay, float bx, float by)
    {
        float abx = bx - ax;
        float aby = by - ay;
        float apx = px - ax;
        float apy = py - ay;
        float abLenSq = (abx * abx) + (aby * aby);
        float t = abLenSq > 1e-12f ? Math.Clamp(((apx * abx) + (apy * aby)) / abLenSq, 0f, 1f) : 0f;
        float dx = px - (ax + (abx * t));
        float dy = py - (ay + (aby * t));
        return (dx * dx) + (dy * dy);
    }

    /// <summary>A cheap, stable hash in [0, 1) for sparkles.</summary>
    private static float Hash(int a, int b, int c)
    {
        uint h = ((uint)a * 0x9E3779B1u) ^ ((uint)b * 0x85EBCA77u) ^ ((uint)c * 0xC2B2AE3Du);
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        return (h & 0xFFFFFF) / 16777216f;
    }

    private bool HasSnow()
    {
        foreach (SnowField field in _fields.Values)
        {
            if (!field.IsBare && !field.IsEmpty)
            {
                return true;
            }
        }

        return false;
    }

    private SnowField? FieldFor(in SurfaceSegment segment, SimulationContext context)
    {
        if (_fields.TryGetValue(segment.Key, out SnowField? field))
        {
            return field;
        }

        int width;
        if (segment.Key.Edge == SurfaceEdge.Top)
        {
            int index = context.Windows.IndexOf(segment.Key.OwnerId);
            if (index < 0)
            {
                return null;
            }

            width = context.Windows[index].Bounds.Width;
        }
        else
        {
            int monitor = segment.MonitorIndex;
            if (monitor < 0 || monitor >= context.Monitors.Count)
            {
                return null;
            }

            width = context.Monitors[monitor].WorkArea.Width;
        }

        int binWidth = Math.Max(1, (int)MathF.Round(BinWidth * _scale));
        field = new SnowField(width, binWidth, MaxPileHeight * _scale, ReposeSlope * binWidth);
        _fields.Add(segment.Key, field);
        return field;
    }

    private void Spawn(float dt, float intensity, SimulationContext context)
    {
        PixelRect desktop = context.DesktopBounds;
        if (intensity <= 0f || desktop.IsEmpty)
        {
            return;
        }

        float windX = context.Wind.Current.X * _scale;
        float fallTime = desktop.Height / (FallSpeed(0.5f) * _scale);
        // 10 % extra margin so gust fronts do not leave a bare strip at the windward edge.
        float margin = MathF.Min(MathF.Abs(windX) * fallTime * 1.1f, desktop.Width);
        float left = desktop.Left - (windX > 0 ? margin : 0f);
        float width = desktop.Width + margin;

        _spawnDebt += MathF.Pow(intensity, 1.1f) * SpawnRatePer1000Pixels * (width / 1000f) * dt;
        while (_spawnDebt >= 1f && _flakes < MaxFlakes)
        {
            _spawnDebt -= 1f;
            int i = _flakes++;
            float z = _random.NextFloat();
            _flakeZ[i] = z;
            _flakeX[i] = left + (_random.NextFloat() * width);
            _flakeY[i] = desktop.Top - (_random.NextFloat() * 20f * _scale);
            _flakeVy[i] = FallSpeed(z) * _scale * _random.NextFloat(0.8f, 1.1f);
            float windTarget = windX * (0.35f + (0.65f * z));
            _flakeVx[i] = windTarget;
            _flakeVyExtra[i] = 0f;
            _flakeDrag[i] = FlakeDragBase * _random.NextFloat(0.7f, 1.4f);
            _flakePhase[i] = _random.NextFloat(0f, 100f);
            _flakeRotation[i] = _random.NextFloat(0f, MathF.Tau);
            _flakeSpin[i] = _random.NextFloat(-1.2f, 1.2f);
            _flakeVariant[i] = (byte)_random.NextInt(Sprite.FlakeVariants);
        }

        if (_flakes == MaxFlakes)
        {
            _spawnDebt = 0f;
        }
    }

    [SkipLocalsInit]
    private void SimulateFlakes(float dt, SimulationContext context)
    {
        float threshold = 1f - NearShare;
        Vector2 wind = context.Wind.Current * _scale;
        float bottom = context.DesktopBounds.Bottom + 10f;
        PixelRect desktop = context.DesktopBounds;
        float columnWidth = MathF.Max(desktop.Width / (float)GustColumns, 1f);

        Span<float> gustX = stackalloc float[GustColumns];
        Span<float> gustLift = stackalloc float[GustColumns];
        BuildGustFronts(context, wind, gustX, gustLift);

        int i = 0;
        while (i < _flakes)
        {
            float z = _flakeZ[i];
            float x = _flakeX[i];

            // Tumbling: sway is a target contribution, not an instantaneous velocity.
            _flakePhase[i] += dt * (1.1f + (0.6f * z));
            float sway = MathF.Sin(_flakePhase[i]) * (14f + (22f * z)) * _scale;
            int column = Math.Clamp((int)((x - desktop.Left) / columnWidth), 0, GustColumns - 1);
            float depth = 0.35f + (0.65f * z);
            float nearBoost = 0.5f + (0.5f * z);
            float target = (wind.X * depth) + sway + (gustX[column] * nearBoost);
            float targetUp = (wind.Y * depth) + (gustLift[column] * nearBoost);
            float follow = MathF.Min(1f, _flakeDrag[i] * dt);
            _flakeVx[i] += (target - _flakeVx[i]) * follow;
            _flakeVyExtra[i] += (targetUp - _flakeVyExtra[i]) * follow;

            // Keep landing tests honest: never climb so fast that nextY < y forever, and never dive
            // much faster than the flake's base fall speed.
            float maxUp = 0.8f * MathF.Abs(_flakeVy[i]);
            float maxDown = 1.2f * MathF.Abs(_flakeVy[i]);
            _flakeVyExtra[i] = Math.Clamp(_flakeVyExtra[i], -maxUp, maxDown);

            _flakeRotation[i] += _flakeSpin[i] * dt;

            float nextX = x + (_flakeVx[i] * dt);
            float nextY = _flakeY[i] + ((_flakeVy[i] + _flakeVyExtra[i]) * dt);

            if (nextY > _flakeY[i] && z >= threshold
                && context.SurfaceIndex.TryFindLanding(nextX, _flakeY[i], nextY, out SurfaceHit hit))
            {
                SurfaceSegment segment = context.Surfaces.Segments[hit.Segment];
                if (FieldFor(segment, context) is { } field)
                {
                    field.Add(nextX - segment.Origin, VolumePerFlake * (0.6f + (0.8f * z)) * _scale * _scale);
                }

                if (z > 0.85f && _random.NextFloat() < 0.04f)
                {
                    SpawnPowder(
                        nextX,
                        nextY - (2f * _scale),
                        new Vector2(_random.NextFloat(-40f, 40f), _random.NextFloat(-80f, -20f)) * _scale,
                        volume: 0f,
                        life: _random.NextFloat(0.25f, 0.5f),
                        size: _random.NextFloat(0.6f, 1.0f) * _scale,
                        home: WindowOcclusion.NoHome,
                        floor: 0f,
                        homeLocked: false);
                }

                RemoveFlake(i);
                continue;
            }

            _flakeX[i] = nextX;
            _flakeY[i] = nextY;
            if (nextY > bottom)
            {
                RemoveFlake(i);
                continue;
            }

            i++;
        }
    }

    private void BuildGustFronts(SimulationContext context, Vector2 wind, Span<float> gustX, Span<float> gustLift)
    {
        float travel = wind.X >= 0f ? -1f : 1f;
        float time = (float)context.Time;
        float liftScale = GustLiftStrength * _scale * (MathF.Abs(wind.X) > 1e-3f ? 1f : 0.4f);
        float xScale = GustStrength * MathF.Abs(wind.X);
        for (int c = 0; c < GustColumns; c++)
        {
            float t = (c * 0.22f) + (travel * time * GustFrontSpeed);
            float n = Noise1D.Fractal(t, 2, 41);
            gustX[c] = n * xScale;
            gustLift[c] = Noise1D.Fractal(t + 17f, 2, 43) * liftScale;
        }
    }

    private void SimulateClumps(float dt, SimulationContext context)
    {
        float bottom = context.DesktopBounds.Bottom + 40f;
        float windX = context.Wind.Current.X * _scale;
        int i = 0;
        while (i < _clumps)
        {
            _clumpVy[i] += Gravity * _scale * dt;
            _clumpVx[i] += ((windX * 0.2f) - _clumpVx[i]) * MathF.Min(1f, 0.8f * dt);
            _clumpRotation[i] += _clumpVx[i] * 0.02f * dt;

            float nextX = _clumpX[i] + (_clumpVx[i] * dt);
            float nextY = _clumpY[i] + (_clumpVy[i] * dt);

            // Landing: on whatever surface lies below, once the clump is past the window it came from.
            float from = MathF.Max(_clumpY[i], _clumpFloor[i]);
            if (_clumpVy[i] > 0f && nextY > from && context.SurfaceIndex.TryFindLanding(nextX, from, nextY, out SurfaceHit hit))
            {
                SurfaceSegment segment = context.Surfaces.Segments[hit.Segment];
                float volume = _clumpVolume[i];
                if (FieldFor(segment, context) is { } field)
                {
                    // Spread over the clump's width, so a heavy clump does not make a spike.
                    float radius = ClumpRadius(volume);
                    int pieces = Math.Clamp((int)MathF.Ceiling(2f * radius / field.BinWidth), 1, 16);
                    float local = nextX - segment.Origin;
                    for (int p = 0; p < pieces; p++)
                    {
                        float offset = pieces == 1 ? 0f : ((p / (pieces - 1f)) - 0.5f) * 2f * radius;
                        field.Add(local + offset, volume / pieces);
                    }
                }

                SpawnLandingPuff(nextX, nextY, volume);
                RemoveClump(i);
                continue;
            }

            _clumpX[i] = nextX;
            _clumpY[i] = nextY;
            if (nextY > bottom)
            {
                BlownAwayVolume += _clumpVolume[i];
                RemoveClump(i);
                continue;
            }

            i++;
        }
    }

    private void SimulateFields(float dt, float intensity, SimulationContext context)
    {
        float rain = Math.Clamp(RainIntensity, 0f, 1f);
        bool melting = (intensity <= 0f && !Frozen) || rain > 0f;
        float rate = MeltRate + (RainMeltRate * rain);

        _staleFields.Clear();
        foreach (KeyValuePair<SurfaceKey, SnowField> entry in _fields)
        {
            SurfaceKey key = entry.Key;
            SnowField field = entry.Value;
            bool isFloor = key.Edge == SurfaceEdge.Floor;
            int index = isFloor ? -1 : context.Windows.IndexOf(key.OwnerId);
            bool gone = isFloor ? key.OwnerId < 0 || key.OwnerId >= context.Monitors.Count : index < 0;
            if (gone)
            {
                _staleFields.Add(key);
                continue;
            }

            if (isFloor)
            {
                field.Resize(context.Monitors[(int)key.OwnerId].WorkArea.Width);
            }

            if (field.IsBare)
            {
                continue;
            }

            field.Relax(passes: 2);

            float clump = ClumpVolume * _scale * _scale;
            if (melting)
            {
                field.Melt(dt, rate, MeltLinear * _scale);

                // Once only a trace is left, it is gone: no remainder keeps the render loop alive.
                if (field.Peak < GoneHeight * _scale && field.LeftShed < clump && field.RightShed < clump)
                {
                    field.TakeAll();
                    continue;
                }
            }

            // The floor's ends are monitor edges: snow pushed over them leaves the desktop.
            if (isFloor)
            {
                BlownAwayVolume += field.LeftShed + field.RightShed;
                field.LeftShed = 0f;
                field.RightShed = 0f;
                continue;
            }

            // Snow pushed over a window's ends falls as clumps from its corners.
            PixelRect bounds = context.Windows[index].Bounds;
            while (field.LeftShed >= clump)
            {
                field.LeftShed -= clump;
                SpawnClump(bounds.Left - ClumpRadius(clump), bounds.Top - (2f * _scale), clump, new Vector2(-15f, 0f) * _scale, bounds.Top, key.OwnerId);
            }

            while (field.RightShed >= clump)
            {
                field.RightShed -= clump;
                SpawnClump(bounds.Right + ClumpRadius(clump), bounds.Top - (2f * _scale), clump, new Vector2(15f, 0f) * _scale, bounds.Top, key.OwnerId);
            }
        }

        foreach (SurfaceKey key in _staleFields)
        {
            _fields.Remove(key);
        }
    }

    private void OnMoved(long id, in WindowEvent windowEvent, SimulationContext context)
    {
        double now = context.Time;
        Vector2 velocity = windowEvent.Velocity;
        Vector2 before = Vector2.Zero;
        if (_motion.TryGetValue(id, out Motion motion) && now - motion.Time <= MoveGap)
        {
            before = motion.Velocity;
        }

        _motion[id] = new Motion(velocity, now);

        // A jerk: the snow keeps its old velocity while the window changes its own.
        float jerk = (velocity - before).Length();
        if (jerk > JerkThreshold * _scale)
        {
            float share = Math.Clamp((jerk / (JerkThreshold * _scale)) - 0.6f, 0.4f, 1f);
            SlideOff(new SurfaceKey(id, SurfaceEdge.Top), windowEvent.PreviousBounds, share, before, toss: false);
        }
    }

    /// <summary>A window that moved fast and then stopped: the snow keeps going and flies off.</summary>
    private void DetectStops(SimulationContext context)
    {
        if (_motion.Count == 0)
        {
            return;
        }

        _staleMotion.Clear();
        foreach (KeyValuePair<long, Motion> entry in _motion)
        {
            if (context.Time - entry.Value.Time <= MoveGap)
            {
                continue;
            }

            _staleMotion.Add(entry.Key);
            Vector2 velocity = entry.Value.Velocity;
            float jerk = velocity.Length();
            if (jerk <= JerkThreshold * _scale)
            {
                continue;
            }

            int index = context.Windows.IndexOf(entry.Key);
            if (index >= 0)
            {
                float share = Math.Clamp((jerk / (JerkThreshold * _scale)) - 0.6f, 0.4f, 1f);
                SlideOff(new SurfaceKey(entry.Key, SurfaceEdge.Top), context.Windows[index].Bounds, share, velocity, toss: false);
            }
        }

        foreach (long id in _staleMotion)
        {
            _motion.Remove(id);
        }
    }

    /// <summary>Breaks <paramref name="share"/> of a window's snow into clumps that fall off.</summary>
    /// <param name="key">The window's top edge.</param>
    /// <param name="bounds">Where the window was when it lost the snow.</param>
    /// <param name="share">How much of the snow comes off, 0 to 1.</param>
    /// <param name="velocity">Velocity the snow keeps (pixels per second).</param>
    /// <param name="toss">Thrown up and sideways (shaking) instead of just dropping.</param>
    private void SlideOff(SurfaceKey key, PixelRect bounds, float share, Vector2 velocity, bool toss)
    {
        if (!_fields.TryGetValue(key, out SnowField? field))
        {
            return;
        }

        int binsPerClump = Math.Max(1, (int)MathF.Round(SlideClumpWidth * _scale / field.BinWidth));
        ReadOnlySpan<float> heights = field.Heights;
        for (int first = 0; first < field.Count; first += binsPerClump)
        {
            float peak = 0f;
            for (int b = first; b < Math.Min(first + binsPerClump, field.Count); b++)
            {
                peak = MathF.Max(peak, heights[b]);
            }

            if (peak <= 0f)
            {
                continue;
            }

            float volume = field.Shed(first, binsPerClump, share);
            float x = bounds.Left + ((first + (binsPerClump / 2f)) * field.BinWidth);
            float y = bounds.Top - (peak / 2f);
            Vector2 v = velocity + (new Vector2(_random.NextFloat(-25f, 25f), _random.NextFloat(-10f, 30f)) * _scale);
            if (toss)
            {
                v += new Vector2(_random.NextFloat(-90f, 90f), _random.NextFloat(-160f, -60f)) * _scale;
            }

            if (!SpawnClump(x, y, volume, v, bounds.Top, key.OwnerId))
            {
                // No room in the air: the rest stays on the window.
                field.Add(x - bounds.Left, volume);
            }
        }

        // What waited at the ends goes along.
        float rest = field.LeftShed + field.RightShed;
        field.LeftShed = 0f;
        field.RightShed = 0f;
        if (rest > 0f && !SpawnClump(bounds.Left + (bounds.Width / 2f), bounds.Top - _scale, rest, velocity, bounds.Top, key.OwnerId))
        {
            field.RightShed = rest;
        }
    }

    private float ClumpRadius(float volume) => MathF.Max(1.2f * _scale, MathF.Sqrt(volume / MathF.PI));

    private bool SpawnClump(float x, float y, float volume, Vector2 velocity, float floor, long home)
    {
        if (volume <= 0f || _clumps >= MaxClumps)
        {
            return volume <= 0f;
        }

        int i = _clumps++;
        _clumpX[i] = x;
        _clumpY[i] = y;
        _clumpVx[i] = velocity.X;
        _clumpVy[i] = velocity.Y;
        _clumpVolume[i] = volume;
        _clumpRotation[i] = _random.NextFloat(0f, MathF.Tau);

        // Below the edge it came from, plus its own size: it falls past its window first.
        _clumpFloor[i] = floor + 1f;
        _clumpHome[i] = home;
        return true;
    }

    private void RemoveFlake(int i)
    {
        int last = --_flakes;
        _flakeX[i] = _flakeX[last];
        _flakeY[i] = _flakeY[last];
        _flakeVy[i] = _flakeVy[last];
        _flakeVx[i] = _flakeVx[last];
        _flakeVyExtra[i] = _flakeVyExtra[last];
        _flakeDrag[i] = _flakeDrag[last];
        _flakeZ[i] = _flakeZ[last];
        _flakePhase[i] = _flakePhase[last];
        _flakeRotation[i] = _flakeRotation[last];
        _flakeSpin[i] = _flakeSpin[last];
        _flakeVariant[i] = _flakeVariant[last];
    }

    private void RemoveClump(int i)
    {
        int last = --_clumps;
        _clumpX[i] = _clumpX[last];
        _clumpY[i] = _clumpY[last];
        _clumpVx[i] = _clumpVx[last];
        _clumpVy[i] = _clumpVy[last];
        _clumpVolume[i] = _clumpVolume[last];
        _clumpRotation[i] = _clumpRotation[last];
        _clumpFloor[i] = _clumpFloor[last];
        _clumpHome[i] = _clumpHome[last];
    }

    private void RemovePowder(int i)
    {
        int last = --_powder;
        _powderX[i] = _powderX[last];
        _powderY[i] = _powderY[last];
        _powderVx[i] = _powderVx[last];
        _powderVy[i] = _powderVy[last];
        _powderVolume[i] = _powderVolume[last];
        _powderLife[i] = _powderLife[last];
        _powderSize[i] = _powderSize[last];
        _powderHome[i] = _powderHome[last];
        _powderFloor[i] = _powderFloor[last];
        _powderHomeLocked[i] = _powderHomeLocked[last];
    }

    /// <summary>Decoration puff when a clump lands. Volume is always 0 so mass balance is untouched.</summary>
    private void SpawnLandingPuff(float x, float y, float volume)
    {
        int n = Math.Clamp((int)(volume / (4f * _scale * _scale)), 0, 6);
        for (int p = 0; p < n; p++)
        {
            float angle = (-MathF.PI * 0.5f) + _random.NextFloat(-0.9f, 0.9f);
            float speed = _random.NextFloat(40f, 110f) * _scale;
            SpawnPowder(
                x + _random.NextFloat(-4f, 4f) * _scale,
                y - (2f * _scale),
                new Vector2(MathF.Cos(angle) * speed, MathF.Sin(angle) * speed),
                volume: 0f,
                life: _random.NextFloat(0.35f, 0.7f),
                size: _random.NextFloat(0.8f, 1.4f) * _scale,
                home: WindowOcclusion.NoHome,
                floor: 0f,
                homeLocked: false);
        }
    }

    private bool SpawnPowder(float x, float y, Vector2 velocity, float volume, float life, float size, long home, float floor, bool homeLocked)
    {
        if (_powder >= MaxPowder)
        {
            return false;
        }

        int i = _powder++;
        _powderX[i] = x;
        _powderY[i] = y;
        _powderVx[i] = velocity.X;
        _powderVy[i] = velocity.Y;
        _powderVolume[i] = volume;
        _powderLife[i] = life;
        _powderSize[i] = size;
        _powderHome[i] = home;
        _powderFloor[i] = floor;
        _powderHomeLocked[i] = homeLocked;
        return true;
    }

    private void ApplyCursorWake(float dt, SimulationContext context, float power)
    {
        if (power <= 0f)
        {
            return;
        }

        Vector2 cursor = context.CursorPredicted;
        Vector2 velocity = context.CursorVelocity;
        float speed = velocity.Length();
        float radius = CursorReach * context.CursorScale;
        ApplyWakeToFlakes(dt, cursor, velocity, speed, radius, power, strength: 1f, context.CursorScale);
        ApplyWakeToClumps(dt, cursor, velocity, speed, radius, power, strength: 0.4f, context.CursorScale);
        ApplyWakeToPowder(dt, cursor, velocity, speed, radius, power, strength: 1f, context.CursorScale);
    }

    private void ApplyWakeToFlakes(float dt, Vector2 cursor, Vector2 velocity, float speed, float radius, float power, float strength, float cursorScale)
    {
        for (int i = 0; i < _flakes; i++)
        {
            // The cursor lives in the near plane: far flakes barely care.
            float depth = 0.35f + (0.65f * _flakeZ[i]);
            if (!TryWake(_flakeX[i] - cursor.X, _flakeY[i] - cursor.Y, radius, power * depth * strength, velocity, speed, dt, cursorScale, out Vector2 target, out float k, out float w, out float side))
            {
                continue;
            }

            _flakeVx[i] += (target.X - _flakeVx[i]) * k;
            _flakeVyExtra[i] += (target.Y - _flakeVyExtra[i]) * k;
            _flakeSpin[i] += MathF.CopySign(3f * w, side);
        }
    }

    private void ApplyWakeToClumps(float dt, Vector2 cursor, Vector2 velocity, float speed, float radius, float power, float strength, float cursorScale)
    {
        for (int i = 0; i < _clumps; i++)
        {
            if (!TryWake(_clumpX[i] - cursor.X, _clumpY[i] - cursor.Y, radius, power * strength, velocity, speed, dt, cursorScale, out Vector2 target, out float k, out _, out _))
            {
                continue;
            }

            _clumpVx[i] += (target.X - _clumpVx[i]) * k;
            _clumpVy[i] += (target.Y - _clumpVy[i]) * k;
        }
    }

    private void ApplyWakeToPowder(float dt, Vector2 cursor, Vector2 velocity, float speed, float radius, float power, float strength, float cursorScale)
    {
        for (int i = 0; i < _powder; i++)
        {
            if (!TryWake(_powderX[i] - cursor.X, _powderY[i] - cursor.Y, radius, power * strength, velocity, speed, dt, cursorScale, out Vector2 target, out float k, out _, out _))
            {
                continue;
            }

            _powderVx[i] += (target.X - _powderVx[i]) * k;
            _powderVy[i] += (target.Y - _powderVy[i]) * k;
        }
    }

    /// <summary>
    /// The cursor wake on one particle at offset (<paramref name="dx"/>, <paramref name="dy"/>) from the cursor: the
    /// velocity it relaxes towards (a share of the cursor velocity plus a vortex and a little outward push) and how
    /// fast it does (<paramref name="k"/>, 0 to 1 for this step). False when the particle is out of reach, so the
    /// bounding-box test keeps the square root away from almost every particle.
    /// </summary>
    private static bool TryWake(float dx, float dy, float radius, float weight, Vector2 velocity, float speed, float dt, float cursorScale, out Vector2 target, out float k, out float w, out float side)
    {
        target = default;
        k = 0f;
        w = 0f;
        side = 1f;
        if (MathF.Abs(dx) >= radius || MathF.Abs(dy) >= radius)
        {
            return false;
        }

        float distSq = (dx * dx) + (dy * dy);
        if (distSq >= radius * radius || distSq < 1e-6f)
        {
            return false;
        }

        float distance = MathF.Sqrt(distSq);
        // Soft edge: 1 - smoothstep(0, 1, d/r) instead of a squared linear falloff (snow v2.1).
        float falloff = 1f - Smoothstep(0f, 1f, distance / radius);
        w = weight * falloff;
        Vector2 dir = new(dx / distance, dy / distance);
        Vector2 swirl = new(-dir.Y, dir.X);
        side = MathF.Sign(Vector2.Dot(swirl, velocity));
        if (side == 0f)
        {
            side = 1f;
        }

        target = (velocity * CursorCoupling)
            + (swirl * side * speed * CursorSwirl)
            + (dir * speed * CursorOutward);
        float maxSpeed = MaxWakeSpeed * MathF.Max(cursorScale, 1e-6f);
        float targetSpeedSq = target.LengthSquared();
        float maxSpeedSq = maxSpeed * maxSpeed;
        if (targetSpeedSq > maxSpeedSq)
        {
            target *= maxSpeed / MathF.Sqrt(targetSpeedSq);
        }

        k = MathF.Min(1f, w * CursorGain * dt);
        return true;
    }

    private void BrushPiles(float dt, SimulationContext context, float power)
    {
        Vector2 previous = context.CursorPrevious;
        Vector2 predicted = context.CursorPredicted;
        Vector2 velocity = context.CursorVelocity;
        float s = context.CursorScale;
        float radius = BrushRadius * s;
        float floor = BrushFloor * _scale;
        float piece = PowderPieceVolume;
        float maxDebt = 20f * piece;

        // Drain debt from earlier steps before lifting more (spawn budget resets every step).
        SpawnBrushDebt(velocity, s, piece, maxDebt);

        // Capsule AABB around the swept path (plus vertical pile band).
        float minX = MathF.Min(previous.X, predicted.X) - radius;
        float maxX = MathF.Max(previous.X, predicted.X) + radius;

        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal)
            {
                continue;
            }

            float top = segment.Position;
            // Cursor must be near the pile: just above the crest down into the title bar.
            float cursorY = predicted.Y;
            // Height of the tallest bin under the path is unknown cheaply; use MaxPile as a bound for the band.
            float bandTop = top - (MaxPileHeight * _scale) - (24f * s);
            float bandBottom = top + (36f * s);
            if (cursorY < bandTop || cursorY > bandBottom)
            {
                // Also accept the previous sample so a vertical flick still brushes.
                if (previous.Y < bandTop || previous.Y > bandBottom)
                {
                    continue;
                }
            }

            if (maxX < segment.Start || minX > segment.End)
            {
                continue;
            }

            if (FieldFor(segment, context) is not { } field || field.IsBare || field.IsEmpty)
            {
                continue;
            }

            float pileMid = (segment.Start + segment.End) * 0.5f;
            int first = field.BinAt(MathF.Max(segment.Start, minX) - segment.Origin);
            int last = field.BinAt(MathF.Min(segment.End - 1, maxX) - segment.Origin);
            ReadOnlySpan<float> heights = field.Heights;
            long home = segment.Key.Edge == SurfaceEdge.Top ? segment.Key.OwnerId : WindowOcclusion.NoHome;
            float powderFloor = top + 1f;

            for (int bin = first; bin <= last; bin++)
            {
                float height = heights[bin];
                if (height <= floor)
                {
                    continue;
                }

                float binCenter = segment.Origin + ((bin + 0.5f) * field.BinWidth);
                // Vertical gate uses the pile crest under this bin.
                float crest = top - height;
                if (cursorY < crest - (24f * s) && previous.Y < crest - (24f * s))
                {
                    continue;
                }

                if (cursorY > top + (36f * s) && previous.Y > top + (36f * s))
                {
                    continue;
                }

                float distSq = DistanceToSegmentSquared(binCenter, top, previous.X, previous.Y, predicted.X, predicted.Y);
                if (distSq >= radius * radius)
                {
                    continue;
                }

                float distance = MathF.Sqrt(MathF.Max(distSq, 1e-6f));
                float w = 1f - Smoothstep(0.35f, 1f, distance / radius);
                if (w <= 0f)
                {
                    continue;
                }

                float fraction = 1f - MathF.Exp(-BrushRate * power * w * dt);
                float take = MathF.Min(height - floor, height * fraction);
                if (take <= 0f)
                {
                    continue;
                }

                float volume = field.Lift(bin, take);
                if (volume <= 0f)
                {
                    continue;
                }

                _brushVolumeDebt += volume;
                _brushDebtX = binCenter;
                _brushDebtY = crest;
                _brushDebtFloor = powderFloor;
                _brushDebtHome = home;
                _brushDebtPileMid = pileMid;
                SpawnBrushDebt(velocity, s, piece, maxDebt, field, binCenter - segment.Origin);
            }
        }
    }

    /// <summary>
    /// Turns accumulated brush debt into volume-carrying powder (and dust). When the pool is full, debt is capped
    /// and the excess returns to <paramref name="refundField"/> if provided.
    /// </summary>
    private void SpawnBrushDebt(Vector2 velocity, float s, float piece, float maxDebt, SnowField? refundField = null, float refundLocalX = 0f)
    {
        while (_brushVolumeDebt >= piece && _powderSpawnedThisStep < MaxPowderPerStep && _powder < MaxPowder)
        {
            _brushVolumeDebt -= piece;
            Vector2 push = BrushLaunchVelocity(velocity, s, _brushDebtX, _brushDebtPileMid);
            float size = MathF.Max(0.9f, MathF.Sqrt(piece / MathF.PI) * 1.25f);
            if (!SpawnPowder(
                    _brushDebtX + _random.NextFloat(-1f, 1f) * _scale,
                    _brushDebtY,
                    push,
                    piece,
                    life: float.PositiveInfinity,
                    size,
                    _brushDebtHome,
                    _brushDebtFloor,
                    homeLocked: true))
            {
                _brushVolumeDebt += piece;
                break;
            }

            _powderSpawnedThisStep++;

            int dust = 1 + (_random.NextFloat() < 0.5f ? 1 : 0);
            for (int d = 0; d < dust && _powder < MaxPowder; d++)
            {
                Vector2 dustV = (push * 0.55f)
                    + (new Vector2(_random.NextFloat(-40f, 40f), -_random.NextFloat(20f, 80f)) * s);
                SpawnPowder(
                    _brushDebtX + _random.NextFloat(-2f, 2f) * s,
                    _brushDebtY,
                    dustV,
                    volume: 0f,
                    life: _random.NextFloat(0.3f, 0.6f),
                    size: _random.NextFloat(0.7f, 1.2f) * s,
                    _brushDebtHome,
                    floor: 0f,
                    homeLocked: false);
            }
        }

        if (_powder >= MaxPowder && _brushVolumeDebt > maxDebt && refundField is not null)
        {
            float refund = _brushVolumeDebt - maxDebt;
            _brushVolumeDebt = maxDebt;
            if (refund > 0f)
            {
                refundField.Add(refundLocalX, refund);
            }
        }
    }

    private Vector2 BrushLaunchVelocity(Vector2 cursorVelocity, float s, float binCenter, float pileMid)
    {
        Vector2 push = cursorVelocity * 0.7f;
        float maxSpeed = 900f * s;
        float pushSpeed = push.Length();
        if (pushSpeed > maxSpeed)
        {
            push *= maxSpeed / pushSpeed;
        }

        push += new Vector2(_random.NextFloat(-25f, 25f), -_random.NextFloat(40f, 120f)) * s;

        float minSide = BrushMinSideSpeed * s;
        if (MathF.Abs(push.X) < minSide)
        {
            float outward = binCenter >= pileMid ? 1f : -1f;
            if (MathF.Abs(binCenter - pileMid) < 1e-3f)
            {
                outward = cursorVelocity.X >= 0f ? 1f : -1f;
            }

            push.X = outward * minSide;
        }

        return push;
    }

    private void SimulatePowder(float dt, SimulationContext context)
    {
        PixelRect desktop = context.DesktopBounds;
        float bottom = desktop.Bottom + 40f;
        float leftBound = desktop.Left - 200f;
        float rightBound = desktop.Right + 200f;
        Vector2 wind = context.Wind.Current * _scale;
        int i = 0;
        while (i < _powder)
        {
            float volume = _powderVolume[i];
            bool carriesVolume = volume > 0f;
            float drag = carriesVolume && _powderHomeLocked[i] ? PowderVolumeDrag : PowderDecorationDrag;
            float gravityShare = carriesVolume && _powderHomeLocked[i] ? 0.6f : 0.25f;
            _powderVy[i] += Gravity * _scale * gravityShare * dt;
            _powderVx[i] += (wind.X - _powderVx[i]) * MathF.Min(1f, drag * dt);
            _powderVy[i] += (wind.Y - _powderVy[i]) * MathF.Min(1f, drag * dt);

            // Decoration always age; volume powder ages only when it has a finite safety lifetime (spindrift).
            if (!carriesVolume || float.IsFinite(_powderLife[i]))
            {
                _powderLife[i] -= dt;
            }

            float nextX = _powderX[i] + (_powderVx[i] * dt);
            float nextY = _powderY[i] + (_powderVy[i] * dt);

            float from = _powderHomeLocked[i] ? MathF.Max(_powderY[i], _powderFloor[i]) : _powderY[i];
            if (_powderVy[i] > 0f && nextY > from
                && context.SurfaceIndex.TryFindLanding(nextX, from, nextY, out SurfaceHit hit))
            {
                SurfaceSegment segment = context.Surfaces.Segments[hit.Segment];
                if (carriesVolume)
                {
                    if (FieldFor(segment, context) is { } field)
                    {
                        field.Add(nextX - segment.Origin, volume);
                    }
                    else
                    {
                        BlownAwayVolume += volume;
                    }
                }

                RemovePowder(i);
                continue;
            }

            if (_powderLife[i] <= 0f)
            {
                // Decoration fade; spindrift safety net books remaining volume as blown away.
                BlownAwayVolume += volume;
                RemovePowder(i);
                continue;
            }

            _powderX[i] = nextX;
            _powderY[i] = nextY;
            if (nextY > bottom || nextX < leftBound || nextX > rightBound)
            {
                BlownAwayVolume += volume;
                RemovePowder(i);
                continue;
            }

            i++;
        }
    }

    private void Spindrift(float dt, float intensity, SimulationContext context)
    {
        float rain = Math.Clamp(RainIntensity, 0f, 1f);
        bool melting = (intensity <= 0f && !Frozen) || rain > 0f;
        if (melting || rain > 0f)
        {
            return;
        }

        float windSpeed = MathF.Abs(context.Wind.Current.X);
        float strength = Smoothstep(SpindriftWindThreshold, SpindriftWindFull, windSpeed);
        if (strength <= 0f)
        {
            return;
        }

        if (Frozen)
        {
            strength *= 0.5f;
        }

        Vector2 wind = context.Wind.Current * _scale;
        foreach (KeyValuePair<SurfaceKey, SnowField> entry in _fields)
        {
            SnowField field = entry.Value;
            if (field.IsBare || field.IsEmpty || field.Count <= 0)
            {
                continue;
            }

            float p = strength * SpindriftRate * dt * (field.Width / (100f * _scale));
            if (_random.NextFloat() >= p)
            {
                continue;
            }

            int bin = _random.NextInt(field.Count);
            // Windward half erodes more: prefer left bins when wind blows right, else right.
            if (wind.X > 0f && bin >= field.Count / 2 && _random.NextFloat() < 0.7f)
            {
                bin = field.Count - 1 - bin;
            }
            else if (wind.X < 0f && bin < field.Count / 2 && _random.NextFloat() < 0.7f)
            {
                bin = field.Count - 1 - bin;
            }

            float minHeight = 1.5f * _scale;
            if (field.Heights[bin] <= minHeight)
            {
                continue;
            }

            float take = _random.NextFloat(0.35f, 0.9f) * _scale;
            float volume = field.Lift(bin, take);
            if (volume <= 0f)
            {
                continue;
            }

            SurfaceKey key = entry.Key;
            float x;
            float y;
            long home = WindowOcclusion.NoHome;
            if (key.Edge == SurfaceEdge.Top)
            {
                int index = context.Windows.IndexOf(key.OwnerId);
                if (index < 0)
                {
                    field.Add((bin + 0.5f) * field.BinWidth, volume);
                    continue;
                }

                PixelRect bounds = context.Windows[index].Bounds;
                x = bounds.Left + ((bin + 0.5f) * field.BinWidth);
                y = bounds.Top - field.Heights[bin];
                home = key.OwnerId;
            }
            else
            {
                if (key.OwnerId < 0 || key.OwnerId >= context.Monitors.Count)
                {
                    field.Add((bin + 0.5f) * field.BinWidth, volume);
                    continue;
                }

                PixelRect work = context.Monitors[(int)key.OwnerId].WorkArea;
                x = work.Left + ((bin + 0.5f) * field.BinWidth);
                y = work.Bottom - field.Heights[bin];
            }

            Vector2 velocity = (wind * _random.NextFloat(0.7f, 1.1f))
                + (new Vector2(0f, -_random.NextFloat(20f, 70f)) * _scale);
            // Spindrift carries volume, may re-land on the lee side (no home lock), and has a 6 s safety life.
            if (!SpawnPowder(
                    x,
                    y,
                    velocity,
                    volume,
                    life: SpindriftMaxLife,
                    size: _random.NextFloat(0.9f, 1.5f) * _scale,
                    home,
                    floor: 0f,
                    homeLocked: false))
            {
                field.Add((bin + 0.5f) * field.BinWidth, volume);
            }
        }
    }

    private void EmitPowder(RenderFrame frame, ReadOnlySpan<TrackedWindow> windows, Vector3 color, float brightness)
    {
        for (int i = 0; i < _powder; i++)
        {
            if (WindowOcclusion.HidesFalling(windows, _powderX[i], _powderY[i], _powderHome[i]))
            {
                continue;
            }

            // Size is stored in physical pixels (spawn sites already apply CursorScale / PixelScale).
            float radius = _powderSize[i];
            float lifeFade = _powderVolume[i] > 0f
                ? 1f
                : Math.Clamp(_powderLife[i] / 0.4f, 0f, 1f);
            float alpha = MathF.Min(1f, 0.9f * brightness) * lifeFade;
            if (alpha <= 0.01f)
            {
                continue;
            }

            frame.Add(new Sprite(
                new Vector2(_powderX[i], _powderY[i]),
                new Vector2(radius, radius),
                0f,
                SpriteShape.Flake,
                Sprite.Premultiply(color, alpha))
            { Variant = 0 });
        }
    }

    private void EmitPiles(RenderFrame frame, SimulationContext context, Vector3 color, float brightness)
    {
        int twinkle = (int)(context.Time * 3);
        float alpha = MathF.Min(1f, 0.95f * brightness);
        Vector4 snow = Sprite.Premultiply(color, alpha);
        Vector4 shadow = Sprite.Premultiply(s_shadowColor * color, MathF.Min(1f, 0.28f * brightness));
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal || !_fields.TryGetValue(segment.Key, out SnowField? field))
            {
                continue;
            }

            ReadOnlySpan<float> heights = field.Heights;
            int first = field.BinAt(segment.Start - segment.Origin);
            int last = field.BinAt(segment.End - 1 - segment.Origin);
            for (int b = first; b <= last; b++)
            {
                float height = heights[b];
                if (height < 0.05f)
                {
                    continue;
                }

                // Clip the bin to the visible part of the surface.
                float left = MathF.Max(segment.Origin + (b * field.BinWidth), segment.Start);
                float right = MathF.Min(segment.Origin + ((b + 1) * field.BinWidth), segment.End);
                if (right <= left)
                {
                    continue;
                }

                float halfWidth = (right - left) / 2f;
                float centerX = (left + right) / 2f;
                float bottom = segment.Position;

                // Whole pixels solid, the fraction as a half-transparent top row: a soft, smooth top edge.
                float whole = MathF.Floor(height);
                float fraction = height - whole;
                if (whole > 0f)
                {
                    frame.Add(new Sprite(new Vector2(centerX, bottom - (whole / 2f)), new Vector2(halfWidth, whole / 2f), 0f, SpriteShape.Rectangle, snow));
                }

                if (fraction > 0.05f)
                {
                    frame.Add(new Sprite(new Vector2(centerX, bottom - whole - 0.5f), new Vector2(halfWidth, 0.5f), 0f, SpriteShape.Rectangle, snow * fraction));
                }

                // A light blue shade towards the bottom gives the pile some volume.
                float shade = MathF.Min(whole, MathF.Max(1f, height * 0.3f));
                if (shade >= 1f)
                {
                    frame.Add(new Sprite(new Vector2(centerX, bottom - (shade / 2f)), new Vector2(halfWidth, shade / 2f), 0f, SpriteShape.Rectangle, shadow));
                }

                // Glitter: now and then a bin near the top of the pile twinkles.
                if (height > 2f * _scale && Hash(b, (int)segment.Key.OwnerId, twinkle) < 0.012f)
                {
                    float glint = 0.5f + (0.5f * Hash(b, twinkle, 7));
                    frame.Add(new Sprite(
                        new Vector2(centerX, bottom - height + (1.5f * _scale)),
                        new Vector2(1.2f, 1.2f) * _scale,
                        MathF.PI / 4f,
                        SpriteShape.Flake,
                        Sprite.Premultiply(Vector3.One, MathF.Min(1f, glint * brightness)))
                    { Variant = 1 });
                }
            }
        }
    }

    private void EmitClumps(RenderFrame frame, ReadOnlySpan<TrackedWindow> windows, Vector3 color, float brightness)
    {
        Vector4 snow = Sprite.Premultiply(color, MathF.Min(1f, 0.95f * brightness));
        for (int i = 0; i < _clumps; i++)
        {
            if (WindowOcclusion.HidesFalling(windows, _clumpX[i], _clumpY[i], _clumpHome[i]))
            {
                continue;
            }

            float radius = ClumpRadius(_clumpVolume[i]);
            var center = new Vector2(_clumpX[i], _clumpY[i]);
            frame.Add(new Sprite(center, new Vector2(radius, radius * 0.85f), _clumpRotation[i], SpriteShape.Disc, snow));

            // A smaller lump on the side makes it look less like a ball.
            var offset = new Vector2(MathF.Cos(_clumpRotation[i]), MathF.Sin(_clumpRotation[i])) * radius * 0.6f;
            frame.Add(new Sprite(center + offset, new Vector2(radius * 0.6f, radius * 0.55f), 0f, SpriteShape.Disc, snow));
        }
    }

    private void EmitFlakes(RenderFrame frame, ReadOnlySpan<TrackedWindow> windows, Vector3 color, float brightness)
    {
        for (int i = 0; i < _flakes; i++)
        {
            float z = _flakeZ[i];

            // Far flakes fall behind the windows; near ones only settle on top edges and never drift across a window's
            // content either (finding F-05).
            if (WindowOcclusion.HidesFalling(windows, _flakeX[i], _flakeY[i], WindowOcclusion.NoHome))
            {
                continue;
            }

            float radius = (0.8f + (3.2f * z * z)) * _scale;
            float alpha = MathF.Min(1f, (0.35f + (0.6f * z)) * brightness);

            // Small flakes cannot show a shape: they are soft blobs.
            int variant = radius >= 2f * _scale ? _flakeVariant[i] : 0;
            frame.Add(new Sprite(
                new Vector2(_flakeX[i], _flakeY[i]),
                new Vector2(radius, radius),
                _flakeRotation[i],
                SpriteShape.Flake,
                Sprite.Premultiply(color, alpha))
            { Variant = variant });
        }
    }

    private readonly record struct Motion(Vector2 Velocity, double Time);
}
