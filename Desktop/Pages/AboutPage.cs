using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tunnelka.Services;
using Tunnelka.UI;

namespace Tunnelka.Desktop;

public sealed class AboutPage : UserControl
{
    private readonly Session _session;
    private readonly AboutUpdateFlow _updates;
    private Button _check = null!;
    private TextBlock _status = null!;
    private SettingsGroup _deviceId = null!;
    private bool _working;

    public AboutPage(Session session)
    {
        _session = session;
        _updates = new AboutUpdateFlow(session, () => TopLevel.GetTopLevel(this) as Window);
        Build();
    }

    public void Localize() => Build();

    public void RefreshHwid() => _deviceId.Opacity = _session.Data.SendHwid ? 1 : 0.5;

    public void OfferUpdate(UpdateInfo update) => _updates.Offer(update);

    private void Build()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        panel.Children.Add(Ui.Title(L.T("О приложении")));
        panel.Children.Add(BuildCard());
        panel.Children.Add(BuildHwidCard());

        _check = SettingsParts.Pill(L.T("Проверить"), true);
        _check.IsEnabled = !_working;
        _check.Click += async (_, _) => await CheckForUpdate();
        panel.Children.Add(Ui.Row(L.T("Обновления"), L.T("Нажмите, чтобы проверить новую версию"), _check, out _, out _status));

        panel.Children.Add(Ui.ClickRow(L.T("Все версии"), L.T("Страница загрузок на GitHub"), () => UpdateService.OpenPage(UpdateService.ReleasesPage), out _, out _));

        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroll = new ScrollViewer { Content = panel };
        var support = BuildSupport();
        Grid.SetRow(support, 1);
        layout.Children.Add(scroll);
        layout.Children.Add(support);
        Content = layout;
    }

    private SettingsGroup BuildHwidCard()
    {
        var idText = new TextBlock
        {
            Text = DeviceInfo.Hwid,
            FontFamily = new FontFamily("Consolas"),
            TextWrapping = TextWrapping.Wrap
        };
        SettingsTheme.Paint(idText, TextBlock.ForegroundProperty, "TextMutedBrush");

        var card = new SettingsGroup(L.T("Идентификатор Tunnelka"))
        {
            Cursor = new Cursor(StandardCursorType.Hand),
            Margin = new Thickness(0, 12, 0, 12)
        };
        ToolTip.SetTip(card, L.T("Нажми, чтобы скопировать HWID"));
        card.Add(idText);
        card.PointerReleased += async (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
                return;
            try
            {
                await clipboard.SetTextAsync(DeviceInfo.Hwid);
                Toast.Popup(L.T("HWID скопирован"));
            }
            catch (Exception)
            {
                Toast.Popup(L.T("Не удалось скопировать HWID"));
            }
        };
        _deviceId = card;
        RefreshHwid();
        return card;
    }

    private static Control BuildSupport()
    {
        var caption = new TextBlock
        {
            Text = L.T("Поддержка приложения"),
            Classes = { "muted" },
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(4, 8, 0, 8)
        };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        panel.Children.Add(caption);
        panel.Children.Add(Ui.ClickRow(L.T("Написать в Telegram"), SupportLinks.TelegramName + L.T(" · быстрый вопрос или совет"), () => UpdateService.OpenPage(SupportLinks.Telegram), out _, out _));
        panel.Children.Add(Ui.ClickRow(L.T("Сообщить об ошибке"), L.T("Создать обращение на GitHub: укажите версию и опишите, что произошло"), () => UpdateService.OpenPage(SupportLinks.Issues), out _, out _));
        return panel;
    }

    private static Border BuildCard()
    {
        var name = new TextBlock { Text = "Tunnelka", FontSize = 25, FontWeight = FontWeight.Bold };
        var version = new TextBlock
        {
            Text = L.F("Версия {0}", UpdateService.Current.ToString(3)),
            FontWeight = FontWeight.SemiBold
        };
        SettingsTheme.Paint(version, TextBlock.ForegroundProperty, "AccentStrongBrush");
        var cores = new TextBlock
        {
            Text = $"Xray {CoreManifest.XrayDisplayVersion} · sing-box {CoreManifest.SingBoxDisplayVersion}",
            Classes = { "muted" },
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var texts = new StackPanel
        {
            Margin = new Thickness(18, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { name, version, cores }
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(new BrandTile(64));
        grid.Children.Add(texts);

        var card = Ui.Card(grid);
        card.Padding = new Thickness(20);
        card.CornerRadius = new CornerRadius(16);
        return card;
    }

    private async Task CheckForUpdate()
    {
        if (_working)
            return;

        _working = true;
        var check = _check;
        var status = _status;
        check.IsEnabled = false;
        status.Text = L.T("Проверяю…");
        try
        {
            status.Text = await _updates.CheckAsync();
        }
        finally
        {
            _working = false;
            check.IsEnabled = true;
        }
    }
}
