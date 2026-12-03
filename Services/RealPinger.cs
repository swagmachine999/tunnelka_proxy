using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tunnelka.Models;

namespace Tunnelka.Services;

public static class RealPinger
{
    private const int Parallel = 4;
    private const int TimeoutMs = 10000;

    public static async Task<Dictionary<ProxyServer, PingResult>> PingAsync(IReadOnlyList<ProxyServer> servers, IReadOnlyList<string> urls,
        Action<ProxyServer, PingResult>? progress = null)
    {
        var results = await TryBatch(servers, urls, progress);
        if (servers.Count == 1)
            return results;

        await RetryFailed(servers, results, async server =>
            (await TryBatch(new[] { server }, urls))[server], progress);
        return results;
    }

    internal static async Task RetryFailed(IReadOnlyList<ProxyServer> servers,
        Dictionary<ProxyServer, PingResult> results, Func<ProxyServer, Task<PingResult>> retry,
        Action<ProxyServer, PingResult>? progress = null)
    {
        var failed = servers.Where(server => results[server].DelayMs < 0
            && results[server].Failure != PingFailure.MissingCore).ToList();
        using var gate = new SemaphoreSlim(Parallel);
        await Task.WhenAll(failed.Select(async server =>
        {
            await gate.WaitAsync();
            try
            {
                var result = await retry(server);
                lock (results)
                    results[server] = result;
                progress?.Invoke(server, result);
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    private static async Task<Dictionary<ProxyServer, PingResult>> TryBatch(IReadOnlyList<ProxyServer> servers, IReadOnlyList<string> urls,
        Action<ProxyServer, PingResult>? progress = null)
    {
        var results = new ConcurrentDictionary<ProxyServer, PingResult>(servers.Select(s =>
            new KeyValuePair<ProxyServer, PingResult>(s, PingResult.Failed(PingFailure.Unexpected))));
        if (servers.Count == 0 || !File.Exists(XrayRunner.XrayPath))
            return servers.ToDictionary(server => server, _ => PingResult.Failed(PingFailure.MissingCore));

        var ports = FreePorts(servers.Count * 2);
        var relayPorts = ports.Skip(servers.Count).ToList();
        var relays = servers.Select((server, i) => (Server: server, Port: relayPorts[i]))
            .Where(r => SingBoxRelay.Needs(r.Server)).ToList();
        var physicalInterface = NetworkAdapters.OwnTunnelActive() ? NetworkAdapters.Physical() : null;

        Directory.CreateDirectory(XrayRunner.ConfigDir);
        var id = Guid.NewGuid().ToString("N");
        var configPath = Path.Combine(XrayRunner.ConfigDir, $"ping-{id}.json");
        var relayPath = Path.Combine(XrayRunner.ConfigDir, $"ping-{id}-relay.json");
        Process? process = null;
        Process? relay = null;

        try
        {
            if (relays.Count > 0)
            {
                if (!File.Exists(XrayRunner.SingBoxPath))
                {
                    foreach (var item in relays)
                        results[item.Server] = PingResult.Failed(PingFailure.MissingCore);
                }
                else
                {
                    try
                    {
                        File.WriteAllText(relayPath, SingBoxRelay.Build(relays, physicalInterface: physicalInterface));
                        relay = Run(XrayRunner.SingBoxPath, relayPath);
                        if (relay == null || !await WaitForPort(relay, relays[0].Port))
                        {
                            foreach (var item in relays)
                                results[item.Server] = PingResult.Failed(PingFailure.RelayStart, ExitDetail(relay));
                        }
                    }
                    catch (Exception ex)
                    {
                        foreach (var item in relays)
                            results[item.Server] = PingResult.Failed(PingFailure.RelayStart, ex.GetType().Name);
                    }
                }
            }

            try
            {
                File.WriteAllText(configPath, BuildConfig(servers, ports, relayPorts, physicalInterface));
            }
            catch (Exception ex)
            {
                return servers.ToDictionary(server => server, _ => PingResult.Failed(PingFailure.Configuration, ex.GetType().Name));
            }

            try
            {
                process = Run(XrayRunner.XrayPath, configPath);
                if (process == null || !await WaitForPort(process, ports[0]))
                    return servers.ToDictionary(server => server,
                        _ => PingResult.Failed(PingFailure.CoreStart, ExitDetail(process)));
            }
            catch (Exception ex)
            {
                return servers.ToDictionary(server => server,
                    _ => PingResult.Failed(PingFailure.CoreStart, ex.GetType().Name));
            }

            using var gate = new SemaphoreSlim(Parallel);
            var tasks = servers.Select(async (server, i) =>
            {
                await Task.Delay(PingOrder.Delay(i));
                await gate.WaitAsync();
                try
                {
                    if (results[server].Failure is PingFailure.MissingCore or PingFailure.RelayStart)
                        return;
                    results[server] = await Measure(ports[i], urls);
                    if (results[server].DelayMs >= 0)
                        progress?.Invoke(server, results[server]);
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks);
            return results.ToDictionary(pair => pair.Key, pair => pair.Value);
        }
        catch (Exception ex)
        {
            return servers.ToDictionary(server => server, _ => PingResult.Failed(PingFailure.Unexpected, ex.GetType().Name));
        }
        finally
        {
            Kill(process);
            Kill(relay);
            Delete(configPath);
            Delete(relayPath);
        }
    }

    private static Process? Run(string exe, string configPath)
    {
        var process = new Process { StartInfo = new ProcessStartInfo(exe, $"run -c \"{configPath}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        } };
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static void Kill(Process? process)
    {
        try
        {
            if (process is { HasExited: false })
                process.Kill(true);
            process?.Dispose();
        }
        catch (Exception)
        {
        }
    }

    private static string ExitDetail(Process? process) => process is { HasExited: true }
        ? $"exit {process.ExitCode}" : "port unavailable";

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
        }
    }

    internal static Task<PingResult> Measure(int port, string url, int timeoutMs = TimeoutMs) =>
        Measure(port, new[] { url }, timeoutMs);

    internal static async Task<PingResult> Measure(int port, IReadOnlyList<string> urls, int timeoutMs = TimeoutMs)
    {
        using var handler = new HttpClientHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{port}"),
            UseProxy = true,
            AllowAutoRedirect = false
        };
        using var client = new HttpClient(handler);
        using var budget = new CancellationTokenSource(timeoutMs);
        var timer = Stopwatch.StartNew();
        var failures = new List<(string Host, PingResult Result)>();

        for (var i = 0; i < urls.Count; i++)
        {
            var remaining = timeoutMs - (int)timer.ElapsedMilliseconds;
            if (remaining <= 0)
                break;

            var host = new Uri(urls[i]).Host;
            var result = await MeasureTarget(client, urls[i], Math.Max(1, remaining / (urls.Count - i)), budget.Token);
            if (result.DelayMs >= 0)
                return result;
            failures.Add((host, result));
        }

        if (failures.Count == 0)
            return PingResult.Failed(PingFailure.Timeout);
        if (urls.Count == 1)
            return failures[0].Result;

        var kind = failures.Count < urls.Count ? PingFailure.Timeout
            : failures.Select(item => item.Result.Failure).Distinct().Count() == 1
            ? failures[0].Result.Failure : PingFailure.TargetsFailed;
        var detail = string.Join("; ", failures.Select(item =>
            $"{item.Host}: {item.Result.Failure} {item.Result.Detail}".TrimEnd()));
        return PingResult.Failed(kind, detail);
    }

    private static async Task<PingResult> MeasureTarget(HttpClient client, string url, int timeoutMs, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(timeoutMs);
        var best = -1;
        var failure = PingResult.Failed(PingFailure.Request);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (budget.IsCancellationRequested)
                break;

            try
            {
                var timer = Stopwatch.StartNew();
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, budget.Token);
                var ms = (int)timer.ElapsedMilliseconds;
                if (response.StatusCode == HttpStatusCode.NoContent && (best < 0 || ms < best))
                    best = ms;
                else if (response.StatusCode != HttpStatusCode.NoContent)
                    failure = PingResult.Failed(PingFailure.HttpStatus, ((int)response.StatusCode).ToString());
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested)
            {
                failure = PingResult.Failed(PingFailure.Timeout);
                break;
            }
            catch (HttpRequestException ex)
            {
                var kind = ex.HttpRequestError == HttpRequestError.ProxyTunnelError
                    ? PingFailure.ProxyTunnel : PingFailure.Request;
                var socket = ex.InnerException is SocketException inner ? $", {inner.SocketErrorCode}" : "";
                failure = PingResult.Failed(kind, ex.HttpRequestError + socket);
            }
            catch (Exception ex)
            {
                failure = PingResult.Failed(PingFailure.Request, ex.GetType().Name);
            }
        }

        return best >= 0 ? PingResult.Success(best, new Uri(url).Host) : failure;
    }

    private static string BuildConfig(IReadOnlyList<ProxyServer> servers, IReadOnlyList<int> ports, IReadOnlyList<int> relayPorts, string? physicalInterface)
    {
        var inbounds = new JsonArray();
        var outbounds = new JsonArray();
        var rules = new JsonArray();

        for (var i = 0; i < servers.Count; i++)
        {
            var outbound = XrayConfigBuilder.Outbound(servers[i], $"out-{i}", relayPorts[i]);
            XrayConfigBuilder.BindOutbound(outbound, physicalInterface);

            outbounds.Add(outbound);
            inbounds.Add(new JsonObject
            {
                ["tag"] = $"in-{i}",
                ["listen"] = "127.0.0.1",
                ["port"] = ports[i],
                ["protocol"] = "http",
                ["settings"] = new JsonObject()
            });
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["inboundTag"] = new JsonArray(JsonValue.Create($"in-{i}")),
                ["outboundTag"] = $"out-{i}"
            });
        }

        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "none" },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["routing"] = new JsonObject { ["rules"] = rules }
        };

        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static List<int> FreePorts(int count)
    {
        var listeners = new List<TcpListener>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                listeners.Add(listener);
            }

            return listeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port).ToList();
        }
        finally
        {
            foreach (var listener in listeners)
                listener.Stop();
        }
    }

    private static async Task<bool> WaitForPort(Process process, int port)
    {
        for (var i = 0; i < 40; i++)
        {
            if (process.HasExited)
                return false;

            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port);
                return true;
            }
            catch (SocketException)
            {
                await Task.Delay(100);
            }
        }

        return false;
    }
}
