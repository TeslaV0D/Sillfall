using System.Numerics;
using System.Runtime.CompilerServices;
using Sillfall.Core.Desktop;
using Sillfall.Core.Displays;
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
public sealed class SnowEffect : IEffectSystem, ISnowWorld
{
    public const int MaxFlakes = 8_000;

    public const int MaxClumps = 1_000;

    /// <summary>Width of a height-field bin in pixels at 100 % scaling (PLAN.md: 2 px x DPI).</summary>
    public const int BinWidth = 2;

    /// <summary>Hard maximum pile height in pixels at 100 % scaling (snow v3 estimate; capacity profile is lower).</summary>
    public const float MaxPileHeight = 42f;

    /// <summary>Shelter depth for overhang exposure, in px at 100 % (snow v3 estimate).</summary>
    private const float ShelterDepthDip = 140f;

    /// <summary>How close a window side must be to count as a wall, in px at 100 % (snow v3 estimate).</summary>
    private const float WallProximityDip = 2f;

    /// <summary>How far a wall must rise above the surface, in px at 100 % (snow v3 estimate).</summary>
    private const float WallRiseDip = 8f;

    /// <summary>Row tolerance for neighbour surfaces, in px at 100 % (snow v3 estimate).</summary>
    private const float NeighborRowDip = 2f;

    /// <summary>Horizontal gap for neighbour ends, in px at 100 % (snow v3 estimate).</summary>
    private const float NeighborGapDip = 2f;

    /// <summary>Air gap under a ceiling, in px at 100 % (snow v3 estimate).</summary>
    private const float CeilingAirGapDip = 1f;

    /// <summary>Share of the flakes that are near enough to land on windows. The others fall behind them.</summary>
    public const float NearShare = 0.65f;

    /// <summary>Static friction coefficient for pile sliding (snow v3 estimate).</summary>
    public const float StaticFriction = 2.5f;

    /// <summary>Kinetic friction coefficient for pile sliding (snow v3 estimate).</summary>
    public const float KineticFriction = 1.2f;

    /// <summary>
    /// A move this far (px at 100 %) out of rest, in one step, is a jump: the window was carried there (a browser's tab
    /// drag catching up with the pointer, Win+Shift+Arrow). The snow goes along; no velocity or acceleration is derived
    /// from the jump. Snaps that change the size are handled as resizes.
    /// </summary>
    public const float SnapJumpDip = 200f;

    /// <summary>Smoothing time constant for window velocity, seconds (snow v3 estimate).</summary>
    private const float MotionSmoothTau = 0.04f;

    /// <summary>
    /// Smoothing time constant for window acceleration, seconds. Positions that wobble by a few pixels between samples
    /// (custom frames, irregular updates) give alternating spikes that cancel out here instead of flinging the snow.
    /// </summary>
    private const float AccelerationSmoothTau = 0.03f;

    /// <summary>Largest window acceleration the snow feels, px/s² at 100 %. Above it a sample is noise, not a hand.</summary>
    private const float MaxWindowAcceleration = 20000f;

    /// <summary>Fastest the snow slides relative to its window, px/s at 100 %.</summary>
    private const float MaxSlideSpeed = 1500f;

    /// <summary>Fastest a clump leaves a moving window, px/s at 100 %: it falls in sight instead of leaving the screen at once.</summary>
    private const float MaxShedSpeed = 1200f;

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
    private float[] _geometryCeiling = [];
    private float[] _geometryExposure = [];
    private Pcg32 _random;
    private float _spawnDebt;
    private float _scale = 1f;
    private SnowLedger _ledger;
    private SimulationContext? _world;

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

    /// <summary>Smoothed cursor velocity for brush launches (snow v3, τ ≈ 70 ms).</summary>
    private Vector2 _brushVelocity;

    /// <summary>Smoothed brush power (snow v3, τ ≈ 60 ms).</summary>
    private float _brushPower;

    private const int MaxLiftSamples = 256;
    private readonly float[] _liftX = new float[MaxLiftSamples];
    private readonly float[] _liftY = new float[MaxLiftSamples];
    private readonly float[] _liftVolume = new float[MaxLiftSamples];
    private readonly float[] _liftFloor = new float[MaxLiftSamples];
    private readonly long[] _liftHome = new long[MaxLiftSamples];
    private readonly float[] _liftPileMid = new float[MaxLiftSamples];
    private readonly float[] _liftLocalX = new float[MaxLiftSamples];
    private readonly SnowField?[] _liftField = new SnowField?[MaxLiftSamples];
    private int _liftRead;
    private int _liftWrite;
    private int _liftCount;

    /// <summary>Age of each powder particle in seconds (fade-in for brush particles).</summary>
    private readonly float[] _powderAge = new float[MaxPowder];

    /// <summary>0 = chunk, 1 = powder, 2 = dust (decoration).</summary>
    private readonly byte[] _powderKind = new byte[MaxPowder];

    private const byte PowderKindChunk = 0;
    private const byte PowderKindPowder = 1;
    private const byte PowderKindDust = 2;
    private const float BrushVelocityTau = 0.07f;
    private const float BrushPowerTau = 0.06f;
    private const float BrushFadeIn = 0.07f;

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

    /// <summary>Speed of the fastest clump in the air, in pixels per second. For tests.</summary>
    public float FastestClumpSpeed
    {
        get
        {
            float fastest = 0f;
            for (int i = 0; i < _clumps; i++)
            {
                fastest = MathF.Max(fastest, MathF.Sqrt((_clumpVx[i] * _clumpVx[i]) + (_clumpVy[i] * _clumpVy[i])));
            }

            return fastest;
        }
    }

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
    public float BrushVolumeDebt
    {
        get
        {
            float sum = _brushVolumeDebt;
            for (int n = 0, i = _liftRead; n < _liftCount; n++, i = (i + 1) % MaxLiftSamples)
            {
                sum += _liftVolume[i];
            }

            return sum;
        }
    }

    /// <summary>Snow volume that left the screen or timed out as spindrift, in square pixels. For mass-balance tests.</summary>
    public float BlownAwayVolume => _ledger.BlownAwayVolume;

    /// <summary>The mass books (ADR-0020). Written by this effect, snow play and visitors.</summary>
    public ref SnowLedger Ledger => ref _ledger;

    /// <summary>
    /// Pause pile brushing while snow mode is on, otherwise rolling would erase the pile. The flake wake stays.
    /// </summary>
    public bool BrushPaused { get; set; }

    /// <summary>Volume on every field (lying + sheds + captured), in square pixels.</summary>
    public float LyingVolume
    {
        get
        {
            float sum = 0f;
            foreach (SnowField pile in _fields.Values)
            {
                sum += pile.Volume + pile.LeftShed + pile.RightShed + pile.CapturedVolume;
            }

            return sum;
        }
    }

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

    /// <inheritdoc />
    public SnowField? FieldOf(SurfaceKey key) => _fields.GetValueOrDefault(key);

    /// <inheritdoc />
    public float SurfaceHeightAt(SurfaceKey key, float localX)
    {
        if (!_fields.TryGetValue(key, out SnowField? field) || field.Count == 0)
        {
            return 0f;
        }

        return field.DisplayHeight(field.BinAt(localX));
    }

    /// <inheritdoc />
    public float Take(SurfaceKey key, float localX, float radius, float maxDepth)
    {
        if (!_fields.TryGetValue(key, out SnowField? field))
        {
            return 0f;
        }

        return field.Take(localX, radius, maxDepth);
    }

    /// <inheritdoc />
    public void Deposit(SurfaceKey key, float localX, float volume, float spread)
    {
        if (volume <= 0f || !_fields.TryGetValue(key, out SnowField? field))
        {
            return;
        }

        if (spread > 0f)
        {
            field.AddSpread(localX, volume);
        }
        else
        {
            field.Add(localX, volume);
        }
    }

    /// <inheritdoc />
    public int SpawnClumps(Vector2 at, Vector2 velocity, float volume, long homeWindow)
    {
        if (volume <= 0f)
        {
            return 0;
        }

        float piece = ClumpVolume * _scale * _scale;
        float remaining = volume;
        int spawned = 0;
        float floor = at.Y;
        while (remaining > 1e-6f && _clumps < MaxClumps)
        {
            float take = MathF.Min(piece, remaining);
            if (!SpawnClump(at.X, at.Y, take, velocity, floor, homeWindow))
            {
                break;
            }

            remaining -= take;
            spawned++;
        }

        if (remaining > 1e-6f)
        {
            DepositBelow(at, remaining);
        }

        return spawned;
    }

    /// <inheritdoc />
    public void SetFootprint(SurfaceKey key, int bodyId, float localLeft, float localRight)
    {
        if (_fields.TryGetValue(key, out SnowField? field))
        {
            field.SetFootprint(bodyId, localLeft, localRight);
        }
    }

    /// <inheritdoc />
    public void ClearFootprint(SurfaceKey key, int bodyId)
    {
        if (_fields.TryGetValue(key, out SnowField? field))
        {
            field.ClearFootprint(bodyId);
        }
    }

    /// <inheritdoc />
    public void ForEachField(FieldVisitor visit)
    {
        ArgumentNullException.ThrowIfNull(visit);
        foreach (KeyValuePair<SurfaceKey, SnowField> entry in _fields)
        {
            visit(entry.Key, entry.Value);
        }
    }

    /// <summary>
    /// Covers every visible window top edge and floor with <paramref name="height"/> pixels of snow (at 100 %),
    /// sloped at the angle of repose. For previews and the sandbox.
    /// </summary>
    public void Fill(SimulationContext context, float height)
    {
        ArgumentNullException.ThrowIfNull(context);
        _scale = context.PixelScale;
        _world = context;
        _brushVolumeDebt = 0f;
        float before = LyingVolume;
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (segment.IsHorizontal && FieldFor(segment, context) is { } field)
            {
                field.Fill(height * _scale);
            }
        }

        _ledger.AddedVolume += MathF.Max(0f, LyingVolume - before);
    }

    public void Simulate(float dt, SimulationContext context)
    {
        float intensity = Settings.ClampedIntensity;
        _scale = context.PixelScale;
        _world = context;
        _powderSpawnedThisStep = 0;
        Spawn(dt, intensity, context);
        float rawPower = CursorPower(context);
        // Fast attack, slower release so a single-frame flick still carves, while stopping stays soft.
        float powerTau = rawPower > _brushPower ? BrushPowerTau * 0.35f : BrushPowerTau;
        float powerAlpha = 1f - MathF.Exp(-dt / powerTau);
        _brushPower += (rawPower - _brushPower) * powerAlpha;
        float velAlpha = 1f - MathF.Exp(-dt / BrushVelocityTau);
        _brushVelocity += (context.CursorVelocity - _brushVelocity) * velAlpha;
        // Seed velocity immediately on the first moving sample so launches are not stuck at zero.
        if (_brushVelocity.LengthSquared() < 1f && context.CursorVelocity.LengthSquared() > 1f)
        {
            _brushVelocity = context.CursorVelocity;
        }
        float cursorPower = _brushPower;
        ApplyCursorWake(dt, context, cursorPower);
        if (!BrushPaused && (cursorPower > 0f || _liftCount > 0 || _brushVolumeDebt > 0f))
        {
            if (cursorPower > 0f)
            {
                BrushPiles(dt, context, cursorPower);
            }

            float piece = PowderPieceVolume;
            SpawnBrushDebt(_brushVelocity, context.CursorScale, piece, maxDebt: 20f * piece, dt);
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
                OnResized(key, windowEvent, context);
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
        _world = context;
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (segment.IsHorizontal)
            {
                FieldFor(segment, context);
            }
        }

        // Clear neighbour links, then recompute ceiling / exposure / ends for every live horizontal field.
        foreach (SnowField field in _fields.Values)
        {
            field.LeftNeighbor = null;
            field.RightNeighbor = null;
        }

        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal || !_fields.TryGetValue(segment.Key, out SnowField? field))
            {
                continue;
            }

            UpdateFieldGeometry(field, segment, context);
        }

        WireNeighbors(context);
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
        uint seed = unchecked((uint)(segment.Key.OwnerId * unchecked((long)0x9E3779B1u))) ^ (uint)segment.Key.Edge;
        bool isFloor = segment.Key.Edge == SurfaceEdge.Floor;
        field = new SnowField(width, binWidth, MaxPileHeight * _scale, ReposeSlope * binWidth, seed, _scale, isFloor);
        _fields.Add(segment.Key, field);
        return field;
    }

    private void EnsureGeometryBuffers(int count)
    {
        if (_geometryCeiling.Length < count)
        {
            _geometryCeiling = new float[count];
            _geometryExposure = new float[count];
        }
    }

    private void UpdateFieldGeometry(SnowField field, in SurfaceSegment segment, SimulationContext context)
    {
        int n = field.Count;
        EnsureGeometryBuffers(n);
        float[] ceiling = _geometryCeiling;
        float[] exposure = _geometryExposure;
        float scale = _scale;
        float seamGap = SurfaceExtractor.SeamGapDip * scale;
        float shelter = ShelterDepthDip * scale;
        float air = CeilingAirGapDip * scale;
        float wallProx = WallProximityDip * scale;
        float wallRise = WallRiseDip * scale;
        int row = segment.Position;
        int origin = segment.Origin;
        int binWidth = field.BinWidth;
        ReadOnlySpan<TrackedWindow> windows = context.Windows.Windows;
        IReadOnlyList<MonitorInfo> monitors = context.Monitors;

        for (int b = 0; b < n; b++)
        {
            float x = origin + ((b + 0.5f) * binWidth);
            float bestGap = float.PositiveInfinity;
            float overhangLeft = 0f;
            float overhangRight = 0f;
            bool hasOverhang = false;

            foreach (TrackedWindow window in windows)
            {
                if (segment.Key.Edge == SurfaceEdge.Top && window.Id == segment.Key.OwnerId)
                {
                    continue;
                }

                PixelRect bounds = window.Bounds;
                if (x < bounds.Left || x >= bounds.Right)
                {
                    continue;
                }

                float bottom = bounds.Bottom;
                if (bottom > row)
                {
                    continue;
                }

                float gap = row - bottom;
                if (gap < bestGap)
                {
                    bestGap = gap;
                    overhangLeft = bounds.Left;
                    overhangRight = bounds.Right;
                    hasOverhang = true;
                }
            }

            // Monitor top when no window sits above this bin.
            float monitorGap = float.PositiveInfinity;
            for (int m = 0; m < monitors.Count; m++)
            {
                PixelRect mb = monitors[m].Bounds;
                if (x < mb.Left || x >= mb.Right || row < mb.Top || row > mb.Bottom)
                {
                    continue;
                }

                monitorGap = MathF.Min(monitorGap, row - mb.Top);
            }

            float geometric = hasOverhang ? bestGap : monitorGap;
            if (float.IsInfinity(geometric))
            {
                geometric = MaxPileHeight * scale;
            }

            ceiling[b] = MathF.Max(0f, geometric - air);

            if (!hasOverhang)
            {
                exposure[b] = 1f;
            }
            else
            {
                float e = Smoothstep(seamGap, shelter, bestGap);
                float edgeReach = 1.5f * MathF.Max(bestGap, 1f);
                float distEnd = MathF.Min(x - overhangLeft, overhangRight - x);
                if (distEnd < edgeReach)
                {
                    e = Lerp(1f, e, Math.Clamp(distEnd / edgeReach, 0f, 1f));
                }

                exposure[b] = Math.Clamp(e, 0f, 1f);
            }
        }

        SnowEndKind left = ClassifyEnd(field, segment, left: true, wallProx, wallRise, context);
        SnowEndKind right = ClassifyEnd(field, segment, left: false, wallProx, wallRise, context);
        field.SetGeometry(ceiling.AsSpan(0, n), exposure.AsSpan(0, n), left, right);
    }

    private SnowEndKind ClassifyEnd(SnowField field, in SurfaceSegment segment, bool left, float wallProx, float wallRise, SimulationContext context)
    {
        int endX = left ? segment.Origin : segment.Origin + field.Width;
        int row = segment.Position;
        float neighborRow = NeighborRowDip * _scale;
        float neighborGap = NeighborGapDip * _scale;

        // Walls: any window side near the end that rises above the surface.
        foreach (TrackedWindow window in context.Windows.Windows)
        {
            if (segment.Key.Edge == SurfaceEdge.Top && window.Id == segment.Key.OwnerId)
            {
                continue;
            }

            PixelRect b = window.Bounds;
            float side = left ? b.Right : b.Left;
            if (MathF.Abs(side - endX) > wallProx)
            {
                continue;
            }

            if (b.Top <= row - wallRise && b.Bottom >= row)
            {
                return SnowEndKind.Wall;
            }
        }

        // Neighbouring horizontal surface on the same row.
        foreach (SurfaceSegment other in context.Surfaces.Segments)
        {
            if (!other.IsHorizontal || other.Key == segment.Key)
            {
                continue;
            }

            if (MathF.Abs(other.Position - row) > neighborRow)
            {
                continue;
            }

            if (left)
            {
                if (MathF.Abs(other.End - endX) <= neighborGap || MathF.Abs(other.Start - endX) <= neighborGap)
                {
                    // Prefer a surface that ends just left of us.
                    if (other.End <= endX + neighborGap && other.Start < endX)
                    {
                        return SnowEndKind.Neighbor;
                    }
                }
            }
            else if (other.Start >= endX - neighborGap && other.Start <= endX + neighborGap)
            {
                return SnowEndKind.Neighbor;
            }
        }

        // Floor at a monitor edge without a same-row neighbour floor: wall (corner drift).
        if (segment.Key.Edge == SurfaceEdge.Floor)
        {
            int monitorIndex = (int)segment.Key.OwnerId;
            if (monitorIndex >= 0 && monitorIndex < context.Monitors.Count)
            {
                PixelRect work = context.Monitors[monitorIndex].WorkArea;
                bool atEdge = left ? endX <= work.Left + 1 : endX >= work.Right - 1;
                if (atEdge)
                {
                    bool hasNeighbourFloor = false;
                    foreach (SurfaceSegment other in context.Surfaces.Segments)
                    {
                        if (other.Key.Edge != SurfaceEdge.Floor || other.Key == segment.Key)
                        {
                            continue;
                        }

                        if (MathF.Abs(other.Position - row) <= neighborRow)
                        {
                            hasNeighbourFloor = true;
                            break;
                        }
                    }

                    return hasNeighbourFloor ? SnowEndKind.Neighbor : SnowEndKind.Wall;
                }
            }
        }

        return SnowEndKind.Open;
    }

    private void WireNeighbors(SimulationContext context)
    {
        float neighborRow = NeighborRowDip * _scale;
        float neighborGap = NeighborGapDip * _scale;
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal || !_fields.TryGetValue(segment.Key, out SnowField? field))
            {
                continue;
            }

            int row = segment.Position;
            if (field.LeftEnd == SnowEndKind.Neighbor)
            {
                int endX = segment.Origin;
                field.LeftNeighbor = FindNeighborField(segment.Key, row, endX, lookingLeft: true, neighborRow, neighborGap, context);
            }

            if (field.RightEnd == SnowEndKind.Neighbor)
            {
                int endX = segment.Origin + field.Width;
                field.RightNeighbor = FindNeighborField(segment.Key, row, endX, lookingLeft: false, neighborRow, neighborGap, context);
            }
        }
    }

    private SnowField? FindNeighborField(
        SurfaceKey self,
        int row,
        int endX,
        bool lookingLeft,
        float neighborRow,
        float neighborGap,
        SimulationContext context)
    {
        SnowField? best = null;
        float bestDist = float.MaxValue;
        foreach (SurfaceSegment other in context.Surfaces.Segments)
        {
            if (!other.IsHorizontal || other.Key == self || !_fields.TryGetValue(other.Key, out SnowField? field))
            {
                continue;
            }

            if (MathF.Abs(other.Position - row) > neighborRow)
            {
                continue;
            }

            float dist;
            if (lookingLeft)
            {
                dist = MathF.Abs(other.End - endX);
                if (other.End > endX + neighborGap)
                {
                    continue;
                }
            }
            else
            {
                dist = MathF.Abs(other.Start - endX);
                if (other.Start < endX - neighborGap)
                {
                    continue;
                }
            }

            if (dist <= neighborGap && dist < bestDist)
            {
                bestDist = dist;
                best = field;
            }
        }

        return best;
    }

    private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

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
                    float localX = nextX - segment.Origin;
                    int bin = field.BinAt(localX);
                    float exposure = field.Exposures[bin];
                    if (exposure >= 1f || _random.NextFloat() < exposure)
                    {
                        float added = VolumePerFlake * (0.6f + (0.8f * z)) * _scale * _scale;
                        field.AddSpread(localX, added);
                        _ledger.AddedVolume += added;
                    }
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
                        field.AddSpread(local + offset, volume / pieces);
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
                _ledger.BlownAwayVolume += _clumpVolume[i];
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

            field.Relax(passes: 2, dt: dt);

            float clump = ClumpVolume * _scale * _scale;
            if (melting)
            {
                _ledger.MeltedVolume += field.Melt(dt, rate, MeltLinear * _scale);

                // Once only a trace is left, it is gone: no remainder keeps the render loop alive.
                if (field.Peak < GoneHeight * _scale && field.LeftShed < clump && field.RightShed < clump)
                {
                    _ledger.MeltedVolume += field.TakeAll();
                    continue;
                }
            }

            // The floor's ends are monitor edges: snow pushed over them leaves the desktop.
            if (isFloor)
            {
                _ledger.BlownAwayVolume += field.LeftShed + field.RightShed;
                field.LeftShed = 0f;
                field.RightShed = 0f;
                continue;
            }

            // Snow pushed over a window's ends falls as clumps from its corners.
            PixelRect bounds = context.Windows[index].Bounds;
            while (field.LeftShed >= clump)
            {
                if (!SpawnClump(bounds.Left - ClumpRadius(clump), bounds.Top - (2f * _scale), clump, new Vector2(-15f, 0f) * _scale, bounds.Top, key.OwnerId))
                {
                    break;
                }

                field.LeftShed -= clump;
            }

            while (field.RightShed >= clump)
            {
                if (!SpawnClump(bounds.Right + ClumpRadius(clump), bounds.Top - (2f * _scale), clump, new Vector2(15f, 0f) * _scale, bounds.Top, key.OwnerId))
                {
                    break;
                }

                field.RightShed -= clump;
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
        Vector2 sample = windowEvent.Velocity;
        Vector2 smoothed = sample;
        Vector2 acceleration = Vector2.Zero;
        float dt = (float)FrameTimeFallback(now, id);

        // A jump out of rest: the window was carried (a browser's tab drag catching up with the pointer). The snow
        // goes along, and the jump makes no velocity: dividing it by one frame would fling the snow off the screen.
        float jumpX = windowEvent.Bounds.Left - windowEvent.PreviousBounds.Left;
        float jumpY = windowEvent.Bounds.Top - windowEvent.PreviousBounds.Top;
        float jump = MathF.Sqrt((jumpX * jumpX) + (jumpY * jumpY));
        bool wasResting = !_motion.TryGetValue(id, out Motion prior) || now - prior.Time > MoveGap || prior.SmoothedVelocity.Length() < 30f * _scale;
        if (wasResting && jump > SnapJumpDip * _scale)
        {
            _motion[id] = new Motion(Vector2.Zero, Vector2.Zero, now);
            return;
        }

        if (_motion.TryGetValue(id, out Motion motion) && now - motion.Time <= MoveGap)
        {
            float alpha = 1f - MathF.Exp(-dt / MotionSmoothTau);
            smoothed = motion.SmoothedVelocity + ((sample - motion.SmoothedVelocity) * alpha);
            Vector2 raw = ClampLength((smoothed - motion.SmoothedVelocity) / MathF.Max(dt, 1e-4f), MaxWindowAcceleration * _scale);
            float beta = 1f - MathF.Exp(-dt / AccelerationSmoothTau);
            acceleration = motion.Acceleration + ((raw - motion.Acceleration) * beta);
        }

        _motion[id] = new Motion(smoothed, acceleration, now);
        StepSlide(id, windowEvent.Bounds, dt, context);
    }

    private void OnResized(SurfaceKey key, in WindowEvent windowEvent, SimulationContext context)
    {
        if (!_fields.TryGetValue(key, out SnowField? field))
        {
            return;
        }

        PixelRect next = windowEvent.Bounds;
        PixelRect prev = windowEvent.PreviousBounds;
        if (prev.IsEmpty)
        {
            field.Resize(next.Width);
            return;
        }

        // Both edges moved (maximize / restore / snap size): dump snow from the old place.
        if (next.Left != prev.Left && next.Right != prev.Right)
        {
            float jump = MathF.Max(MathF.Abs(next.Left - prev.Left), MathF.Abs(next.Right - prev.Right));
            if (jump > SnapJumpDip * _scale * 0.25f)
            {
                SlideOff(key, prev, 1f, Vector2.Zero, toss: false);
            }

            field.ResizeAnchored(next.Left, next.Right, prev.Left, prev.Right);
            return;
        }

        field.ResizeAnchored(next.Left, next.Right, prev.Left, prev.Right);
        EmitShedClumps(key, next, context);
    }

    /// <summary>Random spread for a clump leaving a window end, in px/s at 100 %.</summary>
    private Vector2 ShedScatter() => new(_random.NextFloat(-40f, 40f), _random.NextFloat(-70f, 10f));

    private static Vector2 ClampLength(Vector2 value, float max)
    {
        float lengthSquared = value.LengthSquared();
        return lengthSquared > max * max ? value * (max / MathF.Sqrt(lengthSquared)) : value;
    }

    private float FrameTimeFallback(double now, long id)
    {
        if (_motion.TryGetValue(id, out Motion motion) && now > motion.Time)
        {
            return Math.Clamp((float)(now - motion.Time), 1f / 240f, MoveGap);
        }

        return 1f / 120f;
    }

    /// <summary>Integrates friction sliding for every pile whose window recently moved, and decays the rest.</summary>
    private void DetectStops(SimulationContext context)
    {
        if (_motion.Count == 0)
        {
            return;
        }

        _staleMotion.Clear();
        float dt = 1f / 120f;
        foreach (KeyValuePair<long, Motion> entry in _motion)
        {
            if (context.Time - entry.Value.Time <= MoveGap)
            {
                int live = context.Windows.IndexOf(entry.Key);
                if (live >= 0)
                {
                    // Keep sliding while the window is still being tracked as recently moved.
                    StepSlide(entry.Key, context.Windows[live].Bounds, dt, context);
                }

                continue;
            }

            _staleMotion.Add(entry.Key);
            // Hard stop: acceleration flips against the prior velocity → snow slides forward over the leading end.
            Vector2 velocity = entry.Value.SmoothedVelocity;
            if (velocity.Length() > 30f * _scale)
            {
                int index = context.Windows.IndexOf(entry.Key);
                if (index >= 0)
                {
                    // A real stop after a sustained move, not a noisy sample: it may brake harder than a single sample.
                    Vector2 brake = ClampLength(-velocity / MotionSmoothTau, 3f * MaxWindowAcceleration * _scale);
                    _motion[entry.Key] = new Motion(Vector2.Zero, brake, context.Time);
                    StepSlide(entry.Key, context.Windows[index].Bounds, dt, context);
                    StepSlide(entry.Key, context.Windows[index].Bounds, dt, context);
                    StepSlide(entry.Key, context.Windows[index].Bounds, dt, context);
                }
            }
        }

        foreach (long id in _staleMotion)
        {
            _motion.Remove(id);
        }
    }

    private void StepSlide(long id, PixelRect bounds, float dt, SimulationContext context)
    {
        var key = new SurfaceKey(id, SurfaceEdge.Top);
        if (!_fields.TryGetValue(key, out SnowField? field) || field.IsBare || field.IsEmpty)
        {
            return;
        }

        if (!_motion.TryGetValue(id, out Motion motion))
        {
            return;
        }

        float a = -motion.Acceleration.X;
        float stick = StaticFriction * Gravity * _scale;
        float slip = KineticFriction * Gravity * _scale;
        float slide = field.SlideVelocity;

        // Vertical yank: lift the top layer as powder that may land back.
        float aY = motion.Acceleration.Y;
        if (aY > Gravity * _scale)
        {
            float share = MathF.Min(1f, ((aY / (Gravity * _scale)) - 1f) * 4f * dt);
            LiftTopAsPowder(field, bounds, share, motion.SmoothedVelocity, id);
        }

        if (slide == 0f && MathF.Abs(a) <= stick)
        {
            return;
        }

        float sign = slide == 0f ? MathF.Sign(a) : MathF.Sign(slide);
        if (sign == 0f)
        {
            sign = 1f;
        }

        slide += (a - (slip * sign)) * dt;
        slide = Math.Clamp(slide, -MaxSlideSpeed * _scale, MaxSlideSpeed * _scale);
        if (MathF.Abs(slide) < 2f * _scale && MathF.Abs(a) <= stick)
        {
            slide = 0f;
        }

        field.SlideVelocity = slide;
        if (slide == 0f)
        {
            return;
        }

        float pixels = slide * dt;
        field.Advect(pixels);
        EmitShedClumps(key, bounds, context, worldVelocityX: motion.SmoothedVelocity.X + slide);
    }

    private void LiftTopAsPowder(SnowField field, PixelRect bounds, float share, Vector2 windowVelocity, long home)
    {
        if (share <= 0f)
        {
            return;
        }

        ReadOnlySpan<float> heights = field.Heights;
        for (int b = 0; b < field.Count; b++)
        {
            float h = heights[b];
            if (h <= 0.4f * _scale)
            {
                continue;
            }

            float take = (h - (0.4f * _scale)) * share;
            float volume = field.Lift(b, take);
            if (volume <= 0f)
            {
                continue;
            }

            float x = bounds.Left + ((b + 0.5f) * field.BinWidth);
            float y = bounds.Top - h;
            if (!SpawnPowder(
                    x,
                    y,
                    windowVelocity + (new Vector2(_random.NextFloat(-20f, 20f), -_random.NextFloat(10f, 40f)) * _scale),
                    volume,
                    life: float.PositiveInfinity,
                    size: MathF.Max(0.9f, MathF.Sqrt(volume / MathF.PI)),
                    home,
                    floor: 0f,
                    homeLocked: false))
            {
                field.AddSpread((b + 0.5f) * field.BinWidth, volume);
            }
        }
    }

    private void EmitShedClumps(SurfaceKey key, PixelRect bounds, SimulationContext context, float worldVelocityX = 0f)
    {
        if (!_fields.TryGetValue(key, out SnowField? field))
        {
            return;
        }

        float clump = ClumpVolume * _scale * _scale;
        var velocity = new Vector2(Math.Clamp(worldVelocityX, -MaxShedSpeed * _scale, MaxShedSpeed * _scale), 0f);
        // Each clump gets its own speed and a little lift, so a hard jerk scatters the snow instead of stringing it
        // out in a straight line of equally spaced clumps.
        while (field.LeftShed >= clump)
        {
            if (!SpawnClump(bounds.Left - ClumpRadius(clump), bounds.Top - (_random.NextFloat(1f, 4f) * _scale), clump, (velocity * _random.NextFloat(0.6f, 1f)) + (ShedScatter() + new Vector2(-15f, 0f)) * _scale, bounds.Top, key.OwnerId))
            {
                break;
            }

            field.LeftShed -= clump;
        }

        while (field.RightShed >= clump)
        {
            if (!SpawnClump(bounds.Right + ClumpRadius(clump), bounds.Top - (_random.NextFloat(1f, 4f) * _scale), clump, (velocity * _random.NextFloat(0.6f, 1f)) + (ShedScatter() + new Vector2(15f, 0f)) * _scale, bounds.Top, key.OwnerId))
            {
                break;
            }

            field.RightShed -= clump;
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
                field.AddSpread(x - bounds.Left, volume);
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

    /// <summary>
    /// When the clump pool is full, leftover volume from a burst is deposited on the nearest field below
    /// <paramref name="at"/>, never into thin air (ADR-0020).
    /// </summary>
    private void DepositBelow(Vector2 at, float volume)
    {
        if (volume <= 0f)
        {
            return;
        }

        if (_world is { } context && context.SurfaceIndex.TryFindLanding(at.X, at.Y - 1f, at.Y + 4000f, out SurfaceHit hit))
        {
            SurfaceSegment segment = context.Surfaces.Segments[hit.Segment];
            if (FieldFor(segment, context) is { } field)
            {
                field.AddSpread(at.X - segment.Origin, volume);
                return;
            }
        }

        // No landing: the nearest lying field, else book as blown away.
        SnowField? best = null;
        float bestDistance = float.MaxValue;
        foreach (KeyValuePair<SurfaceKey, SnowField> entry in _fields)
        {
            if (entry.Value.IsBare)
            {
                continue;
            }

            float mid = entry.Value.Width * 0.5f;
            float distance = MathF.Abs(mid - at.X);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = entry.Value;
            }
        }

        if (best is not null)
        {
            best.AddSpread(Math.Clamp(at.X, 0f, best.Width), volume);
        }
        else
        {
            _ledger.BlownAwayVolume += volume;
        }
    }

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
        _powderAge[i] = _powderAge[last];
        _powderKind[i] = _powderKind[last];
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

    private bool SpawnPowder(
        float x,
        float y,
        Vector2 velocity,
        float volume,
        float life,
        float size,
        long home,
        float floor,
        bool homeLocked,
        byte kind = PowderKindPowder,
        float age = 0f)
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
        _powderKind[i] = kind;
        _powderAge[i] = age;
        return true;
    }

    private void ApplyCursorWake(float dt, SimulationContext context, float power)
    {
        if (power <= 0f)
        {
            return;
        }

        Vector2 cursor = context.CursorPredicted;
        Vector2 velocity = _brushVelocity.LengthSquared() > 1f ? _brushVelocity : context.CursorVelocity;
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
        Vector2 velocity = _brushVelocity;
        float s = context.CursorScale;
        float radius = BrushRadius * s;
        float floor = BrushFloor * _scale;

        float minX = MathF.Min(previous.X, predicted.X) - radius;
        float maxX = MathF.Max(previous.X, predicted.X) + radius;
        bool poking = MathF.Abs(velocity.Y) > MathF.Abs(velocity.X);
        float plowShare = Lerp(0.5f, 0.15f, power);
        float dir = velocity.X >= 0f ? 1f : -1f;

        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal)
            {
                continue;
            }

            float top = segment.Position;
            float cursorY = predicted.Y;
            float bandTop = top - (MaxPileHeight * _scale) - (24f * s);
            float bandBottom = top + (36f * s);
            if (cursorY < bandTop || cursorY > bandBottom)
            {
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
            bool liftedAny = false;

            for (int bin = first; bin <= last; bin++)
            {
                float height = heights[bin];
                if (height <= floor)
                {
                    continue;
                }

                float binCenter = segment.Origin + ((bin + 0.5f) * field.BinWidth);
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

                liftedAny = true;
                float throwVol = volume;
                if (!poking && MathF.Abs(velocity.X) > 1f)
                {
                    float plow = volume * plowShare;
                    throwVol = volume - plow;
                    float plowX = binCenter + (dir * radius * _random.NextFloat(0.6f, 1.0f)) - segment.Origin;
                    field.AddSpread(plowX, plow);
                }

                if (throwVol > 0f)
                {
                    PushLiftSample(
                        binCenter,
                        crest,
                        throwVol,
                        powderFloor,
                        home,
                        pileMid,
                        binCenter - segment.Origin,
                        field);
                }
            }

            if (liftedAny)
            {
                // Round the trench walls after a brush pass on this field.
                field.Relax(passes: 2, dt: 0f);
            }
        }
    }

    private void PushLiftSample(float x, float y, float volume, float floor, long home, float pileMid, float localX, SnowField field)
    {
        if (_liftCount >= MaxLiftSamples)
        {
            // Drop the oldest sample's volume back onto its field so mass is not lost.
            SnowField? oldest = _liftField[_liftRead];
            float oldestVol = _liftVolume[_liftRead];
            float oldestLocal = _liftLocalX[_liftRead];
            oldest?.AddSpread(oldestLocal, oldestVol);
            _liftRead = (_liftRead + 1) % MaxLiftSamples;
            _liftCount--;
        }

        int i = _liftWrite;
        _liftX[i] = x;
        _liftY[i] = y;
        _liftVolume[i] = volume;
        _liftFloor[i] = floor;
        _liftHome[i] = home;
        _liftPileMid[i] = pileMid;
        _liftLocalX[i] = localX;
        _liftField[i] = field;
        _liftWrite = (_liftWrite + 1) % MaxLiftSamples;
        _liftCount++;
    }

    /// <summary>
    /// Turns lift samples into chunks, powder and dust along the swept path. Leftover volume stays in the ring
    /// buffer; when the powder pool is full, excess returns to the source field.
    /// </summary>
    private void SpawnBrushDebt(Vector2 velocity, float s, float piece, float maxDebt, float dt)
    {
        while (_liftCount > 0 && _powderSpawnedThisStep < MaxPowderPerStep && _powder < MaxPowder)
        {
            int i = _liftRead;
            float remaining = _liftVolume[i];
            if (remaining <= 0f)
            {
                _liftField[i] = null;
                _liftRead = (_liftRead + 1) % MaxLiftSamples;
                _liftCount--;
                continue;
            }

            // 35 % chunks, 65 % powder by volume.
            bool chunk = _random.NextFloat() < 0.35f;
            float emit = MathF.Min(remaining, chunk ? piece * _random.NextFloat(1.2f, 2.2f) : piece);
            // Stochastic rounding so tiny remainders still emit.
            if (emit < piece * 0.5f && _random.NextFloat() > emit / piece)
            {
                _liftField[i]?.AddSpread(_liftLocalX[i], remaining);
                _liftVolume[i] = 0f;
                continue;
            }

            if (!EmitBrushParticle(velocity, s, emit, _liftX[i], _liftY[i], _liftFloor[i], _liftHome[i], _liftPileMid[i], dt, chunk))
            {
                break;
            }

            remaining -= emit;
            _liftVolume[i] = remaining;
            if (remaining <= piece * 0.05f)
            {
                if (remaining > 0f)
                {
                    _liftField[i]?.AddSpread(_liftLocalX[i], remaining);
                }

                _liftField[i] = null;
                _liftRead = (_liftRead + 1) % MaxLiftSamples;
                _liftCount--;
            }
        }

        float queued = _brushVolumeDebt;
        for (int n = 0, idx = _liftRead; n < _liftCount; n++, idx = (idx + 1) % MaxLiftSamples)
        {
            queued += _liftVolume[idx];
        }

        if (_powder >= MaxPowder && queued > maxDebt)
        {
            float refund = queued - maxDebt;
            while (refund > 0f && _liftCount > 0)
            {
                int i = _liftRead;
                float take = MathF.Min(refund, _liftVolume[i]);
                _liftField[i]?.AddSpread(_liftLocalX[i], take);
                _liftVolume[i] -= take;
                refund -= take;
                if (_liftVolume[i] <= 0f)
                {
                    _liftField[i] = null;
                    _liftRead = (_liftRead + 1) % MaxLiftSamples;
                    _liftCount--;
                }
            }

            if (refund > 0f && _brushVolumeDebt > 0f)
            {
                float take = MathF.Min(refund, _brushVolumeDebt);
                _brushVolumeDebt -= take;
            }
        }
    }

    private bool EmitBrushParticle(
        Vector2 velocity,
        float s,
        float volume,
        float x,
        float y,
        float floor,
        long home,
        float pileMid,
        float dt,
        bool isChunk)
    {
        Vector2 push = BrushLaunchVelocity(velocity, s, x, pileMid, isChunk);
        float size = isChunk
            ? _random.NextFloat(1.6f, 2.8f) * s
            : _random.NextFloat(0.7f, 1.3f) * s;
        float startAge = _random.NextFloat() * dt;
        if (!SpawnPowder(
                x + _random.NextFloat(-0.5f, 0.5f) * BinWidth * _scale,
                y,
                push,
                volume,
                life: float.PositiveInfinity,
                size,
                home,
                floor,
                homeLocked: true,
                kind: isChunk ? PowderKindChunk : PowderKindPowder,
                age: startAge))
        {
            return false;
        }

        // Pre-integrate by the start age so emission is smooth across frame rates.
        int p = _powder - 1;
        _powderX[p] += _powderVx[p] * startAge;
        _powderY[p] += _powderVy[p] * startAge;
        _powderSpawnedThisStep++;

        if (_brushPower > 0.3f && (_powderSpawnedThisStep & 1) == 0 && _powder < MaxPowder)
        {
            Vector2 dustV = (push * 0.4f) + (new Vector2(_random.NextFloat(-30f, 30f), -_random.NextFloat(10f, 50f)) * s);
            SpawnPowder(
                x + _random.NextFloat(-2f, 2f) * s,
                y,
                dustV,
                volume: 0f,
                life: _random.NextFloat(0.5f, 1.1f),
                size: _random.NextFloat(2.5f, 5f) * s,
                home,
                floor: 0f,
                homeLocked: false,
                kind: PowderKindDust,
                age: 0f);
        }

        return true;
    }

    private Vector2 BrushLaunchVelocity(Vector2 cursorVelocity, float s, float binCenter, float pileMid, bool isChunk = false)
    {
        float speed = cursorVelocity.Length();
        float maxSpeed = 900f * s;
        Vector2 dir = speed > 1e-3f ? cursorVelocity / speed : new Vector2(binCenter >= pileMid ? 1f : -1f, 0f);
        float liftAngle = _random.NextFloat(15f, 35f) * (MathF.PI / 180f);
        float scatter = _random.NextFloat(-20f, 20f) * (MathF.PI / 180f);
        float angle = MathF.Atan2(dir.Y, dir.X) - liftAngle + scatter;
        float share = isChunk ? _random.NextFloat(0.35f, 0.65f) : _random.NextFloat(0.5f, 0.9f);
        float launch = MathF.Min(speed * share, maxSpeed);
        var push = new Vector2(MathF.Cos(angle) * launch, MathF.Sin(angle) * launch);

        float minSide = BrushMinSideSpeed * s * (isChunk ? 1f : 0.6f);
        if (MathF.Abs(push.X) < minSide)
        {
            float outward = binCenter >= pileMid ? 1f : -1f;
            if (MathF.Abs(cursorVelocity.Y) > MathF.Abs(cursorVelocity.X))
            {
                // Poking: spray to both sides based on bin vs cursor.
                outward = binCenter >= pileMid ? 1f : -1f;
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
            byte kind = _powderKind[i];
            float drag;
            float gravityShare;
            if (kind == PowderKindChunk)
            {
                drag = 0.9f;
                gravityShare = 0.85f;
            }
            else if (kind == PowderKindDust)
            {
                drag = 5f;
                gravityShare = 0.05f;
                _powderSize[i] *= 1f + (0.8f * dt);
            }
            else if (carriesVolume && _powderHomeLocked[i])
            {
                drag = 2.4f;
                gravityShare = 0.45f;
            }
            else
            {
                drag = PowderDecorationDrag;
                gravityShare = 0.25f;
            }

            _powderAge[i] += dt;
            _powderVy[i] += Gravity * _scale * gravityShare * dt;
            _powderVx[i] += (wind.X - _powderVx[i]) * MathF.Min(1f, drag * dt);
            _powderVy[i] += (wind.Y - _powderVy[i]) * MathF.Min(1f, drag * dt);
            if (kind is PowderKindPowder or PowderKindDust)
            {
                _powderVx[i] += MathF.Sin((_powderAge[i] * 6f) + i) * 18f * _scale * dt;
            }

            // Decorations always age; volume powder ages only when it has a finite safety lifetime (spindrift).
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
                        field.AddSpread(nextX - segment.Origin, volume);
                        if (kind == PowderKindChunk)
                        {
                            SpawnLandingPuff(nextX, nextY, volume);
                        }
                    }
                    else
                    {
                        _ledger.BlownAwayVolume += volume;
                    }
                }

                RemovePowder(i);
                continue;
            }

            if (_powderLife[i] <= 0f)
            {
                // Decorations fade; spindrift safety net books remaining volume as blown away.
                _ledger.BlownAwayVolume += volume;
                RemovePowder(i);
                continue;
            }

            _powderX[i] = nextX;
            _powderY[i] = nextY;
            if (nextY > bottom || nextX < leftBound || nextX > rightBound)
            {
                _ledger.BlownAwayVolume += volume;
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
                    field.AddSpread((bin + 0.5f) * field.BinWidth, volume);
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
                    field.AddSpread((bin + 0.5f) * field.BinWidth, volume);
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
                field.AddSpread((bin + 0.5f) * field.BinWidth, volume);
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
            float fadeIn = Math.Clamp(_powderAge[i] / BrushFadeIn, 0.4f, 1f);
            float lifeFade = _powderVolume[i] > 0f
                ? 1f
                : Math.Clamp(_powderLife[i] / (_powderKind[i] == PowderKindDust ? 0.8f : 0.4f), 0f, 1f);
            float alpha = MathF.Min(1f, 0.9f * brightness) * lifeFade * fadeIn;
            if (_powderKind[i] == PowderKindDust)
            {
                alpha = MathF.Min(0.2f * brightness * fadeIn * lifeFade, alpha);
            }

            if (alpha <= 0.01f)
            {
                continue;
            }

            float halfY = _powderKind[i] == PowderKindChunk ? radius * 0.8f : radius;
            frame.Add(new Sprite(
                new Vector2(_powderX[i], _powderY[i]),
                new Vector2(radius, halfY),
                _powderKind[i] == PowderKindChunk ? _powderAge[i] * 0.8f : 0f,
                SpriteShape.Flake,
                Sprite.Premultiply(color, alpha))
            { Variant = 0 });
        }
    }

    private void EmitPiles(RenderFrame frame, SimulationContext context, Vector3 color, float brightness)
    {
        int twinkle = (int)(context.Time * 3);
        float alpha = MathF.Min(1f, 0.95f * brightness);
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal || !_fields.TryGetValue(segment.Key, out SnowField? field) || field.IsBare)
            {
                continue;
            }

            field.RefreshDisplay();
            ReadOnlySpan<float> display = field.DisplayHeights;
            int first = field.BinAt(segment.Start - segment.Origin);
            int last = field.BinAt(segment.End - 1 - segment.Origin);
            float binWidth = field.BinWidth;
            for (int b = first; b <= last; b++)
            {
                float height = display[b];
                if (height < 0.05f)
                {
                    continue;
                }

                // Clip the bin to the visible part of the surface.
                float left = MathF.Max(segment.Origin + (b * binWidth), segment.Start);
                float right = MathF.Min(segment.Origin + ((b + 1) * binWidth), segment.End);
                if (right <= left)
                {
                    continue;
                }

                float halfWidth = (right - left) / 2f;
                float centerX = (left + right) / 2f;
                float bottom = segment.Position;

                // Smooth trapezoid: left/right heights from neighbouring display bins (snow v3).
                float hL = b > first ? 0.5f * (display[b - 1] + display[b]) : display[b];
                float hR = b < last ? 0.5f * (display[b] + display[b + 1]) : display[b];
                float bodyHeight = MathF.Max(hL, hR);
                if (bodyHeight < 0.05f)
                {
                    continue;
                }

                // Slope lighting: tilt left (uphill to the right) brightens a little; tilt right darkens.
                float leftH = b > first ? display[b - 1] : display[b];
                float rightH = b < last ? display[b + 1] : display[b];
                float slope = (rightH - leftH) / (2f * MathF.Max(binWidth, 1f));
                float light = 1f + Math.Clamp((-slope * 0.04f) - (MathF.Max(0f, slope) * 0.08f), -0.08f, 0.04f);
                Vector3 lit = color * light;
                Vector4 snow = Sprite.Premultiply(lit, alpha);
                Vector4 shadow = Sprite.Premultiply(s_shadowColor * lit, MathF.Min(1f, 0.28f * brightness));

                frame.Add(new Sprite(
                    new Vector2(centerX, bottom - (bodyHeight / 2f)),
                    new Vector2(halfWidth, bodyHeight / 2f),
                    0f,
                    SpriteShape.WaterFilm,
                    snow)
                {
                    Variant = hL,
                    Param = hR,
                });

                float shade = MathF.Max(1f, bodyHeight * 0.3f);
                if (shade >= 1f && bodyHeight >= 1f)
                {
                    frame.Add(new Sprite(
                        new Vector2(centerX, bottom - (shade / 2f)),
                        new Vector2(halfWidth, shade / 2f),
                        0f,
                        SpriteShape.WaterFilm,
                        shadow)
                    {
                        Variant = shade * (hL / MathF.Max(bodyHeight, 1e-3f)),
                        Param = shade * (hR / MathF.Max(bodyHeight, 1e-3f)),
                    });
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

    private readonly record struct Motion(Vector2 SmoothedVelocity, Vector2 Acceleration, double Time);
}
