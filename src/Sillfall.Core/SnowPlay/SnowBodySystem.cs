using System.Numerics;
using System.Runtime.CompilerServices;
using Sillfall.Core.Desktop;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Geometry;
using Sillfall.Core.Rendering;
using Sillfall.Core.Simulation;
using Sillfall.Core.Surfaces;
using Sillfall.Core.Visitors;

namespace Sillfall.Core.SnowPlay;

/// <summary>
/// Rigid snowballs, sculptures and loose props (ADR-0020). Simulates after <see cref="SnowEffect"/> and before
/// <see cref="VisitorSystem"/>. No allocations in <see cref="Simulate"/> / <see cref="Emit"/>.
/// </summary>
public sealed class SnowBodySystem : IEffectSystem
{
    private static readonly Vector3 s_snow = new(0.97f, 0.98f, 1f);
    private static readonly Vector3 s_shadow = new(0.55f, 0.64f, 0.85f);
    private static readonly Vector3 s_spot = new(0.78f, 0.84f, 0.94f);
    private static readonly Vector3 s_frost = new(0.82f, 0.92f, 1f);

    private readonly int[] _ballId = new int[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballX = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballY = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballVx = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballVy = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballR = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballAngle = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballOmega = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballPacked = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballLocalX = new float[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballSquash = new float[SnowPlayConstants.MaxBalls];
    private readonly SurfaceKey[] _ballSurface = new SurfaceKey[SnowPlayConstants.MaxBalls];
    private readonly bool[] _ballOnSurface = new bool[SnowPlayConstants.MaxBalls];
    private readonly int[] _ballSupport = new int[SnowPlayConstants.MaxBalls];
    private readonly long[] _ballHome = new long[SnowPlayConstants.MaxBalls];
    private readonly bool[] _ballHeld = new bool[SnowPlayConstants.MaxBalls];
    private readonly bool[] _ballUser = new bool[SnowPlayConstants.MaxBalls];
    private readonly float[] _ballRest = new float[SnowPlayConstants.MaxBalls];
    private int _balls;
    private int _nextBallId = 1;

    private readonly Sculpture[] _sculptures = new Sculpture[SnowPlayConstants.MaxSculptures];
    private int _sculpturesAlive;
    private int _nextSculptureId = 1;

    private readonly int[] _propId = new int[SnowPlayConstants.MaxProps];
    private readonly float[] _propX = new float[SnowPlayConstants.MaxProps];
    private readonly float[] _propY = new float[SnowPlayConstants.MaxProps];
    private readonly float[] _propVx = new float[SnowPlayConstants.MaxProps];
    private readonly float[] _propVy = new float[SnowPlayConstants.MaxProps];
    private readonly float[] _propLife = new float[SnowPlayConstants.MaxProps];
    private readonly float[] _propVolume = new float[SnowPlayConstants.MaxProps];
    private readonly PropKind[] _propKind = new PropKind[SnowPlayConstants.MaxProps];
    private readonly bool[] _propOnSurface = new bool[SnowPlayConstants.MaxProps];
    private readonly bool[] _propBounced = new bool[SnowPlayConstants.MaxProps];
    private int _props;
    private int _nextPropId = 1;

    private readonly Dictionary<SurfaceKey, Motion> _motion = [];
    private Pcg32 _random;
    private float _scale = 1f;
    private int _heldBall = -1;
    private int _userSnowmen;
    private int _userSculptures;
    private int _visitorHits;
    private bool _firstSnowman;
    private bool _bullseye;

    public SnowBodySystem(ulong seed = 1)
    {
        _random = new Pcg32(seed);
    }

    public string Name => "snow-bodies";

    public bool IsActive => _balls > 0 || _sculpturesAlive > 0 || _props > 0 || SnowModeActive;

    public ISnowWorld? SnowWorld { get; set; }

    public VisitorSystem? Visitors { get; set; }

    /// <summary>Set by the host while snow mode is on, so the frost frame is drawn and brushing stays paused.</summary>
    public bool SnowModeActive { get; set; }

    /// <summary>0 hidden to 1 fully shown (enter/leave fade).</summary>
    public float SnowModeFrame { get; set; }

    public int BallCount => _balls;

    public int SculptureCount => _sculpturesAlive;

    public int PropCount => _props;

    public int UserSnowmenBuilt => _userSnowmen;

    public int UserSculpturesBuilt => _userSculptures;

    public int VisitorHits => _visitorHits;

    public bool ConsumeFirstSnowman()
    {
        bool value = _firstSnowman;
        _firstSnowman = false;
        return value;
    }

    public bool ConsumeBullseye()
    {
        bool value = _bullseye;
        _bullseye = false;
        return value;
    }

    public int HeldBallIndex => _heldBall;

    [SkipLocalsInit]
    public void Simulate(float dt, SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _scale = context.PixelScale;
        _locateContext = context;
        UpdateMotion(dt, context);
        SimulateBalls(dt, context);
        SimulateStacks(dt, context);
        Recognize(context);
        SimulateSculptures(dt, context);
        SimulateProps(dt, context);
        RefreshFootprints();
        BookBodies();
    }

    public void OnWindowEvent(in WindowEvent windowEvent, SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _scale = context.PixelScale;
        long id = windowEvent.WindowId;
        switch (windowEvent.Kind)
        {
            case WindowEventKind.Shaken:
                TossOn(id, context, shaken: true);
                break;
            case WindowEventKind.Disappeared:
                BreakIntoClumps(id, context);
                _motion.Remove(KeyOf(id));
                break;
        }
    }

    public void OnSurfacesChanged(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _scale = context.PixelScale;
        RefreshFootprints();
        DropOffscreenSculptures(context);
    }

    [SkipLocalsInit]
    public void Emit(RenderFrame frame, SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(context);
        _scale = context.PixelScale;
        EmitBalls(frame, context);
        EmitSculptures(frame, context);
        EmitProps(frame);
        if (SnowModeFrame > 0.01f)
        {
            EmitFrostFrame(frame, context);
        }
    }

    /// <summary>A ball as tests see it.</summary>
    public (int Id, Vector2 Position, Vector2 Velocity, float Radius, bool OnSurface, SurfaceKey Surface, float LocalX, bool Held) BallAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_balls, nameof(index));
        return (
            _ballId[index],
            new Vector2(_ballX[index], _ballY[index]),
            new Vector2(_ballVx[index], _ballVy[index]),
            _ballR[index],
            _ballOnSurface[index],
            _ballSurface[index],
            _ballLocalX[index],
            _ballHeld[index]);
    }

    public SculptureInfo SculptureAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_sculpturesAlive, nameof(index));
        Sculpture s = _sculptures[index];
        return new SculptureInfo(s.Id, s.Kind, s.Surface, s.LocalX, s.X, s.Y, s.Volume, s.Cap, s.Tilt, s.Integrity, s.HasDecor, s.BuiltByUser, s.Part0, s.Part1, s.Part2);
    }

    /// <summary>Spawns a loose ball in the air. Returns its id, or 0 when the pool is full.</summary>
    public int SpawnBall(Vector2 position, Vector2 velocity, float radius, long homeWindow, bool user)
    {
        radius = Math.Clamp(radius, SnowPlayConstants.MinBallRadius * _scale * 0.5f, SnowPlayConstants.MaxBallRadius * _scale);
        int index = AddBall(position.X, position.Y, velocity.X, velocity.Y, radius, user, homeWindow);
        return index < 0 ? 0 : _ballId[index];
    }

    /// <summary>Spawns a ball sitting on a pile. Volume is taken from the pile.</summary>
    public int SpawnBallOnPile(SurfaceKey key, float localX, float radius, bool user, SimulationContext? context = null)
    {
        if (context is not null)
        {
            _locateContext = context;
        }

        ISnowWorld? world = SnowWorld;
        if (world is null)
        {
            return 0;
        }

        float r = Math.Clamp(radius, SnowPlayConstants.MinBallRadius * _scale, SnowPlayConstants.MaxBallRadius * _scale);
        float taken = world.Take(key, localX, r, r);
        if (taken <= 0f)
        {
            return 0;
        }

        r = MathF.Sqrt(taken / MathF.PI);
        SnowField? field = world.FieldOf(key);
        float height = world.SurfaceHeightAt(key, localX);
        float x = localX;
        float y = 0f;
        if (TryLocate(key, localX, out float worldX, out float row))
        {
            x = worldX;
            y = row - height - r;
        }

        int index = AddBall(x, y, 0f, 0f, r, user, key.Edge == SurfaceEdge.Top ? key.OwnerId : 0);
        if (index < 0)
        {
            world.Deposit(key, localX, taken, spread: 1f);
            return 0;
        }

        _ballOnSurface[index] = true;
        _ballSurface[index] = key;
        _ballLocalX[index] = localX;
        _ = field;
        return _ballId[index];
    }

    public bool PickUpBall(int id)
    {
        int index = IndexOfBall(id);
        if (index < 0)
        {
            return false;
        }

        DetachFromStack(index);
        _ballHeld[index] = true;
        _ballOnSurface[index] = false;
        _ballSupport[index] = -1;
        _heldBall = index;
        UnsnowmanIfTop(index);
        return true;
    }

    public void DragHeld(Vector2 cursor, Vector2 velocity, bool rolling, SurfaceKey pile, float localX, float dt)
    {
        if (_heldBall < 0 || _heldBall >= _balls)
        {
            return;
        }

        int i = _heldBall;
        float omega = SnowPlayConstants.DragSpringOmega;
        float k = 1f - MathF.Exp(-omega * dt);
        float targetX = cursor.X;
        float targetY = cursor.Y;
        if (rolling && SnowWorld is { } world)
        {
            float height = world.SurfaceHeightAt(pile, localX);
            if (TryLocate(pile, localX, out float worldX, out float row))
            {
                targetX = worldX;
                targetY = row - height - _ballR[i];
            }

            float dx = targetX - _ballX[i];
            Pickup(i, pile, localX, dx, dt);
        }

        _ballX[i] += (targetX - _ballX[i]) * k;
        _ballY[i] += (targetY - _ballY[i]) * k;
        _ballVx[i] = velocity.X;
        _ballVy[i] = velocity.Y;
        _ballSurface[i] = pile;
        _ballLocalX[i] = localX;
        _ballOnSurface[i] = rolling;
        if (rolling && _ballR[i] > 1e-3f)
        {
            _ballOmega[i] = _ballVx[i] / _ballR[i];
            _ballAngle[i] += _ballOmega[i] * dt;
            _ballPacked[i] += dt;
        }
    }

    public void ReleaseHeld(bool throwIt, Vector2 velocity)
    {
        if (_heldBall < 0 || _heldBall >= _balls)
        {
            return;
        }

        int i = _heldBall;
        _ballHeld[i] = false;
        _heldBall = -1;
        if (throwIt)
        {
            float cap = SnowPlayConstants.MaxThrowSpeed * _scale;
            float speed = velocity.Length();
            if (speed > cap)
            {
                velocity *= cap / speed;
            }

            _ballVx[i] = velocity.X;
            _ballVy[i] = velocity.Y;
            _ballOnSurface[i] = false;
        }
        else
        {
            _ballVx[i] = 0f;
            _ballVy[i] = 0f;
        }
    }

    public void Crumble(int ballId)
    {
        int index = IndexOfBall(ballId);
        if (index >= 0)
        {
            Burst(index, clumps: 0.6f, splat: 0.4f);
        }
    }

    public void CrumbleSculpture(int sculptureId)
    {
        for (int i = 0; i < _sculpturesAlive; i++)
        {
            if (_sculptures[i].Id == sculptureId)
            {
                CollapseSculpture(i, clumps: 0.6f, splat: 0.4f);
                return;
            }
        }
    }

    public SnowHit HitTest(Vector2 p)
    {
        float slack = SnowPlayConstants.PileHitSlack * _scale;
        for (int i = _balls - 1; i >= 0; i--)
        {
            if (_ballHeld[i])
            {
                continue;
            }

            float dx = p.X - _ballX[i];
            float dy = p.Y - _ballY[i];
            float r = _ballR[i] + slack * 0.25f;
            if ((dx * dx) + (dy * dy) <= r * r)
            {
                return SnowHit.ForBall(_ballId[i]);
            }
        }

        for (int i = 0; i < _sculpturesAlive; i++)
        {
            Sculpture s = _sculptures[i];
            float topR = s.Part2 > 0f ? s.Part2 : s.Part1 > 0f ? s.Part1 : s.Part0;
            float topY = s.Y - (2f * s.Part0) - (2f * s.Part1) - s.Part2 + (SnowPlayConstants.StackEmbedShare * (s.Part1 + s.Part2));
            if (s.Kind is SculptureKind.Igloo or SculptureKind.Castle or SculptureKind.Wall or SculptureKind.Sleigh)
            {
                if (MathF.Abs(p.X - s.X) <= s.Part0 + slack && p.Y <= s.Y && p.Y >= s.Y - s.Part1 - slack)
                {
                    return SnowHit.ForSculpture(s.Id, 0);
                }
            }
            else if (MathF.Abs(p.X - s.X) <= topR + slack && MathF.Abs(p.Y - topY) <= topR + slack)
            {
                return SnowHit.ForSculpture(s.Id, 2);
            }
        }

        if (SnowWorld is { } world)
        {
            // Walk known fields via a small probe of nearby surfaces: the host passes hits from capture windows.
        }

        return SnowHit.Nothing;
    }

    /// <summary>Pile under the pointer: within the top + slack and tall enough to grab.</summary>
    public SnowHit HitPile(Vector2 p, SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (SnowWorld is null)
        {
            return SnowHit.Nothing;
        }

        float slack = SnowPlayConstants.PileHitSlack * _scale;
        float minH = SnowPlayConstants.PileHitMinHeight * _scale;
        SnowHit best = SnowHit.Nothing;
        float bestDy = float.MaxValue;
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal || p.X < segment.Start || p.X >= segment.End)
            {
                continue;
            }

            float localX = p.X - segment.Origin;
            float h = SnowWorld.SurfaceHeightAt(segment.Key, localX);
            if (h < minH)
            {
                continue;
            }

            float top = segment.Position - h;
            float dy = top - p.Y;
            if (p.Y <= segment.Position + slack && p.Y >= top - slack && MathF.Abs(dy) < bestDy)
            {
                bestDy = MathF.Abs(dy);
                best = SnowHit.ForPile(segment.Key, localX);
            }
        }

        return best;
    }

    /// <summary>Tray / Narrator path: build a snowman on the largest pile, instantly placed with the same physics.</summary>
    public bool BuildSnowmanOnLargestPile(SimulationContext context, out string reason)
    {
        ArgumentNullException.ThrowIfNull(context);
        reason = "not enough snow";
        if (SnowWorld is null)
        {
            return false;
        }

        if (_sculpturesAlive >= SnowPlayConstants.MaxSculptures)
        {
            reason = "too many sculptures";
            return false;
        }

        float need = SnowPlayConstants.SnowmanVolume * _scale * _scale;
        SurfaceKey bestKey = default;
        float bestVolume = 0f;
        float bestLocal = 0f;
        float bestX = 0f;
        float bestY = 0f;
        foreach (SurfaceSegment segment in context.Surfaces.Segments)
        {
            if (!segment.IsHorizontal || SnowWorld.FieldOf(segment.Key) is not { } field)
            {
                continue;
            }

            if (field.Volume > bestVolume && field.Width >= 80f * _scale)
            {
                bestVolume = field.Volume;
                bestKey = segment.Key;
                bestLocal = field.Width * 0.5f;
                bestX = segment.Origin + bestLocal;
                bestY = segment.Position;
            }
        }

        if (bestVolume < need)
        {
            return false;
        }

        float taken = SnowWorld.Take(bestKey, bestLocal, 40f * _scale, 40f * _scale);
        if (taken < need * 0.5f)
        {
            SnowWorld.Deposit(bestKey, bestLocal, taken, spread: 1f);
            return false;
        }

        AddSculpture(SculptureKind.Snowman, bestKey, bestLocal, bestX, bestY, taken, builtByUser: true, VisitorKind.Tuck);
        _userSnowmen++;
        _userSculptures++;
        _firstSnowman = true;
        reason = string.Empty;
        return true;
    }

    /// <summary>Places a guest-built sculpture at a site. Volume must already have been taken from the pile.</summary>
    public bool BuildGuestSculpture(SculptureKind kind, SurfaceKey surface, float localX, float x, float y, float volume, VisitorKind builtBy)
    {
        if (_sculpturesAlive >= SnowPlayConstants.MaxSculptures || volume <= 0f)
        {
            return false;
        }

        AddSculpture(kind, surface, localX, x, y, volume, builtByUser: false, kind == SculptureKind.Effigy ? builtBy : VisitorKind.Tuck);
        return true;
    }

    public int IndexOfBall(int id)
    {
        for (int i = 0; i < _balls; i++)
        {
            if (_ballId[i] == id)
            {
                return i;
            }
        }

        return -1;
    }

    private void SimulateBalls(float dt, SimulationContext context)
    {
        float g = SnowPlayConstants.RigidGravity * _scale;
        float drag = SnowPlayConstants.BallAirDrag;
        float minR = SnowPlayConstants.MinBallRadius * _scale;
        float maxR = SnowPlayConstants.MaxBallRadius * _scale;
        int i = 0;
        while (i < _balls)
        {
            if (_ballHeld[i])
            {
                _ballSquash[i] = MathF.Max(0f, _ballSquash[i] - (dt * 4f));
                i++;
                continue;
            }

            _ballSquash[i] = MathF.Max(0f, _ballSquash[i] - (dt * 4f));
            if (_ballR[i] < minR * 0.5f)
            {
                Burst(i, clumps: 1f, splat: 0f);
                continue;
            }

            if (_ballSupport[i] >= 0)
            {
                FollowSupport(i);
                i++;
                continue;
            }

            if (_ballOnSurface[i])
            {
                if (!FollowBall(i, dt, context, g, maxR))
                {
                    _ballOnSurface[i] = false;
                    _ballRest[i] = 0f;
                }
                else if (_ballSupport[i] < 0)
                {
                    TrySnap(i);
                    float speed = MathF.Abs(_ballVx[i]) + MathF.Abs(_ballVy[i]);
                    _ballRest[i] = speed < 4f * _scale ? _ballRest[i] + dt : 0f;
                }
                else
                {
                    _ballRest[i] += dt;
                }
            }
            else
            {
                _ballRest[i] = 0f;
                FlyBall(i, dt, context, g, drag);
            }

            i++;
        }

        CollideBalls();
        HitVisitors(context);
    }

    private bool FollowBall(int i, float dt, SimulationContext context, float g, float maxR)
    {
        SurfaceKey key = _ballSurface[i];
        if (!TryLocate(key, _ballLocalX[i], out float x, out float row))
        {
            return false;
        }

        ISnowWorld? world = SnowWorld;
        float height = world?.SurfaceHeightAt(key, _ballLocalX[i]) ?? 0f;
        _ballX[i] = x;
        _ballY[i] = row - height - _ballR[i];

        float slope = 0f;
        if (world?.FieldOf(key) is { } field && field.Count >= 2)
        {
            int bin = field.BinAt(_ballLocalX[i]);
            float left = field.Heights[Math.Max(bin - 1, 0)];
            float right = field.Heights[Math.Min(bin + 1, field.Count - 1)];
            slope = (right - left) / (2f * field.BinWidth);
        }

        // a = (5/7) g sinθ − rolling resistance. sinθ ≈ slope / sqrt(1+slope²).
        float sin = slope / MathF.Sqrt(1f + (slope * slope));
        float a = (5f / 7f) * g * sin;
        float resist = SnowPlayConstants.RollingResistance * g;
        if (MathF.Abs(_ballVx[i]) > 1f)
        {
            a -= resist * MathF.Sign(_ballVx[i]);
        }
        else if (MathF.Abs(a) < resist)
        {
            a = 0f;
            _ballVx[i] = 0f;
        }

        Vector2 wind = context.Wind.Current;
        if (MathF.Abs(wind.X) > SnowPlayConstants.SpindriftWind * _scale && MathF.Abs(slope) < 0.05f)
        {
            float area = MathF.PI * _ballR[i] * _ballR[i];
            a += SnowPlayConstants.WindPush * wind.X * _ballR[i] / MathF.Max(area, 1f);
        }

        _ballVx[i] += a * dt;
        _ballLocalX[i] += _ballVx[i] * dt;
        if (_ballR[i] > 1e-3f)
        {
            _ballOmega[i] = _ballVx[i] / _ballR[i];
            _ballAngle[i] += _ballOmega[i] * dt;
        }

        if (MathF.Abs(_ballVx[i]) > 8f * _scale)
        {
            Pickup(i, key, _ballLocalX[i], _ballVx[i] * dt, dt);
            if (_ballR[i] > maxR)
            {
                float extra = (MathF.PI * _ballR[i] * _ballR[i]) - (MathF.PI * maxR * maxR);
                _ballR[i] = maxR;
                world?.Deposit(key, _ballLocalX[i] + (_ballR[i] * MathF.Sign(_ballVx[i])), extra, spread: 1f);
            }
        }

        if (!TryLocate(key, _ballLocalX[i], out _, out _))
        {
            return false;
        }

        return true;
    }

    private void FlyBall(int i, float dt, SimulationContext context, float g, float drag)
    {
        float previousBottom = _ballY[i] + _ballR[i];
        _ballVy[i] += g * dt;
        _ballVx[i] *= MathF.Max(0f, 1f - (drag * dt));
        _ballVy[i] *= MathF.Max(0f, 1f - (drag * dt));
        _ballX[i] += _ballVx[i] * dt;
        _ballY[i] += _ballVy[i] * dt;
        _ballAngle[i] += _ballOmega[i] * dt;
        TrySnap(i);
        if (_ballSupport[i] >= 0)
        {
            return;
        }

        float bottom = _ballY[i] + _ballR[i];
        if (_ballVy[i] > 0f && context.SurfaceIndex.TryFindLanding(_ballX[i], previousBottom, bottom, out SurfaceHit hit))
        {
            LandBall(i, context, hit);
        }
        else if (_ballY[i] > context.DesktopBounds.Bottom + (200f * _scale))
        {
            Burst(i, clumps: 1f, splat: 0f);
        }
    }

    private void LandBall(int i, SimulationContext context, SurfaceHit hit)
    {
        SurfaceSegment segment = context.Surfaces.Segments[hit.Segment];
        float impact = MathF.Abs(_ballVy[i]);
        float packed = _ballPacked[i] >= 1f ? 1.5f : 1f;
        float breakSpeed = SnowPlayConstants.BallBreakSpeed * _scale * packed;
        if (impact > breakSpeed)
        {
            Burst(i, clumps: 0.7f, splat: 0.3f);
            return;
        }

        float height = SnowWorld?.SurfaceHeightAt(segment.Key, _ballX[i] - segment.Origin) ?? 0f;
        _ballY[i] = segment.Position - height - _ballR[i];
        _ballVy[i] = -SnowPlayConstants.BallRestitution * _ballVy[i];
        _ballVx[i] *= 0.7f;
        _ballSquash[i] = 1f;
        _ballOnSurface[i] = MathF.Abs(_ballVy[i]) < 40f * _scale;
        _ballSurface[i] = segment.Key;
        _ballLocalX[i] = _ballX[i] - segment.Origin;
        _ballHome[i] = segment.Key.Edge == SurfaceEdge.Top ? segment.Key.OwnerId : 0;
        TrySnap(i);
    }

    private void Pickup(int i, SurfaceKey key, float localX, float dx, float dt)
    {
        _ = dt;
        ISnowWorld? world = SnowWorld;
        if (world is null || MathF.Abs(dx) < 1e-4f)
        {
            return;
        }

        float r = _ballR[i];
        float depth = SnowPlayConstants.PickupDepthShare * r;
        float maxV = 2f * r * MathF.Abs(dx) * depth;
        float lifted = world.Take(key, localX, r, depth);
        if (lifted <= 0f)
        {
            return;
        }

        float taken = MathF.Min(lifted, maxV);
        float leftover = lifted - taken;
        if (leftover > 0f)
        {
            world.Deposit(key, localX, leftover, spread: 1f);
        }

        float stick = SnowPlayConstants.Stickiness * taken;
        float rest = taken - stick;
        float area = (MathF.PI * r * r) + stick;
        _ballR[i] = MathF.Sqrt(area / MathF.PI);
        if (rest > 0f)
        {
            world.Deposit(key, localX + (r * MathF.Sign(dx)), rest, spread: 1f);
        }
    }

    private void TrySnap(int i)
    {
        for (int j = 0; j < _balls; j++)
        {
            if (j == i || !_ballOnSurface[j] || _ballHeld[j] || _ballSupport[j] >= 0)
            {
                continue;
            }

            if (_ballOnSurface[i] && _ballSurface[j] != _ballSurface[i])
            {
                continue;
            }

            float lowerR = _ballR[j];
            float dx = _ballX[i] - _ballX[j];
            if (MathF.Abs(dx) > SnowPlayConstants.StackSnapShare * lowerR)
            {
                continue;
            }

            float embed = SnowPlayConstants.StackEmbedShare * _ballR[i];
            float jTop = _ballY[j] - lowerR;
            float iBottom = _ballY[i] + _ballR[i];
            // Y grows downward. A smaller ball sitting next to a larger one on the same pile has a
            // *larger* centre Y (closer to the pile), so "above" must not require Y_i <= Y_j.
            // Snap when the bottom is near the lower ball's top (approaching or already overlapping).
            float slack = 8f * _scale;
            if (iBottom < jTop - slack)
            {
                continue;
            }

            if (iBottom > jTop + lowerR + slack)
            {
                continue;
            }

            if (_ballR[i] > SnowPlayConstants.StackMaxRatio * lowerR)
            {
                _ballVx[i] = SnowPlayConstants.UnstableRollSpeed * _scale * (dx >= 0f ? 1f : -1f);
                _ballOnSurface[i] = false;
                return;
            }

            _ballX[i] = _ballX[j];
            _ballY[i] = _ballY[j] - lowerR - _ballR[i] + embed;
            _ballVx[i] = 0f;
            _ballVy[i] = 0f;
            _ballSupport[i] = j;
            _ballOnSurface[i] = true;
            _ballSurface[i] = _ballSurface[j];
            _ballLocalX[i] = _ballLocalX[j];
            _ballHome[i] = _ballHome[j];
            return;
        }
    }

    private void FollowSupport(int i)
    {
        int j = _ballSupport[i];
        if ((uint)j >= (uint)_balls)
        {
            _ballSupport[i] = -1;
            return;
        }

        float embed = SnowPlayConstants.StackEmbedShare * _ballR[i];
        _ballX[i] = _ballX[j];
        _ballY[i] = _ballY[j] - _ballR[j] - _ballR[i] + embed;
        _ballVx[i] = _ballVx[j];
        _ballSurface[i] = _ballSurface[j];
        _ballLocalX[i] = _ballLocalX[j];
        _ballOnSurface[i] = _ballOnSurface[j];
        _ballHome[i] = _ballHome[j];
    }

    private void SimulateStacks(float dt, SimulationContext context)
    {
        _ = context;
        for (int i = 0; i < _balls; i++)
        {
            if (_ballSupport[i] < 0 || _ballHeld[i])
            {
                continue;
            }

            int bottom = BottomOf(i);
            if (!_ballOnSurface[bottom] || !_motion.TryGetValue(KeyOf(_ballHome[bottom]), out Motion motion))
            {
                continue;
            }

            float ax = motion.AccelerationX;
            float g = SnowPlayConstants.RigidGravity * _scale;
            float mass = 0f;
            float yMass = 0f;
            float baseR = _ballR[bottom];
            int n = 0;
            int k = i;
            while (k >= 0 && n++ < 4)
            {
                float m = MathF.PI * _ballR[k] * _ballR[k];
                mass += m;
                yMass += m * _ballY[k];
                k = _ballSupport[k];
            }

            float yCm = mass > 0f ? yMass / mass : _ballY[bottom];
            float hCm = (_ballY[bottom] + _ballR[bottom]) - yCm;
            float b = baseR * 0.6f;
            if (hCm > 1f && MathF.Abs(ax) > g * b / hCm)
            {
                TipStack(i, ax);
                continue;
            }

            if (MathF.Abs(ax) > SnowPlayConstants.StaticFrictionG * g)
            {
                _ballLocalX[bottom] -= MathF.Sign(ax) * SnowPlayConstants.KineticFrictionG * g * dt / MathF.Max(_scale, 1e-3f);
            }

            if (MathF.Abs(motion.Jerk) > SnowPlayConstants.JerkThreshold * _scale)
            {
                TipStack(i, ax);
            }
        }
    }

    private void TipStack(int top, float ax)
    {
        int k = top;
        int n = 0;
        while (k >= 0 && n++ < 4)
        {
            int next = _ballSupport[k];
            _ballSupport[k] = -1;
            _ballOnSurface[k] = false;
            _ballVx[k] += MathF.Sign(ax == 0f ? 1f : ax) * MathF.Abs(ax) * _random.NextFloat(0.5f, 1f) * 0.05f;
            _ballVy[k] -= 40f * _scale;
            k = next;
        }
    }

    private int BottomOf(int index)
    {
        int k = index;
        int n = 0;
        while (_ballSupport[k] >= 0 && n++ < 4)
        {
            k = _ballSupport[k];
        }

        return k;
    }

    private void Recognize(SimulationContext context)
    {
        _ = context;
        if (_sculpturesAlive >= SnowPlayConstants.MaxSculptures)
        {
            return;
        }

        Span<int> stack = stackalloc int[4];
        for (int i = 0; i < _balls; i++)
        {
            if (_ballHeld[i] || _ballSupport[i] >= 0 || !_ballOnSurface[i] || MathF.Abs(_ballVx[i]) > 8f * _scale)
            {
                continue;
            }

            int count = CollectStackFromBottom(i, stack);
            if (count == 3 && StrictlySmaller(stack, count))
            {
                PromoteStack(stack, count, SculptureKind.Snowman, user: AnyUser(stack, count));
                return;
            }

            if (count == 2 && StrictlySmaller(stack, count))
            {
                PromoteStack(stack, count, SculptureKind.MiniSnowman, user: AnyUser(stack, count));
                return;
            }
        }

        TryMergeWall();
    }

    private int CollectStackFromBottom(int bottom, Span<int> stack)
    {
        stack[0] = bottom;
        int count = 1;
        for (int i = 0; i < _balls && count < stack.Length; i++)
        {
            if (_ballSupport[i] == bottom)
            {
                stack[count++] = i;
                bottom = i;
                i = -1;
            }
        }

        return count;
    }

    private bool StrictlySmaller(Span<int> stack, int count)
    {
        for (int i = 1; i < count; i++)
        {
            float ratio = _ballR[stack[i]] / MathF.Max(_ballR[stack[i - 1]], 1e-3f);
            if (ratio <= 0.5f || ratio > 1f)
            {
                return false;
            }
        }

        return true;
    }

    private bool AnyUser(Span<int> stack, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (_ballUser[stack[i]])
            {
                return true;
            }
        }

        return false;
    }

    private void PromoteStack(Span<int> stack, int count, SculptureKind kind, bool user)
    {
        int bottom = stack[0];
        float volume = 0f;
        for (int i = 0; i < count; i++)
        {
            volume += MathF.PI * _ballR[stack[i]] * _ballR[stack[i]];
        }

        AddSculpture(kind, _ballSurface[bottom], _ballLocalX[bottom], _ballX[bottom], _ballY[bottom] + _ballR[bottom], volume, user, VisitorKind.Tuck);
        if (user)
        {
            _userSculptures++;
            if (kind == SculptureKind.Snowman)
            {
                _userSnowmen++;
                _firstSnowman = true;
            }
        }

        Span<int> ids = stackalloc int[4];
        for (int i = 0; i < count; i++)
        {
            ids[i] = _ballId[stack[i]];
        }

        for (int i = 0; i < count; i++)
        {
            int index = IndexOfBall(ids[i]);
            if (index >= 0)
            {
                RemoveBall(index);
            }
        }
    }

    private void TryMergeWall()
    {
        for (int i = 0; i < _balls; i++)
        {
            if (!_ballOnSurface[i] || _ballHeld[i] || _ballSupport[i] >= 0)
            {
                continue;
            }

            for (int j = i + 1; j < _balls; j++)
            {
                if (!_ballOnSurface[j] || _ballHeld[j] || _ballSupport[j] >= 0 || _ballSurface[i] != _ballSurface[j])
                {
                    continue;
                }

                float overlap = (_ballR[i] + _ballR[j]) - MathF.Abs(_ballX[i] - _ballX[j]);
                float minR = MathF.Min(_ballR[i], _ballR[j]);
                // Spec §5.3: merge into a Wall only after 0.5 s of rest while overlapping ≥ 10 %.
                if (overlap >= 0.1f * 2f * minR
                    && _ballRest[i] >= 0.5f
                    && _ballRest[j] >= 0.5f
                    && MathF.Abs(_ballVx[i]) + MathF.Abs(_ballVx[j]) < 4f * _scale)
                {
                    float volume = (MathF.PI * _ballR[i] * _ballR[i]) + (MathF.PI * _ballR[j] * _ballR[j]);
                    float x = (_ballX[i] + _ballX[j]) * 0.5f;
                    float local = (_ballLocalX[i] + _ballLocalX[j]) * 0.5f;
                    AddSculpture(SculptureKind.Wall, _ballSurface[i], local, x, MathF.Max(_ballY[i], _ballY[j]) + MathF.Max(_ballR[i], _ballR[j]), volume, _ballUser[i] || _ballUser[j], VisitorKind.Tuck);
                    if (_ballUser[i] || _ballUser[j])
                    {
                        _userSculptures++;
                    }

                    int later = Math.Max(i, j);
                    int earlier = Math.Min(i, j);
                    RemoveBall(later);
                    RemoveBall(earlier);
                    return;
                }
            }
        }
    }

    private void SimulateSculptures(float dt, SimulationContext context)
    {
        float rain = 0f;
        float rate = SnowPlayConstants.FieldMeltRate + (SnowPlayConstants.RainMeltRate * rain);
        float linear = SnowPlayConstants.FieldMeltLinear * _scale;
        int i = 0;
        while (i < _sculpturesAlive)
        {
            ref Sculpture s = ref _sculptures[i];
            if (!TryLocate(s.Surface, s.LocalX, out float x, out float row))
            {
                FallOff(i);
                continue;
            }

            s.X = x;
            float baseH = SnowWorld?.FieldOf(s.Surface)?.PeakInRange(s.LocalX - s.Part0, s.LocalX + s.Part0) ?? 0f;
            float targetY = row - baseH;
            float k = 1f - MathF.Exp(-dt / 0.3f);
            s.Y += (targetY - s.Y) * k;
            s.BaseY = s.Y;

            if (SnowWorld?.FieldOf(s.Surface) is { } field)
            {
                float captured = field.DrainCaptured();
                float capMax = SnowPlayConstants.CapMaxDip * _scale * (2f * MathF.Max(s.Part0, 4f * _scale));
                s.Cap += captured;
                if (s.Cap > capMax)
                {
                    float overflow = s.Cap - capMax;
                    s.Cap = capMax;
                    SnowWorld.Deposit(s.Surface, s.LocalX + s.Part0 + (4f * _scale), overflow, spread: 1f);
                }
            }

            if (SnowWorld is not null)
            {
                bool frozen = false;
                if (SnowWorld is SnowEffect snow)
                {
                    frozen = snow.Frozen && snow.RainIntensity <= 0f;
                    rate = SnowPlayConstants.FieldMeltRate + (SnowPlayConstants.RainMeltRate * Math.Clamp(snow.RainIntensity, 0f, 1f));
                }

                if (!frozen)
                {
                    float before = s.Volume;
                    s.Volume *= MathF.Exp(-rate * SnowPlayConstants.SculptureMeltShare * dt);
                    s.Volume = MathF.Max(0f, s.Volume - (linear * SnowPlayConstants.SculptureMeltShare * dt * 2f * s.Part0));
                    float melted = MathF.Max(0f, before - s.Volume);
                    SnowWorld.Ledger.SculptureMeltedVolume += melted;
                }
            }

            float built = MathF.Max(s.BuiltVolume, 1f);
            float share = s.Volume / built;
            s.Integrity = share;
            ScaleParts(ref s);
            if (share < 0.6f && s.Tilt == 0f)
            {
                s.TiltSide = _random.NextFloat() < 0.5f ? -1f : 1f;
            }

            if (share < 0.6f)
            {
                s.Tilt = MathF.Min(8f * (MathF.PI / 180f), MathF.Abs(s.Tilt) + (dt * 0.15f)) * s.TiltSide;
            }

            if (share < 0.35f && s.HasHat)
            {
                SpawnProp(PropKind.Hat, s.X, s.Y - s.Part0 - s.Part1, 0f, -40f * _scale, 0f);
                s.HasHat = false;
                s.HasCarrot = false;
                SpawnProp(PropKind.Carrot, s.X, s.Y - s.Part0 - s.Part1, 30f * _scale, -20f * _scale, 0f);
            }

            if (share < 0.15f)
            {
                SnowWorld?.Deposit(s.Surface, s.LocalX, s.Volume + s.Cap, spread: 1f);
                RemoveSculpture(i);
                continue;
            }

            if (_motion.TryGetValue(KeyOf(s.HomeWindow), out Motion motion))
            {
                float g = SnowPlayConstants.RigidGravity * _scale;
                if (MathF.Abs(motion.AccelerationX) > SnowPlayConstants.StaticFrictionG * g
                    || MathF.Abs(motion.Jerk) > SnowPlayConstants.JerkThreshold * _scale)
                {
                    FallOff(i);
                    continue;
                }
            }

            i++;
        }
    }

    private void SimulateProps(float dt, SimulationContext context)
    {
        float g = SnowPlayConstants.RigidGravity * _scale;
        int i = 0;
        while (i < _props)
        {
            _propLife[i] -= dt;
            if (_propLife[i] <= 0f)
            {
                if (_propVolume[i] > 0f && SnowWorld is { } world)
                {
                    world.Ledger.BlownAwayVolume += _propVolume[i];
                }

                RemoveProp(i);
                continue;
            }

            if (!_propOnSurface[i])
            {
                float previous = _propY[i];
                _propVy[i] += g * dt;
                _propX[i] += _propVx[i] * dt;
                _propY[i] += _propVy[i] * dt;
                if (_propVy[i] > 0f && context.SurfaceIndex.TryFindLanding(_propX[i], previous, _propY[i], out SurfaceHit hit))
                {
                    SurfaceSegment segment = context.Surfaces.Segments[hit.Segment];
                    _propY[i] = segment.Position;
                    if (!_propBounced[i])
                    {
                        _propVy[i] = -SnowPlayConstants.PropRestitution * _propVy[i];
                        _propVx[i] *= 0.5f;
                        _propBounced[i] = true;
                        if (_propKind[i] == PropKind.Sack && _propVolume[i] > 0f)
                        {
                            BurstSack(i, context);
                            continue;
                        }
                    }
                    else
                    {
                        _propOnSurface[i] = true;
                        _propVx[i] = 0f;
                        _propVy[i] = 0f;
                    }
                }
            }

            i++;
        }
    }

    private void BurstSack(int i, SimulationContext context)
    {
        _ = context;
        float volume = _propVolume[i];
        Vector2 at = new(_propX[i], _propY[i]);
        SnowWorld?.SpawnClumps(at, new Vector2(_propVx[i], -40f * _scale), volume * 0.5f, 0);
        if (SnowWorld is { } world)
        {
            foreach (SurfaceSegment segment in context.Surfaces.Segments)
            {
                if (segment.IsHorizontal && at.X >= segment.Start && at.X < segment.End)
                {
                    world.Deposit(segment.Key, at.X - segment.Origin, volume * 0.5f, spread: 1f);
                    break;
                }
            }
        }

        if (SnowWorld is not null)
        {
            SnowWorld.Ledger.SackVolume = MathF.Max(0f, SnowWorld.Ledger.SackVolume - volume);
        }

        _propVolume[i] = 0f;
        RemoveProp(i);
    }

    private void CollideBalls()
    {
        for (int i = 0; i < _balls; i++)
        {
            if (_ballHeld[i] || _ballOnSurface[i])
            {
                continue;
            }

            for (int j = i + 1; j < _balls; j++)
            {
                if (_ballHeld[j] || _ballOnSurface[j])
                {
                    continue;
                }

                float dx = _ballX[j] - _ballX[i];
                float dy = _ballY[j] - _ballY[i];
                float distSq = (dx * dx) + (dy * dy);
                float min = _ballR[i] + _ballR[j];
                if (distSq > min * min || distSq < 1e-8f)
                {
                    continue;
                }

                float dist = MathF.Sqrt(distSq);
                float nx = dx / dist;
                float ny = dy / dist;
                float rvx = _ballVx[j] - _ballVx[i];
                float rvy = _ballVy[j] - _ballVy[i];
                float rel = (rvx * nx) + (rvy * ny);
                if (rel > 0f)
                {
                    continue;
                }

                float relSpeed = MathF.Abs(rel);
                if (relSpeed > SnowPlayConstants.BallBreakSpeed * _scale)
                {
                    int smaller = _ballR[i] <= _ballR[j] ? i : j;
                    Burst(smaller, clumps: 0.7f, splat: 0.3f);
                    return;
                }

                float e = SnowPlayConstants.BallBallRestitution;
                float mi = MathF.PI * _ballR[i] * _ballR[i];
                float mj = MathF.PI * _ballR[j] * _ballR[j];
                float impulse = -(1f + e) * rel / ((1f / mi) + (1f / mj));
                _ballVx[i] -= impulse / mi * nx;
                _ballVy[i] -= impulse / mi * ny;
                _ballVx[j] += impulse / mj * nx;
                _ballVy[j] += impulse / mj * ny;
            }
        }
    }

    private void HitVisitors(SimulationContext context)
    {
        if (Visitors is null || Visitors.Count == 0)
        {
            return;
        }

        for (int i = 0; i < _balls; i++)
        {
            if (_ballHeld[i] || _ballOnSurface[i])
            {
                continue;
            }

            for (int v = 0; v < Visitors.Count; v++)
            {
                VisitorInfo info = Visitors[v];
                if (info.State is VisitorState.Held or VisitorState.Leaving)
                {
                    continue;
                }

                PixelRect bounds = info.Bounds;
                float cx = bounds.Left + (bounds.Width * 0.5f);
                float cy = bounds.Top + (bounds.Height * 0.5f);
                float dx = _ballX[i] - cx;
                float dy = _ballY[i] - cy;
                float rr = _ballR[i] + (MathF.Max(bounds.Width, bounds.Height) * 0.35f);
                if ((dx * dx) + (dy * dy) > rr * rr)
                {
                    continue;
                }

                float mBall = MathF.PI * _ballR[i] * _ballR[i];
                float height = bounds.Height;
                float mVisitor = SnowPlayConstants.VisitorMassFactor * SnowPlayConstants.SnowDensity * (0.5f * height) * (0.5f * height);
                float share = mBall / (mBall + mVisitor) * 1.1f;
                var delta = new Vector2(_ballVx[i] * share, _ballVy[i] * share);
                Visitors.HitByBall(info.Id, delta, context);
                _visitorHits++;
                _bullseye = true;
                Burst(i, clumps: 0.7f, splat: 0.3f);
                return;
            }
        }
    }

    private void TossOn(long windowId, SimulationContext context, bool shaken)
    {
        _ = context;
        for (int i = 0; i < _balls; i++)
        {
            if (_ballHome[i] == windowId && !_ballHeld[i])
            {
                _ballSupport[i] = -1;
                _ballOnSurface[i] = false;
                _ballVx[i] += _random.NextFloat(-220f, 220f) * _scale;
                _ballVy[i] += _random.NextFloat(-420f, -280f) * _scale;
            }
        }

        for (int i = _sculpturesAlive - 1; i >= 0; i--)
        {
            if (_sculptures[i].HomeWindow == windowId)
            {
                if (shaken)
                {
                    FallOff(i);
                }
            }
        }
    }

    private void BreakIntoClumps(long windowId, SimulationContext context)
    {
        _ = context;
        for (int i = _balls - 1; i >= 0; i--)
        {
            if (_ballHome[i] == windowId && !_ballHeld[i])
            {
                Burst(i, clumps: 1f, splat: 0f);
            }
        }

        for (int i = _sculpturesAlive - 1; i >= 0; i--)
        {
            if (_sculptures[i].HomeWindow == windowId)
            {
                CollapseSculpture(i, clumps: 1f, splat: 0f);
            }
        }
    }

    private void FallOff(int sculptureIndex)
    {
        Sculpture s = _sculptures[sculptureIndex];
        float side = s.Tilt >= 0f ? 1f : -1f;
        if (s.Part0 > 0f)
        {
            AddBall(s.X, s.Y - s.Part0, side * 40f * _scale, -80f * _scale, s.Part0, user: false, s.HomeWindow);
        }

        if (s.Part1 > 0f)
        {
            AddBall(s.X, s.Y - (2f * s.Part0) - s.Part1, side * 60f * _scale, -100f * _scale, s.Part1, user: false, s.HomeWindow);
        }

        if (s.Part2 > 0f)
        {
            AddBall(s.X, s.Y - (2f * s.Part0) - (2f * s.Part1) - s.Part2, side * 80f * _scale, -120f * _scale, s.Part2, user: false, s.HomeWindow);
        }

        if (s.HasCarrot)
        {
            SpawnProp(PropKind.Carrot, s.X, s.Y - s.Part0, side * 30f * _scale, -20f * _scale, 0f);
        }

        if (s.HasHat)
        {
            SpawnProp(PropKind.Hat, s.X, s.Y - s.Part0 - s.Part1, side * 20f * _scale, -40f * _scale, 0f);
        }

        if (s.Cap > 0f)
        {
            SnowWorld?.Deposit(s.Surface, s.LocalX, s.Cap, spread: 1f);
        }

        RemoveSculpture(sculptureIndex);
    }

    private void CollapseSculpture(int index, float clumps, float splat)
    {
        Sculpture s = _sculptures[index];
        float volume = s.Volume + s.Cap;
        Vector2 at = new(s.X, s.Y - s.Part0);
        SnowWorld?.SpawnClumps(at, new Vector2(_random.NextFloat(-40f, 40f), -60f) * _scale, volume * clumps, s.HomeWindow);
        SnowWorld?.Deposit(s.Surface, s.LocalX, volume * splat, spread: 1f);
        if (s.HasCarrot)
        {
            SpawnProp(PropKind.Carrot, s.X, s.Y - s.Part0, 20f * _scale, -20f * _scale, 0f);
        }

        if (s.HasHat)
        {
            SpawnProp(PropKind.Hat, s.X, s.Y - s.Part0, 0f, -30f * _scale, 0f);
        }

        RemoveSculpture(index);
    }

    private void Burst(int index, float clumps, float splat)
    {
        float volume = MathF.PI * _ballR[index] * _ballR[index];
        Vector2 at = new(_ballX[index], _ballY[index]);
        Vector2 v = new(_ballVx[index], _ballVy[index]);
        SnowWorld?.SpawnClumps(at, v, volume * clumps, _ballHome[index]);
        if (splat > 0f && _ballOnSurface[index])
        {
            SnowWorld?.Deposit(_ballSurface[index], _ballLocalX[index], volume * splat, spread: 1f);
        }
        else if (splat > 0f)
        {
            SnowWorld?.SpawnClumps(at, v * 0.3f, volume * splat, _ballHome[index]);
        }

        RemoveBall(index);
    }

    private void DropOffscreenSculptures(SimulationContext context)
    {
        int i = 0;
        while (i < _sculpturesAlive)
        {
            if (!TryLocate(_sculptures[i].Surface, _sculptures[i].LocalX, out _, out _))
            {
                FallOff(i);
                continue;
            }

            i++;
        }

        _ = context;
    }

    private void RefreshFootprints()
    {
        if (SnowWorld is null)
        {
            return;
        }

        for (int i = 0; i < _sculpturesAlive; i++)
        {
            Sculpture s = _sculptures[i];
            float half = MathF.Max(s.Part0, 8f * _scale);
            SnowWorld.SetFootprint(s.Surface, s.Id, s.LocalX - half, s.LocalX + half);
        }
    }

    /// <summary>
    /// Recomputes body and sack-prop volumes. VisitorSystem calls this at the end of its step so a sack
    /// dropped during the visitor update is in the books the same frame.
    /// </summary>
    public void Rebook() => BookBodies();

    private void BookBodies()
    {
        if (SnowWorld is null)
        {
            return;
        }

        float bodies = 0f;
        float sacks = 0f;
        for (int i = 0; i < _balls; i++)
        {
            bodies += MathF.PI * _ballR[i] * _ballR[i];
        }

        for (int i = 0; i < _sculpturesAlive; i++)
        {
            bodies += _sculptures[i].Volume + _sculptures[i].Cap;
        }

        for (int i = 0; i < _props; i++)
        {
            if (_propKind[i] == PropKind.Sack)
            {
                sacks += _propVolume[i];
            }
        }

        SnowWorld.Ledger.BodyVolume = bodies;
        SnowWorld.Ledger.SackVolume = sacks;
    }

    private void UpdateMotion(float dt, SimulationContext context)
    {
        foreach (TrackedWindow window in context.Windows.Windows)
        {
            var key = new SurfaceKey(window.Id, SurfaceEdge.Top);
            float x = window.Bounds.Left;
            if (!_motion.TryGetValue(key, out Motion motion))
            {
                motion = new Motion { X = x };
            }

            float raw = dt > 1e-6f ? (x - motion.X) / dt : 0f;
            float alpha = 1f - MathF.Exp(-dt / 0.05f);
            float vx = motion.VelocityX + ((raw - motion.VelocityX) * alpha);
            float ax = dt > 1e-6f ? (vx - motion.VelocityX) / dt : 0f;
            motion.Jerk = vx - motion.VelocityX;
            motion.AccelerationX = ax;
            motion.VelocityX = vx;
            motion.X = x;
            _motion[key] = motion;
        }
    }

    private int AddBall(float x, float y, float vx, float vy, float r, bool user, long home)
    {
        if (user)
        {
            int users = 0;
            int oldest = -1;
            int oldestId = int.MaxValue;
            for (int b = 0; b < _balls; b++)
            {
                if (_ballUser[b] && !_ballHeld[b] && _ballSupport[b] < 0)
                {
                    users++;
                    if (_ballId[b] < oldestId)
                    {
                        oldestId = _ballId[b];
                        oldest = b;
                    }
                }
            }

            if (users >= SnowPlayConstants.MaxUserBalls && oldest >= 0)
            {
                Burst(oldest, clumps: 0.6f, splat: 0.4f);
            }
        }

        if (_balls >= SnowPlayConstants.MaxBalls)
        {
            return -1;
        }

        int i = _balls++;
        _ballId[i] = _nextBallId++;
        _ballX[i] = x;
        _ballY[i] = y;
        _ballVx[i] = vx;
        _ballVy[i] = vy;
        _ballR[i] = r;
        _ballAngle[i] = 0f;
        _ballOmega[i] = 0f;
        _ballPacked[i] = 0f;
        _ballLocalX[i] = 0f;
        _ballSquash[i] = 0f;
        _ballSurface[i] = default;
        _ballOnSurface[i] = false;
        _ballSupport[i] = -1;
        _ballHome[i] = home;
        _ballHeld[i] = false;
        _ballUser[i] = user;
        _ballRest[i] = 0f;
        return i;
    }

    private void RemoveBall(int index)
    {
        if (_heldBall == index)
        {
            _heldBall = -1;
        }
        else if (_heldBall == _balls - 1)
        {
            _heldBall = index;
        }

        for (int i = 0; i < _balls; i++)
        {
            if (_ballSupport[i] == index)
            {
                _ballSupport[i] = -1;
            }
            else if (_ballSupport[i] == _balls - 1)
            {
                _ballSupport[i] = index;
            }
        }

        int last = --_balls;
        if (index == last)
        {
            return;
        }

        _ballId[index] = _ballId[last];
        _ballX[index] = _ballX[last];
        _ballY[index] = _ballY[last];
        _ballVx[index] = _ballVx[last];
        _ballVy[index] = _ballVy[last];
        _ballR[index] = _ballR[last];
        _ballAngle[index] = _ballAngle[last];
        _ballOmega[index] = _ballOmega[last];
        _ballPacked[index] = _ballPacked[last];
        _ballLocalX[index] = _ballLocalX[last];
        _ballSquash[index] = _ballSquash[last];
        _ballSurface[index] = _ballSurface[last];
        _ballOnSurface[index] = _ballOnSurface[last];
        _ballSupport[index] = _ballSupport[last];
        _ballHome[index] = _ballHome[last];
        _ballHeld[index] = _ballHeld[last];
        _ballUser[index] = _ballUser[last];
        _ballRest[index] = _ballRest[last];
    }

    private void DetachFromStack(int index)
    {
        for (int i = 0; i < _balls; i++)
        {
            if (_ballSupport[i] == index)
            {
                _ballSupport[i] = -1;
            }
        }

        _ballSupport[index] = -1;
    }

    private void UnsnowmanIfTop(int ballIndex)
    {
        _ = ballIndex;
        // Taking the top ball off a snowman is handled by picking a sculpture part: convert back to a stack.
        for (int i = 0; i < _sculpturesAlive; i++)
        {
            Sculpture s = _sculptures[i];
            if (s.Kind is not (SculptureKind.Snowman or SculptureKind.MiniSnowman) || !s.HasDecor)
            {
                continue;
            }

            if (MathF.Abs(_ballX[ballIndex] - s.X) < s.Part0 + _ballR[ballIndex])
            {
                s.HasDecor = false;
                _sculptures[i] = s;
                SpawnProp(PropKind.Carrot, s.X, s.Y - s.Part0, 20f * _scale, -10f * _scale, 0f);
                SpawnProp(PropKind.Coal, s.X - 4f * _scale, s.Y - s.Part0 - s.Part1, -10f * _scale, -10f * _scale, 0f);
            }
        }
    }

    private void AddSculpture(SculptureKind kind, SurfaceKey surface, float localX, float x, float y, float volume, bool builtByUser, VisitorKind effigyOf)
    {
        if (_sculpturesAlive >= SnowPlayConstants.MaxSculptures)
        {
            return;
        }

        var s = new Sculpture
        {
            Id = _nextSculptureId++,
            Kind = kind,
            Surface = surface,
            LocalX = localX,
            X = x,
            Y = y,
            BaseY = y,
            Volume = volume,
            BuiltVolume = volume,
            Integrity = 1f,
            BuiltByUser = builtByUser,
            HasDecor = kind is SculptureKind.Snowman or SculptureKind.MiniSnowman or SculptureKind.SnowSanta,
            HasCarrot = kind is SculptureKind.Snowman or SculptureKind.MiniSnowman,
            HasHat = kind is SculptureKind.Snowman or SculptureKind.SnowSanta,
            EffigyOf = effigyOf,
            HomeWindow = surface.Edge == SurfaceEdge.Top ? surface.OwnerId : 0,
        };
        ScaleParts(ref s);
        _sculptures[_sculpturesAlive++] = s;
        RefreshFootprints();
    }

    private static void ScaleParts(ref Sculpture s)
    {
        float volume = MathF.Max(s.Volume, 1f);
        switch (s.Kind)
        {
            case SculptureKind.Snowman:
                AssignDiscs(ref s, volume, 1f, 0.75f, 0.55f);
                break;
            case SculptureKind.MiniSnowman:
                AssignDiscs(ref s, volume, 1f, 0.7f, 0f);
                break;
            case SculptureKind.SnowSanta:
                AssignDiscs(ref s, volume, 1f, 0.65f, 0f);
                break;
            case SculptureKind.Effigy:
                AssignDiscs(ref s, volume, 1f, 0.6f, 0f);
                break;
            default:
                s.Part0 = MathF.Sqrt(volume / MathF.PI);
                s.Part1 = s.Part0;
                s.Part2 = 0f;
                break;
        }
    }

    private static void AssignDiscs(ref Sculpture s, float volume, float a, float b, float c)
    {
        float sa = a * a;
        float sb = b * b;
        float sc = c * c;
        float share = sa + sb + sc;
        float k = volume / (MathF.PI * MathF.Max(share, 1e-3f));
        s.Part0 = a * MathF.Sqrt(k);
        s.Part1 = b * MathF.Sqrt(k);
        s.Part2 = c > 0f ? c * MathF.Sqrt(k) : 0f;
    }

    private void RemoveSculpture(int index)
    {
        SnowWorld?.ClearFootprint(_sculptures[index].Surface, _sculptures[index].Id);
        _sculptures[index] = _sculptures[_sculpturesAlive - 1];
        _sculpturesAlive--;
    }

    public int SpawnProp(PropKind kind, float x, float y, float vx, float vy, float volume)
    {
        if (_props >= SnowPlayConstants.MaxProps)
        {
            RemoveProp(0);
        }

        int i = _props++;
        _propId[i] = _nextPropId++;
        _propX[i] = x;
        _propY[i] = y;
        _propVx[i] = vx;
        _propVy[i] = vy;
        _propLife[i] = SnowPlayConstants.PropLife + SnowPlayConstants.PropFade;
        _propVolume[i] = volume;
        _propKind[i] = kind;
        _propOnSurface[i] = false;
        _propBounced[i] = false;
        return _propId[i];
    }

    /// <summary>Drops Frostl's sack as a rigid body that bursts on landing.</summary>
    public int DropSack(Vector2 position, Vector2 velocity, float volume)
    {
        return SpawnProp(PropKind.Sack, position.X, position.Y, velocity.X, velocity.Y, volume);
    }

    private void RemoveProp(int index)
    {
        int last = --_props;
        if (index == last)
        {
            return;
        }

        _propId[index] = _propId[last];
        _propX[index] = _propX[last];
        _propY[index] = _propY[last];
        _propVx[index] = _propVx[last];
        _propVy[index] = _propVy[last];
        _propLife[index] = _propLife[last];
        _propVolume[index] = _propVolume[last];
        _propKind[index] = _propKind[last];
        _propOnSurface[index] = _propOnSurface[last];
        _propBounced[index] = _propBounced[last];
    }

    private SimulationContext? _locateContext;

    private bool TryLocate(SurfaceKey key, float localX, out float x, out float row)
    {
        x = 0f;
        row = 0f;
        if (_locateContext is null)
        {
            return false;
        }

        foreach (SurfaceSegment segment in _locateContext.Surfaces.Segments)
        {
            if (segment.Key != key)
            {
                continue;
            }

            x = segment.Origin + localX;
            if (x >= segment.Start && x < segment.End)
            {
                row = segment.Position;
                return true;
            }
        }

        return false;
    }

    // Cache the last context so TryLocate works during Simulate without threading it through every helper.
    // Simulate sets this at the start via a local assignment in the public entry points.

    private void EmitBalls(RenderFrame frame, SimulationContext context)
    {
        _locateContext = context;
        for (int i = 0; i < _balls; i++)
        {
            float r = _ballR[i] * (1f - (0.15f * _ballSquash[i]));
            float squashY = _ballR[i] * (1f + (0.2f * _ballSquash[i]));
            var center = new Vector2(_ballX[i], _ballY[i]);
            float alpha = 1f;
            frame.Add(new Sprite(center, new Vector2(r, squashY), 0f, SpriteShape.Disc, Sprite.Premultiply(s_snow, alpha)));
            frame.Add(new Sprite(center + new Vector2(r * 0.28f, r * 0.28f), new Vector2(r * 0.55f, r * 0.4f), 0f, SpriteShape.Disc, Sprite.Premultiply(s_shadow, alpha * 0.45f)));
            float a = _ballAngle[i];
            for (int spot = 0; spot < 3; spot++)
            {
                float ang = a + (spot * 2.1f);
                var o = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * (r * 0.35f);
                frame.Add(new Sprite(center + o, new Vector2(r * 0.12f, r * 0.1f), 0f, SpriteShape.Disc, Sprite.Premultiply(s_spot, alpha * 0.8f)));
            }
        }
    }

    private void EmitSculptures(RenderFrame frame, SimulationContext context)
    {
        _locateContext = context;
        for (int i = 0; i < _sculpturesAlive; i++)
        {
            Sculpture s = _sculptures[i];
            frame.AddSculpture(new SculpturePose
            {
                Id = s.Id,
                Kind = s.Kind,
                X = s.X,
                Y = s.Y,
                Radius0 = s.Part0,
                Radius1 = s.Part1,
                Radius2 = s.Part2,
                HalfWidth = s.Part0,
                Height = s.Part1,
                Tilt = s.Tilt,
                Melt = 1f - s.Integrity,
                Cap = s.Cap > 0f && s.Part0 > 0f ? s.Cap / (2f * s.Part0) : 0f,
                Alpha = 1f,
                HasDecor = s.HasDecor,
                HasCarrot = s.HasCarrot,
                HasHat = s.HasHat,
                EffigyOf = s.EffigyOf,
                HomeWindow = s.HomeWindow,
            });

            if (s.Kind is SculptureKind.Igloo or SculptureKind.Castle or SculptureKind.Wall or SculptureKind.Sleigh)
            {
                EmitProfile(frame, s);
            }
            else
            {
                EmitDiscs(frame, s);
            }
        }
    }

    private static void EmitDiscs(RenderFrame frame, in Sculpture s)
    {
        float y = s.Y - s.Part0;
        AddDisc(frame, s.X, y, s.Part0, s.Tilt);
        if (s.Part1 > 0f)
        {
            y -= s.Part0 + s.Part1 - (SnowPlayConstants.StackEmbedShare * s.Part1);
            AddDisc(frame, s.X, y, s.Part1, s.Tilt);
        }

        if (s.Part2 > 0f)
        {
            y -= s.Part1 + s.Part2 - (SnowPlayConstants.StackEmbedShare * s.Part2);
            AddDisc(frame, s.X, y, s.Part2, s.Tilt);
        }
    }

    private static void AddDisc(RenderFrame frame, float x, float y, float r, float tilt)
    {
        if (r <= 0.5f)
        {
            return;
        }

        var center = new Vector2(x, y);
        frame.Add(new Sprite(center, new Vector2(r, r), tilt, SpriteShape.Disc, Sprite.Premultiply(s_snow, 1f)));
        frame.Add(new Sprite(center + new Vector2(r * 0.25f, r * 0.25f), new Vector2(r * 0.5f, r * 0.35f), tilt, SpriteShape.Disc, Sprite.Premultiply(s_shadow, 0.4f)));
    }

    private void EmitProfile(RenderFrame frame, in Sculpture s)
    {
        float half = MathF.Max(s.Part0, 8f * _scale);
        float height = MathF.Max(s.Part1, 10f * _scale);
        int bins = Math.Clamp((int)(half * 2f / MathF.Max(2f * _scale, 1f)), 4, 48);
        float bin = (half * 2f) / bins;
        for (int b = 0; b < bins; b++)
        {
            float t = (b + 0.5f) / bins;
            float x = s.X - half + ((b + 0.5f) * bin);
            float h = height;
            if (s.Kind == SculptureKind.Igloo)
            {
                float nx = (t * 2f) - 1f;
                h = height * MathF.Sqrt(MathF.Max(0f, 1f - (nx * nx)));
                if (MathF.Abs(nx) < 0.18f)
                {
                    h *= 0.35f;
                }
            }
            else if (s.Kind == SculptureKind.Castle)
            {
                bool tower = t < 0.22f || t > 0.78f;
                h = tower ? height : height * 0.65f;
                if (tower && ((b & 1) == 0))
                {
                    h += 3f * _scale;
                }
            }
            else if (s.Kind == SculptureKind.Sleigh)
            {
                h = height * (0.45f + (0.55f * t));
            }

            if (h < 1f)
            {
                continue;
            }

            var center = new Vector2(x, s.Y - (h * 0.5f));
            frame.Add(new Sprite(center, new Vector2(bin * 0.5f, h * 0.5f), s.Tilt, SpriteShape.Rectangle, Sprite.Premultiply(s_snow, 1f)));
        }
    }

    private void EmitProps(RenderFrame frame)
    {
        for (int i = 0; i < _props; i++)
        {
            float fade = _propLife[i] < SnowPlayConstants.PropFade ? Math.Clamp(_propLife[i] / SnowPlayConstants.PropFade, 0f, 1f) : 1f;
            float r = (_propKind[i] == PropKind.Sack ? 10f : 4f) * _scale;
            Vector3 color = _propKind[i] switch
            {
                PropKind.Carrot => new Vector3(0.92f, 0.48f, 0.16f),
                PropKind.Sack => new Vector3(0.45f, 0.32f, 0.18f),
                PropKind.Hat or PropKind.SantaHat => new Vector3(0.75f, 0.22f, 0.17f),
                PropKind.SantaBeard => s_snow,
                _ => new Vector3(0.2f, 0.22f, 0.25f),
            };
            frame.Add(new Sprite(new Vector2(_propX[i], _propY[i]), new Vector2(r, r * 0.7f), 0f, SpriteShape.Disc, Sprite.Premultiply(color, fade)));
        }
    }

    private void EmitFrostFrame(RenderFrame frame, SimulationContext context)
    {
        float t = SnowPlayConstants.FrostFrameDip * _scale;
        float alpha = SnowPlayConstants.FrostFrameAlpha * SnowModeFrame;
        Vector4 color = Sprite.Premultiply(s_frost, alpha);
        foreach (var monitor in context.Monitors)
        {
            PixelRect b = monitor.Bounds;
            float cx = (b.Left + b.Right) * 0.5f;
            float cy = (b.Top + b.Bottom) * 0.5f;
            float w = b.Width;
            float h = b.Height;
            frame.Add(new Sprite(new Vector2(cx, b.Top + (t * 0.5f)), new Vector2(w * 0.5f, t * 0.5f), 0f, SpriteShape.Rectangle, color));
            frame.Add(new Sprite(new Vector2(cx, b.Bottom - (t * 0.5f)), new Vector2(w * 0.5f, t * 0.5f), 0f, SpriteShape.Rectangle, color));
            frame.Add(new Sprite(new Vector2(b.Left + (t * 0.5f), cy), new Vector2(t * 0.5f, h * 0.5f), 0f, SpriteShape.Rectangle, color));
            frame.Add(new Sprite(new Vector2(b.Right - (t * 0.5f), cy), new Vector2(t * 0.5f, h * 0.5f), 0f, SpriteShape.Rectangle, color));
        }
    }

    private static SurfaceKey KeyOf(long windowId) => new(windowId, SurfaceEdge.Top);

    private struct Motion
    {
        public float X;
        public float VelocityX;
        public float AccelerationX;
        public float Jerk;
    }

    private struct Sculpture
    {
        public int Id;
        public SculptureKind Kind;
        public SurfaceKey Surface;
        public float LocalX;
        public float X;
        public float Y;
        public float BaseY;
        public float Volume;
        public float BuiltVolume;
        public float Cap;
        public float Part0;
        public float Part1;
        public float Part2;
        public float Tilt;
        public float TiltSide;
        public float Integrity;
        public bool HasDecor;
        public bool HasCarrot;
        public bool HasHat;
        public bool BuiltByUser;
        public VisitorKind EffigyOf;
        public long HomeWindow;
    }
}

/// <summary>A sculpture as tests and the host see it.</summary>
public readonly record struct SculptureInfo(
    int Id,
    SculptureKind Kind,
    SurfaceKey Surface,
    float LocalX,
    float X,
    float Y,
    float Volume,
    float Cap,
    float Tilt,
    float Integrity,
    bool HasDecor,
    bool BuiltByUser,
    float Part0,
    float Part1,
    float Part2);
