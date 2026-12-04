using System.Text.Json;
using Avalonia.Threading;
using Tunnelka.Services;

namespace Tunnelka.Desktop;

public sealed class TrafficPoller : IDisposable
{
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(2)
    };

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy;

    public event Action<TrafficCounters>? Updated;

    public TrafficPoller()
    {
        _timer.Tick += async (_, _) => await Poll();
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    private async Task Poll()
    {
        if (_busy)
            return;

        _busy = true;
        try
        {
            var json = await Http.GetStringAsync($"http://127.0.0.1:{XrayConfigBuilder.MetricsPort}/debug/vars");
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("stats", out var stats))
                return;

            Updated?.Invoke(TrafficMetrics.Read(stats));
        }
        catch (Exception)
        {
        }
        finally
        {
            _busy = false;
        }
    }

    public void Dispose() => _timer.Stop();
}
