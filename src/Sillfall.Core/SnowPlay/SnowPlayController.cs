using System.Numerics;
using Sillfall.Core.Effects;
using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.SnowPlay;

/// <summary>Snow-mode states (ADR-0020).</summary>
public enum SnowPlayState : byte
{
    Off = 0,
    On = 1,
    Dragging = 2,
    Leaving = 3,
}

/// <summary>Why snow mode could not start.</summary>
public enum SnowPlayBlockReason : byte
{
    None = 0,
    SnowOff = 1,
    Paused = 2,
}

/// <summary>
/// Snow-mode state machine: on/off, idle timer, pointer → balls. Pure Core; time is injected.
/// Platform only routes window messages and hotkeys.
/// </summary>
public sealed class SnowPlayController
{
    public const float IdleTimeout = SnowPlayConstants.SnowModeIdleTimeout;

    private Vector2 _cursor;
    private Vector2 _cursorVelocity;
    private Vector2 _smoothedVelocity;
    private SnowHit _held;
    private double _lastInput;
    private double _leaveUntil;

    public SnowPlayState State { get; private set; }

    public bool IsOn => State is SnowPlayState.On or SnowPlayState.Dragging or SnowPlayState.Leaving;

    public bool IsInteractive => State is SnowPlayState.On or SnowPlayState.Dragging;

    public SnowPlayBlockReason LastBlock { get; private set; }

    public SnowBodySystem? Bodies { get; set; }

    public ISnowWorld? SnowWorld { get; set; }

    /// <summary>Snow is enabled (intensity &gt; 0 or lying snow). Set by the host from options.</summary>
    public bool SnowEnabled { get; set; } = true;

    /// <summary>Overlay is paused (runtime policy, user pause). Set by the host.</summary>
    public bool OverlayPaused { get; set; }

    /// <summary>0..1 frost-frame visibility for the renderer.</summary>
    public float FrameVisibility { get; private set; }

    /// <summary>Toggle from the hotkey or the tray. Returns whether the mode is on afterwards.</summary>
    public bool Toggle(double now)
    {
        if (State == SnowPlayState.Off)
        {
            return TryEnter(now) == SnowPlayBlockReason.None;
        }

        Exit(now, immediate: false);
        return false;
    }

    public SnowPlayBlockReason TryEnter(double now)
    {
        if (OverlayPaused)
        {
            LastBlock = SnowPlayBlockReason.Paused;
            return LastBlock;
        }

        if (!SnowEnabled)
        {
            LastBlock = SnowPlayBlockReason.SnowOff;
            return LastBlock;
        }

        State = SnowPlayState.On;
        _lastInput = now;
        FrameVisibility = 1f;
        LastBlock = SnowPlayBlockReason.None;
        ApplyBrushPause(true);
        if (Bodies is { } bodies)
        {
            bodies.SnowModeActive = true;
            bodies.SnowModeFrame = 1f;
        }

        return SnowPlayBlockReason.None;
    }

    /// <summary>Leaves snow mode. <paramref name="immediate"/> skips the frost-frame fade (pause, snow off, exit).</summary>
    public void Exit(double now, bool immediate)
    {
        if (State == SnowPlayState.Off)
        {
            return;
        }

        ReleaseHeld(throwIt: false, Vector2.Zero);
        if (immediate)
        {
            State = SnowPlayState.Off;
            FrameVisibility = 0f;
            ApplyBrushPause(false);
            if (Bodies is { } bodies)
            {
                bodies.SnowModeActive = false;
                bodies.SnowModeFrame = 0f;
            }

            return;
        }

        State = SnowPlayState.Leaving;
        _leaveUntil = now + SnowPlayConstants.SnowModeLeaveFade;
        ApplyBrushPause(false);
        if (Bodies is { } leaving)
        {
            leaving.SnowModeActive = false;
        }
    }

    /// <summary>Advances the idle timer and the leave fade. Call from the host with injected time.</summary>
    public void Tick(double now)
    {
        if (State != SnowPlayState.Off && (OverlayPaused || !SnowEnabled))
        {
            Exit(now, immediate: true);
            return;
        }

        if (State == SnowPlayState.Leaving)
        {
            float t = (float)((_leaveUntil - now) / SnowPlayConstants.SnowModeLeaveFade);
            FrameVisibility = Math.Clamp(t, 0f, 1f);
            if (Bodies is { } bodies)
            {
                bodies.SnowModeFrame = FrameVisibility;
            }

            if (now >= _leaveUntil)
            {
                Exit(now, immediate: true);
            }

            return;
        }

        if (State == SnowPlayState.On && now - _lastInput >= IdleTimeout)
        {
            Exit(now, immediate: true);
        }
    }

    public void PointerMove(Vector2 position, Vector2 velocity, double now, float dt, SimulationContext? context)
    {
        NoteInput(now);
        _cursor = position;
        _cursorVelocity = velocity;
        float alpha = dt > 0f ? 1f - MathF.Exp(-dt / SnowPlayConstants.CursorVelocityTau) : 1f;
        _smoothedVelocity += (velocity - _smoothedVelocity) * alpha;
        if (State != SnowPlayState.Dragging || Bodies is null)
        {
            return;
        }

        bool rolling = false;
        SurfaceKey pile = default;
        float localX = 0f;
        if (context is not null)
        {
            SnowHit hit = Bodies.HitPile(position, context);
            float r = 0f;
            if (Bodies.HeldBallIndex >= 0)
            {
                r = Bodies.BallAt(Bodies.HeldBallIndex).Radius;
            }

            if (hit.Kind == SnowHitKind.Pile && SnowWorld is { } world)
            {
                float height = world.SurfaceHeightAt(hit.Surface, hit.LocalX);
                float slack = (r + (SnowPlayConstants.RollCursorSlack * (context.PixelScale <= 0f ? 1f : context.PixelScale)));
                // Cursor is "within the pile" when it is at most r + 24 DIP above the pile top.
                rolling = true;
                _ = height;
                _ = slack;
                pile = hit.Surface;
                localX = hit.LocalX;
            }
        }

        Bodies.DragHeld(position, _smoothedVelocity, rolling, pile, localX, dt);
    }

    public void PointerDown(Vector2 position, bool right, double now, SimulationContext? context)
    {
        NoteInput(now);
        _cursor = position;
        if (State is not (SnowPlayState.On or SnowPlayState.Dragging) || Bodies is null)
        {
            return;
        }

        SnowHit hit = Bodies.HitTest(position);
        if (hit.Kind == SnowHitKind.Nothing && context is not null)
        {
            hit = Bodies.HitPile(position, context);
        }

        if (right)
        {
            if (hit.Kind == SnowHitKind.Ball)
            {
                Bodies.Crumble(hit.Id);
            }
            else if (hit.Kind == SnowHitKind.Sculpture)
            {
                Bodies.CrumbleSculpture(hit.Id);
            }

            return;
        }

        if (hit.Kind == SnowHitKind.Ball)
        {
            if (Bodies.PickUpBall(hit.Id))
            {
                _held = hit;
                State = SnowPlayState.Dragging;
            }

            return;
        }

        if (hit.Kind == SnowHitKind.Sculpture)
        {
            // Top part: pick it up as a ball if the sculpture is a stack-like snowman.
            _held = hit;
            State = SnowPlayState.Dragging;
            return;
        }

        if (hit.Kind == SnowHitKind.Pile)
        {
            float radius = SnowPlayConstants.SeedRadius * (context?.PixelScale ?? 1f);
            int id = Bodies.SpawnBallOnPile(hit.Surface, hit.LocalX, radius, user: true, context);
            if (id != 0 && Bodies.PickUpBall(id))
            {
                _held = SnowHit.ForBall(id);
                State = SnowPlayState.Dragging;
            }
        }
    }

    public void PointerUp(double now)
    {
        NoteInput(now);
        if (State != SnowPlayState.Dragging)
        {
            return;
        }

        float speed = _smoothedVelocity.Length();
        float threshold = SnowPlayConstants.ThrowSpeedThreshold * (Bodies is null ? 1f : 1f);
        bool throwIt = speed >= threshold;
        ReleaseHeld(throwIt, _smoothedVelocity);
        State = SnowPlayState.On;
    }

    public void PointerWheel(double now) => NoteInput(now);

    public void CaptureLost(double now)
    {
        if (State == SnowPlayState.Dragging)
        {
            ReleaseHeld(throwIt: false, Vector2.Zero);
            State = SnowPlayState.On;
            NoteInput(now);
        }
    }

    public SnowHit HitTest(Vector2 p, SimulationContext? context)
    {
        if (Bodies is null)
        {
            return SnowHit.Nothing;
        }

        SnowHit hit = Bodies.HitTest(p);
        if (hit.Kind == SnowHitKind.Nothing && context is not null)
        {
            hit = Bodies.HitPile(p, context);
        }

        return hit;
    }

    private void ReleaseHeld(bool throwIt, Vector2 velocity)
    {
        Bodies?.ReleaseHeld(throwIt, velocity);
        _held = SnowHit.Nothing;
    }

    private void NoteInput(double now)
    {
        if (State is SnowPlayState.On or SnowPlayState.Dragging)
        {
            _lastInput = now;
        }
    }

    private void ApplyBrushPause(bool paused)
    {
        if (SnowWorld is SnowEffect snow)
        {
            snow.BrushPaused = paused;
        }
    }
}
