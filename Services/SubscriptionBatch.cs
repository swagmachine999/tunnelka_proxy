using Tunnelka.Models;

namespace Tunnelka.Services;

internal sealed class SubscriptionBatch
{
    private readonly SemaphoreSlim _slots = new(3, 3);
    private readonly Dictionary<string, Task<bool>> _pending = new();
    private readonly Func<string, Task<bool>> _refresh;

    public SubscriptionBatch(Func<string, Task<bool>> refresh) => _refresh = refresh;

    public async Task<bool> Refresh(string url)
    {
        Task<bool> task;
        lock (_pending)
        {
            if (!_pending.TryGetValue(url, out task!))
                _pending.Add(url, task = Load(url));
        }
        try
        {
            return await task;
        }
        finally
        {
            lock (_pending)
                if (_pending.GetValueOrDefault(url) == task)
                    _pending.Remove(url);
        }
    }

    private async Task<bool> Load(string url)
    {
        await Task.Yield();
        await _slots.WaitAsync();
        try
        {
            return await _refresh(url);
        }
        finally
        {
            _slots.Release();
        }
    }

    public async Task<bool> Run(IReadOnlyList<SubscriptionInfo> profiles, bool refreshAll, Func<string, Task>? ping = null)
    {
        var now = DateTime.Now;
        var results = await Task.WhenAll(profiles.DistinctBy(p => p.Url).ToArray().Select(async profile =>
        {
            var due = now - profile.UpdatedAt >= TimeSpan.FromHours(profile.UpdateIntervalHours);
            var ok = !(refreshAll || due) || await Refresh(profile.Url);
            if (ping != null)
                await ping(profile.Url);
            return ok;
        }));
        return results.All(ok => ok);
    }
}
