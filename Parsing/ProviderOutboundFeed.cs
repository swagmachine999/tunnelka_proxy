using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tunnelka.Models;

namespace Tunnelka.Parsing;

public static class ProviderOutboundFeed
{
    public static ProxyServer? ReadAuto(string json, string subscriptionUrl)
    {
        if (!json.TrimStart().StartsWith('['))
            return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (!TryString(item, "remarks", out var name) || !IsAutoName(name)
                    || !TryArray(item, "outbounds", out var outbounds)
                    || !TryObject(item, "routing", out var routing)
                    || !TryArray(routing, "balancers", out var balancers))
                    continue;

                foreach (var balancer in balancers.EnumerateArray())
                {
                    if (!TryArray(balancer, "selector", out var selectors))
                        continue;

                    foreach (var selector in selectors.EnumerateArray())
                    {
                        var tag = selector.ValueKind == JsonValueKind.String ? selector.GetString() : null;
                        var primary = outbounds.EnumerateArray().FirstOrDefault(outbound =>
                            tag != null && TryString(outbound, "tag", out var outboundTag) && outboundTag == tag);
                        if (primary.ValueKind != JsonValueKind.Object || !TryEndpoint(primary, out var address, out var port))
                            continue;

                        var balanced = BalancedConfig(item, outbounds, primary);
                        if (balanced.Length == 0)
                            continue;

                        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subscriptionUrl)))[..16];
                        return new ProxyServer
                        {
                            Protocol = "provider-auto",
                            Name = name,
                            Address = address,
                            Port = port,
                            Secret = id,
                            Link = "provider-auto:" + id,
                            SubscriptionUrl = subscriptionUrl,
                            ProviderBalancedJson = balanced
                        };
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public static bool IsAutoName(string name)
    {
        var value = name.Replace("⚡", "").Trim();
        return value.Equals("Авто", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Auto", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryEndpoint(JsonElement outbound, out string address, out int port)
    {
        address = "";
        port = 0;
        if (!TryString(outbound, "protocol", out var protocol)
            || !TryObject(outbound, "settings", out var settings))
            return false;

        if (protocol == "hysteria")
            return TryString(settings, "address", out address) && address.Length > 0
                && TryInt(settings, "port", out port) && port is > 0 and <= 65535;

        var target = protocol is "vless" or "vmess" ? "vnext" : "servers";
        if (protocol is not ("vless" or "vmess" or "trojan" or "shadowsocks")
            || !TryArray(settings, target, out var endpoints) || endpoints.GetArrayLength() == 0)
            return false;

        return TryString(endpoints[0], "address", out address) && address.Length > 0
            && TryInt(endpoints[0], "port", out port) && port is > 0 and <= 65535;
    }

    public static bool Apply(IEnumerable<ProxyServer> servers, string json)
    {
        if (!json.TrimStart().StartsWith('['))
            return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return false;

            var byName = servers.GroupBy(server => server.Name.Trim()).ToDictionary(group => group.Key, group => group.ToList());
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (!TryString(item, "remarks", out var name) || !byName.TryGetValue(name.Trim(), out var candidates)
                    || !TryArray(item, "outbounds", out var outbounds))
                    continue;

                foreach (var server in candidates)
                {
                    var primary = outbounds.EnumerateArray().FirstOrDefault(outbound => Matches(server, outbound));
                    if (primary.ValueKind != JsonValueKind.Object)
                        continue;

                    var chain = new List<JsonElement> { primary };
                    if (DialerProxy(primary, out _))
                    {
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        var current = primary;
                        while (DialerProxy(current, out var reference) && chain.Count < 16 && seen.Add(reference))
                        {
                            var next = outbounds.EnumerateArray().FirstOrDefault(outbound => TryString(outbound, "tag", out var tag) && tag == reference);
                            if (next.ValueKind != JsonValueKind.Object)
                                break;
                            chain.Add(next);
                            current = next;
                        }

                        if (!DialerProxy(current, out _))
                            server.ProviderOutboundsJson = JsonSerializer.Serialize(chain);
                    }
                    else
                        server.ProviderOutboundsJson = JsonSerializer.Serialize(chain);

                    server.ProviderBalancedJson = BalancedConfig(item, outbounds, primary);
                }
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string BalancedConfig(JsonElement item, JsonElement outbounds, JsonElement primary)
    {
        if (!TryObject(item, "routing", out var routing)
            || !TryArray(routing, "balancers", out var balancers) || balancers.GetArrayLength() == 0
            || !TryObject(item, "burstObservatory", out var observatory)
            || !TryObject(observatory, "pingConfig", out var pingConfig))
            return "";

        foreach (var balancer in balancers.EnumerateArray())
        {
            if (!TryArray(balancer, "selector", out var selectors)
                || !TryString(primary, "tag", out var primaryTag)
                || !selectors.EnumerateArray().Any(selector => selector.ValueKind == JsonValueKind.String && selector.GetString() == primaryTag))
                continue;

            var selected = new List<JsonElement>();
            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (var selector in selectors.EnumerateArray())
            {
                if (selector.ValueKind != JsonValueKind.String)
                    return "";
                var tag = selector.GetString() ?? "";
                var outbound = outbounds.EnumerateArray().FirstOrDefault(candidate => TryString(candidate, "tag", out var value) && value == tag);
                if (outbound.ValueKind != JsonValueKind.Object)
                    return "";

                var current = outbound;
                while (TryString(current, "tag", out var currentTag) && added.Add(currentTag))
                {
                    selected.Add(current);
                    if (!DialerProxy(current, out var reference))
                        break;
                    current = outbounds.EnumerateArray().FirstOrDefault(candidate => TryString(candidate, "tag", out var value) && value == reference);
                    if (current.ValueKind != JsonValueKind.Object || selected.Count > 64)
                        return "";
                }
            }

            if (selectors.GetArrayLength() > 1)
                return JsonSerializer.Serialize(new { outbounds = selected, balancer, pingConfig });
        }

        return "";
    }

    private static bool Matches(ProxyServer server, JsonElement outbound)
    {
        var protocol = server.Protocol switch { "ss" => "shadowsocks", "hysteria2" => "hysteria", _ => server.Protocol };
        if (!TryString(outbound, "protocol", out var actual) || actual != protocol
            || !TryObject(outbound, "settings", out var settings))
            return false;

        if (protocol == "hysteria")
            return TryInt(settings, "version", out var version) && version == 2
                && TryString(settings, "address", out var host) && host.Equals(server.Address, StringComparison.OrdinalIgnoreCase)
                && TryInt(settings, "port", out var hysteriaPort) && hysteriaPort == server.Port
                && TryObject(outbound, "streamSettings", out var stream)
                && TryObject(stream, "hysteriaSettings", out var hysteria)
                && TryString(hysteria, "auth", out var auth) && auth == server.Secret;

        var target = protocol is "vless" or "vmess" ? "vnext" : "servers";
        if (!TryArray(settings, target, out var entries) || entries.GetArrayLength() == 0)
            return false;

        var endpoint = entries[0];
        if (!TryString(endpoint, "address", out var address) || !address.Equals(server.Address, StringComparison.OrdinalIgnoreCase)
            || !TryInt(endpoint, "port", out var port) || port != server.Port)
            return false;

        if (protocol is "vless" or "vmess")
        {
            if (!TryArray(endpoint, "users", out var users) || users.GetArrayLength() == 0
                || !TryString(users[0], "id", out var id))
                return false;
            return id.Equals(server.Secret, StringComparison.OrdinalIgnoreCase);
        }

        return TryString(endpoint, "password", out var password) && password == server.Secret;
    }

    private static bool DialerProxy(JsonElement outbound, out string reference)
    {
        reference = "";
        return TryObject(outbound, "streamSettings", out var stream)
            && TryObject(stream, "sockopt", out var sockopt)
            && TryString(sockopt, "dialerProxy", out reference)
            && reference.Length > 0;
    }

    private static bool TryObject(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;
    }

    private static bool TryArray(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Array;
    }

    private static bool TryString(JsonElement parent, string name, out string value)
    {
        value = "";
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.String)
            return false;
        value = element.GetString() ?? "";
        return true;
    }

    private static bool TryInt(JsonElement parent, string name, out int value)
    {
        value = 0;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }
}
