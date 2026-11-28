using Sillfall.Core.Simulation;

namespace Sillfall.Core.Effects.Snow;

/// <summary>How snow behaves at one end of a <see cref="SnowField"/>.</summary>
public enum SnowEndKind : byte
{
    /// <summary>Nothing beside the end: overflow falls as clumps.</summary>
    Open = 0,

    /// <summary>A taller wall beside the end: snow banks up, no shedding.</summary>
    Wall = 1,

    /// <summary>Another horizontal surface beside the end: overflow passes to the neighbour.</summary>
    Neighbor = 2,
}

/// <summary>
/// Snow lying on one surface, as a height field: a row of bins across the surface width (PLAN.md, section 4.2;
/// ADR-0007 snow v3). Stored relative to the surface origin, so it moves with the window.
/// <para>
/// Heights are in pixels. Volumes are in square pixels (height times bin width), so snow keeps its amount
/// when bins are resampled. Every operation keeps the books: the volume on the field plus everything that
/// was shed (<see cref="LeftShed"/>, <see cref="RightShed"/>, <see cref="TakeAll"/>, <see cref="Shed"/>),
/// lifted (<see cref="Lift"/>), melted (<see cref="Melt"/>), or handed to a neighbour always equals the
/// volume added.
/// </para>
/// </summary>
public sealed class SnowField
{
    /// <summary>How many bins to each side a full bin spills into before snow falls over the end.</summary>
    public const int SpillDistance = 8;

    /// <summary>Hard ceiling on pile height in device-independent pixels at 100 % (snow v3 estimate).</summary>
    public const float HardMaxHeightDip = 42f;

    /// <summary>Soft-cap start as a share of effective capacity (snow v3 estimate).</summary>
    public const float SoftCapStart = 0.75f;

    /// <summary>Soft-cap end as a share of effective capacity (snow v3 estimate).</summary>
    public const float SoftCapEnd = 1.05f;

    /// <summary>Creep rate for small height differences, 1/s (snow v3 estimate).</summary>
    public const float CreepRate = 0.6f;

    /// <summary>Share of height that slides under friction; the rest stays put (snow v3 estimate).</summary>
    public const float SlideShare = 0.65f;

    private float[] _height;
    private float[] _capacity;
    private float[] _ceiling;
    private float[] _exposure;
    private float[] _slope;
    private float[] _display;
    private float[] _scratchA;
    private float[] _scratchB;
    private ushort[] _occupancy;
    private Pcg32 _random;
    private readonly uint _seed;
    private readonly float _scale;
    private readonly bool _isFloor;
    private readonly float _reposeSlope;
    private bool _receivingFromNeighbor;

    /// <param name="width">Width of the surface in pixels.</param>
    /// <param name="binWidth">Width of one bin in pixels.</param>
    /// <param name="maxHeight">Hard maximum pile height in pixels. More falls over the ends.</param>
    /// <param name="maxSlope">
    /// Base angle of repose as the largest height difference between neighbouring bins, in pixels.
    /// Per-bin slopes vary around this.
    /// </param>
    /// <param name="seed">Stable seed for the capacity profile (hash of the surface key).</param>
    /// <param name="scale">Monitor scale factor (1 = 100 %).</param>
    /// <param name="isFloor">Floors get a taller capacity profile and stronger dunes.</param>
    public SnowField(
        int width,
        int binWidth,
        float maxHeight,
        float maxSlope,
        uint seed = 1,
        float scale = 1f,
        bool isFloor = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(binWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSlope);
        BinWidth = binWidth;
        MaxHeight = maxHeight;
        MaxSlope = maxSlope;
        _reposeSlope = maxSlope;
        _seed = seed;
        _scale = MathF.Max(scale, 1e-3f);
        _isFloor = isFloor;
        _random = new Pcg32(seed);
        Width = Math.Max(width, 1);
        int count = BinCount(Width, binWidth);
        _height = new float[count];
        _capacity = new float[count];
        _ceiling = new float[count];
        _exposure = new float[count];
        _slope = new float[count];
        _display = new float[count];
        _scratchA = new float[count];
        _scratchB = new float[count];
        _occupancy = new ushort[count];
        BuildProfile(0, count);
        ClearCeiling();
    }

    public int BinWidth { get; }

    /// <summary>Hard maximum pile height in pixels.</summary>
    public float MaxHeight { get; }

    /// <summary>Base angle of repose (largest neighbour height difference) in pixels.</summary>
    public float MaxSlope { get; }

    /// <summary>Width of the surface in pixels.</summary>
    public int Width { get; private set; }

    public int Count => _height.Length;

    /// <summary>Height of every bin in pixels.</summary>
    public ReadOnlySpan<float> Heights => _height;

    /// <summary>Per-bin capacity profile in pixels (before ceiling).</summary>
    public ReadOnlySpan<float> Capacities => _capacity;

    /// <summary>Per-bin geometric ceiling in pixels.</summary>
    public ReadOnlySpan<float> Ceilings => _ceiling;

    /// <summary>Per-bin sky exposure in [0, 1].</summary>
    public ReadOnlySpan<float> Exposures => _exposure;

    /// <summary>Per-bin angle of repose (max neighbour difference) in pixels.</summary>
    public ReadOnlySpan<float> Slopes => _slope;

    /// <summary>Snow that slid over the left end and waits to fall as clumps, in square pixels.</summary>
    public float LeftShed { get; set; }

    /// <summary>Snow that slid over the right end and waits to fall as clumps, in square pixels.</summary>
    public float RightShed { get; set; }

    /// <summary>How the left end behaves (open, wall, or neighbour).</summary>
    public SnowEndKind LeftEnd { get; set; }

    /// <summary>How the right end behaves (open, wall, or neighbour).</summary>
    public SnowEndKind RightEnd { get; set; }

    /// <summary>Neighbour field when <see cref="LeftEnd"/> is <see cref="SnowEndKind.Neighbor"/>.</summary>
    public SnowField? LeftNeighbor { get; set; }

    /// <summary>Neighbour field when <see cref="RightEnd"/> is <see cref="SnowEndKind.Neighbor"/>.</summary>
    public SnowField? RightNeighbor { get; set; }

    /// <summary>Horizontal slide velocity relative to the window, in px/s (snow v3 friction model).</summary>
    public float SlideVelocity { get; set; }

    /// <summary>
    /// Snow deposited onto occupied bins this step (under sculptures), in square pixels. <see cref="SnowPlay.SnowBodySystem"/>
    /// drains it into the sculpture cap each step so mass stays booked.
    /// </summary>
    public float CapturedVolume { get; set; }

    /// <summary>Per-bin occupancy: 0 = free, otherwise body id + 1. Allocated in <see cref="Resize"/>, never in the step.</summary>
    public ReadOnlySpan<ushort> Occupancy => _occupancy;

    /// <summary>All snow lying on the field in square pixels, not counting what was shed.</summary>
    public float Volume
    {
        get
        {
            float sum = 0f;
            foreach (float height in _height)
            {
                sum += height;
            }

            return sum * BinWidth;
        }
    }

    /// <summary>Height of the highest bin in pixels.</summary>
    public float Peak
    {
        get
        {
            float peak = 0f;
            foreach (float height in _height)
            {
                peak = MathF.Max(peak, height);
            }

            return peak;
        }
    }

    /// <summary>Whether any snow lies on the field or waits to fall off it.</summary>
    public bool IsEmpty => LeftShed <= 0f && RightShed <= 0f && Peak <= 0f && CapturedVolume <= 0f;

    public int BinAt(float localX) => Math.Clamp((int)MathF.Floor(localX / BinWidth), 0, _height.Length - 1);

    /// <summary>
    /// Display-only smoothed height for drawing (does not change simulation).
    /// <c>(h[b-1] + 2h[b] + h[b+1]) / 4</c>.
    /// </summary>
    public float DisplayHeight(int bin)
    {
        bin = Math.Clamp(bin, 0, _height.Length - 1);
        float left = bin > 0 ? _height[bin - 1] : _height[bin];
        float right = bin < _height.Length - 1 ? _height[bin + 1] : _height[bin];
        return (left + (2f * _height[bin]) + right) * 0.25f;
    }

    /// <summary>Refreshes the display scratch buffer for every bin. Call once per frame before emitting.</summary>
    public void RefreshDisplay()
    {
        for (int i = 0; i < _height.Length; i++)
        {
            _display[i] = DisplayHeight(i);
        }
    }

    /// <summary>Cached display height from the last <see cref="RefreshDisplay"/>.</summary>
    public ReadOnlySpan<float> DisplayHeights => _display;

    /// <summary>Effective capacity of a bin: <c>min(Capacity, Ceiling)</c>, at least a trace.</summary>
    public float EffectiveCapacity(int bin)
    {
        bin = Math.Clamp(bin, 0, _height.Length - 1);
        float cap = MathF.Min(_capacity[bin], _ceiling[bin]);
        if (LeftEnd == SnowEndKind.Wall && bin == 0)
        {
            cap *= 1.2f;
        }

        if (RightEnd == SnowEndKind.Wall && bin == _height.Length - 1)
        {
            cap *= 1.2f;
        }

        return MathF.Max(cap, 0.05f * _scale);
    }

    /// <summary>
    /// Overwrites ceiling and exposure for every bin. Call from <c>OnSurfacesChanged</c> with precomputed
    /// values (allocation-free overwrite). Also squeezes any height that exceeds the new ceiling.
    /// </summary>
    public void SetGeometry(ReadOnlySpan<float> ceiling, ReadOnlySpan<float> exposure, SnowEndKind left, SnowEndKind right)
    {
        int n = _height.Length;
        for (int i = 0; i < n; i++)
        {
            _ceiling[i] = i < ceiling.Length ? MathF.Max(0f, ceiling[i]) : MaxHeight;
            _exposure[i] = i < exposure.Length ? Math.Clamp(exposure[i], 0f, 1f) : 1f;
        }

        LeftEnd = left;
        RightEnd = right;
        SqueezeToCeiling();
    }

    /// <summary>
    /// Sets a uniform open ceiling (no overhang) for tests that do not drive geometry.
    /// </summary>
    public void ClearCeiling()
    {
        Array.Fill(_ceiling, MaxHeight);
        Array.Fill(_exposure, 1f);
        LeftEnd = SnowEndKind.Open;
        RightEnd = SnowEndKind.Open;
        LeftNeighbor = null;
        RightNeighbor = null;
    }

    /// <summary>
    /// Adds snow at a position relative to the surface origin. Near capacity, only a soft share stays;
    /// the rest rolls downhill. What fits nowhere is shed at the nearer end (or passed to a neighbour).
    /// </summary>
    public void Add(float localX, float volume) => AddInternal(localX, volume, spread: false);

    /// <summary>
    /// Adds snow spread across three bins with weights 0.25 / 0.5 / 0.25 (normalised at the ends).
    /// Softens thin-layer spikes (snow v3).
    /// </summary>
    public void AddSpread(float localX, float volume)
    {
        if (volume <= 0f)
        {
            return;
        }

        IsBare = false;
        int bin = BinAt(localX);
        if (_height.Length == 1)
        {
            AddInternal(localX, volume, spread: false);
            return;
        }

        if (bin == 0)
        {
            DepositSoft(0, volume * (1f / 3f));
            DepositSoft(1, volume * (2f / 3f));
            return;
        }

        if (bin == _height.Length - 1)
        {
            DepositSoft(bin - 1, volume * (2f / 3f));
            DepositSoft(bin, volume * (1f / 3f));
            return;
        }

        DepositSoft(bin - 1, volume * 0.25f);
        DepositSoft(bin, volume * 0.5f);
        DepositSoft(bin + 1, volume * 0.25f);
    }

    /// <summary>
    /// Lets steep piles slide and soft differences creep. At open ends, snow higher than the slope allows
    /// falls off into <see cref="LeftShed"/> / <see cref="RightShed"/>. Walls skip end shedding; neighbours
    /// exchange across the boundary.
    /// </summary>
    /// <param name="passes">Sweeps over the field, alternating direction. A few per step are plenty.</param>
    /// <param name="dt">Step length for creep (0 skips creep).</param>
    public void Relax(int passes = 2, float dt = 0f)
    {
        float[] h = _height;
        int last = h.Length - 1;
        for (int pass = 0; pass < passes; pass++)
        {
            if ((pass & 1) == 0)
            {
                for (int i = 0; i < last; i++)
                {
                    Settle(h, i, i + 1);
                }
            }
            else
            {
                for (int i = last; i > 0; i--)
                {
                    Settle(h, i, i - 1);
                }
            }

            if (dt > 0f)
            {
                Creep(h, dt);
            }

            ShedEnds(h);
            ExchangeWithNeighbors(h);
        }
    }

    /// <summary>
    /// Melts the snow: every bin loses <paramref name="rate"/> of its height per second plus
    /// <paramref name="linear"/> pixels per second, so even thin layers vanish. Returns the melted volume.
    /// </summary>
    public float Melt(float dt, float rate, float linear)
    {
        float factor = MathF.Exp(-rate * dt);
        float loss = linear * dt;
        float melted = 0f;
        for (int i = 0; i < _height.Length; i++)
        {
            float before = _height[i];
            if (before <= 0f)
            {
                continue;
            }

            float after = MathF.Max(0f, (before * factor) - loss);
            _height[i] = after;
            melted += before - after;
        }

        return melted * BinWidth;
    }

    /// <summary>
    /// Lifts snow in bins covering <paramref name="localX"/> ± <paramref name="radius"/>, up to
    /// <paramref name="maxDepth"/> pixels per bin. Does not mark the field bare. Occupied bins are skipped
    /// so a sculpture's base is not stolen from under it.
    /// </summary>
    public float Take(float localX, float radius, float maxDepth)
    {
        if (radius <= 0f || maxDepth <= 0f || _height.Length == 0)
        {
            return 0f;
        }

        int first = BinAt(localX - radius);
        int last = BinAt(localX + radius);
        float taken = 0f;
        for (int i = first; i <= last; i++)
        {
            if (IsOccupied(i))
            {
                continue;
            }

            taken += Lift(i, maxDepth);
        }

        return taken;
    }

    /// <summary>Whether bin <paramref name="bin"/> is occupied by a sculpture or a resting body.</summary>
    public bool IsOccupied(int bin) => (uint)bin < (uint)_occupancy.Length && _occupancy[bin] != 0;

    /// <summary>
    /// Marks bins covering [<paramref name="localLeft"/>, <paramref name="localRight"/>] as occupied by
    /// <paramref name="bodyId"/>. 0 is free; stored value is body id + 1.
    /// </summary>
    public void SetFootprint(int bodyId, float localLeft, float localRight)
    {
        ClearFootprint(bodyId);
        if (_occupancy.Length == 0 || localRight < localLeft)
        {
            return;
        }

        ushort tag = TagOf(bodyId);
        int first = BinAt(localLeft);
        int last = BinAt(localRight);
        for (int i = first; i <= last; i++)
        {
            if (_occupancy[i] == 0)
            {
                _occupancy[i] = tag;
            }
        }
    }

    /// <summary>Releases bins occupied by <paramref name="bodyId"/>.</summary>
    public void ClearFootprint(int bodyId)
    {
        ushort tag = TagOf(bodyId);
        for (int i = 0; i < _occupancy.Length; i++)
        {
            if (_occupancy[i] == tag)
            {
                _occupancy[i] = 0;
            }
        }
    }

    /// <summary>Takes and zeros <see cref="CapturedVolume"/> so a sculpture can grow its cap.</summary>
    public float DrainCaptured()
    {
        float volume = CapturedVolume;
        CapturedVolume = 0f;
        return volume;
    }

    /// <summary>Highest bin height in [<paramref name="localLeft"/>, <paramref name="localRight"/>], in pixels.</summary>
    public float PeakInRange(float localLeft, float localRight)
    {
        if (_height.Length == 0)
        {
            return 0f;
        }

        int first = BinAt(localLeft);
        int last = BinAt(localRight);
        float peak = 0f;
        for (int i = first; i <= last; i++)
        {
            peak = MathF.Max(peak, _height[i]);
        }

        return peak;
    }

    /// <summary>
    /// Removes up to <paramref name="height"/> pixels from <paramref name="bin"/> and returns the taken volume
    /// in square pixels. Used for cursor brushing and spindrift. Never goes negative; does not mark the field bare.
    /// </summary>
    public float Lift(int bin, float height)
    {
        if (bin < 0 || bin >= _height.Length || height <= 0f)
        {
            return 0f;
        }

        float taken = MathF.Min(_height[bin], height);
        _height[bin] -= taken;
        return taken * BinWidth;
    }

    /// <summary>
    /// Takes <paramref name="fraction"/> of the snow off <paramref name="bins"/> bins starting at <paramref name="first"/>
    /// and returns its volume: the window lost it, it falls as a clump.
    /// </summary>
    public float Shed(int first, int bins, float fraction)
    {
        fraction = Math.Clamp(fraction, 0f, 1f);
        int end = Math.Min(first + bins, _height.Length);
        float taken = 0f;
        for (int i = Math.Max(first, 0); i < end; i++)
        {
            float part = _height[i] * fraction;
            _height[i] -= part;
            taken += part;
        }

        return taken * BinWidth;
    }

    /// <summary>Removes everything, including what waits at the ends, and returns its volume.</summary>
    public float TakeAll()
    {
        float volume = Volume + LeftShed + RightShed + CapturedVolume;
        Array.Clear(_height);
        LeftShed = 0f;
        RightShed = 0f;
        CapturedVolume = 0f;
        SlideVelocity = 0f;
        IsBare = true;
        return volume;
    }

    /// <summary>
    /// No snow was added since the field was made or emptied. A bare field needs no simulation: fields exist for every
    /// surface (finding F-02), most of them stay bare.
    /// </summary>
    public bool IsBare { get; private set; } = true;

    /// <summary>
    /// Covers the field with a layer of <paramref name="height"/> pixels that already rests at the angle of repose
    /// towards both ends. For previews and the sandbox.
    /// </summary>
    public void Fill(float height)
    {
        height = Math.Clamp(height, 0f, MaxHeight);
        IsBare &= height <= 0f;
        int n = _height.Length;
        for (int i = 0; i < n; i++)
        {
            float fromLeft = LeftEnd == SnowEndKind.Wall ? height : 0f;
            if (LeftEnd != SnowEndKind.Wall)
            {
                for (int j = 0; j <= i; j++)
                {
                    fromLeft += _slope[j];
                }
            }

            float fromRight = RightEnd == SnowEndKind.Wall ? height : 0f;
            if (RightEnd != SnowEndKind.Wall)
            {
                for (int j = n - 1; j >= i; j--)
                {
                    fromRight += _slope[j];
                }
            }

            float cap = EffectiveCapacity(i);
            float target = MathF.Min(height, MathF.Min(cap, MathF.Min(fromLeft, fromRight)));
            _height[i] = MathF.Max(_height[i], target);
        }
    }

    /// <summary>
    /// Adapts the field to a new surface width by relative resampling. Prefer <see cref="ResizeAnchored"/> when
    /// the window edge that moved is known.
    /// </summary>
    public void Resize(int width)
    {
        width = Math.Max(width, 1);
        if (width == Width)
        {
            return;
        }

        float volume = Volume;
        float[] old = _height;
        float[] oldCapacity = _capacity;
        float[] oldSlope = _slope;
        int newCount = BinCount(width, BinWidth);
        var resized = new float[newCount];
        var capacity = new float[newCount];
        var slope = new float[newCount];

        for (int i = 0; i < newCount; i++)
        {
            float source = ((i + 0.5f) / newCount * old.Length) - 0.5f;
            int left = Math.Clamp((int)MathF.Floor(source), 0, old.Length - 1);
            int right = Math.Min(left + 1, old.Length - 1);
            float t = Math.Clamp(source - left, 0f, 1f);
            resized[i] = old[left] + ((old[right] - old[left]) * t);
            capacity[i] = oldCapacity[left] + ((oldCapacity[right] - oldCapacity[left]) * t);
            slope[i] = oldSlope[left] + ((oldSlope[right] - oldSlope[left]) * t);
        }

        ReplaceArrays(resized, capacity, slope, newCount);
        Width = width;
        ClearCeiling();

        float sampled = Volume;
        if (sampled > 0f)
        {
            float scale = volume / sampled;
            for (int i = 0; i < _height.Length; i++)
            {
                _height[i] *= scale;
                float cap = EffectiveCapacity(i);
                if (_height[i] > cap)
                {
                    ShedToNearerEnd(i, (_height[i] - cap) * BinWidth);
                    _height[i] = cap;
                }
            }
        }
        else if (volume > 0f)
        {
            float each = volume / BinWidth / _height.Length;
            for (int i = 0; i < _height.Length; i++)
            {
                _height[i] = MathF.Min(each, EffectiveCapacity(i));
            }

            float rest = volume - Volume;
            if (rest > 0f)
            {
                LeftShed += rest / 2f;
                RightShed += rest / 2f;
            }
        }
    }

    /// <summary>
    /// Resizes while keeping bins fixed in screen coordinates when one edge stays put. Snow beyond a
    /// shrinking edge is shed as clumps; a growing edge adds bare bins. When both edges move (snap /
    /// maximize), the caller should dump the old snow instead.
    /// </summary>
    /// <returns>Volume shed beyond the new bounds, already added to <see cref="LeftShed"/> / <see cref="RightShed"/>.</returns>
    public float ResizeAnchored(int newLeft, int newRight, int oldLeft, int oldRight)
    {
        int newWidth = Math.Max(newRight - newLeft, 1);
        int oldWidth = Math.Max(oldRight - oldLeft, 1);
        if (newLeft == oldLeft && newRight == oldRight && newWidth == Width)
        {
            return 0f;
        }

        // Both edges moved: treat as a jump — caller dumps; keep relative resample as fallback.
        if (newLeft != oldLeft && newRight != oldRight)
        {
            Resize(newWidth);
            return 0f;
        }

        float shed = 0f;
        float[] oldHeight = _height;
        float[] oldCapacity = _capacity;
        float[] oldSlope = _slope;
        int newCount = BinCount(newWidth, BinWidth);
        var resized = new float[newCount];
        var capacity = new float[newCount];
        var slope = new float[newCount];

        if (newLeft == oldLeft)
        {
            // Right edge moved: bins stay put from the left.
            int keep = Math.Min(oldHeight.Length, newCount);
            for (int i = 0; i < keep; i++)
            {
                resized[i] = oldHeight[i];
                capacity[i] = oldCapacity[i];
                slope[i] = oldSlope[i];
            }

            for (int i = keep; i < oldHeight.Length; i++)
            {
                float vol = oldHeight[i] * BinWidth;
                RightShed += vol;
                shed += vol;
            }

            BuildProfileInto(capacity, slope, keep, newCount, originShiftBins: 0);
        }
        else
        {
            // Left edge moved: shift so world X stays put.
            int shiftBins = (int)MathF.Round((oldLeft - newLeft) / (float)BinWidth);
            for (int i = 0; i < oldHeight.Length; i++)
            {
                int dest = i + shiftBins;
                float vol = oldHeight[i] * BinWidth;
                if (dest < 0 || dest >= newCount)
                {
                    if (dest < 0)
                    {
                        LeftShed += vol;
                    }
                    else
                    {
                        RightShed += vol;
                    }

                    shed += vol;
                }
                else
                {
                    resized[dest] = oldHeight[i];
                    capacity[dest] = oldCapacity[i];
                    slope[dest] = oldSlope[i];
                }
            }

            for (int i = 0; i < newCount; i++)
            {
                if (capacity[i] <= 0f)
                {
                    // Bare new bins: build capacity at their local index.
                    float localX = (i + 0.5f) * BinWidth;
                    capacity[i] = CapacityAt(localX);
                    slope[i] = SlopeAt(i);
                }
            }
        }

        ReplaceArrays(resized, capacity, slope, newCount);
        Width = newWidth;
        ClearCeiling();
        return shed;
    }

    /// <summary>
    /// Advects the sliding share of the height field by <paramref name="pixels"/> (positive = right).
    /// Volume-preserving upwind flux; overflow goes to the end sheds. Large steps are split.
    /// </summary>
    public void Advect(float pixels)
    {
        if (MathF.Abs(pixels) < 1e-6f || _height.Length == 0)
        {
            return;
        }

        float maxStep = BinWidth * 0.95f;
        int steps = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(pixels) / maxStep));
        float step = pixels / steps;
        for (int s = 0; s < steps; s++)
        {
            AdvectOnce(step);
        }
    }

    /// <summary>Drops any height above the current ceiling into neighbouring bins or the ends.</summary>
    public void SqueezeToCeiling()
    {
        bool any = false;
        for (int i = 0; i < _height.Length; i++)
        {
            float cap = EffectiveCapacity(i);
            if (_height[i] > cap)
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            return;
        }

        for (int i = 0; i < _height.Length; i++)
        {
            float cap = EffectiveCapacity(i);
            if (_height[i] <= cap)
            {
                continue;
            }

            float excess = _height[i] - cap;
            _height[i] = cap;
            float left = excess;
            for (int distance = 1; distance <= SpillDistance && left > 0f; distance++)
            {
                left = Fill(i + distance, left);
                left = Fill(i - distance, left);
            }

            if (left > 0f)
            {
                ShedToNearerEnd(i, left * BinWidth);
            }
        }

        Relax(passes: 2);
    }

    private void AddInternal(float localX, float volume, bool spread)
    {
        if (volume > 0f)
        {
            IsBare = false;
        }

        if (volume <= 0f)
        {
            return;
        }

        _ = spread;
        DepositSoft(BinAt(localX), volume);
    }

    private void DepositSoft(int bin, float volume)
    {
        if (volume <= 0f || bin < 0 || bin >= _height.Length)
        {
            return;
        }

        IsBare = false;
        if (IsOccupied(bin))
        {
            CapturedVolume += volume;
            return;
        }
        float heightAdd = volume / BinWidth;
        float remaining = heightAdd;
        int guard = SpillDistance + 4;
        while (remaining > 1e-6f && guard-- > 0)
        {
            float cap = EffectiveCapacity(bin);
            float ratio = _height[bin] / MathF.Max(cap, 1e-3f);
            float keep = 1f - Smoothstep(SoftCapStart, SoftCapEnd, ratio);
            float take = remaining * MathF.Max(keep, 0f);
            // Soft peaks may slightly exceed capacity, but never the hard MaxHeight.
            float softCap = MathF.Min(MaxHeight, cap * SoftCapEnd);
            float room = MathF.Max(0f, softCap - _height[bin]);
            take = MathF.Min(take, room);
            if (take > 0f)
            {
                _height[bin] += take;
                remaining -= take;
            }

            if (remaining <= 1e-6f)
            {
                return;
            }

            // Roll downhill to a lower of two random candidates 1..4 bins away.
            int d1 = 1 + _random.NextInt(4);
            int d2 = 1 + _random.NextInt(4);
            int c1 = Math.Clamp(bin + ((_random.NextFloat() < 0.5f) ? d1 : -d1), 0, _height.Length - 1);
            int c2 = Math.Clamp(bin + ((_random.NextFloat() < 0.5f) ? d2 : -d2), 0, _height.Length - 1);
            int next = _height[c1] <= _height[c2] ? c1 : c2;
            if (next == bin)
            {
                // Classic spill to neighbours, then shed.
                float excess = remaining;
                for (int distance = 1; distance <= SpillDistance && excess > 0f; distance++)
                {
                    excess = Fill(bin + distance, excess);
                    excess = Fill(bin - distance, excess);
                }

                if (excess > 0f)
                {
                    ShedToNearerEnd(bin, excess * BinWidth);
                }

                return;
            }

            bin = next;
        }

        if (remaining > 1e-6f)
        {
            ShedToNearerEnd(bin, remaining * BinWidth);
        }
    }

    private void AdvectOnce(float pixels)
    {
        float[] h = _height;
        int n = h.Length;
        float flux = pixels / BinWidth; // bins of sliding share
        if (MathF.Abs(flux) < 1e-8f)
        {
            return;
        }

        // Only the upper SlideShare of each bin moves. Scratch buffers are field-owned (no frame alloc).
        float[] mobile = _scratchA;
        float[] next = _scratchB;
        for (int i = 0; i < n; i++)
        {
            mobile[i] = h[i] * SlideShare;
            next[i] = h[i] - mobile[i];
        }

        if (flux > 0f)
        {
            float f = MathF.Min(flux, 1f);
            for (int i = 0; i < n; i++)
            {
                float leave = mobile[i] * f;
                mobile[i] -= leave;
                if (i + 1 < n)
                {
                    mobile[i + 1] += leave;
                }
                else
                {
                    RightShed += leave * BinWidth;
                }
            }
        }
        else
        {
            float f = MathF.Min(-flux, 1f);
            for (int i = n - 1; i >= 0; i--)
            {
                float leave = mobile[i] * f;
                mobile[i] -= leave;
                if (i - 1 >= 0)
                {
                    mobile[i - 1] += leave;
                }
                else
                {
                    LeftShed += leave * BinWidth;
                }
            }
        }

        for (int i = 0; i < n; i++)
        {
            h[i] = next[i] + mobile[i];
        }
    }

    private void ReplaceArrays(float[] height, float[] capacity, float[] slope, int count)
    {
        _height = height;
        _capacity = capacity;
        _slope = slope;
        _ceiling = new float[count];
        _exposure = new float[count];
        _display = new float[count];
        _scratchA = new float[count];
        _scratchB = new float[count];
        // Footprints are re-applied by SnowBodySystem after resize; bins that fall off the end drop their sculpture.
        _occupancy = new ushort[count];
    }

    private void BuildProfile(int from, int to) => BuildProfileInto(_capacity, _slope, from, to, originShiftBins: 0);

    private void BuildProfileInto(float[] capacity, float[] slope, int from, int to, int originShiftBins)
    {
        for (int i = from; i < to; i++)
        {
            float localX = ((i + originShiftBins) + 0.5f) * BinWidth;
            capacity[i] = CapacityAt(localX);
            slope[i] = SlopeAt(i + originShiftBins);
        }
    }

    private float CapacityAt(float localX)
    {
        float widthDip = Width / _scale;
        float baseMin = _isFloor ? 18f : 12f;
        float baseMax = _isFloor ? 40f : 34f;
        float hash = Hash01(_seed);
        float baseHeight = Lerp(baseMin, baseMax, Smoothstep(120f, 1400f, widthDip)) * (0.85f + (0.3f * hash));
        float duneAmp = _isFloor ? 0.35f : 0.28f;
        float seedOffsetA = Hash01(_seed ^ 0xA5A5A5A5u) * 10f;
        float seedOffsetB = Hash01(_seed ^ 0x5A5A5A5Au) * 10f;
        float dunes = 1f + (duneAmp * Noise1D.Fractal((localX / _scale / 220f) + seedOffsetA, 2, _seed));
        float ripples = 1f + (0.08f * Noise1D.Sample((localX / _scale / 38f) + seedOffsetB, _seed ^ 0xBEEFu));
        float capacity = Math.Clamp(baseHeight * dunes * ripples, 6f, HardMaxHeightDip) * _scale;
        return MathF.Min(capacity, MaxHeight);
    }

    private float SlopeAt(int bin)
    {
        float vary = 0.75f + (0.5f * Hash01(_seed, (uint)bin));
        return _reposeSlope * vary;
    }

    private void ShedEnds(float[] h)
    {
        int last = h.Length - 1;
        if (LeftEnd != SnowEndKind.Wall && h[0] > _slope[0])
        {
            float excess = h[0] - _slope[0];
            h[0] = _slope[0];
            if (LeftEnd == SnowEndKind.Neighbor && LeftNeighbor is { } left)
            {
                left.ReceiveFromNeighbor(fromLeft: false, excess * BinWidth);
            }
            else
            {
                LeftShed += excess * BinWidth;
            }
        }

        if (RightEnd != SnowEndKind.Wall && h[last] > _slope[last])
        {
            float excess = h[last] - _slope[last];
            h[last] = _slope[last];
            if (RightEnd == SnowEndKind.Neighbor && RightNeighbor is { } right)
            {
                right.ReceiveFromNeighbor(fromLeft: true, excess * BinWidth);
            }
            else
            {
                RightShed += excess * BinWidth;
            }
        }
    }

    private void ExchangeWithNeighbors(float[] h)
    {
        if (LeftEnd == SnowEndKind.Neighbor && LeftNeighbor is { } left && left._height.Length > 0)
        {
            int li = left._height.Length - 1;
            float maxSlope = 0.5f * (left._slope[li] + _slope[0]);
            float difference = left._height[li] - h[0];
            if (MathF.Abs(difference) > maxSlope)
            {
                float moved = (MathF.Abs(difference) - maxSlope) / 2f;
                if (difference > 0f)
                {
                    left._height[li] -= moved;
                    h[0] += moved;
                }
                else
                {
                    left._height[li] += moved;
                    h[0] -= moved;
                }

                left.IsBare = false;
                IsBare = false;
            }
        }

        if (RightEnd == SnowEndKind.Neighbor && RightNeighbor is { } right && right._height.Length > 0)
        {
            float maxSlope = 0.5f * (_slope[^1] + right._slope[0]);
            float difference = h[^1] - right._height[0];
            if (MathF.Abs(difference) > maxSlope)
            {
                float moved = (MathF.Abs(difference) - maxSlope) / 2f;
                if (difference > 0f)
                {
                    h[^1] -= moved;
                    right._height[0] += moved;
                }
                else
                {
                    h[^1] += moved;
                    right._height[0] -= moved;
                }

                right.IsBare = false;
                IsBare = false;
            }
        }
    }

    /// <summary>Accepts volume from a neighbouring field at the near end (already counted as leaving the donor).</summary>
    internal void ReceiveFromNeighbor(bool fromLeft, float volume)
    {
        if (volume <= 0f)
        {
            return;
        }

        IsBare = false;
        int bin = fromLeft ? 0 : _height.Length - 1;
        // Do not pass overflow straight back to the donor (would recurse forever when both ends are full).
        _receivingFromNeighbor = true;
        try
        {
            DepositSoft(bin, volume);
        }
        finally
        {
            _receivingFromNeighbor = false;
        }
    }

    private void Creep(float[] h, float dt)
    {
        // Only smooth sub-bin spikes (thin-layer jag); do not creep across pile-scale slopes
        // or brush trenches would refill within seconds. Occupied bins are walls.
        float limit = BinWidth;
        int last = h.Length - 1;
        for (int i = 0; i < last; i++)
        {
            if (IsOccupied(i) || IsOccupied(i + 1))
            {
                continue;
            }

            float diff = h[i] - h[i + 1];
            float abs = MathF.Abs(diff);
            if (abs >= limit || abs < 1e-6f)
            {
                continue;
            }

            float moved = diff * CreepRate * dt;
            h[i] -= moved;
            h[i + 1] += moved;
        }
    }

    private static ushort TagOf(int bodyId) => (ushort)Math.Clamp(bodyId + 1, 1, ushort.MaxValue);

    private void Settle(float[] h, int from, int to)
    {
        // Occupied bins are walls: snow banks up against a sculpture instead of flowing under it.
        if (IsOccupied(from) || IsOccupied(to))
        {
            return;
        }

        float maxSlope = 0.5f * (_slope[from] + _slope[to]);
        float difference = h[from] - h[to];
        if (difference > maxSlope)
        {
            float moved = (difference - maxSlope) / 2f;
            h[from] -= moved;
            h[to] += moved;
        }
    }

    private static int BinCount(int width, int binWidth) => Math.Max(1, (width + binWidth - 1) / binWidth);

    /// <summary>Puts as much of <paramref name="height"/> as fits into bin <paramref name="bin"/>, returns the rest.</summary>
    private float Fill(int bin, float height)
    {
        if (bin < 0 || bin >= _height.Length)
        {
            return height;
        }

        float softCap = MathF.Min(MaxHeight, EffectiveCapacity(bin) * SoftCapEnd);
        float taken = MathF.Min(softCap - _height[bin], height);
        if (taken <= 0f)
        {
            return height;
        }

        _height[bin] += taken;
        return height - taken;
    }

    private void ShedToNearerEnd(int bin, float volume)
    {
        if (volume <= 0f)
        {
            return;
        }

        bool towardLeft = bin < _height.Length / 2;
        if (towardLeft)
        {
            if (!_receivingFromNeighbor && LeftEnd == SnowEndKind.Neighbor && LeftNeighbor is { } left)
            {
                left.ReceiveFromNeighbor(fromLeft: false, volume);
                return;
            }

            if (LeftEnd == SnowEndKind.Wall)
            {
                // Bank against the wall without recursing: pack into the end bin up to MaxHeight.
                float room = MathF.Max(0f, MaxHeight - _height[0]);
                float take = MathF.Min(room, volume / BinWidth);
                _height[0] += take;
                volume -= take * BinWidth;
                if (volume > 0f)
                {
                    LeftShed += volume;
                }

                return;
            }

            LeftShed += volume;
        }
        else if (!_receivingFromNeighbor && RightEnd == SnowEndKind.Neighbor && RightNeighbor is { } right)
        {
            right.ReceiveFromNeighbor(fromLeft: true, volume);
        }
        else if (RightEnd == SnowEndKind.Wall)
        {
            int last = _height.Length - 1;
            float room = MathF.Max(0f, MaxHeight - _height[last]);
            float take = MathF.Min(room, volume / BinWidth);
            _height[last] += take;
            volume -= take * BinWidth;
            if (volume > 0f)
            {
                RightShed += volume;
            }
        }
        else
        {
            RightShed += volume;
        }
    }

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

    private static float Hash01(uint seed)
    {
        uint h = seed * 0x9E3779B1u;
        h ^= h >> 15;
        h *= 0x85EBCA77u;
        h ^= h >> 13;
        return (h & 0xFFFFFF) / 16777216f;
    }

    private static float Hash01(uint seed, uint bin)
    {
        uint h = seed * 0x9E3779B1u;
        h ^= bin * 0xC2B2AE3Du;
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        return (h & 0xFFFFFF) / 16777216f;
    }
}
