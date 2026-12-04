using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Tunnelka.Models;

namespace Tunnelka.Services;

public static class XrayJsonExport
{
    public static string Build(ProxyServer server)
    {
        if (SingBoxRelay.Needs(server))
            throw new NotSupportedException(L.T("Эта локация использует Sing-box и не может быть экспортирована как Xray JSON"));

        var path = ProviderOutbounds.BuildPath(server, "proxy", 0, null);
        var rule = new JsonObject
        {
            ["type"] = "field",
            ["network"] = "tcp,udp",
            [path.Balanced ? "balancerTag" : "outboundTag"] = path.RouteTag
        };
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["tag"] = "socks-in",
                    ["listen"] = "127.0.0.1",
                    ["port"] = 10808,
                    ["protocol"] = "socks",
                    ["settings"] = new JsonObject { ["udp"] = true }
                },
                new JsonObject
                {
                    ["tag"] = "http-in",
                    ["listen"] = "127.0.0.1",
                    ["port"] = 10809,
                    ["protocol"] = "http",
                    ["settings"] = new JsonObject()
                }
            },
            ["outbounds"] = new JsonArray(),
            ["routing"] = new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = new JsonArray(rule)
            }
        };

        ProviderOutbounds.Attach(config, path);
        config["outbounds"]!.AsArray().Add(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" });
        XrayConfigBuilder.AttachServerDns(config);
        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = new DefaultJsonTypeInfoResolver() });
    }
}
