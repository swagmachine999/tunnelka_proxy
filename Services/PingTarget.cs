namespace Tunnelka.Services;

public static class PingTarget
{
    public const string Url = "https://www.gstatic.com/generate_204";

    public static IReadOnlyList<string> Urls { get; } = new[]
    {
        Url,
        "https://cp.cloudflare.com/generate_204",
        "https://firefox-portal-detection.com/generate_204"
    };
}
