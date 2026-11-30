using Tunnelka.Models;

namespace Tunnelka.Desktop;

public sealed class RoutingModeGroup : SettingsGroup
{
    private readonly Dictionary<RoutingMode, SettingsRadioCard> _cards = new();

    public RoutingModeGroup() : base(L.T("Режим списка"))
    {
        AddCard(RoutingMode.AllVpn, L.T("Всё через VPN"), L.T("По умолчанию всё через VPN; отдельные назначения в списке действуют"));
        AddCard(RoutingMode.DirectForListed, L.T("Без VPN для выбранных"), L.T("По умолчанию список идёт напрямую, остальное через VPN"));
        AddCard(RoutingMode.VpnForListed, L.T("VPN только для выбранных"), L.T("По умолчанию через VPN идёт только список"));
    }

    public event Action<RoutingMode>? ModeSelected;

    public void Show(RoutingMode mode, bool hasRules)
    {
        foreach (var pair in _cards)
        {
            pair.Value.Checked = pair.Key == mode;
            pair.Value.LockedHint = !hasRules && pair.Key != RoutingMode.AllVpn ? L.T("Сначала добавь программу или сайт") : null;
        }
    }

    private void AddCard(RoutingMode mode, string title, string subtitle)
    {
        var card = new SettingsRadioCard(title, subtitle);
        card.Selected += (_, _) => ModeSelected?.Invoke(mode);
        _cards[mode] = card;
        Add(card);
    }
}
