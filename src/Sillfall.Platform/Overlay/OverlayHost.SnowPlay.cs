using System.Diagnostics;
using System.Numerics;
using Sillfall.Core.Geometry;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Visitors;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Sillfall.Platform.Overlay;

public sealed partial class OverlayHost
{
    /// <summary>The snow-mode toggle: Ctrl+Alt+S.</summary>
    public const string SnowModeShortcut = "Ctrl+Alt+S";

    private readonly List<nint> _snowCaptureWindows = [];
    private readonly List<string> _snowCaptureMonitors = [];
    private bool _snowHotkeyRegistered;
    private bool _escHotkeyRegistered;
    private Vector2 _snowCursor;
    private Vector2 _snowCursorVelocity;
    private double _snowCursorTime;
    private HCURSOR _arrowCursor;

    /// <summary>Whether Ctrl+Alt+S could be registered.</summary>
    public bool SnowModeShortcutRegistered => Volatile.Read(ref _snowHotkeyRegistered);

    /// <summary>Snow mode is on (including the leave fade).</summary>
    public bool SnowModeOn => Invoke(() => _snowPlay.IsOn);

    public event EventHandler? SnowModeChanged;

    /// <summary>Raised when snow mode could not start (snow off or overlay paused).</summary>
    public event EventHandler<SnowPlayBlockReason>? SnowModeBlocked;

    public bool ToggleSnowMode() => Invoke(() =>
    {
        double now = StopwatchTime();
        bool wasOn = _snowPlay.IsOn;
        bool on = _snowPlay.Toggle(now);
        if (!on && !wasOn)
        {
            SnowModeBlocked?.Invoke(this, _snowPlay.LastBlock);
            return false;
        }

        ApplySnowModeWindows(now);
        SnowModeChanged?.Invoke(this, EventArgs.Empty);
        UpdateAnimation();
        return on;
    });

    public bool ConsumeBullseye() => Invoke(() => _snowBodies.ConsumeBullseye());

    public bool ConsumeFirstSnowman() => Invoke(() => _snowBodies.ConsumeFirstSnowman());

    public bool BuildSnowman(out string reason)
    {
        string reported = "not enough snow";
        bool ok = Invoke(() =>
        {
            bool built = _snowBodies.BuildSnowmanOnLargestPile(_engine.Context, out string why);
            reported = why;
            if (built)
            {
                UpdateAnimation();
            }

            return built;
        });
        reason = reported;
        return ok;
    }

    private void RegisterSnowModeShortcut()
    {
        if (!_options.SnowPlayHotkey)
        {
            UnregisterSnowModeShortcut();
            return;
        }

        _snowHotkeyRegistered = PInvoke.RegisterHotKey(
            (HWND)_controlWindow,
            SnowModeHotkeyId,
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT,
            SnowModeHotkeyKey);
    }

    private void UnregisterSnowModeShortcut()
    {
        if (_snowHotkeyRegistered)
        {
            PInvoke.UnregisterHotKey((HWND)_controlWindow, SnowModeHotkeyId);
            _snowHotkeyRegistered = false;
        }
    }

    private void RegisterEscHotkey()
    {
        if (_escHotkeyRegistered)
        {
            return;
        }

        _escHotkeyRegistered = PInvoke.RegisterHotKey((HWND)_controlWindow, EscHotkeyId, (HOT_KEY_MODIFIERS)0, EscHotkeyKey);
    }

    private void UnregisterEscHotkey()
    {
        if (_escHotkeyRegistered)
        {
            PInvoke.UnregisterHotKey((HWND)_controlWindow, EscHotkeyId);
            _escHotkeyRegistered = false;
        }
    }

    private void OnHotkey(int id)
    {
        if (id == CollectHotkeyId)
        {
            CollectFirstVisitor();
            return;
        }

        if (id == SnowModeHotkeyId)
        {
            double now = StopwatchTime();
            bool wasOn = _snowPlay.IsOn;
            bool on = _snowPlay.Toggle(now);
            if (!on && !wasOn)
            {
                SnowModeBlocked?.Invoke(this, _snowPlay.LastBlock);
                return;
            }

            ApplySnowModeWindows(now);
            SnowModeChanged?.Invoke(this, EventArgs.Empty);
            UpdateAnimation();
            return;
        }

        if (id == EscHotkeyId && _snowPlay.IsOn)
        {
            _snowPlay.Exit(StopwatchTime(), immediate: false);
            ApplySnowModeWindows(StopwatchTime());
            SnowModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void TickSnowPlay(double now)
    {
        _snowPlay.SnowEnabled = _options.Snow.ClampedIntensity > 0f || _snow.IsActive;
        _snowPlay.OverlayPaused = !_options.Enabled;
        SnowPlayState before = _snowPlay.State;
        _snowPlay.Tick(now);
        if (before != _snowPlay.State)
        {
            ApplySnowModeWindows(now);
            SnowModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplySnowModeWindows(double now)
    {
        _ = now;
        if (_snowPlay.IsInteractive)
        {
            RegisterEscHotkey();
            SyncSnowCaptureWindows();
            SyncHitWindows();
        }
        else
        {
            UnregisterEscHotkey();
            DestroySnowCaptureWindows();
            SyncHitWindows();
        }
    }

    private void SyncSnowCaptureWindows()
    {
        int i = 0;
        foreach (OverlayWindow overlay in _overlays.Values)
        {
            PixelRect bounds = overlay.Monitor.Bounds;
            if (i == _snowCaptureWindows.Count)
            {
                _snowCaptureWindows.Add(CreateHitWindow());
                _snowCaptureMonitors.Add(overlay.Monitor.DeviceName);
            }

            PInvoke.SetWindowPos(
                (HWND)_snowCaptureWindows[i],
                HWND.HWND_TOPMOST,
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
            i++;
        }

        while (_snowCaptureWindows.Count > i)
        {
            int last = _snowCaptureWindows.Count - 1;
            if (_snowCaptureWindows[last] != 0)
            {
                PInvoke.DestroyWindow((HWND)_snowCaptureWindows[last]);
            }

            _snowCaptureWindows.RemoveAt(last);
            _snowCaptureMonitors.RemoveAt(last);
        }
    }

    private void DestroySnowCaptureWindows()
    {
        foreach (nint window in _snowCaptureWindows)
        {
            if (window != 0)
            {
                PInvoke.DestroyWindow((HWND)window);
            }
        }

        _snowCaptureWindows.Clear();
        _snowCaptureMonitors.Clear();
    }

    private bool IsSnowCaptureWindow(HWND window)
    {
        foreach (nint capture in _snowCaptureWindows)
        {
            if (capture != 0 && capture == (nint)window)
            {
                return true;
            }
        }

        return false;
    }

    private bool OnSnowCaptureMessage(HWND window, uint message, out LRESULT result)
    {
        result = new LRESULT(0);
        // Only the snow-mode capture windows. A previous check also matched WM_LBUTTONUP /
        // WM_CAPTURECHANGED on every window, which stole the visitor hit-window drop and left
        // the visitor Held (smoke: "Drag into the box collects").
        if (!IsSnowCaptureWindow(window))
        {
            return false;
        }

        double now = StopwatchTime();
        switch (message)
        {
            case PInvoke.WM_SETCURSOR:
                SetSnowCursor(window);
                result = new LRESULT(1);
                return true;

            case PInvoke.WM_LBUTTONDOWN:
                PInvoke.SetCapture(window);
                PointerSnow(now, down: true, right: false);
                return true;

            case PInvoke.WM_RBUTTONUP:
                PointerSnow(now, down: true, right: true);
                return true;

            case PInvoke.WM_MOUSEMOVE:
                PointerSnow(now, down: false, right: false);
                return true;

            case PInvoke.WM_LBUTTONUP:
                _snowPlay.PointerUp(now);
                PInvoke.ReleaseCapture();
                return true;

            case PInvoke.WM_MOUSEWHEEL:
                _snowPlay.PointerWheel(now);
                return true;

            case PInvoke.WM_CAPTURECHANGED:
                _snowPlay.CaptureLost(now);
                return true;

            case PInvoke.WM_CANCELMODE:
                _snowPlay.CaptureLost(now);
                return true;
        }

        return false;
    }

    private void PointerSnow(double now, bool down, bool right)
    {
        if (!PInvoke.GetCursorPos(out System.Drawing.Point cursor))
        {
            return;
        }

        var position = new Vector2(cursor.X, cursor.Y);
        float dt = now > _snowCursorTime ? (float)(now - _snowCursorTime) : 1f / 60f;
        _snowCursorVelocity = dt > 1e-4f ? (position - _snowCursor) / dt : Vector2.Zero;
        _snowCursor = position;
        _snowCursorTime = now;
        _visitors.Aim = position;
        if (down)
        {
            _snowPlay.PointerDown(position, right, now, _engine.Context);
        }
        else
        {
            _snowPlay.PointerMove(position, _snowCursorVelocity, now, dt, _engine.Context);
        }
    }

    private void SetSnowCursor(HWND window)
    {
        if (!PInvoke.GetCursorPos(out System.Drawing.Point cursor))
        {
            return;
        }

        SnowHit hit = _snowPlay.HitTest(new Vector2(cursor.X, cursor.Y), _engine.Context);
        if (hit.Kind != SnowHitKind.Nothing)
        {
            if (_handCursor.IsNull)
            {
                _handCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_HAND);
            }

            PInvoke.SetCursor(_handCursor);
            _ = window;
            return;
        }

        if (_arrowCursor.IsNull)
        {
            _arrowCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_ARROW);
        }

        PInvoke.SetCursor(_arrowCursor);
    }

    private void InviteSnowGuestWhenDue(double now)
    {
        _snowGuestPlanner.Today = DateOnly.FromDateTime(DateTime.Now);
        _snowGuestPlanner.SnowGuestsEnabled = _options.SnowGuests;
        if (!_snowGuestPlanner.IsDue(now, _snow, _engine.Context.PixelScale, _snowBodies.SculptureCount, _visitors.Count, _options.Visitors))
        {
            return;
        }

        (VisitorKind kind, VisitorTask task) = _snowGuestPlanner.Choose(_snow, _engine.Context.PixelScale, _snowBodies.SculptureCount, null);
        if (_visitors.Count < VisitorScheduler.MaxAtOnce(_options.Visitors) && _visitors.Spawn(kind, _engine.Context, task))
        {
            OnVisitorArrived(kind);
            SyncHitWindows();
            UpdateAnimation();
        }
    }

    private static double StopwatchTime() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}
