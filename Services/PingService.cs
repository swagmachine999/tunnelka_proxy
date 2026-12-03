using Tunnelka.Models;

namespace Tunnelka.Services;

public sealed class PingService
{
    private readonly AppLog _log;

    public PingService(AppLog log) => _log = log;

    public async Task Ping(IReadOnlyList<ProxyServer> servers, Action<ProxyServer> done)
    {
        if (servers.Count == 0)
            return;

        var reported = new HashSet<ProxyServer>();
        void Report(ProxyServer server, PingResult result)
        {
            lock (reported)
            {
                if (!reported.Add(server))
                    return;
            }

            server.PingMs = result.DelayMs;
            server.PingError = result.Message;
            server.PingSource = result.Source;
            var name = server.Name.Replace('\r', ' ').Replace('\n', ' ');
            if (result.Failure != PingFailure.None)
            {
                var detail = result.Detail.Length > 0 ? $", {result.Detail}" : "";
                _log.Write($"Пинг {name}: {result.Message} ({result.Failure}{detail})");
            }
            else if (result.Source.Length > 0 && result.Source != new Uri(PingTarget.Url).Host)
                _log.Write($"Пинг {name}: резервный адрес {result.Source}");
            done(server);
        }

        var results = await RealPinger.PingAsync(servers, PingTarget.Urls, Report);
        foreach (var pair in results)
            Report(pair.Key, pair.Value);
    }
}
