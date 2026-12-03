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
            if (result.Failure != PingFailure.None)
            {
                var name = server.Name.Replace('\r', ' ').Replace('\n', ' ');
                var detail = result.Detail.Length > 0 ? $", {result.Detail}" : "";
                _log.Write($"Пинг {name}: {result.Message} ({result.Failure}{detail})");
            }
            done(server);
        }

        var results = await RealPinger.PingAsync(servers, PingTarget.Url, Report);
        foreach (var pair in results)
            Report(pair.Key, pair.Value);
    }
}
