using Avalonia.Threading;
using Tunnelka.Services;

namespace Tunnelka.Desktop;

public sealed class UpdateWatcher : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Repeat = TimeSpan.FromHours(6);

    private static readonly TimeSpan Retry = TimeSpan.FromHours(6);

    private static Version? _offered;

    private readonly Func<int?> _proxyPort;
    private readonly Action<UpdateInfo> _offer;
    private readonly DispatcherTimer _timer = new() { Interval = FirstCheck };
    private readonly DispatcherTimer _offerTimer = new();
    private UpdateInfo? _pending;
    private bool _disposed;
    public UpdateWatcher(Func<int?> proxyPort, Action<UpdateInfo> offer)
    {
        _proxyPort = proxyPort;
        _offer = offer;
        _timer.Tick += async (_, _) => await Check();
        _offerTimer.Tick += (_, _) => OfferPending();
    }

    public void Start()
    {
        if (!_disposed)
            _timer.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _offerTimer.Stop();
    }

    private async Task Check()
    {
        _timer.Stop();
        _timer.Interval = Repeat;
        try
        {
            var update = await UpdateService.CheckAsync(_proxyPort());
            if (update == null || update.Version == _offered)
                return;

            if (update.DownloadUrl.Length == 0)
            {
                _timer.Interval = Retry;
                return;
            }

            var remaining = UpdateService.DelayUntilOffer(update.PublishedAt, DateTimeOffset.UtcNow);
            if (remaining > TimeSpan.Zero)
            {
                _pending = update;
                _offerTimer.Interval = remaining;
                _offerTimer.Start();
                return;
            }

            _offerTimer.Stop();
            _pending = null;
            _offered = update.Version;
            _offer(update);
        }
        catch (Exception)
        {
            _timer.Interval = Retry;
        }
        finally
        {
            if (!_disposed)
                _timer.Start();
        }
    }

    private void OfferPending()
    {
        _offerTimer.Stop();
        if (_disposed || _pending is not { } update || update.Version == _offered)
            return;

        _pending = null;
        _offered = update.Version;
        _offer(update);
    }
}
