using Tunnelka.Models;
using Tunnelka.Parsing;

namespace Tunnelka.Services;

public sealed class AutoServers
{
    private const string LinkPrefix = "auto:";
    private const string LinkValue = "auto";

    private readonly IReadOnlyList<ProxyServer> _servers;
    private readonly ProxyServer _auto = new() { Protocol = "auto", Name = "⚡ " + L.T("Авто") };
    private readonly Dictionary<string, ProxyServer> _subscriptions = new(StringComparer.Ordinal);

    public AutoServers(IReadOnlyList<ProxyServer> servers)
    {
        _servers = servers;
    }

    public static bool IsAuto(ProxyServer? server) => server?.Protocol == "auto";

    public static bool ShouldShowFor(IReadOnlyCollection<ProxyServer> servers) =>
        servers.Count > 1 && !servers.Any(server => ProviderOutboundFeed.IsAutoName(server.Name));

    public static string Link(ProxyServer auto) => auto.SubscriptionUrl is { } url ? LinkPrefix + url : LinkValue;

    public ProxyServer For(string? subscriptionUrl = null)
    {
        if (subscriptionUrl == null)
        {
            _auto.Name = "⚡ " + L.T("Авто");
            return _auto;
        }

        if (!_subscriptions.TryGetValue(subscriptionUrl, out var auto))
        {
            auto = new ProxyServer { Protocol = "auto", SubscriptionUrl = subscriptionUrl };
            _subscriptions[subscriptionUrl] = auto;
        }
        auto.Name = "⚡ " + L.T("Авто");
        return auto;
    }

    public List<ProxyServer> Members(ProxyServer? auto = null) => _servers
        .Where(server => server.Protocol != "provider-auto"
            && (auto?.SubscriptionUrl == null || server.SubscriptionUrl == auto.SubscriptionUrl))
        .ToList();

    public ProxyServer? Restore(string link)
    {
        if (link == LinkValue)
            return Members().Count > 0 ? For() : null;
        if (!link.StartsWith(LinkPrefix, StringComparison.Ordinal))
            return null;

        var auto = For(link[LinkPrefix.Length..]);
        return Members(auto).Count > 0 ? auto : null;
    }
}
