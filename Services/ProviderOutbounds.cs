using System.Text.Json.Nodes;
using Tunnelka.Models;

namespace Tunnelka.Services;

public static class ProviderOutbounds
{
    public sealed record Path(IReadOnlyList<JsonObject> Outbounds, string RouteTag, bool Balanced, JsonObject? Balancer,
        JsonArray? ProbeTags, JsonObject? PingConfig);

    public static Path BuildPath(ProxyServer server, string tag, int relayPort, string? physicalInterface, bool secureRelay = false)
    {
        if (server.ProviderBalancedJson.Length == 0 || SingBoxRelay.Needs(server))
            return new Path(Build(server, tag, relayPort, physicalInterface, secureRelay), tag, false, null, null, null);

        var source = JsonNode.Parse(server.ProviderBalancedJson)?.AsObject()
            ?? throw new FormatException("Provider balanced config is invalid");
        var original = source["outbounds"]?.AsArray() ?? throw new FormatException("Provider outbounds are missing");
        var (outbounds, tags) = Rewrite(original, tag, false, physicalInterface);

        var balancer = source["balancer"]?.DeepClone() as JsonObject
            ?? throw new FormatException("Provider balancer is missing");
        var selectors = balancer["selector"]?.AsArray()
            ?? throw new FormatException("Provider balancer selectors are missing");
        var probes = new JsonArray();
        for (var i = 0; i < selectors.Count; i++)
        {
            var oldTag = selectors[i]?.ToString() ?? "";
            if (!tags.TryGetValue(oldTag, out var replacement))
                throw new FormatException("Provider balancer references an unknown outbound");
            selectors[i] = replacement;
            probes.Add(replacement);
        }

        var fallback = balancer["fallbackTag"]?.ToString();
        if (fallback != null)
        {
            if (!tags.TryGetValue(fallback, out var replacement))
                throw new FormatException("Provider fallback is missing");
            balancer["fallbackTag"] = replacement;
        }

        var balancerTag = tag + "-balancer";
        balancer["tag"] = balancerTag;
        var pingConfig = source["pingConfig"]?.DeepClone() as JsonObject
            ?? throw new FormatException("Provider probe configuration is missing");
        return new Path(outbounds, balancerTag, true, balancer, probes, pingConfig);
    }

    public static void Attach(JsonObject config, Path path)
    {
        var outbounds = config["outbounds"]!.AsArray();
        foreach (var outbound in path.Outbounds)
            outbounds.Add(outbound);

        if (path.Balancer is null)
            return;

        var routing = config["routing"]!.AsObject();
        if (routing["balancers"] is not JsonArray balancers)
        {
            balancers = new JsonArray();
            routing["balancers"] = balancers;
        }
        balancers.Add(path.Balancer);

        if (config["burstObservatory"] is not JsonObject observatory)
        {
            observatory = new JsonObject
            {
                ["subjectSelector"] = new JsonArray(),
                ["pingConfig"] = path.PingConfig!.DeepClone()
            };
            config["burstObservatory"] = observatory;
        }
        var subjects = observatory["subjectSelector"]!.AsArray();
        foreach (var probe in path.ProbeTags!)
            subjects.Add(probe!.ToString());
    }

    public static IReadOnlyList<JsonObject> Build(ProxyServer server, string tag, int relayPort, string? physicalInterface, bool secureRelay = false)
    {
        if (server.ProviderOutboundsJson.Length == 0 || SingBoxRelay.Needs(server))
        {
            var outbound = XrayConfigBuilder.Outbound(server, tag, relayPort, secureRelay);
            XrayConfigBuilder.BindOutbound(outbound, physicalInterface);
            XrayConfigBuilder.EnsureServerDnsStrategy(outbound);
            return new[] { outbound };
        }

        var parsed = JsonNode.Parse(server.ProviderOutboundsJson)?.AsArray()
            ?? throw new FormatException("Provider outbound chain is empty");
        if (parsed.Count == 0 || parsed.Any(node => node is not JsonObject))
            throw new FormatException("Provider outbound chain is incomplete");

        return Rewrite(parsed, tag, true, physicalInterface).Outbounds;
    }

    private static (List<JsonObject> Outbounds, Dictionary<string, string> Tags) Rewrite(
        JsonArray original, string tag, bool primaryTag, string? physicalInterface)
    {
        var outbounds = original.Select(node => node?.DeepClone() as JsonObject
            ?? throw new FormatException("Provider outbound is invalid")).ToList();
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < outbounds.Count; i++)
        {
            var oldTag = outbounds[i]["tag"]?.ToString();
            var replacement = primaryTag && i == 0 ? tag : $"{tag}-provider-{i}";
            if (string.IsNullOrEmpty(oldTag) || !tags.TryAdd(oldTag, replacement))
                throw new FormatException("Provider outbound tags are invalid");
        }

        foreach (var outbound in outbounds)
        {
            var oldTag = outbound["tag"]!.ToString();
            outbound["tag"] = tags[oldTag];
            var sockopt = outbound["streamSettings"]?["sockopt"] as JsonObject;
            var reference = sockopt?["dialerProxy"]?.ToString();
            if (reference != null)
            {
                if (!tags.TryGetValue(reference, out var replacement))
                    throw new FormatException("Provider outbound reference is missing");
                sockopt!["dialerProxy"] = replacement;
            }
            else
            {
                XrayConfigBuilder.BindOutbound(outbound, physicalInterface);
                XrayConfigBuilder.EnsureServerDnsStrategy(outbound);
            }
        }

        return (outbounds, tags);
    }
}
