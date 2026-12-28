using Avalonia.Threading;
using Microsoft.Win32;
using Tunnelka.Models;
using Tunnelka.Parsing;
using Tunnelka.Services;
using Tunnelka.Services.Privileged;
using Tunnelka.Storage;
using Tunnelka.UI;

namespace Tunnelka.Desktop;

public enum Tone
{
    Muted,
    Good,
    Mid,
    Bad
}

public interface IDialogs
{
    Task<bool> AskCoreDownload(IReadOnlyList<CorePackage> missing);

    void ShowMessage(string text);

    Task<bool> AskYesNo(string text);

    void Balloon(string text);
}

public sealed class Session : IDisposable
{
    private readonly Settings _settings;
    private readonly PingService _pinger;
    private readonly SubscriptionBatch _batch;
    private readonly SemaphoreSlim _pingSlots = new(2, 2);
    private readonly SemaphoreSlim _coreCheck = new(1, 1);
    private bool _refreshing;
    private int _heroOperations;
    private readonly TrafficTracker _tracker;
    private readonly TrafficPoller _poller = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly Dictionary<ProxyServer, Task> _pinging = new();
    private readonly ServerWatchdog _watchdog;
    private readonly Func<string, int, CancellationToken, Task<bool>> _tunnelProbe;
    private bool _resuming;
    private DateTime _connectedAt;
    private bool _exiting;

    public Session()
    {
        Log = new AppLog();
        _settings = new Settings(Log);
        Data.AutoStart = Autostart.IsEnabled();
        Connection = new ConnectionService(Log);
        KillSwitch = new KillSwitch(Log);
        Subscriptions = new SubscriptionService(_settings, Log, () => Connection.IsRunning ? XrayConfigBuilder.HttpPort : null);
        _batch = new SubscriptionBatch(async url =>
        {
            if (!Subscriptions.IsKnown(url))
                return false;
            var ok = await Subscriptions.Refresh(url, Active);
            if (ok)
                AfterServersChanged();
            return ok;
        });
        Autos = new AutoServers(Data.Servers);
        History = new TrafficHistory(_settings);
        _pinger = new PingService(Log);
        _tracker = new TrafficTracker(_settings);
        Selected = Autos.Restore(Data.LastServerLink)
            ?? Data.Servers.FirstOrDefault(s => s.Link == Data.LastServerLink)
            ?? Data.Servers.FirstOrDefault();

        _clock.Tick += (_, _) => ClockTick?.Invoke(Elapsed);
        _poller.Updated += OnTraffic;
        _refreshTimer.Tick += async (_, _) => await RefreshProfiles(false);
        _tunnelProbe = ServerWatchdog.TunnelProbe(() => ProxyPort, () => PingTarget.Url);
        _watchdog = new ServerWatchdog(_tunnelProbe, TimeSpan.FromSeconds(15), 3);
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _watchdog.Lost += server => Dispatcher.UIThread.Post(() => _ = Failover(server));
        Connection.Exited += () => Dispatcher.UIThread.Post(OnCoreExited);
        Connection.Warning += text => Dispatcher.UIThread.Post(() => Hint?.Invoke(text, Tone.Mid));
        Subscriptions.StatusChanged += _ => Dispatcher.UIThread.Post(() => CardsChanged?.Invoke());
        Log.Written += text => Dispatcher.UIThread.Post(() => LogWritten?.Invoke($"[{DateTime.Now:HH:mm:ss}] {text}"));
        _refreshTimer.Start();
    }

    public AppLog Log { get; }

    public ConnectionService Connection { get; }

    public KillSwitch KillSwitch { get; }

    public SubscriptionService Subscriptions { get; }

    public AutoServers Autos { get; }

    public TrafficHistory History { get; }

    public AppData Data => _settings.Data;

    public IDialogs? Dialogs { get; set; }

    public OverlayService Overlay { get; } = new();

    public ProxyServer? Selected { get; private set; }

    public ProxyServer? Active { get; private set; }

    public ProxyServer? HeroServer => Active ?? Selected;

    public bool Busy { get; private set; }

    public bool HeroBusy { get; private set; }

    public bool Connecting { get; private set; }

    public string Elapsed
    {
        get
        {
            var span = DateTime.Now - _connectedAt;
            return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        }
    }

    public int? ProxyPort => Connection.IsRunning ? XrayConfigBuilder.HttpPort : null;

    public bool IsPinging(ProxyServer server) => _pinging.ContainsKey(server);

    public event Action? StateChanged;
    public event Action? ServersChanged;
    public event Action? CardsChanged;
    public event Action<string, Tone>? Hint;
    public event Action<string?, string?>? Speed;
    public event Action<string>? ClockTick;
    public event Action<string>? LogWritten;
    public event Action<long, long, bool>? Traffic;
    public event Action<bool>? ReconnectHint;
    public event Action? ThemeChanged;
    public event Action? LanguageChanged;
    public event Action? ScaleChanged;
    public event Action? ModeChanged;
    public event Action? ShowLogRequested;
    public event Action? ExitRequested;

    public void Save() => _settings.Save();

    public void SetDark(bool dark)
    {
        Data.DarkTheme = dark;
        Save();
        ThemeChanged?.Invoke();
    }

    public void SetLanguage(string language)
    {
        Data.Language = language;
        Save();
        L.Use(language);
        LanguageChanged?.Invoke();
    }

    public void SetScale(int percent)
    {
        Data.UiScale = UiScaleMigration.Nearest(percent);
        Save();
        ScaleChanged?.Invoke();
    }

    public void StepScale(int direction)
    {
        var steps = UiScaleMigration.Steps;
        var index = Array.IndexOf(steps, UiScaleMigration.Nearest(Data.UiScale));
        SetScale(steps[Math.Max(0, Math.Min(steps.Length - 1, index + direction))]);
    }

    public void Select(ProxyServer server)
    {
        var switching = Active != null && !Busy && !ReferenceEquals(server, Active);
        Selected = server;
        CardsChanged?.Invoke();
        StateChanged?.Invoke();
        if (switching)
            _ = SwitchLive();
    }

    public string SelectedLink() => AutoServers.IsAuto(Selected) ? AutoServers.Link(Selected!) : Selected?.Link ?? "";

    public void Toggle()
    {
        if (Busy)
            return;

        if (Active == null && Data.Servers.Count == 0)
        {
            AddRequested?.Invoke();
            return;
        }

        if (Active != null)
            Disconnect();
        else
            _ = Connect();
    }

    public event Action? AddRequested;

    public Task Connect() => ConnectInternal(false);

    private async Task SwitchLive()
    {
        if (Data.Tun && Connection.CanSwitchLive)
        {
            await ConnectInternal(true);
            return;
        }

        Disconnect();
        await Connect();
    }

    private async Task ConnectInternal(bool live)
    {
        if (Busy)
            return;

        Busy = true;
        StateChanged?.Invoke();
        try
        {
            await ConnectTo(Selected, live);
        }
        finally
        {
            Busy = false;
            Connecting = false;
            StateChanged?.Invoke();
        }
    }

    private async Task ConnectTo(ProxyServer? server, bool live = false)
    {
        Connecting = true;
        StateChanged?.Invoke();
        if (AutoServers.IsAuto(server))
        {
            if (Data.Tun && !live && !Connection.CanStartTun)
            {
                RestartAsAdministrator("--connect");
                return;
            }
            Hint?.Invoke(L.T("Ищу самый быстрый сервер…"), Tone.Muted);
            server = await FindFastest(server!);
            if (server == null)
            {
                Hint?.Invoke(L.T("Ни один сервер не ответил"), Tone.Bad);
                Failed?.Invoke();
                return;
            }
        }

        if (server == null)
            return;

        var outcome = live ? await StartLive(server) : await Start(server) ? StartOutcome.Connected : StartOutcome.Failed;
        if (outcome != StartOutcome.Connected)
        {
            if (outcome == StartOutcome.Failed)
            {
                Failed?.Invoke();
                if (Active != null)
                    Disconnect();
            }
            return;
        }

        Active = server;
        _connectedAt = DateTime.Now;
        _tracker.Reset();
        Speed?.Invoke(ServerText.Bytes(0) + L.T("/с"), ServerText.Bytes(0) + L.T("/с"));
        Data.LastServerLink = SelectedLink();
        Save();
        Connecting = false;
        _clock.Start();
        _poller.Start();
        if (Data.AutoSwitch && ServerWatchdog.CanWatch(server))
            _watchdog.Start(server);
        Traffic?.Invoke(0, 0, true);
        Overlay.SetConnected(true);
        await EngageKillSwitch();
        CardsChanged?.Invoke();
        StateChanged?.Invoke();
        Log.Write(L.F("Подключено к {0}", ServerText.CleanName(server)));
    }

    public event Action? Failed;

    private enum StartOutcome { Connected, Reverted, Failed }

    private async Task<StartOutcome> StartLive(ProxyServer server)
    {
        var result = await Connection.SwitchAsync(server, Data.Routing, PingTarget.Url);
        if (result == ConnectResult.Ok)
            return StartOutcome.Connected;
        if (result == ConnectResult.Reverted)
        {
            if (Active != null)
                Selected = Active;
            CardsChanged?.Invoke();
            Hint?.Invoke(L.F("Локация {0} не ответила, прежнее подключение сохранено", ServerText.CleanName(server)), Tone.Bad);
            return StartOutcome.Reverted;
        }

        return await Start(server) ? StartOutcome.Connected : StartOutcome.Failed;
    }

    private async Task<bool> Start(ProxyServer server)
    {
        if (Data.Tun && !Connection.IsRunning && Dialogs != null)
        {
            var outdated = await Task.Run(() => CoreLocator.Missing(true, new[] { server })
                .Where(package => File.Exists(CoreLocator.Find(package.Executable)))
                .ToList());
            if (outdated.Count > 0)
                await Dialogs.AskCoreDownload(outdated);
        }

        var result = await Connection.StartAsync(server, Data.Tun, Data.Routing, PingTarget.Url, Data.Servers);
        switch (result)
        {
            case ConnectResult.Ok:
                return true;
            case ConnectResult.XrayMissing:
            case ConnectResult.SingBoxMissing:
                var missing = await Task.Run(() => CoreLocator.Missing(Data.Tun, new[] { server }));
                if (missing.Count > 0 && Dialogs != null && await Dialogs.AskCoreDownload(missing))
                    return await Start(server);

                Hint?.Invoke(L.F("Не найден {0}", result == ConnectResult.XrayMissing ? XrayRunner.XrayPath : XrayRunner.SingBoxPath), Tone.Bad);
                break;
            case ConnectResult.NeedsAdministrator:
                RestartAsAdministrator("--connect");
                break;
            case ConnectResult.NoTraffic:
                Hint?.Invoke(L.T("Сервер запустился, но интернет через него не работает"), Tone.Bad);
                break;
            default:
                ShowLogRequested?.Invoke();
                Hint?.Invoke(L.T("Не удалось подключиться, подробности в журнале"), Tone.Bad);
                break;
        }

        return false;
    }

    private void RestartAsAdministrator(string argument)
    {
        try
        {
            Data.LastServerLink = SelectedLink();
            Save();
            Elevation.RestartElevated(argument);
            _exiting = true;
            ExitRequested?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write(L.F("Перезапуск отменён: {0}", ex.Message));
            Hint?.Invoke(L.T("Для режима TUN нужны права администратора"), Tone.Mid);
        }
    }

    public void Disconnect(bool wait = false, bool keepKillSwitch = false)
    {
        var wasRunning = Active != null || Connection.IsRunning;
        _watchdog.Stop();
        if (wait)
            Connection.Stop();
        else
            _ = Connection.StopAsync();

        if (!keepKillSwitch)
        {
            if (wait)
                KillSwitch.Release();
            else
                _ = ReleaseKillSwitch();
        }

        _clock.Stop();
        _poller.Stop();
        Active = null;
        ReconnectHint?.Invoke(false);
        if (wasRunning)
            Save();

        Speed?.Invoke(null, null);
        Traffic?.Invoke(0, 0, false);
        Overlay.SetConnected(false);
        CardsChanged?.Invoke();
        StateChanged?.Invoke();
        if (wasRunning)
            Log.Write(L.T("Отключено"));
    }

    private DateTime _healedAt;

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.UIThread.Post(() => _ = AfterResume());
    }

    private async Task AfterResume()
    {
        if (_resuming || Active == null)
            return;

        _resuming = true;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            var server = Active;
            if (server == null || Busy || _exiting)
                return;

            Log.Write(L.T("Компьютер проснулся, проверяю связь"));
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (await _tunnelProbe(server.Address, server.Port, CancellationToken.None))
                {
                    Log.Write(L.T("Связь в порядке"));
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(3));
                if (Active != server || Busy || _exiting)
                    return;
            }

            if (await TryHeal(server, true))
                return;

            _resuming = false;
            await Failover(server);
        }
        finally
        {
            _resuming = false;
        }
    }

    private async Task<bool> TryHeal(ProxyServer lost, bool force = false)
    {
        if (!Data.Tun || !Connection.CanSwitchLive || (!force && DateTime.UtcNow - _healedAt < TimeSpan.FromMinutes(2)))
            return false;

        _healedAt = DateTime.UtcNow;
        Log.Write(L.F("Связь с сервером {0} пропала, перезапускаю соединение", ServerText.CleanName(lost)));
        Busy = true;
        StateChanged?.Invoke();
        var ok = false;
        try
        {
            ok = await Connection.SwitchAsync(lost, Data.Routing, PingTarget.Url) == ConnectResult.Ok;
        }
        finally
        {
            Busy = false;
            StateChanged?.Invoke();
        }

        if (!ok || Active != lost)
            return false;

        Log.Write(L.T("Соединение восстановлено"));
        if (Data.AutoSwitch && ServerWatchdog.CanWatch(lost))
            _watchdog.Start(lost);
        return true;
    }

    private async Task Failover(ProxyServer lost)
    {
        if (Active != lost || Busy || _resuming)
            return;

        var name = ServerText.CleanName(lost);
        if (await TryHeal(lost))
            return;

        Log.Write(L.F("Сервер {0} не отвечает, ищу другой", name));
        Hint?.Invoke(L.F("Сервер {0} не отвечает, ищу другой…", name), Tone.Mid);

        var candidates = Data.Servers
            .Where(s => s != lost && s.SubscriptionUrl == lost.SubscriptionUrl && ServerWatchdog.CanWatch(s))
            .ToList();
        await PingServers(candidates);
        if (Active != lost || Busy)
            return;

        var best = candidates.Where(s => s.PingMs is >= 0).OrderBy(s => s.PingMs).FirstOrDefault();
        if (best == null)
        {
            Log.Write(L.T("Ни один сервер не ответил, проверьте интернет"));
            Hint?.Invoke(L.T("Серверы не отвечают, проверьте интернет"), Tone.Bad);
            Dialogs?.Balloon(L.F("Сервер {0} не отвечает, других рабочих серверов нет", name));
            return;
        }

        Selected = best;
        Dialogs?.Balloon(L.F("Сервер {0} не отвечал, переключился на {1}", name, ServerText.CleanName(best)));
        await SwitchLive();
    }

    public void SetMode(bool tun)
    {
        if (Data.Tun == tun)
            return;

        Data.Tun = tun;
        Save();
        Log.Write(tun ? L.T("Режим TUN: через VPN идёт весь трафик") : L.T("Режим прокси: через VPN идут браузер и программы"));
        ModeChanged?.Invoke();
        StateChanged?.Invoke();
        if (Active != null && !Busy)
        {
            Disconnect();
            _ = Connect();
        }
    }

    public void OnRulesChanged()
    {
        Save();
        ModeChanged?.Invoke();
        ReconnectHint?.Invoke(Active != null && Connection.IsRunning);
    }

    public async Task Reconnect()
    {
        ReconnectHint?.Invoke(false);
        if (Busy || Active == null || !Connection.IsRunning)
            return;

        Busy = true;
        Connecting = true;
        StateChanged?.Invoke();
        try
        {
            _tracker.ResetCounters();
            if (await Start(Active))
                Log.Write(L.T("Правила применены"));
            else
                Disconnect();
        }
        finally
        {
            Busy = false;
            Connecting = false;
            StateChanged?.Invoke();
        }
    }

    public async Task StartUp(bool reconnect)
    {
        if (!KillSwitch.IsEngaged && KillSwitch.WasLeftOn())
        {
            if (KillSwitch.CanRelease)
                await ReleaseKillSwitch();
            else if (Dialogs != null && await Dialogs.AskYesNo(L.T("Kill switch остался включённым после сбоя, поэтому интернет может не работать. Перезапустить Tunnelka от имени администратора, чтобы снять блокировку?")))
            {
                RestartAsAdministrator("--elevated");
                return;
            }
        }

        var resume = Data.ResumeAfterRestart;
        if (resume)
        {
            Data.ResumeAfterRestart = false;
            Save();
        }

        if (Active == null && (reconnect || resume || Data.ConnectOnStart))
            await Connect();

        UpdateCheck?.Invoke();
        await RefreshProfiles(Data.RefreshOnStart, Data.PingOnStart);
    }

    public event Action? UpdateCheck;

    public void AddInput(string text)
    {
        text = text.Trim();
        if (text.StartsWith("http://") || text.StartsWith("https://"))
        {
            _ = AddSubscriptionUrl(SubscriptionUrl.Normalize(text));
            return;
        }

        var servers = LinkParser.ParseInput(text);
        if (servers.Count == 0)
        {
            Log.Write(L.T("Не нашёл поддерживаемых ключей (vless, vmess, trojan, ss, hysteria2, tuic)"));
            Hint?.Invoke(L.T("Ключ не распознан"), Tone.Bad);
            return;
        }

        var first = Data.Servers.Count == 0;
        Data.Servers.AddRange(servers);
        Selected ??= servers[0];
        Save();
        ServersChanged?.Invoke();
        StateChanged?.Invoke();
        ShowServersRequested?.Invoke();
        Log.Write(L.F("Добавлено серверов: {0}", servers.Count));
        if (first)
            Hint?.Invoke(L.T("Готово! Нажми большую кнопку, чтобы подключиться"), Tone.Good);
    }

    public event Action? ShowServersRequested;

    private async Task AddSubscriptionUrl(string url)
    {
        var first = Data.Servers.Count == 0;
        Subscriptions.Add(url);
        ShowServersRequested?.Invoke();
        await RefreshSubscription(url);
        if (first && Data.Servers.Count > 0)
            Hint?.Invoke(L.T("Готово! Нажми большую кнопку, чтобы подключиться"), Tone.Good);
    }

    private async Task RefreshProfiles(bool all, bool ping = false)
    {
        if (_refreshing)
            return;

        _refreshing = true;
        if (ping)
        {
            _pingStatuses[""] = new RefreshStatus(RefreshState.Busy, "", DateTime.Now);
            CardsChanged?.Invoke();
        }
        try
        {
            var standalone = ping
                ? Data.Servers.Where(s => s.SubscriptionUrl == null || !Subscriptions.IsKnown(s.SubscriptionUrl)).ToList()
                : new List<ProxyServer>();
            var refresh = _batch.Run(Subscriptions.Profiles, all, ping ? PingSubscription : null);
            await Task.WhenAll(refresh, PingServers(standalone));
            var ok = await refresh;
            if (all && Subscriptions.Profiles.Count > 0)
                ShowResult(ok);
        }
        finally
        {
            _refreshing = false;
            if (ping)
                _pingStatuses[""] = new RefreshStatus(RefreshState.Done, "", DateTime.Now);
            CardsChanged?.Invoke();
        }
    }

    public async Task RefreshCurrentSubscription()
    {
        var url = HeroServer?.SubscriptionUrl;
        if (url != null && Subscriptions.IsKnown(url))
            await RefreshSubscription(url);
        else
            await RefreshProfiles(true);
    }

    public async Task RefreshSubscription(string url)
    {
        if (Subscriptions.StatusOf(url)?.State == RefreshState.Busy)
            return;

        var shown = HeroServer?.SubscriptionUrl == url;
        if (shown)
            SetHeroBusy(true);
        var ok = await _batch.Refresh(url);
        if (shown)
        {
            SetHeroBusy(false);
            ShowResult(ok);
        }
    }

    private void ShowResult(bool ok)
    {
        Hint?.Invoke(ok ? L.T("Подписка обновлена") : L.T("Не удалось обновить подписку"), ok ? Tone.Good : Tone.Bad);
    }

    private void SetHeroBusy(bool busy)
    {
        _heroOperations += busy ? 1 : -1;
        HeroBusy = _heroOperations > 0;
        StateChanged?.Invoke();
    }

    public void DeleteSubscription(string url)
    {
        if (Active?.SubscriptionUrl == url)
            Disconnect();

        Subscriptions.Delete(url);
        AfterServersChanged();
    }

    private void AfterServersChanged()
    {
        if (Selected == null || (AutoServers.IsAuto(Selected) ? Autos.Members(Selected).Count == 0 : !Data.Servers.Contains(Selected)))
            Selected = (AutoServers.IsAuto(Selected) ? null : ServerMatcher.Successor(Selected, Data.Servers)) ?? Data.Servers.FirstOrDefault();

        ServersChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public void Delete(ProxyServer server)
    {
        if (AutoServers.IsAuto(server))
            return;

        if (server == Active)
            Disconnect();

        Data.Servers.Remove(server);
        if (Selected == server)
            Selected = Data.Servers.FirstOrDefault();

        Save();
        ServersChanged?.Invoke();
        StateChanged?.Invoke();
    }

    private readonly Dictionary<string, RefreshStatus> _pingStatuses = new();

    public RefreshStatus? PingStatusOf(string key) => _pingStatuses.TryGetValue(key, out var status) ? status : null;

    public Task PingAll() => PingTracked("", Subscriptions.InListOrder());

    public Task PingSubscription(string url) => PingTracked(url, Subscriptions.Servers(url));

    private async Task PingTracked(string key, List<ProxyServer> servers)
    {
        if (servers.Count == 0 || _pingStatuses.TryGetValue(key, out var current) && current.State == RefreshState.Busy)
            return;

        _pingStatuses[key] = new RefreshStatus(RefreshState.Busy, "", DateTime.Now);
        CardsChanged?.Invoke();
        try
        {
            await PingServers(servers);
        }
        finally
        {
            _pingStatuses[key] = new RefreshStatus(RefreshState.Done, "", DateTime.Now);
            CardsChanged?.Invoke();
        }
    }

    public async Task PingCurrent()
    {
        var server = Selected ?? Active;
        if (server == null)
            return;

        if (AutoServers.IsAuto(server))
        {
            var best = await FindFastest(server);
            CardsChanged?.Invoke();
            StateChanged?.Invoke();
            if (best != null)
                Hint?.Invoke($"{ServerText.CleanName(best)}: {PingText(best)}", PingTone(best.PingMs));
            return;
        }

        await PingServers(new List<ProxyServer> { server });
        if (server != HeroServer)
            Hint?.Invoke($"{ServerText.CleanName(server)}: {PingText(server)}", PingTone(server.PingMs));
    }

    private async Task<ProxyServer?> FindFastest(ProxyServer auto)
    {
        var servers = Autos.Members(auto);
        await PingServers(servers);
        var best = servers.Where(s => s.PingMs >= 0).OrderBy(s => s.PingMs).FirstOrDefault();
        auto.PingMs = best?.PingMs ?? -1;
        return best;
    }

    private Task PingServers(List<ProxyServer> servers)
    {
        var pending = new HashSet<Task>();
        var fresh = new List<ProxyServer>();
        foreach (var server in servers.Distinct())
        {
            if (_pinging.TryGetValue(server, out var task))
                pending.Add(task);
            else
                fresh.Add(server);
        }
        if (fresh.Count > 0)
        {
            var batch = RunPingBatch(fresh);
            foreach (var server in fresh)
                _pinging.Add(server, batch);
            pending.Add(batch);
            CardsChanged?.Invoke();
        }
        return Task.WhenAll(pending);
    }

    private async Task RunPingBatch(List<ProxyServer> servers)
    {
        await Task.Yield();
        var batch = _pinging[servers[0]];
        await _pingSlots.WaitAsync();
        try
        {
            await RunPing(servers, batch);
        }
        finally
        {
            _pingSlots.Release();
            foreach (var server in servers)
                if (_pinging.GetValueOrDefault(server) == batch)
                    _pinging.Remove(server);
            CardsChanged?.Invoke();
            StateChanged?.Invoke();
        }
    }

    private async Task RunPing(List<ProxyServer> servers, Task batch)
    {
        await _coreCheck.WaitAsync();
        try
        {
            if (!await CheckPingCores(servers))
                return;
        }
        finally
        {
            _coreCheck.Release();
        }

        var hero = HeroServer;
        var shown = hero != null && (servers.Contains(hero)
            || (AutoServers.IsAuto(hero) && Autos.Members(hero).Any(servers.Contains)));
        if (shown)
            SetHeroBusy(true);
        try
        {
            await _pinger.Ping(servers, server =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (_pinging.GetValueOrDefault(server) == batch)
                        _pinging.Remove(server);
                    CardsChanged?.Invoke();
                }));
        }
        finally
        {
            if (shown)
                SetHeroBusy(false);
        }
    }

    private async Task<bool> CheckPingCores(List<ProxyServer> servers)
    {
        var missing = await Task.Run(() => CoreLocator.Missing(false, servers));
        if (missing.Count > 0)
        {
            if (Dialogs == null || !await Dialogs.AskCoreDownload(missing))
            {
                foreach (var server in servers)
                {
                    server.PingMs = -1;
                    server.PingError = "Не найдены файлы VPN";
                }
                CardsChanged?.Invoke();
                Hint?.Invoke(L.T("Для проверки пинга нужны файлы VPN"), Tone.Mid);
                return false;
            }
        }

        return true;
    }

    public static string PingText(ProxyServer server) => server.PingMs switch
    {
        null => "",
        < 0 => L.T(server.PingError.Length > 0 ? server.PingError : "Сервер не ответил"),
        var ms => L.F("Пинг {0} мс", ms)
    };

    public static Tone PingTone(int? ms) => ms switch
    {
        null => Tone.Muted,
        < 0 => Tone.Bad,
        < 150 => Tone.Good,
        < 400 => Tone.Mid,
        _ => Tone.Bad
    };

    public (string Host, int Port)? LossTarget() => Active is { Protocol: not "provider-auto" } s ? (s.Address, s.Port) : null;

    public void RestartSpeedAveraging() => _tracker.RestartAveraging();

    private void OnTraffic(TrafficCounters counters)
    {
        var delta = _tracker.Process(counters);
        History.Add(delta);
        var down = delta.ProxyDown + delta.DirectDown;
        var up = delta.ProxyUp + delta.DirectUp;
        Traffic?.Invoke(down, up, true);
        Overlay.SetSpeed(down, up);
        if (_tracker.TryGetAverage(out var averageDown, out var averageUp))
            Speed?.Invoke(ServerText.Bytes(averageDown) + L.T("/с"), ServerText.Bytes(averageUp) + L.T("/с"));
    }

    private DateTime _recoverSince = DateTime.MinValue;
    private int _recoverCount;

    private void OnCoreExited()
    {
        if (_exiting || Busy || Active == null)
            return;

        if (Data.Tun && Connection.CanRecover)
        {
            _ = RecoverOrDisconnect();
            return;
        }

        CoreLost();
    }

    private async Task RecoverOrDisconnect()
    {
        var server = Active;
        var now = DateTime.UtcNow;
        if (now - _recoverSince > TimeSpan.FromMinutes(2))
        {
            _recoverSince = now;
            _recoverCount = 0;
        }

        if (server != null && ++_recoverCount <= 3)
        {
            Log.Write(L.T("Xray остановлен извне, перезапускаю"));
            if (await Connection.RecoverAsync(server, Data.Routing, PingTarget.Url) == ConnectResult.Ok)
                return;
        }

        if (Active == server)
            CoreLost();
    }

    private void CoreLost()
    {
        Log.Write(L.T("Ядро VPN завершилось. Причина обычно видна в строках выше"));
        Log.Write(Connection.DescribeExit());
        var blocked = KillSwitch.IsEngaged;
        Disconnect(keepKillSwitch: blocked);
        ShowLogRequested?.Invoke();
        if (!blocked)
            return;

        Hint?.Invoke(L.T("VPN упал — интернет заблокирован. Нажми кнопку, чтобы переподключиться"), Tone.Bad);
        Failed?.Invoke();
        Dialogs?.Balloon(L.T("VPN отключился, kill switch заблокировал интернет. Переподключитесь или выключите kill switch в настройках."));
    }

    public async Task EngageKillSwitch()
    {
        if (!Data.KillSwitch || !Data.Tun)
            return;

        if (!await Task.Run(KillSwitch.Engage))
            Hint?.Invoke(L.T("Kill switch не включился, подробности в журнале"), Tone.Mid);
    }

    public Task ReleaseKillSwitch() =>
        KillSwitch.IsEngaged || KillSwitch.WasLeftOn() ? Task.Run(KillSwitch.Release) : Task.CompletedTask;

    public void SetAutoSwitch(bool on)
    {
        Data.AutoSwitch = on;
        Save();
        if (!on)
            _watchdog.Stop();
        else if (Active != null && !Busy && ServerWatchdog.CanWatch(Active))
            _watchdog.Start(Active);
    }

    private bool _repairing;

    public async Task Repair()
    {
        if (_repairing || Busy)
            return;

        _repairing = true;
        Busy = true;
        StateChanged?.Invoke();
        try
        {
            Disconnect();
            await Connection.StopAsync();
            await Task.Run(() =>
            {
                ConnectionService.CleanUpAfterCrash();
                if (ServiceClient.Default.IsAvailable)
                    ServiceClient.Default.Send(new ServiceRequest { Command = ServiceCommand.TunStop });
                ServiceClient.Default.Forget();
            });
            Log.Write(L.T("Починка: ядра остановлены, системный прокси и блокировка сняты"));

            if (!KillSwitch.IsEngaged && KillSwitch.WasLeftOn() && !KillSwitch.CanRelease)
            {
                if (Dialogs != null && await Dialogs.AskYesNo(L.T("Kill switch остался включённым, поэтому интернет может не работать. Перезапустить Tunnelka от имени администратора, чтобы снять блокировку?")))
                {
                    RestartAsAdministrator("--elevated");
                    return;
                }
            }
            else
            {
                Hint?.Invoke(L.T("Готово. Подключитесь заново"), Tone.Good);
            }
        }
        finally
        {
            Busy = false;
            _repairing = false;
            StateChanged?.Invoke();
        }
    }

    public void Shutdown()
    {
        if (Active != null)
        {
            Data.ResumeAfterRestart = false;
            Save();
        }

        _exiting = true;
        Disconnect(wait: true);
    }

    public void RequestExit()
    {
        _exiting = true;
        ExitRequested?.Invoke();
    }

    public void Dispose()
    {
        _clock.Stop();
        _refreshTimer.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _poller.Dispose();
        _watchdog.Dispose();
        Overlay.Dispose();
        Connection.Dispose();
    }
}
