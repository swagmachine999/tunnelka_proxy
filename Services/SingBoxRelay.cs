using System.Text.Json;
using System.Text.Json.Nodes;
using Tunnelka.Models;

namespace Tunnelka.Services;

public static class SingBoxRelay
{
    public static bool Needs(ProxyServer server) => server.Protocol == "tuic"
        || server.Protocol == "ss" && server.Plugin.Length > 0;

    public static string Build(IReadOnlyList<(ProxyServer Server, int Port)> relays, bool secure = false,
        string? physicalInterface = null, Func<ProxyServer, string?>? resolvedAddress = null)
    {
        var inbounds = new JsonArray();
        var outbounds = new JsonArray();
        var rules = new JsonArray();

        for (var i = 0; i < relays.Count; i++)
        {
            var inbound = new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = $"in-{i}",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = relays[i].Port
            };
            if (secure && LocalAccess.Enabled)
                inbound["users"] = new JsonArray(new JsonObject { ["username"] = LocalAccess.User, ["password"] = LocalAccess.Password });
            inbounds.Add(inbound);
            outbounds.Add(Outbound(relays[i].Server, $"out-{i}", resolvedAddress?.Invoke(relays[i].Server)));
            rules.Add(new JsonObject { ["inbound"] = $"in-{i}", ["outbound"] = $"out-{i}" });
        }

        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray(new JsonObject { ["type"] = "local", ["tag"] = "local" })
            },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject
            {
                ["default_domain_resolver"] = "local",
                ["rules"] = rules
            }
        };

        var route = config["route"]!.AsObject();
        if (physicalInterface != null)
            route["default_interface"] = physicalInterface;
        else
            route["auto_detect_interface"] = true;

        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonObject Outbound(ProxyServer s, string tag, string? resolvedAddress)
    {
        if (s.Protocol == "ss")
            return new JsonObject
            {
                ["type"] = "shadowsocks",
                ["tag"] = tag,
                ["server"] = resolvedAddress ?? s.Address,
                ["server_port"] = s.Port,
                ["method"] = s.Method,
                ["password"] = s.Secret,
                ["plugin"] = s.Plugin,
                ["plugin_opts"] = s.PluginOptions
            };

        var outbound = new JsonObject
        {
            ["type"] = "tuic",
            ["tag"] = tag,
            ["server"] = resolvedAddress ?? s.Address,
            ["server_port"] = s.Port,
            ["tls"] = Tls(s),
            ["uuid"] = s.Secret,
            ["password"] = s.Password,
            ["congestion_control"] = s.Congestion.Length > 0 ? s.Congestion : "bbr"
        };
        if (s.UdpRelayMode.Length > 0)
            outbound["udp_relay_mode"] = s.UdpRelayMode;

        return outbound;
    }

    private static JsonObject Tls(ProxyServer s)
    {
        var tls = new JsonObject
        {
            ["enabled"] = true,
            ["server_name"] = s.Sni.Length > 0 ? s.Sni : s.Address,
            ["alpn"] = new JsonArray((s.Alpn.Length > 0 ? s.Alpn : "h3").Split(',').Select(a => (JsonNode)a.Trim()).ToArray())
        };
        if (s.AllowInsecure)
            tls["insecure"] = true;
        return tls;
    }
}
