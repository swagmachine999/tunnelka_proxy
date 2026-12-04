using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Tunnelka.Models;

namespace Tunnelka.Services;

public static class XrayConfigBuilder
{
    public const int PreferredSocksPort = 10808;

    public static int SocksPort { get; private set; } = PreferredSocksPort;
    public static int HttpPort { get; private set; } = PreferredSocksPort + 1;
    public static int MetricsPort { get; private set; } = PreferredSocksPort + 5;
    public static int RelayPort { get; private set; } = PreferredSocksPort + 2;

    public static void ChoosePorts()
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var start = Random.Shared.Next(20000, 48000);
            if (IsFree(start) && IsFree(start + 1) && IsFree(start + 2) && IsFree(start + 5))
            {
                SocksPort = start;
                HttpPort = start + 1;
                RelayPort = start + 2;
                MetricsPort = start + 5;
                return;
            }
        }
    }

    public static bool IsFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public static string Build(ProxyServer server, RoutingSettings routing, bool protectHttp = false, string? physicalInterface = null,
        IReadOnlyList<(ProxyServer Server, int SocksPort, int RelayPort)>? splitServers = null,
        int? primarySocksPort = null, int? httpPort = null, int? metricsPort = null, int? primaryRelayPort = null)
    {
        var proxyPath = ProviderOutbounds.BuildPath(server, "proxy", primaryRelayPort ?? RelayPort, physicalInterface, true);
        var routingRules = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "field",
                ["ip"] = new JsonArray("127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"),
                ["outboundTag"] = "direct"
            }
        };

        foreach (var rule in routing.ActiveRules)
            routingRules.Add(RuleNode(rule, routing, proxyPath));

        if (routing.Final == RoutingRule.Direct)
            routingRules.Add(new JsonObject { ["type"] = "field", ["network"] = "tcp,udp", ["outboundTag"] = "direct" });
        else if (proxyPath.Balanced)
            routingRules.Add(new JsonObject { ["type"] = "field", ["network"] = "tcp,udp", ["balancerTag"] = proxyPath.RouteTag });

        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning", ["access"] = "none" },
            ["stats"] = new JsonObject(),
            ["metrics"] = new JsonObject { ["tag"] = "metrics", ["listen"] = $"127.0.0.1:{metricsPort ?? MetricsPort}" },
            ["policy"] = new JsonObject
            {
                ["system"] = new JsonObject
                {
                    ["statsInboundUplink"] = true,
                    ["statsInboundDownlink"] = true,
                    ["statsOutboundUplink"] = true,
                    ["statsOutboundDownlink"] = true
                }
            },
            ["inbounds"] = new JsonArray
            {
                Inbound("socks-in", "socks", primarySocksPort ?? SocksPort, SocksSettings()),
                Inbound("http-in", "http", httpPort ?? HttpPort, protectHttp ? HttpSettings() : new JsonObject())
            },
            ["outbounds"] = new JsonArray(),
            ["routing"] = new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = routingRules
            }
        };

        ProviderOutbounds.Attach(config, proxyPath);
        config["outbounds"]!.AsArray().Add(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" });
        config["outbounds"]!.AsArray().Add(new JsonObject { ["tag"] = "block", ["protocol"] = "blackhole" });

        if (splitServers != null)
        {
            for (var i = 0; i < splitServers.Count; i++)
            {
                var (splitServer, socksPort, relayPort) = splitServers[i];
                var tag = "split-" + i;
                var splitPath = ProviderOutbounds.BuildPath(splitServer, tag, relayPort, physicalInterface, true);
                config["inbounds"]!.AsArray().Add(Inbound(tag + "-in", "socks", socksPort, SocksSettings()));
                ProviderOutbounds.Attach(config, splitPath);
                routingRules.Insert(i, new JsonObject
                {
                    ["type"] = "field", ["inboundTag"] = new JsonArray(tag + "-in"),
                    [splitPath.Balanced ? "balancerTag" : "outboundTag"] = splitPath.RouteTag
                });
            }
        }

        AttachServerDns(config);

        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = new DefaultJsonTypeInfoResolver() });
    }

    public static void BindOutbound(JsonObject outbound, string? physicalInterface)
    {
        if (physicalInterface == null || outbound["protocol"]?.ToString() == "socks")
            return;

        if (outbound["streamSettings"] is not JsonObject stream)
        {
            stream = new JsonObject();
            outbound["streamSettings"] = stream;
        }
        if (stream["sockopt"] is not JsonObject sockopt)
        {
            sockopt = new JsonObject();
            stream["sockopt"] = sockopt;
        }
        sockopt["interface"] = physicalInterface;
    }

    public static void AttachServerDns(JsonObject config)
    {
        var strategies = config["outbounds"]?.AsArray()
            .Select(outbound => outbound?["streamSettings"]?["sockopt"]?["domainStrategy"]?.ToString())
            .Where(strategy => strategy is "UseIP" or "UseIPv4" or "UseIPv6")
            .ToList();
        if (strategies is not { Count: > 0 })
            return;

        config["dns"] = new JsonObject
        {
            ["servers"] = new JsonArray("https+local://1.1.1.1/dns-query", "https+local://8.8.8.8/dns-query", "localhost"),
            ["queryStrategy"] = strategies.All(strategy => strategy == "UseIPv4") ? "UseIPv4" : "UseIP"
        };
    }

    public static void EnsureServerDnsStrategy(JsonObject outbound)
    {
        var protocol = outbound["protocol"]?.ToString();
        var settings = outbound["settings"] as JsonObject;
        var address = protocol switch
        {
            "hysteria" => settings?["address"]?.ToString(),
            "vless" or "vmess" => (settings?["vnext"] as JsonArray)?.FirstOrDefault()?["address"]?.ToString(),
            "trojan" or "shadowsocks" => (settings?["servers"] as JsonArray)?.FirstOrDefault()?["address"]?.ToString(),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(address) || IPAddress.TryParse(address, out _))
            return;

        if (outbound["streamSettings"] is not JsonObject stream)
        {
            stream = new JsonObject();
            outbound["streamSettings"] = stream;
        }
        if (stream["sockopt"] is not JsonObject sockopt)
        {
            sockopt = new JsonObject();
            stream["sockopt"] = sockopt;
        }
        if (sockopt["dialerProxy"]?.ToString() is { Length: > 0 })
            return;
        if (sockopt["domainStrategy"] is null)
            sockopt["domainStrategy"] = protocol == "hysteria" ? "UseIPv4" : "UseIP";
        if (protocol != "hysteria" && sockopt["domainStrategy"]?.ToString() == "UseIP"
            && sockopt["happyEyeballs"] is null)
            sockopt["happyEyeballs"] = new JsonObject
            {
                ["tryDelayMs"] = 250,
                ["prioritizeIPv6"] = false,
                ["interleave"] = 1,
                ["maxConcurrentTry"] = 4
            };
    }

    private static JsonObject RuleNode(RoutingRule rule, RoutingSettings routing, ProviderOutbounds.Path proxyPath)
    {
        var node = new JsonObject { ["type"] = "field" };
        node[routing.ActionFor(rule) == RoutingRule.Proxy && proxyPath.Balanced ? "balancerTag" : "outboundTag"] =
            routing.ActionFor(rule) == RoutingRule.Proxy ? proxyPath.RouteTag : "direct";
        if (rule.IsProcess)
            node["process"] = new JsonArray(JsonValue.Create(rule.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? rule.Target[..^4] : rule.Target));
        else if (RoutingValues.IsIp(rule.Value))
            node["ip"] = new JsonArray(JsonValue.Create(rule.Value));
        else
            node["domain"] = new JsonArray(JsonValue.Create(rule.Value.Contains(':') ? rule.Value : "domain:" + rule.Value));
        return node;
    }

    private static JsonArray Accounts() =>
        new(new JsonObject { ["user"] = LocalAccess.User, ["pass"] = LocalAccess.Password });

    private static JsonObject SocksSettings()
    {
        var settings = new JsonObject { ["udp"] = true };
        if (LocalAccess.Enabled)
        {
            settings["auth"] = "password";
            settings["accounts"] = Accounts();
        }

        return settings;
    }

    private static JsonObject HttpSettings()
    {
        var settings = new JsonObject();
        if (LocalAccess.Enabled)
            settings["accounts"] = Accounts();
        return settings;
    }

    private static JsonObject Inbound(string tag, string protocol, int port, JsonObject settings) => new()
    {
        ["tag"] = tag,
        ["listen"] = "127.0.0.1",
        ["port"] = port,
        ["protocol"] = protocol,
        ["settings"] = settings,
        ["sniffing"] = new JsonObject
        {
            ["enabled"] = true,
            ["destOverride"] = new JsonArray("http", "tls")
        }
    };

    public static JsonObject Outbound(ProxyServer server, string tag, int relayPort, bool secureRelay = false)
    {
        if (SingBoxRelay.Needs(server))
        {
            var relay = new JsonObject { ["address"] = "127.0.0.1", ["port"] = relayPort };
            if (secureRelay && LocalAccess.Enabled)
                relay["users"] = Accounts();

            return new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "socks",
                ["settings"] = new JsonObject { ["servers"] = new JsonArray(relay) }
            };
        }

        var outbound = new JsonObject
        {
            ["tag"] = tag,
            ["protocol"] = server.Protocol switch { "ss" => "shadowsocks", "hysteria2" => "hysteria", _ => server.Protocol },
            ["settings"] = Settings(server)
        };

        if (server.Protocol != "ss")
            outbound["streamSettings"] = Stream(server);

        return outbound;
    }

    private static JsonObject Settings(ProxyServer s) => s.Protocol switch
    {
        "hysteria2" => new JsonObject
        {
            ["address"] = s.Address,
            ["port"] = s.Port,
            ["version"] = 2
        },
        "vless" => new JsonObject
        {
            ["vnext"] = new JsonArray(new JsonObject
            {
                ["address"] = s.Address,
                ["port"] = s.Port,
                ["users"] = new JsonArray(new JsonObject
                {
                    ["id"] = s.Secret,
                    ["encryption"] = Or(s.Method, "none"),
                    ["flow"] = s.Flow
                })
            })
        },
        "vmess" => new JsonObject
        {
            ["vnext"] = new JsonArray(new JsonObject
            {
                ["address"] = s.Address,
                ["port"] = s.Port,
                ["users"] = new JsonArray(new JsonObject
                {
                    ["id"] = s.Secret,
                    ["alterId"] = 0,
                    ["security"] = Or(s.Method, "auto")
                })
            })
        },
        "trojan" => new JsonObject
        {
            ["servers"] = new JsonArray(new JsonObject
            {
                ["address"] = s.Address,
                ["port"] = s.Port,
                ["password"] = s.Secret
            })
        },
        "ss" => new JsonObject
        {
            ["servers"] = new JsonArray(new JsonObject
            {
                ["address"] = s.Address,
                ["port"] = s.Port,
                ["method"] = s.Method,
                ["password"] = s.Secret
            })
        },
        _ => throw new NotSupportedException(L.F("Протокол {0} не поддерживается", s.Protocol))
    };

    private static JsonObject Stream(ProxyServer s)
    {
        var network = s.Protocol == "hysteria2" ? "hysteria" : s.Network switch
        {
            "" or "raw" => "tcp",
            "splithttp" => "xhttp",
            var other => other
        };

        var stream = new JsonObject
        {
            ["network"] = network,
            ["security"] = s.Security
        };

        switch (network)
        {
            case "hysteria":
                stream["hysteriaSettings"] = new JsonObject { ["version"] = 2, ["auth"] = s.Secret };
                break;
            case "ws":
                stream["wsSettings"] = new JsonObject { ["path"] = Or(s.Path, "/"), ["host"] = s.Host };
                break;
            case "httpupgrade":
                stream["httpupgradeSettings"] = new JsonObject { ["path"] = Or(s.Path, "/"), ["host"] = s.Host };
                break;
            case "xhttp":
                var xhttp = new JsonObject { ["path"] = Or(s.Path, "/"), ["host"] = s.Host, ["mode"] = Or(s.Mode, "auto") };
                if (!string.IsNullOrWhiteSpace(s.XhttpExtra) && s.XhttpExtra != "null")
                    xhttp["extra"] = JsonNode.Parse(s.XhttpExtra) as JsonObject
                        ?? throw new FormatException("Invalid XHTTP extra");
                stream["xhttpSettings"] = xhttp;
                break;
            case "grpc":
                stream["grpcSettings"] = new JsonObject
                {
                    ["authority"] = s.GrpcAuthority,
                    ["serviceName"] = s.ServiceName,
                    ["multiMode"] = s.Mode == "multi",
                    ["idle_timeout"] = 30,
                    ["health_check_timeout"] = 15,
                    ["permit_without_stream"] = true
                };
                break;
            case "tcp" when s.HeaderType == "http":
                stream["tcpSettings"] = new JsonObject
                {
                    ["header"] = new JsonObject
                    {
                        ["type"] = "http",
                        ["request"] = new JsonObject
                        {
                            ["path"] = new JsonArray(Or(s.Path, "/")),
                            ["headers"] = new JsonObject { ["Host"] = new JsonArray(Or(s.Host, s.Address)) }
                        }
                    }
                };
                break;
        }

        if (!string.IsNullOrWhiteSpace(s.FinalMask))
            stream["finalmask"] = JsonNode.Parse(s.FinalMask) ?? throw new FormatException("Empty finalmask");
        else if (s.Protocol == "hysteria2" && s.Obfs.Length > 0)
        {
            if (!s.Obfs.Equals("salamander", StringComparison.OrdinalIgnoreCase) || s.ObfsPassword.Length == 0)
                throw new FormatException("Unsupported Hysteria2 obfuscation");
            stream["finalmask"] = new JsonObject
            {
                ["udp"] = new JsonArray(new JsonObject
                {
                    ["type"] = "salamander",
                    ["settings"] = new JsonObject { ["password"] = s.ObfsPassword }
                })
            };
        }

        if (network != "hysteria")
            stream["sockopt"] = new JsonObject { ["tcpKeepAliveIdle"] = 30, ["tcpKeepAliveInterval"] = 15 };
        else if (!IPAddress.TryParse(s.Address, out _))
            stream["sockopt"] = new JsonObject { ["domainStrategy"] = "UseIPv4" };

        if (s.Security == "tls")
        {
            var tls = new JsonObject
            {
                ["serverName"] = Or(s.Sni, s.Address),
                ["fingerprint"] = Or(s.Fingerprint, "chrome")
            };
            if (s.AllowInsecure)
                tls["allowInsecure"] = true;
            if (s.Alpn.Length > 0 || s.Protocol == "hysteria2")
                tls["alpn"] = new JsonArray(Or(s.Alpn, "h3").Split(',').Select(a => (JsonNode)a.Trim()).ToArray());
            if (s.VerifyPeerCertByName.Length > 0)
                tls["verifyPeerCertByName"] = s.VerifyPeerCertByName;
            if (s.PinnedPeerCertSha256.Length > 0)
                tls["pinnedPeerCertSha256"] = s.PinnedPeerCertSha256;
            stream["tlsSettings"] = tls;
        }
        else if (s.Security == "reality")
        {
            stream["realitySettings"] = new JsonObject
            {
                ["serverName"] = s.Sni,
                ["fingerprint"] = Or(s.Fingerprint, "chrome"),
                ["publicKey"] = s.PublicKey,
                ["shortId"] = s.ShortId,
                ["spiderX"] = s.SpiderX
            };
        }

        return stream;
    }

    private static string Or(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;
}
