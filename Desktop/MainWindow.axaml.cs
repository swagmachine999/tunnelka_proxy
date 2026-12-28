using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Tunnelka.Desktop.Controls;
using Tunnelka.Services;
using Tunnelka.Storage;

namespace Tunnelka.Desktop;

public partial class MainWindow : Window
{
    private enum Page
    {
        Servers,
        Stats,
        About,
        Settings
    }

    private readonly Session _session;
    private readonly Dictionary<Page, Control> _pages = new();
    private readonly Dictionary<Page, Button> _buttons = new();
    private readonly HeroPanel _hero;
    private readonly ServersPage _servers;
    private readonly StatsPage _stats;
    private readonly AboutPage _about;
    private readonly SettingsHost _settings;
    private readonly TrayService _tray;
    private readonly UpdateWatcher _updates;
    private readonly WindowScaler _scaler;
    private readonly DispatcherTimer _restoreTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private UpdateInfo? _availableUpdate;
    private bool _exiting;

    public MainWindow() : this(new Session())
    {
    }

    public MainWindow(Session session)
    {
        _session = session;
        AvaloniaXamlLoader.Load(this);
        var holidayDecor = Part<NewYearDecor>("HolidayDecor");
        var lightsButton = Part<Button>("LightsButton");
        ToolTip.SetTip(lightsButton, "Потянуть шнурок — выключить гирлянду");
        lightsButton.Click += (_, _) =>
        {
            holidayDecor.ToggleLights();
            lightsButton.Content = holidayDecor.LightsOn ? "✦" : "○";
            lightsButton.Margin = new Thickness(0, holidayDecor.LightsOn ? 92 : 110, 4, 0);
            lightsButton.Background = new SolidColorBrush(Color.Parse(
                holidayDecor.LightsOn ? "#F9D783" : "#726A80"));
            lightsButton.Foreground = new SolidColorBrush(Color.Parse(
                holidayDecor.LightsOn ? "#2B2340" : "#F4EEFF"));
            ToolTip.SetTip(lightsButton, holidayDecor.LightsOn
                ? "Потянуть шнурок — выключить гирлянду"
                : "Потянуть шнурок — включить гирлянду");
        };
        _restoreTimer.Tick += (_, _) => RestoreIfRequested();
        Activated += (_, _) => TryOfferUpdate();

        _hero = new HeroPanel(session);
        _servers = new ServersPage(session);
        _stats = new StatsPage(session);
        _about = new AboutPage(session);
        _settings = new SettingsHost(session);
        _tray = new TrayService(this, session);
        _scaler = new WindowScaler(this, Part<LayoutTransformControl>("Scaler"), session);

        Part<Button>("AddButton").Content = NavIcon(NavIcons.Add);
        Part<Button>("ServersButton").Content = NavIcon(NavIcons.Servers);
        Part<Button>("StatsButton").Content = NavIcon(NavIcons.Stats);
        Part<Button>("AboutButton").Content = NavIcon(NavIcons.About);
        Part<Button>("SettingsButton").Content = NavIcon(NavIcons.Settings);
        Part<Panel>("HeroHost").Children.Add(_hero);
        var host = Part<Panel>("PagesHost");
        _pages[Page.Servers] = _servers;
        _pages[Page.Stats] = _stats;
        _pages[Page.About] = _about;
        _pages[Page.Settings] = _settings;
        foreach (var page in _pages.Values)
        {
            page.IsVisible = false;
            host.Children.Add(page);
        }

        _buttons[Page.Servers] = Part<Button>("ServersButton");
        _buttons[Page.Stats] = Part<Button>("StatsButton");
        _buttons[Page.About] = Part<Button>("AboutButton");
        _buttons[Page.Settings] = Part<Button>("SettingsButton");
        foreach (var pair in _buttons)
        {
            var page = pair.Key;
            pair.Value.Click += (_, _) =>
            {
                if (page == Page.Settings)
                    _settings.ShowRoot();
                ShowPage(page);
            };
        }

        Part<Button>("AddButton").Click += async (_, _) => await AskKey();
        _servers.ManualRequested += async () => await AskKey();

        session.Dialogs = new Dialogs(this, _tray);
        session.Overlay.Attach(session);
        session.Overlay.ApplyHotkey();
        _updates = new UpdateWatcher(() => session.ProxyPort, ShowAvailableUpdate);

        session.ThemeChanged += ApplyTheme;
        session.ScaleChanged += () => _scaler.Apply(false);
        session.LanguageChanged += Localize;
        session.AddRequested += async () => await AskKey();
        session.ShowServersRequested += () => ShowPage(Page.Servers);
        session.ShowLogRequested += () =>
        {
            _settings.ShowLog();
            ShowPage(Page.Settings);
        };
        session.ExitRequested += () => Dispatcher.UIThread.Post(Quit);
        session.UpdateCheck += _updates.Start;

        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        KeyDown += OnKeyDown;

        ApplyTheme();
        _scaler.Apply(true);
        Localize();
        ShowPage(Page.Servers);

        Opened += OnFirstOpened;
        Closing += OnClosing;
    }

    private async void OnFirstOpened(object? sender, EventArgs e)
    {
        Opened -= OnFirstOpened;
        _restoreTimer.Start();
        _scaler.Apply(false);
        if (Program.Minimized)
            Hide();
        await _session.StartUp(Program.Connect);
    }

    public Session Session => _session;

    private T Part<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private void ShowPage(Page page)
    {
        if (page == Page.About)
            _about.RefreshHwid();

        foreach (var pair in _pages)
            pair.Value.IsVisible = pair.Key == page;

        foreach (var pair in _buttons)
            pair.Value.Classes.Set("active", pair.Key == page);
    }

    private static Avalonia.Controls.Shapes.Path NavIcon(string data) =>
        new() { Data = Avalonia.Media.Geometry.Parse(data), Width = 24, Height = 24, Stretch = Avalonia.Media.Stretch.None };

    private async Task AskKey()
    {
        var text = await AddKeyDialog.Ask(this);
        if (!string.IsNullOrWhiteSpace(text))
            _session.AddInput(text);
    }

    private void ApplyTheme() =>
        Application.Current!.RequestedThemeVariant = _session.Data.DarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;

    private void Localize()
    {
        ToolTip.SetTip(Part<Button>("AddButton"), L.T("Добавить ключ"));
        ToolTip.SetTip(Part<Button>("ServersButton"), L.T("Серверы"));
        ToolTip.SetTip(Part<Button>("StatsButton"), L.T("Статистика"));
        ToolTip.SetTip(Part<Button>("AboutButton"), L.T("О приложении"));
        ToolTip.SetTip(Part<Button>("SettingsButton"), L.T("Настройки"));
        _hero.Localize();
        _servers.Localize();
        _stats.Localize();
        _about.Localize();
        _settings.Localize();
        _tray.Localize();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _session.Shutdown();
        _updates.Dispose();
        _restoreTimer.Stop();
        _tray.Dispose();
        _session.Dispose();
    }

    private void ShowAvailableUpdate(UpdateInfo update)
    {
        _availableUpdate = update;
        TryOfferUpdate();
    }

    private void TryOfferUpdate()
    {
        if (_availableUpdate is not { } update || !IsVisible || !IsActive
            || WindowState == WindowState.Minimized || Win32.FullscreenAppActive())
            return;

        _availableUpdate = null;
        _about.OfferUpdate(update);
    }

    private void RestoreIfRequested()
    {
        if (!Program.RestorePending || Win32.FullscreenAppActive())
            return;

        Program.ClearRestoreRequest();
        _tray.Restore();
    }

    private void Quit()
    {
        _exiting = true;
        Close();
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & KeyModifiers.Control) == 0)
            return;

        _session.StepScale(e.Delta.Y > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.KeyModifiers & KeyModifiers.Control) == 0)
            return;

        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                _session.StepScale(1);
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract:
                _session.StepScale(-1);
                e.Handled = true;
                break;
            case Key.D0 or Key.NumPad0:
                _session.SetScale(UiScaleMigration.DefaultPercent);
                e.Handled = true;
                break;
        }
    }
}
