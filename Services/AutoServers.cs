using Tunnelka.Models;

namespace Tunnelka.Services;

public sealed class AutoServers
{
    private const string LinkPrefix = "auto:";
    private const string LinkValue = "auto";

    private readonly IReadOnlyList<ProxyServer> _servers;
    private readonly ProxyServer _auto = new() { Protocol = "auto", Name = "⚡ " + L.T("Авто") };

    public AutoServers(IReadOnlyList<ProxyServer> servers)
    {
        _servers = servers;
    }

    public static bool IsAuto(ProxyServer? server) => server?.Protocol == "auto";

    public static string Link() => LinkValue;

    public ProxyServer For()
    {
        _auto.Name = "⚡ " + L.T("Авто");
        return _auto;
    }

    public List<ProxyServer> Members() => _servers.Where(server => server.Protocol != "provider-auto").ToList();

    public ProxyServer? Restore(string link)
    {
        if (link != LinkValue && !link.StartsWith(LinkPrefix, StringComparison.Ordinal))
            return null;

        return _servers.Count > 0 ? For() : null;
    }
}
