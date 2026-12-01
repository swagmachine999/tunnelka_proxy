using Tunnelka.Models;

namespace Tunnelka.Services.Privileged;

public sealed record TunParameters(int SocksPort, string ServerHost, string? PhysicalInterface, RoutingSettings Routing, string SocksUser = "", string SocksPassword = "",
    IReadOnlyDictionary<string, int>? SplitPorts = null);

public static class TunRequestValidator
{
    private const int MaxRules = 2000;
    private const int MaxValueLength = 300;
    private const int MaxHostLength = 253;
    private const int MaxInterfaceLength = 100;

    public static bool TryValidate(ServiceRequest request, out TunParameters? parameters, out string error)
    {
        parameters = null;

        if (request.SocksPort is < 1024 or > 65535)
            return Reject("socks port out of range", out error);

        if (!IsToken(request.SocksUser) || !IsToken(request.SocksPassword))
            return Reject("invalid socks credentials", out error);

        if (!IsHost(request.ServerHost))
            return Reject("invalid server host", out error);

        if (request.PhysicalInterface != null && !IsPlain(request.PhysicalInterface, MaxInterfaceLength, false))
            return Reject("invalid interface name", out error);

        if (!Enum.TryParse<RoutingMode>(request.Mode, false, out var mode) || !Enum.IsDefined(mode))
            return Reject("invalid routing mode", out error);

        if (request.Rules == null || request.Rules.Count > MaxRules)
            return Reject("too many rules", out error);

        var rules = new List<RoutingRule>();
        foreach (var rule in request.Rules)
        {
            if (rule == null || !IsPlain(rule.Value, MaxValueLength, true))
                return Reject("invalid rule", out error);
            if (rule.Action is not (null or RoutingRule.Proxy or RoutingRule.Direct))
                return Reject("invalid rule action", out error);
            if (rule.ServerLink != null && (!IsPlain(rule.ServerLink, 4096, true) || rule.Action != null))
                return Reject("invalid split destination", out error);
            rules.Add(new RoutingRule { Value = rule.Value, Action = rule.Action, ServerLink = rule.ServerLink });
        }

        if (request.SplitPorts == null || request.SplitPorts.Count > 64
            || request.SplitPorts.Values.Distinct().Count() != request.SplitPorts.Count
            || request.SplitPorts.ContainsValue(request.SocksPort)
            || request.SplitPorts.Any(pair =>
                !IsPlain(pair.Key, 4096, true) || pair.Value is < 1024 or > 65535
                || !rules.Any(rule => rule.ServerLink == pair.Key)))
            return Reject("invalid split ports", out error);

        parameters = new TunParameters(request.SocksPort, request.ServerHost, request.PhysicalInterface,
            new RoutingSettings { ListMode = mode, Rules = rules }, request.SocksUser, request.SocksPassword, request.SplitPorts);
        error = "";
        return true;
    }

    private static bool IsToken(string value) =>
        value.Length is >= 8 and <= 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z');

    private static bool Reject(string reason, out string error)
    {
        error = reason;
        return false;
    }

    private static bool IsHost(string value)
    {
        if (value.Length > MaxHostLength)
            return false;

        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':'))
                return false;
        }

        return true;
    }

    private static bool IsPlain(string value, int maxLength, bool allowEscapes)
    {
        if (value.Length > maxLength || value.Length == 0)
            return false;

        foreach (var c in value)
        {
            if (char.IsControl(c) || (!allowEscapes && (c == '"' || c == '\\')))
                return false;
        }

        return true;
    }
}
