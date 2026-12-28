using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tunnelka.Models;
using Tunnelka.Parsing;
using Tunnelka.Services;
using Tunnelka.Services.Privileged;

var fails = 0;
void Check(bool ok, string name) { Console.WriteLine((ok ? "OK   " : "FAIL ") + name); if (!ok) fails++; }

ServiceRequest Start(Action<ServiceRequest>? tweak = null)
{
    var r = new ServiceRequest { Command = ServiceCommand.TunStart, SocksPort = 10808, SocksUser = "abcd1234", SocksPassword = "secretpass99", ServerHost = "example.com", Mode = "DirectForListed", Rules = { new RoutingRule { Value = "process:chrome.exe" }, new RoutingRule { Value = "domain:ya.ru" } } };
    tweak?.Invoke(r);
    return r;
}

bool Valid(ServiceRequest r) => TunRequestValidator.TryValidate(r, out _, out _);

var slowProfile = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var fastPing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var refreshCalls = new System.Collections.Concurrent.ConcurrentBag<string>();
var pingCalls = new System.Collections.Concurrent.ConcurrentBag<string>();
var subscriptionsBatch = new SubscriptionBatch(url =>
{
    refreshCalls.Add(url);
    return url == "slow" ? slowProfile.Task : Task.FromResult(url != "failed");
});
var batchProfiles = new[] { "slow", "fast", "failed" }.Select(SubscriptionInfo.Placeholder).ToList();
var startupBatch = subscriptionsBatch.Run(batchProfiles, true, url =>
{
    pingCalls.Add(url);
    if (url == "fast")
        fastPing.TrySetResult(true);
    return Task.CompletedTask;
});
var concurrentRefresh = subscriptionsBatch.Refresh("slow");
await fastPing.Task.WaitAsync(TimeSpan.FromSeconds(5));
Check(!startupBatch.IsCompleted && !pingCalls.Contains("slow"), "fast subscription pings before slow refresh completes");
slowProfile.SetResult(true);
Check(!await startupBatch && await concurrentRefresh && refreshCalls.Count(x => x == "slow") == 1, "overlapping refreshes share one request");
Check(pingCalls.Count == 3 && pingCalls.Contains("failed"), "failed refresh still schedules cached locations");
batchProfiles.ForEach(profile => profile.UpdatedAt = DateTime.Now);
await subscriptionsBatch.Run(batchProfiles, false, url => { pingCalls.Add(url); return Task.CompletedTask; });
Check(refreshCalls.Count == 3 && pingCalls.Count == 6, "ping works without refreshing recent subscriptions");
await subscriptionsBatch.Run(batchProfiles, true);
Check(refreshCalls.Count == 6 && pingCalls.Count == 6, "refresh works with startup ping disabled");

Check(Valid(Start()), "validator accepts good request");
Check(!Valid(Start(r => r.SocksPort = 80)), "validator rejects low port");
Check(!Valid(Start(r => r.SocksPort = 70000)), "validator rejects high port");
Check(!Valid(Start(r => r.SocksPassword = "")), "validator rejects empty socks password");
Check(!Valid(Start(r => r.SocksUser = "a\"b")), "validator rejects quote in socks user");
Check(!Valid(Start(r => r.SocksPassword = new string('a', 100))), "validator rejects long socks password");
Check(!Valid(Start(r => r.ServerHost = "a b")), "validator rejects space in host");
Check(!Valid(Start(r => r.ServerHost = "a\"b")), "validator rejects quote in host");
Check(!Valid(Start(r => r.ServerHost = new string('a', 300))), "validator rejects long host");
Check(Valid(Start(r => r.ServerHost = "2001:db8::1")), "validator accepts ipv6");
Check(!Valid(Start(r => r.Mode = "Hack")), "validator rejects mode");
Check(!Valid(Start(r => r.Mode = "7")), "validator rejects numeric mode");
Check(!Valid(Start(r => r.PhysicalInterface = "Eth\\0\"")), "validator rejects bad interface");
Check(Valid(Start(r => r.PhysicalInterface = "Ethernet 2")), "validator accepts interface name");
Check(!Valid(Start(r => r.Rules.Add(new RoutingRule { Value = "bad\nline" }))), "validator rejects control char rule");
Check(!Valid(Start(r => r.Rules.Add(new RoutingRule { Value = "" }))), "validator rejects empty rule");
Check(Valid(Start(r => r.Rules.Add(new RoutingRule { Value = @"regexp:^a\.b$" }))), "validator accepts regexp with backslash");
Check(!Valid(Start(r => { r.Rules.Clear(); for (var i = 0; i < 2001; i++) r.Rules.Add(new RoutingRule { Value = "a" + i }); })), "validator rejects too many rules");
TunRequestValidator.TryValidate(Start(), out var p, out _);
var cfg = TunConfigBuilder.Build(p!.SocksPort, p.Routing, p.ServerHost, p.PhysicalInterface);
Check(cfg.Contains("chrome.exe") && cfg.Contains("ya.ru") && cfg.Contains("\"final\": \"proxy\""), "service builds config from parameters");
Check(!Valid(new ServiceRequest { Command = ServiceCommand.TunStart }), "validator rejects empty request");
var securedCfg = TunConfigBuilder.Build(p.SocksPort, p.Routing, p.ServerHost, p.PhysicalInterface, p.SocksUser, p.SocksPassword);
Check(securedCfg.Contains("abcd1234") && securedCfg.Contains("secretpass99"), "tun config carries socks credentials");
Check(!cfg.Contains("\"username\""), "tun config without credentials has none");
ProxyServer Srv(string name, string address, string sub, string secret = "id") => new() { Protocol = "vless", Name = name, Address = address, Port = 443, Secret = secret, SubscriptionUrl = sub };
var autoCandidates = new List<ProxyServer> { Srv("Первый", "1.1.1.1", "https://a"), Srv("Второй", "2.2.2.2", "https://b") };
var automatic = new AutoServers(autoCandidates);
Check(automatic.Members().SequenceEqual(autoCandidates), "auto considers locations from every provider");
var scopedAuto = automatic.For("https://a");
Check(ReferenceEquals(automatic.Restore("auto:https://a"), scopedAuto)
    && automatic.Members(scopedAuto).SequenceEqual(new[] { autoCandidates[0] })
    && AutoServers.Link(scopedAuto) == "auto:https://a",
    "subscription auto stays within its provider and restores independently");
Check(ReferenceEquals(automatic.Restore("auto"), automatic.For()) && AutoServers.Link(automatic.For()) == "auto",
    "global auto keeps its own selection");
autoCandidates.Add(Srv("Третий", "3.3.3.3", "https://c"));
Check(automatic.Members().Count == 3, "auto sees locations added after refresh");
var providerAuto = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111" + "@vpn.example.com:443?type=tcp#%E2%9A%A1%20%D0%90%D0%B2%D1%82%D0%BE");
Check(providerAuto.Name == "⚡ Авто" && !AutoServers.IsAuto(providerAuto), "provider auto link remains a selectable server");
Check(AutoServers.ShouldShowFor(autoCandidates.Take(2).ToList())
    && !AutoServers.ShouldShowFor(new[] { autoCandidates[0], providerAuto })
    && !AutoServers.ShouldShowFor(new[] { autoCandidates[0] }),
    "subscription auto appears for multiple locations without duplicating a provided auto");
var oldSelected = Srv("Германия", "1.1.1.1", "https://a");
var refreshed = new List<ProxyServer> { Srv("Другой", "9.9.9.9", "https://b"), Srv("Франция", "2.2.2.2", "https://a"), Srv("Германия 2", "1.1.1.1", "https://a"), Srv("Германия", "3.3.3.3", "https://a") };
Check(oldSelected.IsSameAs(Srv("переименован", "1.1.1.1", "https://a")), "same endpoint is same server even if renamed");
Check(!oldSelected.IsSameAs(Srv("Германия", "1.1.1.1", "https://a", "other")), "different key is a different server");
var changedMask = Srv("Германия", "1.1.1.1", "https://a");
changedMask.FinalMask = "{\"udp\":[]}";
Check(!oldSelected.IsSameAs(changedMask), "changed finalmask is a new server configuration");
var changedObfs = Srv("Германия", "1.1.1.1", "https://a");
changedObfs.ObfsPassword = "new-obfs";
Check(!oldSelected.IsSameAs(changedObfs), "changed obfuscation key is a new server configuration");
Check(ServerMatcher.Successor(oldSelected, refreshed) == refreshed[2], "successor prefers the same endpoint");
Check(ServerMatcher.Successor(Srv("Германия", "7.7.7.7", "https://a"), refreshed) == refreshed[3], "successor falls back to the same name");
Check(ServerMatcher.Successor(Srv("Нет", "7.7.7.7", "https://a"), refreshed) == refreshed[1], "successor falls back to first of same subscription");
Check(ServerMatcher.Successor(Srv("Нет", "7.7.7.7", "https://zzz"), refreshed) == null, "successor is null when subscription is gone");
Check(ServerMatcher.Successor(new ProxyServer { Name = "manual" }, refreshed) == null, "manual server has no successor");
var noted = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@1.2.3.4:443?type=tcp&security=none#%D0%93%D0%B5%D1%80%D0%BC%D0%B0%D0%BD%D0%B8%D1%8F?serverDescription=0JHRi9GB0YLRgNGL0Lkg0YHQtdGA0LLQtdGA");
Check(noted.Name == "Германия" && noted.Description == "Быстрый сервер", "provider description is read from the fragment");
var notedQuery = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@1.2.3.4:443?type=tcp&serverDescription=0JHRi9GB0YLRgNGL0Lkg0YHQtdGA0LLQtdGA#Name");
Check(notedQuery.Name == "Name" && notedQuery.Description == "Быстрый сервер", "provider description is read from the query");
var plain = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@1.2.3.4:443?type=tcp#Name");
Check(plain.Name == "Name" && plain.Description == "", "no description when the provider sends none");
var routerJson = JsonNode.Parse(XrayJsonExport.Build(plain))!;
Check(routerJson["inbounds"]!.AsArray().Count == 2
    && routerJson["inbounds"]![0]!["settings"]!["auth"] is null
    && routerJson["metrics"] is null
    && routerJson["outbounds"]![0]!["settings"]!["vnext"]![0]!["users"]![0]!["id"]!.ToString() == plain.Secret
    && routerJson["routing"]!["rules"]![0]!["outboundTag"]!.ToString() == "proxy",
    "Xray JSON export has a standalone location config without app credentials");
var unsupportedExport = false;
try { XrayJsonExport.Build(new ProxyServer { Protocol = "tuic" }); }
catch (NotSupportedException) { unsupportedExport = true; }
Check(unsupportedExport, "TUIC is not presented as an Xray JSON configuration");
var vmessUri = LinkParser.Parse("vmess://11111111-1111-1111-1111-111111111111@vpn.example.com:443?encryption=auto&type=ws&security=tls&sni=front.example.com&host=front.example.com&path=%2Fstream#VMess");
Check(vmessUri.Protocol == "vmess" && vmessUri.Method == "auto" && vmessUri.Network == "ws"
    && vmessUri.Sni == "front.example.com" && vmessUri.Path == "/stream",
    "VMess AEAD URI retains its transport and TLS settings");
var protocolLinks = new[]
{
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=tcp&security=tls&sni=front.example.com#VLESS RAW TLS",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=grpc&security=tls&sni=front.example.com&serviceName=tunnel#VLESS GRPC TLS",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=ws&security=tls&sni=front.example.com&host=front.example.com&path=%2Fstream#VLESS WS TLS",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=xhttp&security=tls&sni=front.example.com&path=%2Fstream#VLESS XHTTP TLS",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=httpupgrade&security=tls&sni=front.example.com&path=%2Fstream#VLESS HTTPUpgrade TLS",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=tcp&security=reality&sni=front.example.com&pbk=wmSNNvJaRmvSEriWTiNS9qPXKp0609lsMuFVeJjVnmI&sid=01234567#VLESS RAW REALITY",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=grpc&security=reality&sni=front.example.com&pbk=wmSNNvJaRmvSEriWTiNS9qPXKp0609lsMuFVeJjVnmI&sid=01234567&serviceName=tunnel#VLESS GRPC REALITY",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=xhttp&security=reality&sni=front.example.com&pbk=wmSNNvJaRmvSEriWTiNS9qPXKp0609lsMuFVeJjVnmI&sid=01234567&path=%2Fstream#VLESS XHTTP REALITY",
    "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=mkcp&security=tls&sni=front.example.com#VLESS mKCP TLS",
    "vmess://11111111-1111-1111-1111-111111111111@vpn.example.com:443?encryption=auto&type=ws&security=tls&sni=front.example.com&path=%2Fstream#VMess WS TLS",
    "trojan://synthetic-password@vpn.example.com:443?type=grpc&security=tls&sni=front.example.com&serviceName=tunnel#Trojan GRPC TLS",
    "ss://YWVzLTI1Ni1nY206c3ludGhldGljLXBhc3N3b3Jk@vpn.example.com:443#Shadowsocks",
    "hy2://synthetic-password@vpn.example.com:443?sni=front.example.com#Hysteria2"
};
var protocolServers = protocolLinks.Select(LinkParser.Parse).ToArray();
Check(protocolServers.Length == 13 && protocolServers.All(server => server.Address == "vpn.example.com")
    && protocolServers.All(server => XrayConfigBuilder.Build(server, new RoutingSettings()).Length > 0),
    "supported link protocols build independent ping and connection outbounds");
if (File.Exists(XrayRunner.XrayPath))
{
    var configPath = Path.Combine(Path.GetTempPath(), "tunnelka-core-check-" + Guid.NewGuid().ToString("N") + ".json");
    try
    {
        foreach (var matrixServer in protocolServers)
        {
            File.WriteAllText(configPath, XrayConfigBuilder.Build(matrixServer, new RoutingSettings()));
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(XrayRunner.XrayPath)
            {
                ArgumentList = { "run", "-test", "-c", configPath },
                WorkingDirectory = Path.GetDirectoryName(XrayRunner.XrayPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            })!;
            var completed = process.WaitForExit(10000);
            if (!completed)
                process.Kill(true);
            Check(completed && process.ExitCode == 0, "installed Xray accepts " + matrixServer.Name);
        }
    }
    finally
    {
        File.Delete(configPath);
    }

    var brokenServer = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=xhttp&security=tls&extra=%5B1%5D#Broken");
    var workingServer = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=tcp#Working");
    workingServer.ProviderOutboundsJson = "[{\"tag\":\"provider\",\"protocol\":\"freedom\"}]";
    var isolatedResults = await RealPinger.PingAsync(new[] { brokenServer, workingServer },
        new[] { "http://127.0.0.1:1/generate_204" });
    Check(isolatedResults[brokenServer].Failure == PingFailure.Configuration
        && isolatedResults[workingServer].Failure is not PingFailure.Configuration and not PingFailure.CoreStart,
        "one invalid location does not mark its siblings as configuration failures");
}
var pinnedLink = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@1.2.3.4:443?type=ws&security=tls&sni=1.2.3.4&vcn=valid.example.com&pcs=0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef#Pinned");
var pinnedTls = XrayConfigBuilder.Outbound(pinnedLink, "proxy", 10810)["streamSettings"]!["tlsSettings"]!;
Check(pinnedTls["verifyPeerCertByName"]!.ToString() == "valid.example.com" && pinnedTls["pinnedPeerCertSha256"]!.ToString().Length == 64,
    "provider certificate name and pin reach Xray");
var changedPin = LinkParser.Parse(pinnedLink.Link.Replace("pcs=0123456789abcdef", "pcs=f123456789abcdef"));
Check(!pinnedLink.IsSameAs(changedPin), "certificate pin is part of server identity");
var storedPin = LinkParser.Parse(pinnedLink.Link);
storedPin.VerifyPeerCertByName = "";
storedPin.PinnedPeerCertSha256 = "";
Tunnelka.Storage.StoredServerMigration.Apply(new Tunnelka.Storage.AppData { Servers = { storedPin } });
Check(storedPin.VerifyPeerCertByName == pinnedLink.VerifyPeerCertByName && storedPin.PinnedPeerCertSha256 == pinnedLink.PinnedPeerCertSha256,
    "saved links recover certificate policy after an update");
var xhttpExtra = "{\"xmux\":{\"maxConnections\":2},\"scMaxEachPostBytes\":\"8192-16384\"}";
var xhttpLink = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=xhttp&security=tls&host=front.example.com&extra="
    + Uri.EscapeDataString(xhttpExtra) + "#XHTTP");
var xhttpConfig = JsonNode.Parse(XrayConfigBuilder.Build(xhttpLink, new RoutingSettings()))!;
Check(xhttpConfig["outbounds"]![0]!["streamSettings"]!["xhttpSettings"]!["extra"]!["xmux"]!["maxConnections"]!.GetValue<int>() == 2
    && xhttpConfig["outbounds"]![0]!["streamSettings"]!["xhttpSettings"]!["extra"]!["scMaxEachPostBytes"]!.ToString() == "8192-16384"
    && xhttpConfig["outbounds"]![0]!["streamSettings"]!["tlsSettings"]!["serverName"]!.ToString() == "vpn.example.com",
    "XHTTP extra is preserved and HTTP host does not replace TLS server name");
var grpcLink = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=grpc&security=tls&authority=front.example.com&serviceName=tunnel#GRPC");
var grpcConfig = JsonNode.Parse(XrayConfigBuilder.Build(grpcLink, new RoutingSettings()))!;
Check(grpcConfig["outbounds"]![0]!["streamSettings"]!["grpcSettings"]!["authority"]!.ToString() == "front.example.com"
    && grpcConfig["outbounds"]![0]!["streamSettings"]!["tlsSettings"]!["serverName"]!.ToString() == "vpn.example.com",
    "gRPC authority and TLS server name are independent");
var storedTransports = new Tunnelka.Storage.AppData();
storedTransports.Servers.Add(new ProxyServer { Protocol = "vless", Link = xhttpLink.Link });
storedTransports.Servers.Add(new ProxyServer { Protocol = "vless", Network = "grpc", Link = grpcLink.Link });
Tunnelka.Storage.StoredServerMigration.Apply(storedTransports);
Check(storedTransports.Servers[0].XhttpExtra == xhttpExtra && storedTransports.Servers[1].GrpcAuthority == "front.example.com",
    "saved links recover XHTTP and gRPC transport options");
var feedJson = "[{\"remarks\":\"Германия\",\"meta\":{\"serverDescription\":\"Быстрый сервер\"},\"outbounds\":[]},{\"remarks\":\"Без заметки\",\"outbounds\":[]}]";
var feedServers = new List<ProxyServer> { new() { Name = "Германия" }, new() { Name = "Без заметки" }, new() { Name = "Другая" } };
DescriptionFeed.Apply(feedServers, feedJson);
Check(feedServers[0].Description == "Быстрый сервер" && feedServers[1].Description == "" && feedServers[2].Description == "", "descriptions from the json feed are matched by name");
var directFeed = "[{\"remarks\":\"Без заметки\",\"serverDescription\":\"Для любых задач\"}]";
DescriptionFeed.Apply(feedServers, directFeed);
Check(feedServers[1].Description == "Для любых задач", "top-level server descriptions from Xray JSON are read");
feedServers[0].Description = "Описание из ссылки";
DescriptionFeed.Apply(feedServers, feedJson);
Check(feedServers[0].Description == "Описание из ссылки", "json feed does not replace a description from the link");
Check(SubscriptionUrl.JsonVariant("https://example.com/sub/key?device=1") == "https://example.com/sub/key/json?device=1", "json subscription variant preserves the query");
Check(SubscriptionUrl.JsonVariant("https://example.com/sub/key/json?device=1") == "https://example.com/sub/key/json?device=1", "json subscription variant is not appended twice");
DescriptionFeed.Apply(feedServers, "vless://not-json");
Check(DescriptionFeed.Read("[broken").Count == 0, "broken description feed is ignored");
using (var subscriptionListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
{
    subscriptionListener.Start();
    var subscriptionPort = ((System.Net.IPEndPoint)subscriptionListener.LocalEndpoint).Port;
    var seenRequests = new List<string>();
    var subscriptionReplies = Task.Run(async () =>
    {
        for (var i = 0; i < 3; i++)
        {
            using var connection = await subscriptionListener.AcceptTcpClientAsync();
            var stream = connection.GetStream();
            var buffer = new byte[8192];
            var length = await stream.ReadAsync(buffer);
            var requestText = System.Text.Encoding.ASCII.GetString(buffer, 0, length);
            seenRequests.Add(requestText);
            var body = i switch
            {
                0 => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
                    "vless://11111111-1111-1111-1111-111111111111@127.0.0.1:443?type=tcp#Local")),
                1 => "[]",
                _ => "[{\"remarks\":\"Local\",\"meta\":{\"serverDescription\":\"Recovered\"}}]"
            };
            var payload = System.Text.Encoding.UTF8.GetBytes(body);
            var headers = System.Text.Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers);
            await stream.WriteAsync(payload);
        }
    });
    var localSubscription = await SubscriptionLoader.LoadAsync($"http://127.0.0.1:{subscriptionPort}/subscription", sendHwid: true);
    await subscriptionReplies.WaitAsync(TimeSpan.FromSeconds(5));
    Check(localSubscription.Servers.Single().Description == "Recovered"
        && seenRequests[0].Contains("Tunnelka/") && seenRequests[1].Contains("Tunnelka/")
        && seenRequests[1].Contains("/subscription/json") && seenRequests[2].Contains("Happ/2.0")
        && seenRequests.Take(2).All(request => request.Contains("x-hwid", StringComparison.OrdinalIgnoreCase))
        && !seenRequests[2].Contains("x-hwid", StringComparison.OrdinalIgnoreCase)
        && !seenRequests[2].Contains("x-device-os", StringComparison.OrdinalIgnoreCase)
        && !seenRequests[2].Contains("x-device-model", StringComparison.OrdinalIgnoreCase),
        "legacy descriptions load without registering the device as another client");
}
var chainServer = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111" + "@vpn.example.com:443?type=grpc&security=tls&serviceName=tunnel#Germany");
var otherChainServer = LinkParser.Parse("vless://22222222-2222-2222-2222-222222222222" + "@vpn.example.com:443?type=grpc&security=tls&serviceName=tunnel#Germany");
var chainFeed = """
    [{"remarks":"Germany","outbounds":[{"tag":"primary","protocol":"vless","settings":{"vnext":[{"address":"vpn.example.com","port":443,"users":[{"id":"11111111-1111-1111-1111-111111111111"}]}]},"streamSettings":{"network":"grpc","security":"tls","sockopt":{"dialerProxy":"noise"}}},{"tag":"noise","protocol":"freedom","settings":{"noises":[{"type":"rand","delay":"1-2","packet":"1-2"}]}}]}]
    """;
ProviderOutboundFeed.Apply(new[] { chainServer, otherChainServer }, chainFeed);
Check(chainServer.ProviderOutboundsJson.Length > 0 && otherChainServer.ProviderOutboundsJson.Length == 0, "provider chain is matched by credentials, not just its name");
var standaloneFeed = """
    [{"remarks":"Germany","outbounds":[{"tag":"primary","protocol":"vless","settings":{"vnext":[{"address":"vpn.example.com","port":443,"users":[{"id":"11111111-1111-1111-1111-111111111111"}]}]},"streamSettings":{"network":"grpc","security":"tls","grpcSettings":{"serviceName":"provider-path"}}}]}]
    """;
ProviderOutboundFeed.Apply(new[] { chainServer, otherChainServer }, standaloneFeed);
var standaloneConfig = JsonNode.Parse(XrayConfigBuilder.Build(chainServer, new RoutingSettings()))!;
Check(standaloneConfig["outbounds"]![0]!["streamSettings"]!["grpcSettings"]!["serviceName"]!.ToString() == "provider-path"
    && otherChainServer.ProviderOutboundsJson.Length == 0, "single provider outbound preserves transport options only for the matching key");
Check(standaloneConfig["outbounds"]![0]!["streamSettings"]!["sockopt"]!["domainStrategy"]!.ToString() == "UseIP"
    && standaloneConfig["outbounds"]![0]!["streamSettings"]!["sockopt"]!["happyEyeballs"]!["tryDelayMs"]!.GetValue<int>() == 250
    && standaloneConfig["dns"]!["queryStrategy"]!.ToString() == "UseIP",
    "domain-based provider VLESS resolves its server through the built-in DNS");
var literalVless = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@203.0.113.1:443?type=tcp#Literal");
var literalVlessConfig = JsonNode.Parse(XrayConfigBuilder.Build(literalVless, new RoutingSettings()))!;
Check(literalVlessConfig["dns"] is null && literalVlessConfig["outbounds"]![0]!["streamSettings"]!["sockopt"]!["domainStrategy"] is null,
    "literal VLESS endpoints are not resolved again");
ProviderOutboundFeed.Apply(new[] { chainServer, otherChainServer }, chainFeed);
var chainOutbounds = ProviderOutbounds.Build(chainServer, "out-3", 10810, "Ethernet");
Check(chainOutbounds.Count == 2 && chainOutbounds[0]["streamSettings"]!["sockopt"]!["dialerProxy"]!.ToString() == "out-3-provider-1"
    && chainOutbounds[0]["streamSettings"]!["sockopt"]!["domainStrategy"] is null
    && chainOutbounds[1]["tag"]!.ToString() == "out-3-provider-1"
    && chainOutbounds[1]["settings"]!["noises"]![0]!["type"]!.ToString() == "rand"
    && chainOutbounds[1]["streamSettings"]!["sockopt"]!["interface"]!.ToString() == "Ethernet", "provider dialer chain is preserved and bound to the physical adapter");
var chainExport = JsonNode.Parse(XrayJsonExport.Build(chainServer))!;
Check(chainExport["outbounds"]!.AsArray().Count == 3
    && chainExport["outbounds"]![0]!["streamSettings"]!["sockopt"]!["dialerProxy"]!.ToString() == "proxy-provider-1"
    && chainExport["outbounds"]![1]!["settings"]!["noises"]![0]!["type"]!.ToString() == "rand",
    "Xray JSON export keeps the provider dialer chain");
var balancedFeed = """
    [{"remarks":"Germany","outbounds":[{"tag":"primary","protocol":"vless","settings":{"vnext":[{"address":"vpn.example.com","port":443,"users":[{"id":"11111111-1111-1111-1111-111111111111"}]}]},"streamSettings":{"network":"grpc","security":"tls","sockopt":{"dialerProxy":"noise"}}},{"tag":"backup","protocol":"vless","settings":{"vnext":[{"address":"backup.example.com","port":443,"users":[{"id":"33333333-3333-3333-3333-333333333333"}]}]},"streamSettings":{"network":"grpc","security":"tls"}},{"tag":"noise","protocol":"freedom","settings":{"noises":[{"type":"rand","delay":"1-2","packet":"1-2"}]}}],"routing":{"balancers":[{"tag":"provider-balance","selector":["primary","backup"],"fallbackTag":"primary","strategy":{"type":"leastPing"}}]},"burstObservatory":{"pingConfig":{"sampling":2,"destination":"https://www.gstatic.com/generate_204","interval":"15s","timeout":"4s"}}}]
    """;
var providerAutoFeed = balancedFeed.Replace("\"Germany\"", "\"⚡ Авто\"");
var providedAuto = ProviderOutboundFeed.ReadAuto(providerAutoFeed, "https://provider.example.com/key")!;
Check(providedAuto != null && providedAuto.Protocol == "provider-auto"
    && providedAuto.Address == "vpn.example.com" && providedAuto.ProviderBalancedJson.Length > 0
    && !AutoServers.IsAuto(providedAuto)
    && new AutoServers(new[] { providedAuto, chainServer }).Members().SequenceEqual(new[] { chainServer })
    && JsonNode.Parse(XrayConfigBuilder.Build(providedAuto, new RoutingSettings()))!["routing"]!["balancers"]![0]!["selector"]!.AsArray().Count == 2,
    "provider-supplied auto config stays in its subscription and uses its balancer");
ProviderOutboundFeed.Apply(new[] { chainServer, otherChainServer }, balancedFeed);
Check(chainServer.ProviderBalancedJson.Length > 0 && otherChainServer.ProviderBalancedJson.Length == 0, "provider balancer is matched to the correct server");
var balancedPath = ProviderOutbounds.BuildPath(chainServer, "out-3", 10810, "Ethernet");
Check(balancedPath.Balanced && balancedPath.Outbounds.Count == 3 && balancedPath.Balancer!["selector"]!.AsArray().Count == 2
    && balancedPath.Balancer["fallbackTag"]!.ToString() == "out-3-provider-0", "provider backup candidates and fallback are preserved");
var balancedTrafficConfig = JsonNode.Parse(XrayConfigBuilder.Build(chainServer, new RoutingSettings()))!;
Check(balancedTrafficConfig["policy"]!["system"]!["statsInboundUplink"]!.GetValue<bool>()
    && balancedTrafficConfig["policy"]!["system"]!["statsInboundDownlink"]!.GetValue<bool>()
    && !balancedTrafficConfig["outbounds"]!.AsArray().Any(node => node!["tag"]!.ToString() == "proxy"),
    "balanced locations expose inbound traffic when no proxy outbound exists");
using var regularMetrics = JsonDocument.Parse("""
    {"outbound":{"proxy":{"downlink":800,"uplink":300},"direct":{"downlink":200,"uplink":100}},"inbound":{"socks-in":{"downlink":1000,"uplink":400}}}
    """);
var regularTraffic = TrafficMetrics.Read(regularMetrics.RootElement);
Check(regularTraffic.ProxyDown == 800 && regularTraffic.ProxyUp == 300
    && regularTraffic.DirectDown == 200 && regularTraffic.DirectUp == 100,
    "ordinary locations retain outbound traffic accounting");
using var balancedMetrics = JsonDocument.Parse("""
    {"outbound":{"proxy-provider-0":{"downlink":800,"uplink":300},"proxy-provider-2":{"downlink":800,"uplink":300},"direct":{"downlink":200,"uplink":100}},"inbound":{"socks-in":{"downlink":700,"uplink":250},"http-in":{"downlink":300,"uplink":150}}}
    """);
var balancedTraffic = TrafficMetrics.Read(balancedMetrics.RootElement);
Check(balancedTraffic.ProxyDown == 800 && balancedTraffic.ProxyUp == 300
    && balancedTraffic.DirectDown == 200 && balancedTraffic.DirectUp == 100,
    "balanced locations report traffic once despite multiple provider outbounds");
var balancedExport = JsonNode.Parse(XrayJsonExport.Build(chainServer))!;
Check(balancedExport["routing"]!["rules"]![0]!["balancerTag"]!.ToString() == "proxy-balancer"
    && balancedExport["routing"]!["balancers"]![0]!["selector"]!.AsArray().Count == 2
    && balancedExport["burstObservatory"]!["subjectSelector"]!.AsArray().Count == 2,
    "Xray JSON export keeps the provider balancer and its probes");
var chainedConfig = JsonNode.Parse(XrayConfigBuilder.Build(chainServer, new RoutingSettings(), splitServers: new[] { (chainServer, 10900, 10901) }))!;
var chainedTags = chainedConfig["outbounds"]!.AsArray().Select(outbound => outbound!["tag"]!.ToString()).ToArray();
Check(chainedTags.Distinct().Count() == chainedTags.Length && chainedTags.Contains("proxy-provider-1") && chainedTags.Contains("split-0-provider-1")
    && chainedConfig["routing"]!["balancers"]!.AsArray().Count == 2
    && chainedConfig["burstObservatory"]!["subjectSelector"]!.AsArray().Count == 4,
    "provider balancers and probes have distinct tags for primary and split routing");
var noText = LinkParser.Parse("vless://11111111-1111-1111-1111-111111111111@1.2.3.4:443?type=tcp#Name?serverDescription=%D0%9F%D1%80%D0%BE%D1%81%D1%82%D0%BE%20%D1%82%D0%B5%D0%BA%D1%81%D1%82");
Check(noText.Description == "Просто текст", "plain text description is kept as is");
var lostSignal = new TaskCompletionSource<ProxyServer>();
var dead = new ServerWatchdog((h, p, t) => Task.FromResult(false), TimeSpan.FromMilliseconds(20), 3);
dead.Lost += s => lostSignal.TrySetResult(s);
var watched = Srv("W", "1.2.3.4", "https://a");
dead.Start(watched);
Check(await Task.WhenAny(lostSignal.Task, Task.Delay(3000)) == lostSignal.Task && lostSignal.Task.Result == watched, "watchdog reports a server that keeps failing");
dead.Dispose();
var probes = 0;
var flakyLost = false;
var flaky = new ServerWatchdog((h, p, t) => Task.FromResult(++probes % 3 == 0), TimeSpan.FromMilliseconds(20), 3);
flaky.Lost += s => flakyLost = true;
flaky.Start(watched);
await Task.Delay(600);
flaky.Dispose();
Check(probes > 5 && !flakyLost, "watchdog forgives occasional failures");
var stoppedLost = false;
var stopped = new ServerWatchdog((h, p, t) => Task.FromResult(false), TimeSpan.FromMilliseconds(20), 2);
stopped.Lost += s => stoppedLost = true;
stopped.Start(watched);
stopped.Stop();
await Task.Delay(300);
Check(!stoppedLost, "stopped watchdog stays silent");
Check(ServerWatchdog.CanWatch(watched)
    && ServerWatchdog.CanWatch(new ProxyServer { Protocol = "hysteria2", Address = "vpn.example.com" })
    && ServerWatchdog.CanWatch(new ProxyServer { Protocol = "tuic", Address = "vpn.example.com" })
    && !ServerWatchdog.CanWatch(new ProxyServer()), "watchdog checks all valid server protocols");
var tuicServer = new ProxyServer { Protocol = "tuic", Address = "vpn.example.com", Port = 443, Secret = "test-id", Password = "test-password", Sni = "example.com" };
var fm = "{\"udp\":[{\"type\":\"salamander\",\"settings\":{\"password\":\"test-obfs\"}}],\"quicParams\":{\"congestion\":\"bbr\"}}";
var hyLink = "hysteria2://test-password@vpn.example.com:443?obfs=salamander&obfs-password=test-obfs&sni=example.com&fm=" + Uri.EscapeDataString(fm) + "#Lithuania";
var masked = LinkParser.Parse(hyLink);
Check(masked.FinalMask == fm && !SingBoxRelay.Needs(masked), "Hysteria2 uses native Xray with its finalmask");
var standardHysteria = LinkParser.Parse("hy2://test-password@vpn.example.com:443?obfs=salamander&obfs-password=test-obfs&sni=example.com#Standard");
var standardHysteriaConfig = JsonNode.Parse(XrayConfigBuilder.Build(standardHysteria, new RoutingSettings()))!;
Check(standardHysteriaConfig["outbounds"]![0]!["streamSettings"]!["finalmask"]!["udp"]![0]!["settings"]!["password"]!.ToString() == "test-obfs",
    "standard Hysteria2 salamander link passes its obfuscation password to Xray");
var unsupportedObfs = LinkParser.Parse("hy2://test-password@vpn.example.com:443?obfs=unknown&obfs-password=test-obfs#Unsupported");
var rejectedObfs = false;
try { XrayConfigBuilder.Build(unsupportedObfs, new RoutingSettings()); }
catch (FormatException) { rejectedObfs = true; }
Check(rejectedObfs, "unsupported Hysteria2 obfuscation fails explicitly");
var providerMasked = LinkParser.Parse(hyLink);
var otherHysteria = LinkParser.Parse(hyLink.Replace("test-password@", "other-password@"));
var hysteriaFeed = """
    [{"remarks":"Lithuania","outbounds":[{"tag":"provider-hy","protocol":"hysteria","settings":{"version":2,"address":"vpn.example.com","port":443},"streamSettings":{"network":"hysteria","security":"tls","hysteriaSettings":{"version":2,"auth":"test-password"},"finalmask":{"quicParams":{"congestion":"bbr"}}}}]}]
    """;
ProviderOutboundFeed.Apply(new[] { providerMasked, otherHysteria }, hysteriaFeed);
var providerHysteria = JsonNode.Parse(XrayConfigBuilder.Build(providerMasked, new RoutingSettings()))!;
Check(providerHysteria["outbounds"]![0]!["streamSettings"]!["finalmask"]!["quicParams"]!["congestion"]!.ToString() == "bbr"
    && providerHysteria["outbounds"]![0]!["streamSettings"]!["sockopt"]!["domainStrategy"]!.ToString() == "UseIPv4"
    && providerHysteria["dns"] is not null && otherHysteria.ProviderOutboundsJson.Length == 0,
    "matched Hysteria2 provider options retain DNS behavior and do not leak to another key");
var oldData = new Tunnelka.Storage.AppData();
oldData.Servers.Add(new ProxyServer { Protocol = "hysteria2", Link = hyLink });
Tunnelka.Storage.StoredServerMigration.Apply(oldData);
Check(oldData.Servers[0].FinalMask == fm, "stored servers recover finalmask without a subscription refresh");
var nativeHyConfig = JsonNode.Parse(XrayConfigBuilder.Build(masked, new RoutingSettings(), true, "Ethernet"))!;
var nativeHy = nativeHyConfig["outbounds"]![0]!;
Check(nativeHy["protocol"]!.ToString() == "hysteria" && nativeHy["streamSettings"]!["network"]!.ToString() == "hysteria"
    && nativeHy["streamSettings"]!["finalmask"]!["udp"]![0]!["settings"]!["password"]!.ToString() == "test-obfs"
    && nativeHy["streamSettings"]!["sockopt"]!["tcpKeepAliveIdle"] == null, "Xray receives Hysteria2 mask without TCP socket tuning");
Check(nativeHy["streamSettings"]!["sockopt"]!["domainStrategy"]!.ToString() == "UseIPv4"
    && nativeHyConfig["dns"]!["servers"]!.AsArray().Count == 3
    && nativeHyConfig["dns"]!["queryStrategy"]!.ToString() == "UseIPv4", "domain-based Hysteria2 uses two encrypted DNS sources and a system fallback");
var ipHysteria = LinkParser.Parse("hysteria2://test-password@203.0.113.1:443?sni=example.com#IP");
var ipHysteriaConfig = JsonNode.Parse(XrayConfigBuilder.Build(ipHysteria, new RoutingSettings()))!;
Check(ipHysteriaConfig["dns"] == null && ipHysteriaConfig["outbounds"]![0]!["streamSettings"]!["sockopt"] == null,
    "literal Hysteria2 addresses do not trigger DNS lookup");
var pinnedRelay = JsonNode.Parse(SingBoxRelay.Build(new[] { (tuicServer, 10809) }, physicalInterface: "Ethernet"))!;
Check(pinnedRelay["route"]!["default_interface"]!.ToString() == "Ethernet"
    && pinnedRelay["route"]!["auto_detect_interface"] == null
    && pinnedRelay["outbounds"]![0]!["uuid"]!.ToString() == "test-id", "TUIC relay uses the physical adapter and retains credentials");
if (File.Exists(XrayRunner.SingBoxPath))
{
    var configPath = Path.Combine(Path.GetTempPath(), "tunnelka-relay-check-" + Guid.NewGuid().ToString("N") + ".json");
    try
    {
        var coreTuic = LinkParser.Parse("tuic://11111111-1111-1111-1111-111111111111:synthetic-password@vpn.example.com:443?sni=front.example.com&alpn=h3#TUIC");
        var ssPlugin = LinkParser.Parse("ss://YWVzLTI1Ni1nY206c3ludGhldGljLXBhc3N3b3Jk@vpn.example.com:443?plugin=v2ray-plugin%3Bmode%3Dwebsocket%3Bhost%3Dfront.example.com#SS Plugin");
        Check(ssPlugin.Plugin == "v2ray-plugin" && ssPlugin.PluginOptions == "mode=websocket;host=front.example.com"
            && SingBoxRelay.Needs(ssPlugin), "Shadowsocks link keeps its SIP003 plugin options");
        var storedPlugin = new Tunnelka.Storage.AppData();
        storedPlugin.Servers.Add(new ProxyServer { Protocol = "ss", Link = ssPlugin.Link });
        Tunnelka.Storage.StoredServerMigration.Apply(storedPlugin);
        Check(storedPlugin.Servers[0].Plugin == ssPlugin.Plugin && storedPlugin.Servers[0].PluginOptions == ssPlugin.PluginOptions,
            "saved Shadowsocks links recover plugin settings");
        foreach (var relayServer in new[] { coreTuic, ssPlugin })
        {
            File.WriteAllText(configPath, SingBoxRelay.Build(new[] { (relayServer, 10809) }));
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(XrayRunner.SingBoxPath)
            {
                ArgumentList = { "check", "-c", configPath },
                WorkingDirectory = Path.GetDirectoryName(XrayRunner.SingBoxPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            })!;
            var completed = process.WaitForExit(10000);
            if (!completed)
                process.Kill(true);
            Check(completed && process.ExitCode == 0, "installed sing-box accepts " + relayServer.Name);
        }
    }
    finally
    {
        File.Delete(configPath);
    }
}
var fallbackRelay = JsonNode.Parse(SingBoxRelay.Build(new[] { (tuicServer, 10809) }))!;
Check(fallbackRelay["route"]!["auto_detect_interface"]!.GetValue<bool>(), "relay detects the adapter when no physical interface was found");
var resolvedRelay = JsonNode.Parse(SingBoxRelay.Build(new[] { (tuicServer, 10809) },
    resolvedAddress: _ => "203.0.113.10"))!;
Check(resolvedRelay["outbounds"]![0]!["server"]!.ToString() == "203.0.113.10"
    && resolvedRelay["outbounds"]![0]!["tls"]!["server_name"]!.ToString() == "example.com"
    && tuicServer.Address == "vpn.example.com", "relay pins the resolved address without changing TLS identity or the saved server");
Check(CoreManifest.All.All(p => !p.Executable.Contains("sing", StringComparison.OrdinalIgnoreCase) && !p.Executable.Contains("xray", StringComparison.OrdinalIgnoreCase)), "core files carry neutral names");
Check(XrayRunner.XrayPath.EndsWith(CoreFiles.Proxy) && XrayRunner.SingBoxPath.EndsWith(CoreFiles.Tun), "runner looks for the renamed cores");
Check(await ServerWatchdog.TunnelProbe(() => null, () => "http://127.0.0.1/")("h", 1, CancellationToken.None), "tunnel probe stays quiet when nothing is running");
Check(!await ServerWatchdog.TunnelProbe(() => 1, () => "http://127.0.0.1/")("h", 1, CancellationToken.None), "tunnel probe fails when the proxy does not answer");
var buffer = new LineBuffer(3);
for (var i = 1; i <= 5; i++) buffer.Add("l" + i);
var (c1, l1) = buffer.ReadFrom(0);
Check(c1 == 5 && string.Join(",", l1) == "l3,l4,l5", "line buffer keeps last 3");
var (c2, l2) = buffer.ReadFrom(4);
Check(c2 == 5 && string.Join(",", l2) == "l5", "line buffer cursor");
Check(buffer.ReadFrom(99).Lines.Count == 0, "line buffer cursor beyond end");

var log = new List<string>();
var runner = new FakeRunner();
var owner = new FakeOwner();
var tun = new TunSupervisor(runner, owner, log.Add);
var ks = new FakeKill();
var left = false;
var dispatcher = new ServiceDispatcher(tun, ks, () => left, "C:\\x\\Tunnelka.exe", log.Add);

var ping = dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.Ping }, 1);
Check(ping.Ok && ping.ServiceExe == "C:\\x\\Tunnelka.exe" && ping.Protocol == ServiceConstants.ProtocolVersion, "ping");
Check(!dispatcher.Handle(new ServiceRequest { Command = "format-c" }, 1).Ok, "unknown command rejected");
var bad = dispatcher.Handle(Start(r => r.SocksPort = 5), 1);
Check(!bad.Ok && !runner.Started, "bad request does not start core");
var good = dispatcher.Handle(Start(), 42);
Check(good.Ok && runner.Started && good.TunRunning && owner.Pid == 42, "good request starts core and watches owner");
Check(runner.Config!.Contains("\"type\": \"tun\""), "core got built config");
runner.Emit("line1"); runner.Emit("line2");
var st = dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.Status, Cursor = good.Cursor }, 42);
Check(st.Lines.Count == 2 && st.Lines[0] == "line1", "status returns new lines");
var st2 = dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.Status, Cursor = st.Cursor }, 42);
Check(st2.Lines.Count == 0, "status returns nothing twice");
owner.Exit();
Check(!runner.Running && !tun.IsRunning, "owner exit stops tun");
dispatcher.Handle(Start(), 43);
Check(runner.Running, "tun restarts");
dispatcher.Handle(Start(), 44);
owner.ExitStale();
Check(runner.Running, "stale owner exit does not stop new tun");
Check(dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.TunStop }, 44).Ok && !runner.Running, "tun-stop");
runner.FailFast = true;
var failed = dispatcher.Handle(Start(), 45);
Check(!failed.Ok && failed.Error!.Contains("exited"), "immediate exit reported");
runner.FailFast = false;
Check(dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.KillSwitchOn }, 1).KillSwitchOn && ks.IsEngaged, "kill switch on");
Check(!dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.KillSwitchOff }, 1).KillSwitchOn && !ks.IsEngaged, "kill switch off");
left = true;
Check(dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.Status }, 1).KillSwitchOn, "left-over kill switch reported");
ks.Fail = true; left = false;
Check(!dispatcher.Handle(new ServiceRequest { Command = ServiceCommand.KillSwitchOn }, 1).Ok, "kill switch failure reported");

var name = "tk-test-" + Environment.ProcessId;
var self = Environment.ProcessPath!;
var server = new PipeServer(name, new PlainFactory(name), new Verifier(true), new ServiceDispatcher(tun, ks, () => false, self, log.Add), log.Add);
server.Start();
var client = new ServiceClient(name, () => self);
Check(client.IsAvailable, "client sees service over pipe");
var wrong = new ServiceClient(name, () => "/other/app");
Check(!wrong.IsAvailable, "client rejects service with other path");
var reply = client.Send(Start());
Check(reply is { Ok: true, TunRunning: true }, "pipe: tun-start");
var back = new ServiceTunBackend(client);
var lines = new List<string>();
back.Output += lines.Add;
var exited = new ManualResetEventSlim();
back.Exited += exited.Set;
back.Start(new TunParameters(10808, "example.com", null, new RoutingSettings(), "abcd1234", "secretpass99"));
Check(back.IsRunning, "backend running");
runner.Emit("from-core");
Thread.Sleep(1300);
Check(lines.Contains("from-core"), "backend relays lines");
runner.Crash();
Check(exited.Wait(3000) && !back.IsRunning, "backend reports exit");
back.Stop();
var missing = new ServiceClient("tk-nothing-" + Environment.ProcessId, () => self);
Check(!missing.IsAvailable && missing.Send(new ServiceRequest { Command = "ping" }) == null, "no service: not available, no hang");

var hostile = new PipeServer(name + "x", new PlainFactory(name + "x"), new Verifier(false), new ServiceDispatcher(tun, ks, () => false, self, log.Add), log.Add);
hostile.Start();
Check(new ServiceClient(name + "x", () => self).Send(new ServiceRequest { Command = "ping" }) is null or { Ok: false }, "untrusted peer gets nothing");
using (var raw = new NamedPipeClientStream(".", name, PipeDirection.InOut))
{
    raw.Connect(1000);
    var junk = System.Text.Encoding.UTF8.GetBytes("{not json\n");
    raw.Write(junk, 0, junk.Length);
    var sr = new StreamReader(raw);
    Check((sr.ReadLine() ?? "").Contains("bad request"), "garbage gets bad request");
}
Check(client.Send(new ServiceRequest { Command = "ping" }) is { Ok: true }, "server survives garbage");

if (OperatingSystem.IsWindows() && System.Security.Principal.WindowsIdentity.GetCurrent().Groups!.Contains(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.InteractiveSid, null)))
{
    var wname = "tk-win-" + Environment.ProcessId;
    var wdispatch = new ServiceDispatcher(tun, ks, () => false, self, log.Add);
    var wserver = new PipeServer(wname, new WindowsPipeFactory(wname), new WindowsPeerVerifier(self), wdispatch, log.Add);
    wserver.Start();
    var wclient = new ServiceClient(wname, () => self);
    Check(wclient.IsAvailable, "windows: secured pipe and peer check accept the app");
    var second = false;
    try { using var dup = new WindowsPipeFactory(wname).Create(true); }
    catch (Exception) { second = true; }
    Check(second, "windows: second first-instance pipe is refused");
    wserver.Dispose();

    var foreign = new PipeServer(wname + "f", new WindowsPipeFactory(wname + "f"), new WindowsPeerVerifier(@"C:\Windows\notepad.exe"), wdispatch, log.Add);
    foreign.Start();
    Check(new ServiceClient(wname + "f", () => self).Send(new ServiceRequest { Command = "ping" }) is null or { Ok: false }, "windows: other program path is rejected");
    foreign.Dispose();

    var dir = Path.Combine(Path.GetTempPath(), "tk-secure-" + Environment.ProcessId);
    SecureDirectory.Ensure(dir);
    var rules = new DirectoryInfo(dir).GetAccessControl();
    Check(rules.AreAccessRulesProtected, "windows: data folder does not inherit user access");
    rules.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
        System.Security.Principal.WindowsIdentity.GetCurrent().User!,
        System.Security.AccessControl.FileSystemRights.FullControl,
        System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
        System.Security.AccessControl.PropagationFlags.None,
        System.Security.AccessControl.AccessControlType.Allow));
    new DirectoryInfo(dir).SetAccessControl(rules);
    Directory.Delete(dir, true);
}

{
    var w = new LossWindow();
    for (var i = 0; i < 9; i++) w.Add(false);
    Check(w.Percent == 0, "loss: below minimum samples shows 0");
    w.Add(false);
    Check(w.Percent == 100, "loss: 10 of 10 lost is 100");
    w.Clear();
    for (var i = 0; i < 50; i++) w.Add(i != 0);
    Check(w.Percent == 2, "loss: 1 of 50 is 2 percent");
    w.Add(true);
    Check(w.Count == 50 && w.Percent == 0, "loss: old lost probe leaves the window");
    for (var i = 0; i < 3; i++) w.Add(false);
    Check(w.Percent == 6, "loss: 3 of 50 is 6 percent");
    for (var i = 0; i < 50; i++) w.Add(true);
    Check(w.Percent == 0, "loss: recovers to 0");
}
{
    var calls = 0;
    var seen = new List<int>();
    var probe = new LossProbe(() => ("h", 1), async (_, _, _) => { await Task.Yield(); return Interlocked.Increment(ref calls) % 5 != 0; }, 2);
    probe.Measured += seen.Add;
    probe.Start();
    await Task.Delay(600);
    probe.Stop();
    Check(seen.Count > 0 && seen.Contains(20), "loss probe: every fifth lost gives 20 percent");
    var after = seen.Count;
    await Task.Delay(100);
    Check(seen.Count == after && !probe.IsRunning, "loss probe: stops reporting after Stop");
}
{
    var none = 0;
    var probe = new LossProbe(() => null, (_, _, _) => { none++; return Task.FromResult(true); }, 2);
    probe.Start();
    await Task.Delay(100);
    probe.Stop();
    Check(none == 0, "loss probe: no target means no probes");
}
{
    var host = "a";
    var seen = new List<int>();
    var probe = new LossProbe(() => (host, 1), (h, _, _) => Task.FromResult(h == "a" ? false : true), 2);
    probe.Measured += seen.Add;
    probe.Start();
    await Task.Delay(300);
    var lossy = seen.Count > 0 && seen[^1] == 100;
    host = "b";
    await Task.Delay(300);
    probe.Stop();
    Check(lossy && seen[^1] == 0, "loss probe: switching server resets the window");
}
{
    var seen = new List<int>();
    var probe = new LossProbe(() => ("h", 1), (_, _, _) => throw new InvalidOperationException(), 2);
    probe.Measured += seen.Add;
    probe.Start();
    await Task.Delay(300);
    probe.Stop();
    Check(seen.Count > 0 && seen[^1] == 100, "loss probe: probe errors count as lost");
}
{
    using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    var seen = new List<int>();
    var probe = new LossProbe(() => ("127.0.0.1", port));
    probe.Measured += seen.Add;
    probe.Start();
    await Task.Delay(2500);
    probe.Stop();
    Check(seen.Count == 0 || seen[^1] == 0, "loss probe: real tcp to open port is 0");
}

var appLog = new AppLog();
for (var i = 0; i < 400; i++) appLog.Write("line " + i);
var recentLines = appLog.Recent();
Check(recentLines.Count == 300 && recentLines[299].EndsWith("line 399"), "log keeps the last 300 lines");


var routeServer = new ProxyServer { Protocol = "vless", Address = "vpn.example.com", Port = 443, Secret = "11111111-1111-1111-1111-111111111111", Network = "tcp", Security = "reality", PublicKey = "x", ShortId = "ab", Sni = "example.com" };
var pinnedXray = JsonNode.Parse(XrayConfigBuilder.Build(routeServer, new RoutingSettings(), true, "Ethernet"))!;
Check(pinnedXray["outbounds"]![0]!["streamSettings"]!["sockopt"]!["interface"]!.ToString() == "Ethernet", "VLESS outbound stays on the physical adapter under TUN");
var ssOutbound = XrayConfigBuilder.Outbound(new ProxyServer { Protocol = "ss", Address = "vpn.example.com", Port = 443, Method = "aes-256-gcm", Secret = "test" }, "proxy", 10810);
XrayConfigBuilder.BindOutbound(ssOutbound, "Ethernet");
Check(ssOutbound["streamSettings"]!["sockopt"]!["interface"]!.ToString() == "Ethernet", "Shadowsocks outbound can use the physical adapter");
var localRelayOutbound = XrayConfigBuilder.Outbound(tuicServer, "proxy", 10810);
XrayConfigBuilder.BindOutbound(localRelayOutbound, "Ethernet");
Check(localRelayOutbound["streamSettings"] == null, "local relay traffic stays on loopback");
var listedRouting = new RoutingSettings { ListMode = RoutingMode.VpnForListed, Rules = { new RoutingRule { Value = "process:chrome.exe" }, new RoutingRule { Value = "domain:ya.ru" } } };
string Final(RoutingSettings r) { var rules = JsonNode.Parse(XrayConfigBuilder.Build(routeServer, r))!["routing"]!["rules"]!.AsArray(); var last = rules[rules.Count - 1]!; return last["outboundTag"]!.ToString() + "/" + (last["network"]?.ToString() ?? "-"); }
LocalAccess.Renew(true);
var guarded = JsonNode.Parse(XrayConfigBuilder.Build(routeServer, new RoutingSettings(), true))!["inbounds"]!.AsArray();
Check(guarded[0]!["settings"]!["auth"]!.ToString() == "password" && guarded[1]!["settings"]!["accounts"] != null, "xray inbounds are protected in tun mode");
var openProxy = JsonNode.Parse(XrayConfigBuilder.Build(routeServer, new RoutingSettings(), false))!["inbounds"]!.AsArray();
Check(openProxy[0]!["settings"]!["auth"]!.ToString() == "password" && openProxy[1]!["settings"]!["accounts"] == null, "http inbound stays open in proxy mode");
Check(Final(listedRouting) == "direct/tcp,udp", "proxy mode, VPN for listed: everything else goes direct");
var forTun = XrayRoutingPolicy.For(true, listedRouting);
Check(forTun.Rules.Count == 0 && forTun.EffectiveMode == RoutingMode.AllVpn, "TUN: xray gets no split rules");
Check(!Final(forTun).StartsWith("direct/tcp,udp"), "TUN: xray sends everything it receives to VPN");
Check(ReferenceEquals(XrayRoutingPolicy.For(false, listedRouting), listedRouting), "proxy mode keeps the user's rules");
var directRouting = new RoutingSettings { ListMode = RoutingMode.DirectForListed, Rules = { new RoutingRule { Value = "domain:ya.ru" } } };
Check(XrayRoutingPolicy.For(true, directRouting).Rules.Count == 0, "TUN with direct list: split done only by sing-box");
var tunJson = TunConfigBuilder.Build(10808, listedRouting, "vpn.example.com", null);
var tunRoute = JsonNode.Parse(tunJson)!["route"]!;
Check(tunRoute["final"]!.ToString() == "direct", "sing-box: everything else direct");
Check(tunJson.Contains("\"outbound\": \"proxy\"") && tunJson.Contains("chrome.exe") && tunJson.Contains("ya.ru"), "sing-box: listed items go to VPN");
var tunDns = JsonNode.Parse(tunJson)!["dns"]!;
Check(tunDns["final"]!.ToString() == "local", "dns: VPN for listed - unlisted apps resolve locally");
var dnsRules = tunDns["rules"]!.AsArray();
Check(dnsRules.Any(r => r!["server"]!.ToString() == "remote" && r["process_name"] != null), "dns: listed app resolves through VPN");
var directDns = JsonNode.Parse(TunConfigBuilder.Build(10808, directRouting, "vpn.example.com", null))!["dns"]!;
Check(directDns["final"]!.ToString() == "remote" && directDns["rules"]!.AsArray().Any(r => r!["server"]!.ToString() == "local" && r["domain_suffix"] != null), "dns: direct list resolves locally, rest through VPN");

var splitLink = routeServer.Link.Length > 0 ? routeServer.Link : "vless://split-example";
var splitRouting = new RoutingSettings { ListMode = RoutingMode.DirectForListed, Rules =
{
    new RoutingRule { Value = "process:discord.exe", ServerLink = splitLink },
    new RoutingRule { Value = "domain:avito.ru", Action = RoutingRule.Proxy },
    new RoutingRule { Value = "process:game.exe" }
} };
var splitPorts = new Dictionary<string, int> { [splitLink] = 22001 };
var splitTun = JsonNode.Parse(TunConfigBuilder.Build(10808, splitRouting, "vpn.example.com", null, "user12345", "password1234567890abcdef", splitPorts))!;
var splitRouteRules = splitTun["route"]!["rules"]!.AsArray();
Check(splitRouteRules.Any(r => r?["process_name"]?.ToJsonString().Contains("discord.exe") == true && r["outbound"]?.ToString() == TunConfigBuilder.SplitTag(splitLink)), "split process uses its assigned location");
Check(splitRouteRules.Any(r => r?["domain_suffix"]?.ToJsonString().Contains("avito.ru") == true && r["outbound"]?.ToString() == "proxy"), "current location overrides direct-list mode");
Check(splitRouteRules.Any(r => r?["process_name"]?.ToJsonString().Contains("game.exe") == true && r["outbound"]?.ToString() == "direct"), "unassigned process keeps the original routing mode");
Check(splitTun["dns"]!["servers"]!.AsArray().Any(s => s?["tag"]?.ToString() == "dns-" + TunConfigBuilder.SplitTag(splitLink)), "split location has its own DNS detour");
var allVpnSplit = new RoutingSettings { ListMode = RoutingMode.AllVpn, Rules = { new RoutingRule { Value = "domain:example.org", ServerLink = splitLink } } };
Check(JsonNode.Parse(TunConfigBuilder.Build(10808, allVpnSplit, "vpn.example.com", null, splitPorts: splitPorts))!["route"]!["rules"]!.AsArray().Any(r => r?["domain_suffix"]?.ToJsonString().Contains("example.org") == true), "split override works while all other traffic uses VPN");
var missingSplit = JsonNode.Parse(TunConfigBuilder.Build(10808, allVpnSplit, "vpn.example.com", null))!;
Check(missingSplit["route"]!["rules"]!.AsArray().Any(r => r?["outbound"]?.ToString() == "block")
    && missingSplit["dns"]!["rules"]!.AsArray().Any(r => r?["action"]?.ToString() == "reject"), "missing location blocks traffic and DNS");
var splitXray = JsonNode.Parse(XrayConfigBuilder.Build(routeServer, new RoutingSettings(), true, "Ethernet", new[] { (routeServer, 22001, 22002) }))!;
Check(splitXray["inbounds"]!.AsArray().Any(i => i?["port"]?.ToString() == "22001")
    && splitXray["routing"]!["rules"]!.AsArray().Any(r => r?["outboundTag"]?.ToString() == "split-0"), "xray exposes a separate protected exit for a split location");
var isolatedSplitCore = JsonNode.Parse(XrayConfigBuilder.Build(routeServer, new RoutingSettings(), true, "Ethernet",
    new[] { (routeServer, 22003, 22004) }, 22001, 22002, 22005, 22006))!;
Check(isolatedSplitCore["inbounds"]!.AsArray().Any(i => i?["port"]?.ToString() == "22001")
    && isolatedSplitCore["inbounds"]!.AsArray().Any(i => i?["port"]?.ToString() == "22003")
    && isolatedSplitCore["metrics"]!["listen"]!.ToString().EndsWith(":22005"), "split exits can run in a separate Xray process without main port conflicts");
Check(Valid(Start(r => { r.Rules[0].ServerLink = splitLink; r.SplitPorts[splitLink] = 22001; })), "service accepts a split route and its local port");
Check(!Valid(Start(r => { r.Rules[0].ServerLink = splitLink; r.Rules[0].Action = RoutingRule.Direct; })), "service rejects conflicting route targets");
Check(!Valid(Start(r => { r.Rules[0].ServerLink = splitLink; r.SplitPorts[splitLink] = r.SocksPort; })), "service rejects a split port that conflicts with the main exit");
var splitRequest = Start(r => { r.Rules[0].ServerLink = splitLink; r.SplitPorts[splitLink] = 22001; });
var splitWire = System.Text.Json.JsonSerializer.Deserialize<ServiceRequest>(System.Text.Json.JsonSerializer.Serialize(splitRequest))!;
Check(splitWire.Rules[0].ServerLink == splitLink && splitWire.SplitPorts[splitLink] == 22001, "split destination survives the service message");

Check(new Tunnelka.Storage.AppData().AutoSwitch, "auto-switch is on by default");
Check(System.Text.Json.JsonSerializer.Deserialize<Tunnelka.Storage.AppData>("{\"KillSwitch\":true}")!.AutoSwitch, "old settings without the field keep auto-switch on");
Check(!System.Text.Json.JsonSerializer.Deserialize<Tunnelka.Storage.AppData>("{\"AutoSwitch\":false}")!.AutoSwitch, "auto-switch can be turned off");

Check(PingOrder.Delay(0) == 0 && PingOrder.Delay(3) == 3 * PingOrder.StepMs, "ping starts are spaced in list order");
Check(PingOrder.Delay(100000) == PingOrder.MaxMs, "ping spacing is capped");
using (var stalledProxy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
{
    stalledProxy.Start();
    var pending = stalledProxy.AcceptTcpClientAsync();
    var port = ((System.Net.IPEndPoint)stalledProxy.LocalEndpoint).Port;
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var pingResult = await RealPinger.Measure(port, PingTarget.Url, 250);
    Check(pingResult.DelayMs == -1 && pingResult.Failure == PingFailure.Timeout
        && timer.Elapsed < TimeSpan.FromSeconds(1), "ping retries share one timeout budget and report timeout");
    if (pending.IsCompletedSuccessfully)
        pending.Result.Dispose();
}
using (var failingProxy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
{
    failingProxy.Start();
    var port = ((System.Net.IPEndPoint)failingProxy.LocalEndpoint).Port;
    var replies = Task.Run(async () =>
    {
        using var connection = await failingProxy.AcceptTcpClientAsync();
        var stream = connection.GetStream();
        var buffer = new byte[1024];
        await stream.ReadAsync(buffer);
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
            "HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
    });
    var pingResult = await RealPinger.Measure(port, "http://example.test/", 1500);
    await replies.WaitAsync(TimeSpan.FromSeconds(3));
    Check(pingResult.Failure == PingFailure.HttpStatus && pingResult.Detail == "503",
        "HTTP test failure keeps its status code");
}
using (var backupProxy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
{
    backupProxy.Start();
    var port = ((System.Net.IPEndPoint)backupProxy.LocalEndpoint).Port;
    var replies = Task.Run(async () =>
    {
        var connections = new List<Task>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var connection = await backupProxy.AcceptTcpClientAsync();
            connections.Add(Task.Run(async () =>
            {
                using (connection)
                {
                    var stream = connection.GetStream();
                    var buffer = new byte[1024];
                    var length = await stream.ReadAsync(buffer);
                    var request = System.Text.Encoding.ASCII.GetString(buffer, 0, length);
                    var status = request.Contains("backup.test") ? "204 No Content" : "503 Service Unavailable";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                }
            }));
        }
        await Task.WhenAll(connections);
    });
    var pingResult = await RealPinger.Measure(port,
        new[] { "http://primary.test/generate_204", "http://backup.test/generate_204" }, 1500);
    await replies.WaitAsync(TimeSpan.FromSeconds(3));
    Check(pingResult.DelayMs >= 0 && pingResult.Source == "backup.test",
        "fallback URL returns a real proxy request time and its source");
}
using (var slowProxy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
{
    slowProxy.Start();
    var port = ((System.Net.IPEndPoint)slowProxy.LocalEndpoint).Port;
    var slowRequests = 0;
    var replies = Task.Run(async () =>
    {
        var connections = new List<Task>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var connection = await slowProxy.AcceptTcpClientAsync();
            connections.Add(Task.Run(async () =>
            {
                using (connection)
                {
                    var stream = connection.GetStream();
                    var buffer = new byte[1024];
                    var length = await stream.ReadAsync(buffer);
                    var request = System.Text.Encoding.ASCII.GetString(buffer, 0, length);
                    if (request.Contains("slow.test") && Interlocked.Increment(ref slowRequests) == 1)
                        await Task.Delay(1300);
                    var status = request.Contains("slow.test") ? "204 No Content" : "503 Service Unavailable";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                }
            }));
        }
        await Task.WhenAll(connections);
    });
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var pingResult = await RealPinger.Measure(port,
        new[] { "http://slow.test/generate_204", "http://failed.test/generate_204" }, 2400);
    await replies.WaitAsync(TimeSpan.FromSeconds(3));
    Check(timer.ElapsedMilliseconds >= 1250 && pingResult.DelayMs >= 0
        && pingResult.DelayMs < 1200 && pingResult.Source == "slow.test",
        "a slow working location keeps the full timeout and reports a warm repeat request");
}
var retryServers = Enumerable.Range(0, 6).Select(i => new ProxyServer { Name = $"retry-{i}" }).ToArray();
var retryResults = retryServers.ToDictionary(server => server,
    server => server == retryServers[0] ? PingResult.Success(42)
        : server == retryServers[1] ? PingResult.Failed(PingFailure.Configuration)
        : server == retryServers[2] ? PingResult.Failed(PingFailure.CoreStart)
        : server == retryServers[3] ? PingResult.Failed(PingFailure.Unexpected)
        : PingResult.Failed(PingFailure.Timeout));
var retryCalls = new System.Collections.Concurrent.ConcurrentBag<ProxyServer>();
var activeRetries = 0;
var peakRetries = 0;
await RealPinger.RetryFailed(retryServers, retryResults, async server =>
{
    retryCalls.Add(server);
    var active = Interlocked.Increment(ref activeRetries);
    peakRetries = Math.Max(peakRetries, active);
    await Task.Delay(20);
    Interlocked.Decrement(ref activeRetries);
    return PingResult.Success(50);
});
Check(retryCalls.Count == 3 && !retryCalls.Contains(retryServers[0])
    && !retryCalls.Contains(retryServers[4]) && !retryCalls.Contains(retryServers[5])
    && retryResults[retryServers[1]].DelayMs >= 0 && retryResults[retryServers[2]].DelayMs >= 0
    && retryResults[retryServers[3]].DelayMs >= 0 && peakRetries <= 5,
    "startup failures retry individually while network timeouts do not extend the scan");
var pingOrderSettings = new Settings(appLog);
pingOrderSettings.Data.Profiles.Clear();
pingOrderSettings.Data.Servers.Clear();
pingOrderSettings.Data.Profiles.Add(new SubscriptionInfo { Url = "https://a" });
pingOrderSettings.Data.Profiles.Add(new SubscriptionInfo { Url = "https://b" });
var pa1 = new ProxyServer { Name = "a1", SubscriptionUrl = "https://a" };
var pb1 = new ProxyServer { Name = "b1", SubscriptionUrl = "https://b" };
var pa2 = new ProxyServer { Name = "a2", SubscriptionUrl = "https://a" };
var pl1 = new ProxyServer { Name = "loose" };
pingOrderSettings.Data.Servers.AddRange(new[] { pb1, pl1, pa1, pa2 });
var pingOrderResult = new SubscriptionService(pingOrderSettings, appLog, () => null).InListOrder().Select(s => s.Name).ToArray();
Check(string.Join(",", pingOrderResult) == "a1,a2,b1,loose", "ping all goes provider by provider, top to bottom");

var fcLog = new List<string>();
var fcRunner = new FakeRunner();
var fcOrder = new List<string>();
var fcTun = new TunSupervisor(fcRunner, new FakeOwner(), fcLog.Add, () => { fcOrder.Add(fcRunner.Started ? "after" : "before"); return new List<string> { "C:\\Happ\\sing-box.exe" }; });
fcTun.Start(new TunParameters(10808, "vpn.example.com", null, new RoutingSettings(), "user12345", "password1234567890abcdef"), 7);
Check(fcOrder.SequenceEqual(new[] { "before" }) && fcRunner.Started, "service closes other VPN cores before starting TUN");
Check(fcTun.Read(0).Lines.Any(l => l.Contains("Happ")), "closed cores are reported to the app log");
var fcFailRunner = new FakeRunner();
var fcFailTun = new TunSupervisor(fcFailRunner, new FakeOwner(), fcLog.Add, () => throw new InvalidOperationException("denied"));
fcFailTun.Start(new TunParameters(10808, "vpn.example.com", null, new RoutingSettings(), "user12345", "password1234567890abcdef"), 7);
Check(fcFailRunner.Started, "failure to close other cores does not block TUN");

var savedRouting = new Tunnelka.Storage.AppData();
savedRouting.Routing.ListMode = RoutingMode.DirectForListed;
savedRouting.Routing.Rules.Add(new RoutingRule { Value = "process:discord.exe", ServerLink = splitLink });
savedRouting.Routing.Rules.Add(new RoutingRule { Value = "domain:avito.ru", Action = RoutingRule.Proxy });
savedRouting.Routing.Rules.Add(new RoutingRule { Value = "process:game.exe", Action = RoutingRule.Direct });
var reloadedRouting = System.Text.Json.JsonSerializer.Deserialize<Tunnelka.Storage.AppData>(
    System.Text.Json.JsonSerializer.Serialize(savedRouting))!;
Tunnelka.Storage.AppStorage.MigrateRouting(reloadedRouting);
Check(reloadedRouting.Routing.ListMode == RoutingMode.DirectForListed
    && reloadedRouting.Routing.Rules.Count == 3
    && reloadedRouting.Routing.Rules[0].ServerLink == splitLink
    && reloadedRouting.Routing.Rules[1].Action == RoutingRule.Proxy
    && reloadedRouting.Routing.Rules[2].Action == RoutingRule.Direct,
    "current routing and split locations survive reload");
var legacyRouting = new Tunnelka.Storage.AppData();
legacyRouting.Routing.LegacyEnabled = true;
legacyRouting.Routing.Rules.Add(new RoutingRule { Value = "process:game.exe", Action = RoutingRule.Direct });
Tunnelka.Storage.AppStorage.MigrateRouting(legacyRouting);
Check(legacyRouting.Routing.ListMode == RoutingMode.DirectForListed
    && legacyRouting.Routing.Rules.Count == 1
    && legacyRouting.Routing.Rules[0].Action == null
    && legacyRouting.Routing.LegacyEnabled == null,
    "legacy routing still migrates");
Check(new Tunnelka.Storage.AppData().SendHwid
    && !System.Text.Json.JsonSerializer.Deserialize<Tunnelka.Storage.AppData>("{\"SendHwid\":false}")!.SendHwid,
    "HWID sharing defaults on and can be disabled in saved settings");

var deviceTestPath = Path.Combine(Path.GetTempPath(), "tunnelka-device-test-" + Guid.NewGuid().ToString("N"), "device-id.dat");
try
{
    var firstId = DeviceInfo.LoadOrCreateHwid(deviceTestPath);
    var devReq = new HttpRequestMessage();
    DeviceInfo.Apply(devReq.Headers, firstId);
    Check(devReq.Headers.Count() == 3
        && devReq.Headers.GetValues("x-hwid").Single() == firstId
        && firstId.Length == 32 && firstId.All(Uri.IsHexDigit)
        && devReq.Headers.GetValues("x-device-os").Single() == DeviceInfo.Platform
        && devReq.Headers.GetValues("x-device-model").Single() == DeviceInfo.Platform,
        "subscription headers contain a stable opaque ID and a generic platform name");
    Check(!devReq.Headers.Contains("x-ver-os")
        && DeviceInfo.UserAgent.StartsWith("Tunnelka/", StringComparison.Ordinal),
        "subscription requests omit OS version and use the Tunnelka user agent");

    Check(firstId == DeviceInfo.LoadOrCreateHwid(deviceTestPath), "device ID survives another load");
    if (OperatingSystem.IsWindows())
        Check(!System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(deviceTestPath)).Contains(firstId), "device ID is protected on disk");
    var disabledReq = new HttpRequestMessage();
    DeviceInfo.Apply(disabledReq.Headers, false);
    Check(!disabledReq.Headers.Contains("x-hwid") && disabledReq.Headers.Contains("x-device-os"),
        "disabled HWID omits the identifier");
}
finally
{
    Directory.Delete(Path.GetDirectoryName(deviceTestPath)!, true);
}

var publishedAt = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
Check(UpdateService.DelayUntilOffer(publishedAt, publishedAt.AddMinutes(14)) == TimeSpan.FromMinutes(1)
    && UpdateService.DelayUntilOffer(publishedAt, publishedAt.AddMinutes(15)) == TimeSpan.Zero,
    "update offer waits 15 minutes after release publication");

if (OperatingSystem.IsWindows())
{
    var signals = 0;
    var signalName = "Local\\Tunnelka.TestRestore." + Guid.NewGuid().ToString("N");
    using var restoreSignal = new SingleInstanceSignal(() => Interlocked.Increment(ref signals), signalName);
    Check(SingleInstanceSignal.TrySend(signalName) && SpinWait.SpinUntil(() => Volatile.Read(ref signals) == 1, 2000),
        "second launch signals the running instance to restore");
}

Console.WriteLine(fails == 0 ? "ALL OK" : fails + " FAILED");
return fails == 0 ? 0 : 1;


sealed class FakeRunner : ICoreRunner
{
    public event Action<string>? Output;
    public event Action? Exited;
    public bool Started, Running, FailFast;
    public string? Config;
    public bool IsRunning => Running;
    public int? ExitCode => Running ? null : 1;
    public bool WaitForExit(int ms) => FailFast ? true : !Running;
    public void Start(string json) { Config = json; Started = true; Running = !FailFast; }
    public void Stop() { Running = false; }
    public void Emit(string line) => Output?.Invoke(line);
    public void Crash() { Running = false; Exited?.Invoke(); }
    public void Dispose() { }
}
sealed class FakeOwner : IOwnerMonitor
{
    public int Pid;
    private Action? _on;
    private Action? _old;
    public IDisposable Watch(int pid, Action onExit) { Pid = pid; _old = _on; _on = onExit; return new Noop(); }
    public void Exit() => _on?.Invoke();
    public void ExitStale() => _old?.Invoke();
    sealed class Noop : IDisposable { public void Dispose() { } }
}
sealed class FakeKill : IKillSwitchEngine
{
    public bool IsEngaged { get; private set; }
    public bool Fail;
    public bool Engage() { if (Fail) return false; IsEngaged = true; return true; }
    public void Release() => IsEngaged = false;
}
sealed class PlainFactory : IPipeFactory
{
    private readonly string _n;
    public PlainFactory(string n) { _n = n; }
    public NamedPipeServerStream Create(bool first) => new(_n, PipeDirection.InOut, 16, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
}
sealed class Verifier : IPeerVerifier
{
    private readonly bool _ok;
    public Verifier(bool ok) { _ok = ok; }
    public bool TryGetTrustedProcess(NamedPipeServerStream pipe, out int processId) { processId = 77; return _ok; }
}
