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
            if (!needsMask && !needsCertName && !needsCertPin)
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
            }
            catch (Exception)
            {
            }
        }
    }
}
