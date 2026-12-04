using System.Text.Json;

namespace Tunnelka.Services;

public static class TrafficMetrics
{
    public static TrafficCounters Read(JsonElement stats)
    {
        var outbound = Property(stats, "outbound");
        var directDown = Value(outbound, "direct", "downlink");
        var directUp = Value(outbound, "direct", "uplink");
        var proxy = Property(outbound, "proxy");
        if (proxy.ValueKind == JsonValueKind.Object)
            return new TrafficCounters
            {
                ProxyDown = Value(proxy, "downlink"),
                ProxyUp = Value(proxy, "uplink"),
                DirectDown = directDown,
                DirectUp = directUp
            };

        var inbound = Property(stats, "inbound");
        return new TrafficCounters
        {
            ProxyDown = Math.Max(0, Sum(inbound, "downlink") - directDown),
            ProxyUp = Math.Max(0, Sum(inbound, "uplink") - directUp),
            DirectDown = directDown,
            DirectUp = directUp
        };
    }

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var child)
            ? child : default;

    private static long Value(JsonElement parent, string tag, string direction) =>
        Value(Property(parent, tag), direction);

    private static long Value(JsonElement parent, string direction) =>
        Property(parent, direction) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out var value)
            ? value : 0;

    private static long Sum(JsonElement inbound, string direction) =>
        inbound.ValueKind == JsonValueKind.Object
            ? inbound.EnumerateObject().Sum(entry => Value(entry.Value, direction)) : 0;
}
