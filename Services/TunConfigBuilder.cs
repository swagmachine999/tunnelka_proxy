using System.Text.Json;
using System.Text.Json.Nodes;
using Tunnelka.Models;

namespace Tunnelka.Services;

public static class TunConfigBuilder
{
    public const string InterfaceName = "Tunnelka";
    public const string Address = "172.19.0.1";

    private static readonly string[] DirectProcesses = { CoreFiles.Proxy, CoreFiles.Tun, "Tunnelka.exe" };

    public static string Build(int socksPort, RoutingSettings routing, string serverHost, string? physicalInterface, string? socksUser = null, string? socksPassword = null,
        IReadOnlyDictionary<string, int>? splitPorts = null)
    {
        splitPorts ??= new Dictionary<string, int>();
        var routeRules = new JsonArray
        {
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new JsonObject
            {
                ["process_name"] = new JsonArray(DirectProcesses.Select(p => (JsonNode)p).ToArray()),
                ["outbound"] = "direct"
            },
            new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" }
        };

        foreach (var rule in routing.ActiveRules)
        {
            if (Rule(rule, routing, splitPorts) is { } node)
                routeRules.Add(node);
        }

        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray
                {
                    new JsonObject { ["type"] = "tcp", ["tag"] = "remote", ["server"] = "1.1.1.1", ["detour"] = "proxy" },
                    new JsonObject { ["type"] = "udp", ["tag"] = "local", ["server"] = "77.88.8.8" }
                },
                ["rules"] = DnsRules(serverHost, routing, splitPorts),
                ["final"] = routing.Final == RoutingRule.Direct ? "local" : "remote",
                ["strategy"] = "ipv4_only"
            },
            ["inbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "tun",
                    ["tag"] = "tun-in",
                    ["interface_name"] = InterfaceName,
                    ["address"] = new JsonArray(JsonValue.Create(Address + "/30")),
                    ["mtu"] = 9000,
                    ["auto_route"] = true,
                    ["strict_route"] = true,
                    ["stack"] = "mixed"
                }
            },
            ["outbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "socks",
                    ["tag"] = "proxy",
                    ["server"] = "127.0.0.1",
                    ["server_port"] = socksPort,
                    ["version"] = "5"
                },
                new JsonObject { ["type"] = "direct", ["tag"] = "direct" },
                new JsonObject { ["type"] = "block", ["tag"] = "block" }
            },
            ["route"] = new JsonObject
            {
                ["default_domain_resolver"] = "local",
                ["rules"] = routeRules,
                ["final"] = routing.Final == RoutingRule.Direct ? "direct" : "proxy"
            }
        };

        if (!string.IsNullOrEmpty(socksUser) && !string.IsNullOrEmpty(socksPassword))
        {
            var proxy = config["outbounds"]!.AsArray()[0]!.AsObject();
            proxy["username"] = socksUser;
            proxy["password"] = socksPassword;
        }

        foreach (var (link, port) in splitPorts)
        {
            var tag = SplitTag(link);
            var outbound = new JsonObject
            {
                ["type"] = "socks", ["tag"] = tag, ["server"] = "127.0.0.1", ["server_port"] = port, ["version"] = "5"
            };
            if (!string.IsNullOrEmpty(socksUser) && !string.IsNullOrEmpty(socksPassword))
            {
                outbound["username"] = socksUser;
                outbound["password"] = socksPassword;
            }
            config["outbounds"]!.AsArray().Add(outbound);
            config["dns"]!["servers"]!.AsArray().Add(new JsonObject
            {
                ["type"] = "tcp", ["tag"] = "dns-" + tag, ["server"] = "1.1.1.1", ["detour"] = tag
            });
        }

        var route = config["route"]!.AsObject();
        if (physicalInterface != null)
            route["default_interface"] = physicalInterface;
        else
            route["auto_detect_interface"] = true;

        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonArray DnsRules(string serverHost, RoutingSettings routing, IReadOnlyDictionary<string, int> splitPorts)
    {
        var rules = new JsonArray
        {
            new JsonObject
            {
                ["process_name"] = new JsonArray(DirectProcesses.Select(p => (JsonNode)p).ToArray()),
                ["server"] = "local"
            }
        };

        if (!System.Net.IPAddress.TryParse(serverHost, out _) && serverHost.Length > 0)
            rules.Add(new JsonObject { ["domain"] = new JsonArray(JsonValue.Create(serverHost)), ["server"] = "local" });

        foreach (var rule in routing.ActiveRules)
        {
            var (field, value) = Match(rule);
            if (field is "process_name" or "domain" or "domain_suffix" or "domain_keyword" or "domain_regex")
            {
                if (!string.IsNullOrEmpty(rule.ServerLink) && !splitPorts.ContainsKey(rule.ServerLink))
                {
                    rules.Add(new JsonObject { [field] = new JsonArray(JsonValue.Create(value)), ["action"] = "reject" });
                    continue;
                }
                var server = !string.IsNullOrEmpty(rule.ServerLink)
                    ? "dns-" + SplitTag(rule.ServerLink)
                    : routing.ActionFor(rule) == RoutingRule.Proxy ? "remote" : "local";
                rules.Add(new JsonObject { [field] = new JsonArray(JsonValue.Create(value)), ["server"] = server });
            }
        }

        return rules;
    }

    private static JsonObject? Rule(RoutingRule rule, RoutingSettings routing, IReadOnlyDictionary<string, int> splitPorts)
    {
        var (field, value) = Match(rule);
        if (field == null)
            return null;

        return new JsonObject
        {
            [field] = new JsonArray(JsonValue.Create(value)),
            ["outbound"] = !string.IsNullOrEmpty(rule.ServerLink)
                ? splitPorts.ContainsKey(rule.ServerLink) ? SplitTag(rule.ServerLink) : "block"
                : routing.ActionFor(rule)
        };
    }

    public static string SplitTag(string link) => "split-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(link)))[..16].ToLowerInvariant();

    private static (string? Field, string Value) Match(RoutingRule rule)
    {
        if (rule.IsProcess)
            return ("process_name", RoutingRule.ProcessName(rule.Target));

        var value = rule.Value;
        if (RoutingValues.IsIp(value))
            return value.StartsWith("geoip:") ? (null, value) : ("ip_cidr", value.Contains('/') ? value : value + (value.Contains(':') ? "/128" : "/32"));

        foreach (var (prefix, field) in new[] { ("full:", "domain"), ("domain:", "domain_suffix"), ("keyword:", "domain_keyword"), ("regexp:", "domain_regex") })
        {
            if (value.StartsWith(prefix))
                return (field, value[prefix.Length..]);
        }

        return value.StartsWith("geosite:") ? (null, value) : ("domain_suffix", value);
    }
}
