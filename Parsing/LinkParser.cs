using System.Text.Json;
using System.Web;
using Tunnelka.Models;

namespace Tunnelka.Parsing;

public static class LinkParser
{
    public static ProxyServer Parse(string link)
    {
        link = link.Trim();
        var schemeEnd = link.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0)
            throw new FormatException(L.T("Это не ключ сервера"));

        var scheme = link[..schemeEnd].ToLowerInvariant();
        var server = scheme switch
        {
            "vless" => ParseUriBased(link, "vless"),
            "trojan" => ParseUriBased(link, "trojan"),
            "vmess" => ParseVmess(link),
            "ss" => ParseShadowsocks(link),
            "hysteria2" or "hy2" => ParseHysteria2(link),
            "tuic" => ParseTuic(link),
            _ => throw new FormatException(L.F("Протокол {0} не поддерживается", scheme))
        };

        server.Link = link;
        ApplyDescription(server, link);
        if (string.IsNullOrWhiteSpace(server.Name))
            server.Name = $"{server.Address}:{server.Port}";

        return server;
    }

    private const string DescriptionKey = "serverDescription=";

    private static void ApplyDescription(ProxyServer server, string link)
    {
        var hash = link.IndexOf('#');
        var fragment = hash >= 0 ? link[(hash + 1)..] : "";
        var inFragment = fragment.IndexOf(DescriptionKey, StringComparison.OrdinalIgnoreCase);
        if (inFragment >= 0)
        {
            server.Description = ReadDescription(fragment, inFragment);
            server.Name = Unescape(fragment[..inFragment].TrimEnd('?', '&'));
            return;
        }

        var query = hash >= 0 ? link[..hash] : link;
        var inQuery = query.IndexOf(DescriptionKey, StringComparison.OrdinalIgnoreCase);
        if (inQuery > 0 && query[inQuery - 1] is '?' or '&')
            server.Description = ReadDescription(query, inQuery);
    }

    private static string ReadDescription(string text, int keyStart)
    {
        var start = keyStart + DescriptionKey.Length;
        var end = text.IndexOf('&', start);
        var raw = Unescape(end < 0 ? text[start..] : text[start..end]).Trim();
        if (raw.Length == 0)
            return "";

        try
        {
            var decoded = Base64Helper.Decode(raw).Trim();
            return decoded.Contains('\uFFFD') ? raw : decoded;
        }
        catch (FormatException)
        {
            return raw;
        }
    }

    private static string Unescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    public static List<ProxyServer> ParseInput(string text)
    {
        text = text.Trim();
        if (!text.Contains("://"))
        {
            try
            {
                text = Base64Helper.Decode(text);
            }
            catch (FormatException)
            {
            }
        }

        return ParseMany(text);
    }

    public static List<ProxyServer> ParseMany(string text)
    {
        var result = new List<ProxyServer>();
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var line in lines)
        {
            try
            {
                result.Add(Parse(line));
            }
            catch (Exception)
            {
            }
        }

        return result;
    }

    private static ProxyServer ParseUriBased(string link, string protocol)
    {
        var uri = new Uri(link);
        var query = HttpUtility.ParseQueryString(uri.Query);
        string Get(string key, string fallback = "") => query[key] is { Length: > 0 } value ? value : fallback;

        var server = new ProxyServer
        {
            Protocol = protocol,
            Secret = Uri.UnescapeDataString(uri.UserInfo),
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port,
            Name = Uri.UnescapeDataString(uri.Fragment.TrimStart('#')),
            Method = protocol == "vless" ? Get("encryption", "none") : "",
            Flow = Get("flow"),
            Network = Get("type", "tcp"),
            Security = Get("security", protocol == "trojan" ? "tls" : "none"),
            Sni = Get("sni", Get("peer")),
            Fingerprint = Get("fp"),
            PublicKey = Get("pbk"),
            ShortId = Get("sid"),
            SpiderX = Get("spx"),
            Path = Get("path"),
            Host = Get("host"),
            ServiceName = Get("serviceName"),
            GrpcAuthority = Get("authority", Get("host")),
            XhttpExtra = Get("extra"),
            Mode = Get("mode"),
            HeaderType = Get("headerType"),
            Alpn = Get("alpn"),
            VerifyPeerCertByName = Get("vcn"),
            PinnedPeerCertSha256 = Get("pcs"),
            FinalMask = Get("fm"),
            AllowInsecure = Get("allowInsecure") is "1" or "true"
        };

        if (server.Port <= 0)
            throw new FormatException(L.T("В ключе нет порта"));
        if (string.IsNullOrEmpty(server.Secret))
            throw new FormatException(L.T("В ключе нет пароля"));

        return server;
    }

    private static ProxyServer ParseHysteria2(string link)
    {
        var uri = new Uri("hysteria2" + link[link.IndexOf("://", StringComparison.Ordinal)..]);
        var query = HttpUtility.ParseQueryString(uri.Query);
        string Get(string key) => query[key] ?? "";

        var server = new ProxyServer
        {
            Protocol = "hysteria2",
            Secret = Uri.UnescapeDataString(uri.UserInfo),
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : 443,
            Name = Uri.UnescapeDataString(uri.Fragment.TrimStart('#')),
            Network = "udp",
            Security = "tls",
            Sni = Get("sni"),
            Alpn = Get("alpn"),
            Obfs = Get("obfs"),
            ObfsPassword = Get("obfs-password"),
            FinalMask = Get("fm"),
            AllowInsecure = Get("insecure") is "1" or "true"
        };

        if (string.IsNullOrEmpty(server.Secret))
            throw new FormatException(L.T("В ключе нет пароля"));
        return server;
    }

    private static ProxyServer ParseTuic(string link)
    {
        var uri = new Uri(link);
        var query = HttpUtility.ParseQueryString(uri.Query);
        string Get(string key) => query[key] ?? "";

        var user = Uri.UnescapeDataString(uri.UserInfo);
        var colon = user.IndexOf(':');
        var server = new ProxyServer
        {
            Protocol = "tuic",
            Secret = colon >= 0 ? user[..colon] : user,
            Password = colon >= 0 ? user[(colon + 1)..] : "",
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port,
            Name = Uri.UnescapeDataString(uri.Fragment.TrimStart('#')),
            Network = "udp",
            Security = "tls",
            Sni = Get("sni"),
            Alpn = Get("alpn"),
            Congestion = Get("congestion_control"),
            UdpRelayMode = Get("udp_relay_mode"),
            AllowInsecure = Get("allow_insecure") is "1" or "true" || Get("insecure") is "1" or "true"
        };

        if (server.Port <= 0)
            throw new FormatException(L.T("В ключе нет порта"));
        if (string.IsNullOrEmpty(server.Secret))
            throw new FormatException(L.T("В ключе нет пароля"));
        return server;
    }

    private static ProxyServer ParseVmess(string link)
    {
        if (link.IndexOf('@', "vmess://".Length) >= 0)
        {
            var server = ParseUriBased(link, "vmess");
            server.Method = HttpUtility.ParseQueryString(new Uri(link).Query)["encryption"] is { Length: > 0 } method
                ? method : "auto";
            return server;
        }

        var json = Base64Helper.Decode(link["vmess://".Length..]);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string Get(string key)
        {
            if (!root.TryGetProperty(key, out var value))
                return "";
            return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
        }

        var network = Get("net") is { Length: > 0 } net ? net : "tcp";

        return new ProxyServer
        {
            Protocol = "vmess",
            Name = Get("ps"),
            Address = Get("add"),
            Port = int.Parse(Get("port")),
            Secret = Get("id"),
            Method = Get("scy") is { Length: > 0 } scy ? scy : "auto",
            Network = network,
            HeaderType = Get("type"),
            Host = Get("host"),
            Path = Get("path"),
            ServiceName = network == "grpc" ? Get("path") : "",
            GrpcAuthority = network == "grpc" ? Get("host") : "",
            XhttpExtra = Get("extra"),
            Security = Get("tls") == "tls" ? "tls" : "none",
            Sni = Get("sni"),
            Alpn = Get("alpn"),
            Fingerprint = Get("fp")
        };
    }

    private static ProxyServer ParseShadowsocks(string link)
    {
        var body = link["ss://".Length..];
        var name = "";

        var hashIndex = body.IndexOf('#');
        if (hashIndex >= 0)
        {
            name = Uri.UnescapeDataString(body[(hashIndex + 1)..]);
            body = body[..hashIndex];
        }

        var queryIndex = body.IndexOf('?');
        var plugin = "";
        var pluginOptions = "";
        if (queryIndex >= 0)
        {
            var specification = HttpUtility.ParseQueryString(body[(queryIndex + 1)..])["plugin"] ?? "";
            var separator = specification.IndexOf(';');
            plugin = separator < 0 ? specification : specification[..separator];
            pluginOptions = separator < 0 ? "" : specification[(separator + 1)..];
            if (plugin.Length > 0 && plugin is not ("obfs-local" or "v2ray-plugin"))
                throw new FormatException(L.F("Плагин {0} не поддерживается", plugin));
            body = body[..queryIndex];
        }

        body = body.TrimEnd('/');

        string userInfo;
        string hostPort;
        var atIndex = body.LastIndexOf('@');

        if (atIndex >= 0)
        {
            userInfo = Uri.UnescapeDataString(body[..atIndex]);
            hostPort = body[(atIndex + 1)..];
            if (!userInfo.Contains(':'))
                userInfo = Base64Helper.Decode(userInfo);
        }
        else
        {
            var decoded = Base64Helper.Decode(body);
            atIndex = decoded.LastIndexOf('@');
            userInfo = decoded[..atIndex];
            hostPort = decoded[(atIndex + 1)..];
        }

        var colon = userInfo.IndexOf(':');
        var portColon = hostPort.LastIndexOf(':');

        return new ProxyServer
        {
            Protocol = "ss",
            Name = name,
            Method = userInfo[..colon],
            Secret = userInfo[(colon + 1)..],
            Address = hostPort[..portColon].Trim('[', ']'),
            Port = int.Parse(hostPort[(portColon + 1)..]),
            Plugin = plugin,
            PluginOptions = pluginOptions
        };
    }
}
