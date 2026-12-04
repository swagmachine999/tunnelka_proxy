using Tunnelka.Parsing;

namespace Tunnelka.Storage;

public static class StoredServerMigration
{
    public static void Apply(AppData data)
    {
        foreach (var server in data.Servers)
        {
            var needsMask = server.FinalMask.Length == 0 && server.Link.Contains("fm=", StringComparison.OrdinalIgnoreCase);
            var needsCertName = server.VerifyPeerCertByName.Length == 0 && server.Link.Contains("vcn=", StringComparison.OrdinalIgnoreCase);
            var needsCertPin = server.PinnedPeerCertSha256.Length == 0 && server.Link.Contains("pcs=", StringComparison.OrdinalIgnoreCase);
            var needsXhttpExtra = server.XhttpExtra.Length == 0 && server.Link.Contains("extra=", StringComparison.OrdinalIgnoreCase);
            var needsGrpcAuthority = server.GrpcAuthority.Length == 0 && (server.Link.Contains("authority=", StringComparison.OrdinalIgnoreCase)
                || server.Network == "grpc" && server.Link.Contains("host=", StringComparison.OrdinalIgnoreCase));
            var needsPlugin = server.Protocol == "ss" && server.Plugin.Length == 0
                && server.Link.Contains("plugin=", StringComparison.OrdinalIgnoreCase);
            if (!needsMask && !needsCertName && !needsCertPin && !needsXhttpExtra && !needsGrpcAuthority && !needsPlugin)
                continue;

            try
            {
                var parsed = LinkParser.Parse(server.Link);
                if (needsMask)
                    server.FinalMask = parsed.FinalMask;
                if (needsCertName)
                    server.VerifyPeerCertByName = parsed.VerifyPeerCertByName;
                if (needsCertPin)
                    server.PinnedPeerCertSha256 = parsed.PinnedPeerCertSha256;
                if (needsXhttpExtra)
                    server.XhttpExtra = parsed.XhttpExtra;
                if (needsGrpcAuthority)
                    server.GrpcAuthority = parsed.GrpcAuthority;
                if (needsPlugin)
                {
                    server.Plugin = parsed.Plugin;
                    server.PluginOptions = parsed.PluginOptions;
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
