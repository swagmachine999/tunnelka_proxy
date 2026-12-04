using System.Text.Json.Serialization;

namespace Tunnelka.Models;

public class ProxyServer
{
    public string Protocol { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public string Secret { get; set; } = "";
    public string Method { get; set; } = "";
    public string Flow { get; set; } = "";
    public string Network { get; set; } = "tcp";
    public string Security { get; set; } = "none";
    public string Sni { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string ShortId { get; set; } = "";
    public string SpiderX { get; set; } = "";
    public string Path { get; set; } = "";
    public string Host { get; set; } = "";
    public string ServiceName { get; set; } = "";
    public string GrpcAuthority { get; set; } = "";
    public string XhttpExtra { get; set; } = "";
    public string Mode { get; set; } = "";
    public string HeaderType { get; set; } = "";
    public string Alpn { get; set; } = "";
    public string VerifyPeerCertByName { get; set; } = "";
    public string PinnedPeerCertSha256 { get; set; } = "";
    public bool AllowInsecure { get; set; }
    public string Password { get; set; } = "";
    public string Obfs { get; set; } = "";
    public string ObfsPassword { get; set; } = "";
    public string Plugin { get; set; } = "";
    public string PluginOptions { get; set; } = "";
    public string Congestion { get; set; } = "";
    public string UdpRelayMode { get; set; } = "";
    public string FinalMask { get; set; } = "";
    public string Link { get; set; } = "";
    public string Description { get; set; } = "";
    public string ProviderOutboundsJson { get; set; } = "";
    public string ProviderBalancedJson { get; set; } = "";
    public string? SubscriptionUrl { get; set; }

    [JsonIgnore]
    public int? PingMs { get; set; }

    [JsonIgnore]
    public string PingError { get; set; } = "";

    public bool IsSameAs(ProxyServer other) =>
        Protocol == other.Protocol && Address == other.Address && Port == other.Port
        && Secret == other.Secret && Password == other.Password
        && Method == other.Method && Flow == other.Flow
        && Network == other.Network && Security == other.Security && Sni == other.Sni
        && Fingerprint == other.Fingerprint && PublicKey == other.PublicKey && ShortId == other.ShortId
        && SpiderX == other.SpiderX && Path == other.Path && Host == other.Host
        && ServiceName == other.ServiceName && GrpcAuthority == other.GrpcAuthority
        && XhttpExtra == other.XhttpExtra && Mode == other.Mode && HeaderType == other.HeaderType
        && Alpn == other.Alpn && AllowInsecure == other.AllowInsecure
        && VerifyPeerCertByName == other.VerifyPeerCertByName
        && PinnedPeerCertSha256 == other.PinnedPeerCertSha256
        && Obfs == other.Obfs && ObfsPassword == other.ObfsPassword
        && Plugin == other.Plugin && PluginOptions == other.PluginOptions
        && Congestion == other.Congestion && UdpRelayMode == other.UdpRelayMode
        && FinalMask == other.FinalMask;
}
