using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tunnelka.Models;
using Tunnelka.UI;

namespace Tunnelka.Desktop;

public sealed class RuleCard : Border
{
    private const double SlotSize = 28;

    public event EventHandler? DeleteClicked;
    public event EventHandler? RouteChanged;

    public RuleCard(RoutingRule rule, bool dimmed, IReadOnlyList<ProxyServer> servers, IReadOnlyList<SubscriptionInfo> profiles)
    {
        Rule = rule;
        Classes.Add("card");
        Padding = new Thickness(16, 10);
        Margin = new Thickness(0);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        var icon = BuildIcon(rule, dimmed);
        var name = BuildName(rule, dimmed);
        var route = BuildRoute(rule, servers, profiles);
        var remove = BuildRemove();
        Grid.SetColumn(name, 1);
        Grid.SetColumn(route, 2);
        Grid.SetColumn(remove, 3);
        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(route);
        grid.Children.Add(remove);
        Child = grid;
    }

    public RoutingRule Rule { get; }

    private Control BuildRoute(RoutingRule rule, IReadOnlyList<ProxyServer> servers, IReadOnlyList<SubscriptionInfo> profiles)
    {
        var selected = servers.FirstOrDefault(s => s.Link == rule.ServerLink);
        var label = rule.ServerLink != null
            ? selected == null ? L.T("Локация недоступна") : ServerText.CleanName(selected)
            : rule.Action switch
            {
                RoutingRule.Proxy => L.T("Текущая локация"),
                RoutingRule.Direct => L.T("Напрямую"),
                _ => L.T("Общее правило")
            };
        var button = SettingsParts.Outline(label + " ▾");
        button.MinWidth = 140;
        button.MaxWidth = 195;
        button.Content = new TextBlock { Text = label + " ▾", TextTrimming = TextTrimming.CharacterEllipsis };
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.Margin = new Thickness(8, 0);

        var menu = new ContextMenu();
        var pingLabels = new List<(ProxyServer Server, TextBlock Label, MenuItem Item)>();
        AddChoice(menu, L.T("Общее правило"), rule, null, null);
        AddChoice(menu, L.T("Текущая локация"), rule, RoutingRule.Proxy, null);
        AddChoice(menu, L.T("Напрямую"), rule, RoutingRule.Direct, null);

        var grouped = servers.Where(s => s.Protocol != "auto" && !string.IsNullOrEmpty(s.Link))
            .GroupBy(s => s.SubscriptionUrl ?? "", StringComparer.Ordinal);
        foreach (var group in grouped)
        {
            var title = group.Key.Length == 0 ? L.T("Свои локации")
                : profiles.FirstOrDefault(p => p.Url == group.Key)?.Title ?? L.T("Провайдер");
            var provider = new MenuItem { Header = title };
            foreach (var server in group.DistinctBy(s => s.Link))
            {
                var name = new TextBlock { Text = ServerText.CleanName(server), MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis };
                var ping = new TextBlock { Text = PingText(server.PingMs), Margin = new Thickness(18, 0, 0, 0) };
                SettingsTheme.Paint(ping, TextBlock.ForegroundProperty, "TextMutedBrush");
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinWidth = 230 };
                Grid.SetColumn(ping, 1);
                header.Children.Add(name);
                header.Children.Add(ping);
                var location = new MenuItem { Header = header };
                ToolTip.SetTip(location, PingTip(server));
                var link = server.Link;
                location.Click += (_, _) => SetRoute(rule, null, link);
                provider.Items.Add(location);
                pingLabels.Add((server, ping, location));
            }
            menu.Items.Add(provider);
        }

        button.ContextMenu = menu;
        button.Click += (_, _) =>
        {
            foreach (var (server, ping, item) in pingLabels)
            {
                ping.Text = PingText(server.PingMs);
                ToolTip.SetTip(item, PingTip(server));
            }
            menu.Open(button);
        };
        return button;
    }

    private static string PingText(int? pingMs) => pingMs switch
    {
        null => "",
        < 0 => "n/a",
        var ms => $"{ms} ms"
    };

    private static string? PingTip(ProxyServer server) => server.PingMs switch
    {
        < 0 when server.PingError.Length > 0 => L.T(server.PingError),
        >= 0 when server.PingSource.Length > 0 => L.F("Проверено через {0}", server.PingSource),
        _ => null
    };

    private void AddChoice(ContextMenu menu, string title, RoutingRule rule, string? action, string? link)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => SetRoute(rule, action, link);
        menu.Items.Add(item);
    }

    private void SetRoute(RoutingRule rule, string? action, string? link)
    {
        rule.Action = action;
        rule.ServerLink = link;
        RouteChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Control BuildIcon(RoutingRule rule, bool dimmed)
    {
        Control content;
        var bitmap = ExeIcons.Load(rule.IconPath);
        if (bitmap != null)
        {
            content = new Image { Source = bitmap, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        else
        {
            content = new GlyphPath(rule.IsProcess ? Glyphs.Process : Glyphs.Site, dimmed ? "TextMutedBrush" : "AccentStrongBrush");
        }

        return new Grid
        {
            Width = SlotSize,
            Height = SlotSize,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { content }
        };
    }

    private static TextBlock BuildName(RoutingRule rule, bool dimmed)
    {
        var name = new TextBlock
        {
            Text = rule.DisplayName,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        SettingsTheme.Paint(name, TextBlock.ForegroundProperty, dimmed ? "TextMutedBrush" : "TextBrush");
        return name;
    }

    private Control BuildRemove()
    {
        var cross = new GlyphPath(Glyphs.Cross, "TextMutedBrush");
        var remove = new Border
        {
            Width = SlotSize,
            Height = SlotSize,
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Child = cross
        };
        remove.PointerEntered += (_, _) => cross.Tint("PingBadBrush");
        remove.PointerExited += (_, _) => cross.Tint("TextMutedBrush");
        remove.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
                DeleteClicked?.Invoke(this, EventArgs.Empty);
        };
        return remove;
    }
}
