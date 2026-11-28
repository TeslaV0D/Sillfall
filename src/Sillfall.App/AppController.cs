using Microsoft.UI.Dispatching;
using Sillfall.Audio;
using Sillfall.Core.Audio;
using Sillfall.Core.Localization;
using Sillfall.Core.Overlay;
using Sillfall.Core.Scenes;
using Sillfall.Core.Settings;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Visitors;
using Sillfall.Core.Weather;
using Sillfall.Platform.Overlay;

namespace Sillfall.App;

/// <summary>
/// The one place that knows the user's settings (PLAN.md, section 7). Every window (settings, flyout, tray,
/// diagnostics) changes them through <see cref="Update"/>; the controller turns them into overlay options with
/// the runtime policy (pause, frame rate, battery) and the random walks, applies them, stores them debounced and
/// switches autostart. It also runs the weather sync (PLAN.md, section 5): asks the weather service when due, mixes
/// the weather into the options and pauses the sync of an element the user changes by hand.
/// </summary>
internal sealed class AppController
{
    /// <summary>Settings are written this long after the last change.</summary>
    private static readonly TimeSpan s_saveDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>Slider drags are applied at most this often: every apply rebuilds the overlay's options.</summary>
    private static readonly TimeSpan s_applyDelay = TimeSpan.FromMilliseconds(60);

    /// <summary>How often the weather sync looks whether a request is due (the service's schedule decides).</summary>
    private static readonly TimeSpan s_weatherCheck = TimeSpan.FromSeconds(30);

    /// <summary>The PC's location is asked for again after this long.</summary>
    private static readonly TimeSpan s_deviceLocationAge = TimeSpan.FromHours(1);

    private readonly MainWindow _window;
    private readonly SettingsStore? _store;
    private readonly bool _followSystem;
    private readonly IntensityDirector _director = new(seed: (ulong)Environment.TickCount64);
    private readonly DispatcherQueueTimer _saveTimer;
    private readonly DispatcherQueueTimer _applyTimer;
    private readonly DispatcherQueueTimer _randomTimer;
    private readonly DispatcherQueueTimer _weatherTimer;
    private readonly WeatherSync? _weatherSync;
    private readonly AlbumStore? _albumStore;
    private readonly VisitorSoundPlayer? _sounds;
    private int _visitorsOnScreen;
    private DateTime _lastRandomUpdate = DateTime.UtcNow;
    private bool _applying;
    private bool _refreshing;
    private GeoPoint? _deviceLocation;
    private DateTimeOffset _deviceLocationTime;

    /// <param name="window">The diagnostics window: it owns the overlay host.</param>
    /// <param name="store">Where the settings are saved; <see langword="null"/> keeps them in memory (smoke test).</param>
    /// <param name="settings">The settings to start with.</param>
    /// <param name="followSystem">Apply the runtime policy and the random walks (off in the smoke test, which sets its own state).</param>
    /// <param name="weatherProvider">The weather service; <see langword="null"/> has no weather sync (smoke test: no network).</param>
    /// <param name="albumStore">Where the visitor collection is saved; <see langword="null"/> keeps it in memory.</param>
    /// <param name="sounds">Plays the visitors' sounds; <see langword="null"/> without audio output.</param>
    public AppController(
        MainWindow window, SettingsStore? store, AppSettings settings, bool followSystem, IWeatherProvider? weatherProvider,
        AlbumStore? albumStore = null, VisitorSoundPlayer? sounds = null)
    {
        _window = window;
        _store = store;
        _followSystem = followSystem;
        Settings = settings.Sanitized();
        Texts.Use(Settings.Advanced.Language);

        DispatcherQueue queue = window.DispatcherQueue;
        _saveTimer = CreateTimer(queue, s_saveDelay, repeating: false, SaveNow);
        _applyTimer = CreateTimer(queue, s_applyDelay, repeating: false, Apply);
        _randomTimer = CreateTimer(queue, TimeSpan.FromSeconds(1), repeating: true, () =>
        {
            if (HasRandomEffect)
            {
                Apply();
            }
        });

        _weatherSync = weatherProvider is null ? null : new WeatherSync(weatherProvider);
        _albumStore = albumStore;
        _sounds = sounds;
        Album = albumStore?.Load() ?? new VisitorAlbum();
        window.VisitorArrived += OnVisitorArrived;
        window.VisitorCollected += OnVisitorCollected;
        window.VisitorDropped += (_, e) => PlaySound(VisitorSound.Sulk, e.Kind);
        window.SnowModeChanged += OnSnowModeChanged;
        window.SnowModeBlocked += OnSnowModeBlocked;
        _weatherTimer = CreateTimer(queue, s_weatherCheck, repeating: true, () =>
        {
            // Every half minute: ask the service when due, and follow the forecast from one hour to the next.
            _ = RefreshWeatherAsync(force: false);
            if (Settings.WeatherSync.Enabled)
            {
                Apply();
            }
        });

        window.OptionsChanged += OnWindowOptionsChanged;
        if (followSystem)
        {
            window.SystemStateChanged += (_, _) => Apply();
            _randomTimer.Start();
        }

        if (_weatherSync is not null)
        {
            _weatherTimer.Start();
            _ = RefreshWeatherAsync(force: false);
        }
    }

    /// <summary>Raised on the UI thread after the settings or the runtime decision changed.</summary>
    public event EventHandler? Changed;

    public AppSettings Settings { get; private set; }

    /// <summary>The latest runtime decision: why the weather pauses, the frame rate, the battery factor.</summary>
    public RuntimeDecision Decision { get; private set; } = new(false, null, 60, 1f);

    public MainWindow Window => _window;

    /// <summary>The visitor collection: points, who came how often, achievements.</summary>
    public VisitorAlbum Album { get; private set; }

    /// <summary>Raised on the UI thread after a visitor was collected, with what it brought.</summary>
    public event EventHandler<CollectReward>? VisitorRewarded;

    /// <summary>Visitors on screen, as far as the controller knows (arrivals minus collects; refreshed on status reads).</summary>
    public int VisitorsOnScreen => _window.GetStatus()?.Visitors.Count ?? _visitorsOnScreen;

    /// <summary>Lets a visitor come now ("Invite a visitor").</summary>
    public bool InviteVisitor() => _window.InviteVisitor();

    /// <summary>Collects the visitor that came first: the keyboard and Narrator way (tray menu, Ctrl+Alt+V).</summary>
    public void CollectVisitor() => _window.CollectVisitor();

    /// <summary>Toggles snow mode (tray / hotkey path).</summary>
    public bool ToggleSnowMode() => _window.ToggleSnowMode();

    /// <summary>Builds a snowman on the largest pile, for the tray / Narrator path.</summary>
    public bool BuildSnowman()
    {
        if (_window.BuildSnowman(out string reason))
        {
            PollSnowPlayAchievements();
            PlaySound(VisitorSound.Pling, VisitorKind.Tuck);
            return true;
        }

        string text = reason switch
        {
            "too many sculptures" => Texts.Get("SnowPlay.Full"),
            _ => Texts.Get("SnowPlay.NotEnoughSnow"),
        };
        _window.Tray?.ShowNotification(Texts.Get("Tray.BuildSnowman"), text);
        return false;
    }

    /// <summary>The weather sync's state; <see langword="null"/> when this run has none (smoke test).</summary>
    public WeatherSync? Weather => _weatherSync;

    /// <summary>Why the location is unknown (location service refused, no city chosen), for the sync page.</summary>
    public string? LocationProblem { get; private set; }

    /// <summary>The (rounded) location the weather comes from.</summary>
    public GeoPoint? WeatherLocation => Settings.WeatherSync switch
    {
        { Source: LocationSource.City, City: { } city } => city.Location.RoundedForSending(),
        { Source: LocationSource.Device } => _deviceLocation,
        _ => null,
    };

    /// <summary>Built-in presets followed by the user's own templates.</summary>
    public IReadOnlyList<Scene> AllTemplates => [.. ScenePresets.All, .. Settings.Templates];

    private bool HasRandomEffect => Enum.GetValues<EffectKind>().Any(kind => Settings.Effect(kind).Mode == IntensityMode.Random);

    /// <summary>Changes the settings. Applied soon (slider drags are throttled) and saved after a short pause.</summary>
    public void Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        AppSettings previous = Settings;
        Settings = change(Settings).Sanitized();
        if (previous.Advanced.Autostart != Settings.Advanced.Autostart)
        {
            _ = Autostart.SetAsync(Settings.Advanced.Autostart);
        }

        if (previous.Advanced.Language != Settings.Advanced.Language)
        {
            Texts.Use(Settings.Advanced.Language);
        }

        WeatherSyncConfig before = previous.WeatherSync;
        WeatherSyncConfig after = Settings.WeatherSync;
        if (before.Enabled != after.Enabled || before.Source != after.Source || before.City != after.City)
        {
            // Another place or the sync switched on: ask right away instead of at the next tick.
            _ = RefreshWeatherAsync(force: true);
        }

        ApplySoon();
        ScheduleSave();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Sets one effect's intensity by hand (tray menu, flyout, settings). While the weather sync runs, it stops syncing
    /// this effect until the user resumes it (PLAN.md, section 5: manual override).
    /// </summary>
    public void SetIntensity(EffectKind kind, float intensity) =>
        Update(settings => PauseSync(settings.WithEffect(kind, settings.Effect(kind) with { Intensity = intensity }), WeatherBlend.ElementOf(kind)));

    /// <summary>Changes the wind by hand; like <see cref="SetIntensity"/> it pauses the sync of the wind.</summary>
    public void SetWind(Func<WindConfig, WindConfig> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Update(settings => PauseSync(settings with { Wind = change(settings.Wind) }, SyncElement.Wind));
    }

    /// <summary>"Resume sync": every element follows the weather again.</summary>
    public void ResumeSync() => Update(settings => settings with { WeatherSync = settings.WeatherSync.Resumed() });

    /// <summary>Asks the weather service now ("Update now").</summary>
    public void RefreshWeatherNow() => _ = RefreshWeatherAsync(force: true);

    /// <summary>Applies a template's weather.</summary>
    public void ApplyScene(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Update(scene.ApplyTo);
    }

    /// <summary>Back to the defaults (the templates the user made are kept).</summary>
    public void Reset() => Update(settings => new AppSettings { Templates = settings.Templates });

    /// <summary>Recomputes the options from the settings and the system and gives them to the overlay if they changed.</summary>
    public void Apply()
    {
        _applyTimer.Stop();
        DateTime now = DateTime.UtcNow;
        double elapsed = (now - _lastRandomUpdate).TotalSeconds;
        _lastRandomUpdate = now;

        AppSettings effective = _followSystem ? Settings : Settings with { Advanced = Settings.Advanced with { ReducedMotion = ReducedMotion.Never } };
        SystemState system = _followSystem ? _window.SystemState : SystemState.Default;
        Decision = RuntimePolicy.Decide(effective, system);
        ReadOnlySpan<float> intensities = _director.Update(Settings, elapsed);
        WeatherTargets? weather = Settings.WeatherSync.Enabled ? _weatherSync?.Targets(DateTimeOffset.UtcNow, Settings.WeatherSync.Invert) : null;
        OverlayOptions options = RuntimeOptions.Build(Settings, _window.Options, intensities, Decision, weather);

        _applying = true;
        try
        {
            if (!RuntimeOptions.Same(options, _window.Options))
            {
                _window.ApplyOptions(options);
            }

            _window.SoundVolume = Settings.Sound.Master * Settings.Sound.Rain;
            if (_window.SoundOn == Settings.Sound.Muted)
            {
                _window.SetSound(!Settings.Sound.Muted);
            }
        }
        finally
        {
            _applying = false;
        }

        _window.Tray?.SetTooltip(Decision.Reason is { } reason
            ? Texts.Format("Tray.TooltipReason", Core.AppInfo.Name, reason)
            : Core.Tray.TrayMenu.Tooltip(options));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes the settings now (quit, or after the save delay).</summary>
    public void SaveNow()
    {
        _saveTimer.Stop();
        if (_store is null)
        {
            return;
        }

        try
        {
            _store.Save(Settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember a setting is no reason to interrupt the user. It is tried again on the next change.
        }
    }

    private void OnVisitorArrived(object? sender, VisitorEventArgs e)
    {
        _visitorsOnScreen++;
        PlaySound(VisitorSound.Arrive, e.Kind);
        string name = VisitorCatalog.DisplayName(e.Kind);
        string how = Settings.Visitors.Interactive ? Texts.Format("Visitors.HowInteractive", Texts.Get("Visitors.ShortcutKeys")) : Texts.Format("Visitors.HowKeyboard", Texts.Get("Visitors.ShortcutKeys"));
        _window.Tray?.SetTooltip(Texts.Format("Visitors.VisitingTooltip", Core.AppInfo.Name, name, how));
        if (Settings.Visitors.Announce)
        {
            _window.Tray?.ShowNotification(Texts.Format("Visitors.Visiting", name), how);
        }
    }

    private void OnVisitorCollected(object? sender, VisitorCollectedEventArgs e)
    {
        _visitorsOnScreen = Math.Max(0, _visitorsOnScreen - 1);
        (VisitorAlbum album, CollectReward reward) = Album.Collect(e.Kind, e.Mood, DateTimeOffset.UtcNow, e.SackFill);
        PollSnowPlayAchievements();
        Album = album;
        try
        {
            _albumStore?.Save(album);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The points stay in memory and are written with the next collect.
        }

        PlaySound(VisitorSound.Collect, e.Kind);
        string name = VisitorCatalog.DisplayName(e.Kind);
        var details = new List<string> { Texts.Format("Visitors.Points", reward.Points) };
        if (reward.FavouriteWeather)
        {
            details.Add(Texts.Get("Visitors.FavouriteWeather"));
        }

        if (reward.Combo > 1)
        {
            details.Add(Texts.Format("Visitors.Combo", reward.Combo));
        }

        foreach (Achievement achievement in reward.NewAchievements)
        {
            details.Add(Texts.Format("Visitors.NewAchievement", Achievements.Describe(achievement).Title));
        }

        _window.Tray?.ShowNotification(Texts.Format("Visitors.Collected", name), string.Join(", ", details) + ".");
        Apply();
        VisitorRewarded?.Invoke(this, reward);
    }

    private void OnSnowModeChanged(object? sender, EventArgs e)
    {
        PollSnowPlayAchievements();
        if (_window.SnowModeOn)
        {
            PlaySound(VisitorSound.Pling, VisitorKind.Tuck);
            _window.Tray?.ShowNotification(Texts.Get("SnowPlay.OnNotification"), Texts.Get("SnowPlay.OnNotificationBody"));
        }

        Apply();
    }

    private void OnSnowModeBlocked(object? sender, SnowPlayBlockReason reason)
    {
        string text = reason == SnowPlayBlockReason.Paused
            ? Texts.Get("SnowPlay.BlockedPaused")
            : Texts.Get("SnowPlay.BlockedSnow");
        _window.Tray?.ShowNotification(Texts.Get("SnowPlay.Title"), text);
    }

    private void PollSnowPlayAchievements()
    {
        if (_window.ConsumeFirstSnowman())
        {
            (VisitorAlbum album, IReadOnlyList<Achievement> reached) = Album.RecordUserSculpture(Album.UserSculptures + 1, snowman: true);
            SaveAlbum(album, reached);
        }

        if (_window.ConsumeBullseye())
        {
            (VisitorAlbum album, IReadOnlyList<Achievement> reached) = Album.Grant(Achievement.Bullseye);
            SaveAlbum(album, reached);
        }
    }

    private void SaveAlbum(VisitorAlbum album, IReadOnlyList<Achievement> reached)
    {
        Album = album;
        try
        {
            _albumStore?.Save(album);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        foreach (Achievement achievement in reached)
        {
            _window.Tray?.ShowNotification(
                Texts.Format("Visitors.NewAchievement", Achievements.Describe(achievement).Title),
                Achievements.Describe(achievement).Description);
        }

        if (reached.Count > 0)
        {
            VisitorRewarded?.Invoke(this, new CollectReward(VisitorKind.Tuck, 0, Album.Combo, false, reached));
        }
    }

    private void PlaySound(VisitorSound sound, VisitorKind kind)
    {
        if (!Settings.Sound.Muted)
        {
            _sounds?.Play(sound, kind, Settings.Sound.Master * Settings.Sound.Visitors);
        }
    }

    private static AppSettings PauseSync(AppSettings settings, SyncElement? element) =>
        settings.WeatherSync.Enabled && element is { } synced
            ? settings with { WeatherSync = settings.WeatherSync.WithPaused(synced) }
            : settings;

    /// <summary>
    /// Asks the weather service if the sync is on and a request is due (or <paramref name="force"/>), then applies the
    /// new weather. Runs on the UI thread; the request itself does not block it.
    /// </summary>
    private async Task RefreshWeatherAsync(bool force)
    {
        if (_weatherSync is null || _refreshing || !Settings.WeatherSync.Enabled)
        {
            return;
        }

        _refreshing = true;
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (Settings.WeatherSync.Source == LocationSource.Device && (_deviceLocation is null || force || now - _deviceLocationTime > s_deviceLocationAge))
            {
                (GeoPoint? location, string? error) = await DeviceLocation.GetAsync();
                if (location is not null)
                {
                    _deviceLocation = location;
                    _deviceLocationTime = now;
                }

                LocationProblem = error;
            }
            else
            {
                LocationProblem = Settings.WeatherSync.Source == LocationSource.City && Settings.WeatherSync.City is null
                    ? Texts.Get("Sync.ChooseCity")
                    : null;
            }

            if (WeatherLocation is not { } place || (!force && !_weatherSync.IsDue(now)))
            {
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }

            await _weatherSync.RefreshAsync(place, now, CancellationToken.None);
            Apply();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private static DispatcherQueueTimer CreateTimer(DispatcherQueue queue, TimeSpan interval, bool repeating, Action tick)
    {
        DispatcherQueueTimer timer = queue.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = repeating;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    private void ApplySoon()
    {
        if (!_applyTimer.IsRunning)
        {
            _applyTimer.Start();
        }
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>
    /// The diagnostics window's own switches and sliders changed the options: they become the settings. Changes the
    /// controller made itself (pauses, random walks, the battery factor) are not written back.
    /// </summary>
    private void OnWindowOptionsChanged(object? sender, EventArgs e)
    {
        if (_applying)
        {
            return;
        }

        // While the policy pauses the weather the overlay switch shows off; that is not the user's master switch.
        bool enabled = Decision.Paused ? Settings.Enabled : _window.Options.Enabled;
        Settings = (Settings.WithOverlay(_window.Options, _window.SoundOn) with { Enabled = enabled }).Sanitized();
        ScheduleSave();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
