using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PokeTokenBar.Core;
using PokeTokenBar.Platform.Windows;

namespace PokeTokenBar.Windows;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceName = "Local\\io.github.chattymin.PokeTokenBar.Windows";

    private SingleInstanceGuard? _singleInstance;
    private TrayIconController? _trayIcon;
    private MainWindow? _popover;
    private FloatingPetWindow? _floatingPet;
    private Icon? _appIcon;
    private UsageStore? _usageStore;
    private RateLimitStore? _rateLimitStore;
    private CompanionStore? _companionStore;
    private CompanionMilestoneTracker? _milestoneTracker;
    private AppSettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private WindowsStartupRegistration? _startupRegistration;
    private string? _logsDirectory;
    private PokemonSpriteStore? _spriteStore;
    private HttpClient? _httpClient;
    private DispatcherTimer? _usageTimer;
    private readonly CancellationTokenSource _refreshCancellation = new();
    private int _spriteGeneration;
    private int? _homeSpriteId;
    private bool _homeSpriteShiny;
    private int? _representativeSpriteId;
    private bool _representativeSpriteShiny;
    private bool _homeSpriteReady;
    private bool _representativeSpriteReady;
    private readonly Dictionary<SpriteKey, (byte[] Bytes, DecodedPokemonSprite Sprite)> _decodedSprites = new();
    private readonly HashSet<SpriteKey> _unreadableAnimations = new();
    private readonly record struct SpriteKey(int Id, bool Shiny, bool Back, bool Animated);
    private SpriteAnimationQuality EffectiveAnimationQuality => SystemParameters.ClientAreaAnimation
        ? _settings.AnimationQuality : SpriteAnimationQuality.Still;
    private readonly EggPrayerRefreshGate _prayerRefreshGate = new();

    private bool CompanionFacesBack => _companionStore is { } companion && _usageStore is { } usage
        && LimitInteraction.FacesBack(companion.HasActivePokemon, _settings.AlwaysFacesBack,
            LimitInteraction.IsSulking(companion.HasActivePokemon, usage.Snapshots.Count > 0,
                usage.LastUsageAt, _rateLimitStore?.FreshSnapshots ?? [], DateTimeOffset.Now));
    private bool _explicitExitRequested;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += App_OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_OnUnhandledException;

        _singleInstance = new SingleInstanceGuard(SingleInstanceName);
        if (!_singleInstance.IsPrimaryInstance)
        {
            _singleInstance.SignalPrimary();
            Shutdown();
            return;
        }

        var paths = WindowsAppPaths.CreateDefault();
        try
        {
            paths.EnsureDirectories();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            System.Windows.MessageBox.Show("저장소를 준비하지 못했습니다. 기존 진행은 변경하지 않았습니다.\n\n" + error.Message,
                "PokeTokenBar 저장소 오류", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        _logsDirectory = paths.LogsDirectory;
        LogLifecycle("start", $"pid={Environment.ProcessId} args={string.Join(' ', e.Args)}");
        _settingsStore = new AppSettingsStore(Path.Combine(paths.DataDirectory, "settings.json"));
        _settings = _settingsStore.Current;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var installedExecutable = Path.Combine(
            localAppData,
            "Programs",
            "PokeTokenBar",
            "PokeTokenBar.Windows.exe");
        if (Environment.ProcessPath is { } currentExecutable && WindowsUpdateInstaller.IsInstalledExecutable(currentExecutable))
            installedExecutable = currentExecutable;
        _startupRegistration = new WindowsStartupRegistration(installedExecutable);
        if (_settings.LaunchAtLogin)
        {
            TryRepairStartupRegistration();
        }

        var localCodexRoots = WindowsCodexPaths.CreateDefaultRoots();
        var providers = new List<IUsageProvider>
        {
            new CodexUsageProvider(localCodexRoots),
            new RemoteCodexUsageProvider(
                () => AppSettings.ParseRemoteCodexSshHosts(_settings.RemoteCodexSshHosts),
                Path.Combine(paths.CacheDirectory, "RemoteCodex"),
                localCodexRoots),
            new GeminiUsageProvider(WindowsGeminiPaths.CreateDefaultRoots()),
            new AntigravityUsageProvider(WindowsAntigravityPaths.CreateDefaultRoots()),
            new CursorUsageProvider(WindowsCursorPaths.CreateDefaultRoots()),
            new CopilotUsageProvider(WindowsCopilotPaths.CreateDefaultRoots()),
        };
        foreach (var providerId in WindowsLocalToolPaths.ProviderIds)
        {
            var reader = new LocalToolUsageReader(providerId);
            var displayName = providerId switch
            {
                "claude_code" => "Claude Code", "opencode" => "OpenCode", "hermes" => "Hermes Agent",
                "grok" => "Grok CLI", "kiro" => "Kiro CLI (추정)", "pi" => "Pi Agent", _ => "omp",
            };
            providers.Add(new LocalToolUsageProvider(providerId, displayName,
                (since, token) => reader.ReadEntries(WindowsLocalToolPaths.CreateRoots(providerId), since, token)));
        }
        _usageStore = new UsageStore(providers);
        _usageStore.Changed += UsageStore_OnChanged;
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PokeTokenBar-Windows/0.1");
        _rateLimitStore = new RateLimitStore(
            [
                new CodexRateLimitsProvider(),
                new ClaudeRateLimitsProvider(_httpClient),
                new AntigravityRateLimitsProvider(_httpClient),
            ]);
        _rateLimitStore.Changed += RateLimitStore_OnChanged;
        var pokemonProvider = BundledPokemonCatalog.Default;
        _spriteStore = new PokemonSpriteStore(
            _httpClient,
            Path.Combine(paths.CacheDirectory, "Sprites"), pokemonProvider);
        try
        {
            _companionStore = new CompanionStore(
                Path.Combine(paths.DataDirectory, "companion-state.json"),
                pokemonProvider,
                dittoDisguiseRollingEnabled: true,
                settings: _settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LogSettingsError(error.Message);
            System.Windows.MessageBox.Show("저장된 난이도를 적용하지 못했습니다. 저장소를 확인한 뒤 다시 실행하십시오.\n\n" + error.Message,
                "PokeTokenBar 저장소 오류", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        _milestoneTracker = new CompanionMilestoneTracker(CaptureCompanionSnapshot());
        LogCompanionStateLoad(paths.LogsDirectory, _companionStore);
        if (_companionStore.LastPersistenceError is { } persistenceError)
        {
            LogCompanionPersistenceError(paths.LogsDirectory, persistenceError);
        }
        _companionStore.Changed += CompanionStore_OnChanged;

        _appIcon = LoadAppIcon();
        _popover = new MainWindow(
            _usageStore,
            _rateLimitStore,
            _companionStore,
            _spriteStore,
            _settings,
            _refreshCancellation.Token,
            WindowsSshHostDiscovery.Discover());
        _popover.RefreshRequested += Popover_OnRefreshRequested;
        _popover.SettingsChanged += Popover_OnSettingsChanged;
        InitializeUpdates(paths);
        MainWindow = _popover;

        _floatingPet = new FloatingPetWindow();
        _floatingPet.OpenRequested += FloatingPet_OnOpenRequested;
        _floatingPet.PrayRequested += FloatingPet_OnPrayRequested;
        _floatingPet.HideRequested += FloatingPet_OnHideRequested;
        _floatingPet.PositionChanged += FloatingPet_OnPositionChanged;
        _floatingPet.ApplySettings(_settings);

        _trayIcon = new TrayIconController(_appIcon);
        _trayIcon.ToggleRequested += (_, _) => TogglePopover();
        _trayIcon.ExitRequested += (_, _) => ExitApplication();
        _trayIcon.NotificationClicked += (_, _) => ShowPopover();
        _singleInstance.StartListening(() =>
            Dispatcher.BeginInvoke(new Action(ShowPopover)));

        // A newly registered notification icon can be placed in Windows' overflow
        // area. Showing the popup once makes first launch discoverable; after it is
        // dismissed the application continues to behave as a tray-only app.
        var backgroundLaunch = e.Args.Any(argument =>
            string.Equals(argument, "--background", StringComparison.OrdinalIgnoreCase));
        if (!backgroundLaunch)
        {
            _popover.ShowNearNotificationArea(hideOnDeactivate: false);
        }

        _usageTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(_settings.RefreshIntervalSeconds),
        };
        _usageTimer.Tick += UsageTimer_OnTick;
        _usageTimer.Start();

        ApplyUsageState();
        Dispatcher.BeginInvoke(new Action(async () => await RefreshUsageAsync()));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        LogLifecycle(
            "exit",
            $"code={e.ApplicationExitCode} explicit={_explicitExitRequested}");
        DispatcherUnhandledException -= App_OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= CurrentDomain_OnUnhandledException;
        _usageTimer?.Stop();
        if (_usageTimer is not null)
        {
            _usageTimer.Tick -= UsageTimer_OnTick;
        }

        _refreshCancellation.Cancel();
        _companionStore?.Persist();
        if (_popover is not null)
        {
            _popover.RefreshRequested -= Popover_OnRefreshRequested;
            _popover.SettingsChanged -= Popover_OnSettingsChanged;
        }

        if (_floatingPet is not null)
        {
            _floatingPet.OpenRequested -= FloatingPet_OnOpenRequested;
            _floatingPet.PrayRequested -= FloatingPet_OnPrayRequested;
            _floatingPet.HideRequested -= FloatingPet_OnHideRequested;
            _floatingPet.PositionChanged -= FloatingPet_OnPositionChanged;
            _floatingPet.Close();
        }

        if (_usageStore is not null)
        {
            _usageStore.Changed -= UsageStore_OnChanged;
        }

        if (_rateLimitStore is not null)
        {
            _rateLimitStore.Changed -= RateLimitStore_OnChanged;
        }

        if (_companionStore is not null)
        {
            _companionStore.Changed -= CompanionStore_OnChanged;
        }

        _trayIcon?.Dispose();
        _usageStore?.Dispose();
        _rateLimitStore?.Dispose();
        _httpClient?.Dispose();
        _updateHttp?.Dispose();
        _appIcon?.Dispose();
        _singleInstance?.Dispose();
        _refreshCancellation.Dispose();
        base.OnExit(e);
    }

    private void TogglePopover()
    {
        if (_popover is null)
        {
            return;
        }

        if (_popover.IsVisible)
        {
            _popover.Hide();
        }
        else
        {
            _popover.ShowNearNotificationArea();
        }
    }

    private void ShowPopover()
    {
        if (_popover is null)
        {
            return;
        }

        _popover.ShowNearNotificationArea();
    }

    private void ExitApplication()
    {
        _explicitExitRequested = true;
        _popover?.Close();
        Shutdown();
    }

    private async void Popover_OnRefreshRequested(object? sender, EventArgs e)
    {
        await RefreshUsageAsync();
    }

    private void Popover_OnSettingsChanged(AppSettings requested)
    {
        if (_settingsStore is null || _startupRegistration is null || _popover is null || _companionStore is null)
        {
            return;
        }

        var previous = _settings;
        try
        {
            _startupRegistration.SetEnabled(requested.LaunchAtLogin);
            _companionStore.SaveSettings(_settingsStore, requested);
            _settings = _settingsStore.Current;
            ApplyRuntimeSettings();
            _popover.ApplySettings(_settings);
            _popover.ShowSettingsStatus("설정을 저장했습니다");
        }
        catch (Exception error) when (error is IOException
                                           or UnauthorizedAccessException
                                           or System.Security.SecurityException
                                           or InvalidOperationException)
        {
            try
            {
                _startupRegistration.SetEnabled(previous.LaunchAtLogin);
            }
            catch
            {
                // Preserve the original settings error shown below.
            }

            _settings = previous;
            _popover.ApplySettings(previous);
            _popover.ShowSettingsStatus($"설정 저장 실패 · {error.Message}", isError: true);
            LogSettingsError(error.Message);
        }
    }

    private void ApplyRuntimeSettings()
    {
        if (_usageTimer is not null)
        {
            _usageTimer.Interval = TimeSpan.FromSeconds(_settings.RefreshIntervalSeconds);
        }

        _popover?.ApplySettings(_settings);
        _floatingPet?.ApplySettings(_settings);
        ApplyCompanionState();
    }

    private void TryRepairStartupRegistration()
    {
        try
        {
            _startupRegistration?.SetEnabled(enabled: true);
        }
        catch (Exception error) when (error is IOException
                                           or UnauthorizedAccessException
                                           or System.Security.SecurityException
                                           or InvalidOperationException)
        {
            LogSettingsError(error.Message);
        }
    }

    private async void UsageTimer_OnTick(object? sender, EventArgs e)
    {
        await RefreshUsageAsync();
    }

    private async Task RefreshUsageAsync()
    {
        if (_usageStore is null || _refreshCancellation.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var usageRefresh = _usageStore.RefreshAsync(_refreshCancellation.Token);
            var limitRefresh = _rateLimitStore?.RefreshAsync(_refreshCancellation.Token)
                ?? Task.CompletedTask;
            await Task.WhenAll(usageRefresh, limitRefresh);
            ApplyUsageState();
            if (_companionStore is not null)
            {
                await _companionStore.EnsureHatchedAsync(_refreshCancellation.Token);
            }
        }
        catch (OperationCanceledException) when (_refreshCancellation.IsCancellationRequested)
        {
            // Normal application shutdown.
        }
        catch (Exception error)
        {
            LogRuntimeError("usage-refresh", error);
        }
    }

    private void UsageStore_OnChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyUsageState();
        }
        else
        {
            Dispatcher.BeginInvoke(new Action(ApplyUsageState));
        }
    }

    private void RateLimitStore_OnChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyOfficialLimitState();
        }
        else
        {
            Dispatcher.BeginInvoke(new Action(ApplyOfficialLimitState));
        }
    }

    private void ApplyOfficialLimitState()
    {
        _popover?.ApplyRateLimitState();
        if (_rateLimitStore is null || _companionStore is null || _rateLimitStore.IsRefreshing) return;
        try
        {
            var result = _companionStore.ApplyOfficialLimits(_rateLimitStore.FreshSnapshots, DateTimeOffset.Now);
            var alert = result.Notices.OrderByDescending(n => n.Tier).ThenByDescending(n => n.UsedPercent).FirstOrDefault();
            if (_settings.NotificationsEnabled && (alert is not null || result.Rewards.Count > 0))
            {
                var parts = result.Rewards.Select(r => $"{r.Name}: 이상한 사탕 {r.Count}개 획득").ToList();
                if (alert is not null) parts.Insert(0, $"{alert.Name} · {alert.UsedPercent:0.#}% 사용");
                _trayIcon?.ShowNotification(result.Rewards.Count > 0 ? "한도 달성 보상"
                    : alert?.Tier == 2 ? "사용량 한도 임박" : "사용량 한도 경고", string.Join("\n", parts));
                if (alert is not null) _floatingPet?.ShowLimitAlert($"{alert.Name}\n{alert.UsedPercent:0.#}% 사용");
            }
            ApplyCompanionState();
        }
        catch (Exception error)
        {
            LogRuntimeError("official-limit-effects", error);
        }
    }

    private void CompanionStore_OnChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyCompanionState();
        }
        else
        {
            Dispatcher.BeginInvoke(new Action(ApplyCompanionState));
        }
    }

    private void ApplyUsageState()
    {
        if (_usageStore is null)
        {
            return;
        }

        var todayByProvider = _usageStore.TodayTokensByProvider;
        _companionStore?.Update(
            todayByProvider,
            DateOnly.FromDateTime(DateTime.Now),
            hasUsageData: _usageStore.Snapshots.Count > 0);
        _popover?.ApplyUsageState();
        ApplyCompanionState();
    }

    private void ApplyCompanionState()
    {
        if (_usageStore is null || _companionStore is null)
        {
            return;
        }

        _popover?.ApplyCompanionState();
        ApplyFloatingCompanionState();
        QueueSpriteRefresh();
        ShowCompanionMilestoneIfNeeded();
        var compact = TokenFormatter.Compact(_usageStore.TodayTotalTokens);
        var representative = _companionStore.Representative;
        if (representative.IsPinned)
        {
            _trayIcon?.UpdateTooltip($"PokeTokenBar · {compact} today · 대표 {representative.Name}");
        }
        else if (_companionStore.HasActivePokemon)
        {
            var name = _companionStore.CurrentPokemonName ?? "Pokémon";
            var growthPercent = (int)Math.Round(_companionStore.GrowthProgress * 100);
            _trayIcon?.UpdateTooltip($"PokeTokenBar · {compact} today · {name} {growthPercent}%");
        }
        else
        {
            var eggPercent = (int)Math.Round(_companionStore.EggProgress * 100);
            _trayIcon?.UpdateTooltip($"PokeTokenBar · {compact} today · Egg {eggPercent}%");
        }
    }

    private void ApplyFloatingCompanionState()
    {
        if (_usageStore is null || _companionStore is null || _floatingPet is null)
        {
            return;
        }

        var today = TokenFormatter.Grouped(_usageStore.TodayTotalTokens);
        var representative = _companionStore.Representative;
        var tooltip = $"{representative.Name}{(representative.IsPinned ? " · 대표" : "")} · 오늘 {today} 토큰";
        tooltip += "\n" + LimitInteraction.Mood(_companionStore.HasActivePokemon,
            _usageStore.Snapshots.Count > 0, _usageStore.TodayTotalTokens,
            _usageStore.Snapshots.Sum(s => s.ActiveBlock?.TokensPerMinute ?? 0),
            _rateLimitStore?.FreshSnapshots ?? [], DateTimeOffset.Now, _usageStore.LastUsageAt);
        if (representative.SpeciesId is null && _companionStore.EggPrayerCount > 0)
            tooltip += "\n" + EggPrayerInteraction.HoverLine(_companionStore.EggPrayerCount);
        _floatingPet.UpdateCompanionState(representative.SpeciesId is not null, tooltip);
    }

    private CompanionMilestoneSnapshot CaptureCompanionSnapshot()
    {
        if (_companionStore is null)
        {
            return default;
        }

        return new CompanionMilestoneSnapshot(
            _companionStore.CurrentSpeciesId,
            _companionStore.CurrentPokemonName,
            _companionStore.HasActivePokemon ? _companionStore.CurrentStage : 0,
            _companionStore.IsCurrentPokemonShiny,
            _companionStore.DexCount,
            _companionStore.IsCurrentPokemonRevealedDitto);
    }

    private void ShowCompanionMilestoneIfNeeded()
    {
        var milestone = _milestoneTracker?.Observe(CaptureCompanionSnapshot());
        if (milestone is null)
        {
            return;
        }

        _popover?.QueueMilestoneAnimation(milestone);
        if (_trayIcon is null || !_settings.NotificationsEnabled)
        {
            return;
        }

        var name = string.IsNullOrWhiteSpace(milestone.PokemonName)
            ? "포켓몬"
            : milestone.PokemonName;
        var shiny = milestone.IsShiny ? "이로치 " : string.Empty;
        var (title, message) = milestone.Kind switch
        {
            CompanionMilestoneKind.Hatched =>
                ("포켓몬이 태어났어요!", $"새로운 동료: {shiny}{name}"),
            CompanionMilestoneKind.Evolved =>
                ("포켓몬이 진화했어요!", $"새로운 모습: {shiny}{name}"),
            CompanionMilestoneKind.DittoRevealed =>
                ("메타몽이 정체를 드러냈어요!", $"진화인 줄 알았는데… {shiny}{name}이었어요!"),
            CompanionMilestoneKind.Graduated =>
                ("육성을 완료했어요!", $"{shiny}{name}의 기록이 도감에 등록되었습니다."),
            _ => throw new ArgumentOutOfRangeException(),
        };
        _trayIcon.ShowNotification(title, message);
    }

    private void QueueSpriteRefresh()
    {
        if (_popover is null || _companionStore is null || _spriteStore is null)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _spriteGeneration);
        var back = CompanionFacesBack;
        var homeId = _companionStore.CurrentSpeciesId;
        var homeShiny = _companionStore.IsCurrentPokemonShiny;
        var representative = _companionStore.Representative;
        if (homeId != _homeSpriteId || homeShiny != _homeSpriteShiny || homeId is null)
        {
            _popover.SetPokemonSprite(null);
            _homeSpriteReady = false;
            _homeSpriteId = homeId;
            _homeSpriteShiny = homeShiny;
        }
        if (representative.SpeciesId != _representativeSpriteId || representative.IsShiny != _representativeSpriteShiny
            || representative.SpeciesId is null)
        {
            _floatingPet?.SetPokemonSprite(null);
            _trayIcon?.UpdatePokemonSprite(null);
            _representativeSpriteReady = false;
            _representativeSpriteId = representative.SpeciesId;
            _representativeSpriteShiny = representative.IsShiny;
        }
        var shared = homeId == representative.SpeciesId && homeShiny == representative.IsShiny;
        if (homeId is { } speciesId) _ = LoadPokemonSpriteAsync(speciesId, homeShiny, back, generation, true, shared);
        if (!shared && representative.SpeciesId is { } representativeId)
            _ = LoadPokemonSpriteAsync(representativeId, representative.IsShiny, back, generation, false, true);
    }

    private async Task LoadPokemonSpriteAsync(int speciesId, bool shiny, bool back, int generation, bool updateHome, bool updateRepresentative)
    {
        if (_spriteStore is null)
        {
            return;
        }

        try
        {
            // Show the bundled front immediately; optional art must not leave a
            // blank companion while the first download is pending or offline.
            if ((updateHome && !_homeSpriteReady) || (updateRepresentative && !_representativeSpriteReady))
            {
                var front = await _spriteStore.GetSpriteAsync(speciesId, shiny, _refreshCancellation.Token);
                if (front is not null) await PresentSpriteAsync(new(speciesId, shiny, false, false), front,
                    generation, updateHome, updateRepresentative);
            }
            var key = new SpriteKey(speciesId, shiny, back, EffectiveAnimationQuality != SpriteAnimationQuality.Still);
            if (_unreadableAnimations.Contains(key)) key = key with { Animated = false };
            if (updateRepresentative && key.Animated)
            {
                // The tray always uses a static PNG; animation quality only affects the home and floating pet.
                var still = await _spriteStore.GetSpriteAsync(speciesId, shiny, _refreshCancellation.Token, back: back);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (generation != _spriteGeneration || _refreshCancellation.IsCancellationRequested) return;
                    _trayIcon?.UpdatePokemonSprite(still);
                });
            }
            var bytes = await _spriteStore.GetSpriteAsync(
                speciesId,
                shiny,
                _refreshCancellation.Token, back: back, animated: key.Animated);
            if (generation != Volatile.Read(ref _spriteGeneration)
                || _refreshCancellation.IsCancellationRequested)
            {
                return;
            }

            if (bytes is not null)
            {
                try { await PresentSpriteAsync(key, bytes, generation, updateHome, updateRepresentative); }
                catch (InvalidDataException) when (key.Animated)
                {
                    _unreadableAnimations.Add(key);
                    var fallback = await _spriteStore.GetSpriteAsync(speciesId, shiny, _refreshCancellation.Token, back: back);
                    if (fallback is not null) await PresentSpriteAsync(key with { Animated = false }, fallback,
                        generation, updateHome, updateRepresentative);
                }
            }
        }
        catch (OperationCanceledException) when (_refreshCancellation.IsCancellationRequested)
        {
            // Normal application shutdown.
        }
        catch (Exception error) when (error is HttpRequestException
                                           or IOException
                                           or InvalidDataException
                                           or UnauthorizedAccessException)
        {
            // The name and growth state remain useful while the sprite host is offline.
            LogSpriteError(speciesId, shiny, error.Message);
        }
    }

    private async Task PresentSpriteAsync(SpriteKey key, byte[] bytes, int generation, bool home, bool representative)
    {
        if (generation != _spriteGeneration || _refreshCancellation.IsCancellationRequested) return;
        if (!_decodedSprites.TryGetValue(key, out var cached) || !cached.Bytes.AsSpan().SequenceEqual(bytes))
        {
            var decoded = await Task.Run(() => DecodedPokemonSprite.Decode(bytes), _refreshCancellation.Token);
            if (generation != _spriteGeneration || _refreshCancellation.IsCancellationRequested) return;
            cached = (bytes, decoded);
            if (_decodedSprites.Count >= 4) _decodedSprites.Remove(_decodedSprites.Keys.First());
            _decodedSprites[key] = cached;
        }
        await Dispatcher.InvokeAsync(() =>
        {
            if (generation != _spriteGeneration || _refreshCancellation.IsCancellationRequested) return;
            if (home) { _popover?.SetPokemonAnimation(cached.Sprite); _homeSpriteReady = true; }
            if (representative)
            {
                _floatingPet?.SetPokemonAnimation(cached.Sprite);
                if (!key.Animated) _trayIcon?.UpdatePokemonSprite(bytes);
                _representativeSpriteReady = true;
            }
        });
    }

    private void FloatingPet_OnOpenRequested(object? sender, EventArgs e) => TogglePopover();

    private async void FloatingPet_OnPrayRequested(object? sender, EventArgs e)
    {
        if (_companionStore?.Pray() is not { } count) return;
        ApplyFloatingCompanionState();
        _floatingPet?.ShowPrayer(count);
        if (_prayerRefreshGate.TryRequestRefresh(count, DateTimeOffset.UtcNow)) await RefreshUsageAsync();
    }

    private void FloatingPet_OnHideRequested(object? sender, EventArgs e)
    {
        SaveFloatingPetSettings(_settings with { FloatingPetEnabled = false });
    }

    private void FloatingPet_OnPositionChanged(double left, double top)
    {
        SaveFloatingPetSettings(_settings with
        {
            FloatingPetLeft = left,
            FloatingPetTop = top,
        });
    }

    private void SaveFloatingPetSettings(AppSettings requested)
    {
        if (_settingsStore is null)
        {
            return;
        }

        try
        {
            _settingsStore.Save(requested);
            _settings = _settingsStore.Current;
            _popover?.ApplySettings(_settings);
            _floatingPet?.ApplySettings(_settings);
            if (_settings.FloatingPetEnabled)
            {
                ApplyFloatingCompanionState();
                QueueSpriteRefresh();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LogSettingsError(error.Message);
        }
    }

    private void LogSpriteError(int speciesId, bool shiny, string description)
    {
        if (_logsDirectory is null)
        {
            return;
        }

        try
        {
            var variant = shiny ? "shiny" : "normal";
            var line = $"{DateTimeOffset.Now:O} species #{speciesId} ({variant}) | "
                + $"{description}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(_logsDirectory, "sprite-errors.log"), line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Sprite loading remains unaffected when diagnostics cannot be written.
        }
    }

    private static Icon LoadAppIcon()
    {
        var resource = GetResourceStream(new Uri("pack://application:,,,/Assets/icon.png"))
            ?? throw new InvalidOperationException("The tray icon resource is missing.");

        using var stream = resource.Stream;
        using var bitmap = new Bitmap(stream);
        var handle = bitmap.GetHicon();

        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static void LogCompanionPersistenceError(string logsDirectory, string description)
    {
        try
        {
            var line = $"{DateTimeOffset.Now:O} {description}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(logsDirectory, "companion-errors.log"), line);
        }
        catch (IOException)
        {
            // Companion operation is unaffected when diagnostics cannot be written.
        }
        catch (UnauthorizedAccessException)
        {
            // Companion operation is unaffected when diagnostics cannot be written.
        }
    }

    private static void LogCompanionStateLoad(string logsDirectory, CompanionStore store)
    {
        try
        {
            var line = $"{DateTimeOffset.Now:O} {store.StateFilePath} | "
                + $"{store.StateLoadDescription}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(logsDirectory, "companion-load.log"), line);
        }
        catch (IOException)
        {
            // State loading is unaffected when diagnostics cannot be written.
        }
        catch (UnauthorizedAccessException)
        {
            // State loading is unaffected when diagnostics cannot be written.
        }
    }

    private void LogSettingsError(string description)
    {
        if (_logsDirectory is null)
        {
            return;
        }

        try
        {
            var line = $"{DateTimeOffset.Now:O} {description}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(_logsDirectory, "settings-errors.log"), line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Settings remain usable even when diagnostics cannot be written.
        }
    }

    private void App_OnDispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs e)
    {
        LogRuntimeError("dispatcher-unhandled", e.Exception);
        e.Handled = true;
    }

    private void CurrentDomain_OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var error = e.ExceptionObject as Exception
            ?? new InvalidOperationException(e.ExceptionObject?.ToString() ?? "Unknown fatal exception");
        LogRuntimeError(e.IsTerminating ? "runtime-fatal" : "runtime-unhandled", error);
    }

    private void LogLifecycle(string action, string description)
    {
        AppendRuntimeLog($"lifecycle-{action}", description);
    }

    private void LogRuntimeError(string operation, Exception error)
    {
        AppendRuntimeLog(operation, $"{error.GetType().FullName}: {error.Message}{Environment.NewLine}{error.StackTrace}");
    }

    private void AppendRuntimeLog(string operation, string description)
    {
        if (_logsDirectory is null)
        {
            return;
        }

        try
        {
            var line = $"{DateTimeOffset.Now:O} [{operation}] {description}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(_logsDirectory, "runtime.log"), line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Runtime behavior remains unaffected when diagnostics cannot be written.
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
