using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tunnelka.Models;
using Tunnelka.Services;
using Tunnelka.UI;

namespace Tunnelka.Desktop;

public sealed class XrayJsonDialog : DialogBase
{
    private readonly string _json;
    private readonly Button _copy;

    private XrayJsonDialog(ProxyServer server, string json) : base("Xray JSON", 760)
    {
        _json = json;
        Height = 560 * DialogScale.Factor;
        MinWidth = 540;
        MinHeight = 380;
        SizeToContent = SizeToContent.Manual;
        CanResize = true;
        this.Paint(BackgroundProperty, "HeroBrush");

        var title = new TextBlock
        {
            Text = ServerText.CleanName(server),
            FontSize = 19,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var description = Body(L.T("Конфигурация выбранной локации для Xray. Содержит ключ подключения."));
        description.Margin = new Thickness(0, 5, 0, 0);
        var heading = new StackPanel { Children = { title, description } };

        var code = new TextBox
        {
            Text = json,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Margin = new Thickness(0, 18, 0, 0)
        };

        _copy = Primary(L.T("Копировать"), 130);
        _copy.Click += async (_, _) => await Copy();
        var close = Secondary(L.T("Закрыть"));
        close.Click += (_, _) => Close();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { _copy, close }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(22) };
        Grid.SetRow(code, 1);
        Grid.SetRow(buttons, 2);
        root.Children.Add(heading);
        root.Children.Add(code);
        root.Children.Add(buttons);
        Content = root;
    }

    public static Task Show(Window? owner, ProxyServer server, string json) =>
        new XrayJsonDialog(server, json).Present(owner);

    private async Task Copy()
    {
        if (Clipboard == null)
            return;

        try
        {
            await Clipboard.SetTextAsync(_json);
            _copy.Content = L.T("Скопировано");
        }
        catch (Exception)
        {
            _copy.Content = L.T("Не удалось скопировать");
        }
    }
}
