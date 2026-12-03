namespace Tunnelka.Services;

public enum PingFailure
{
    None,
    MissingCore,
    Configuration,
    RelayStart,
    CoreStart,
    Timeout,
    HttpStatus,
    ProxyTunnel,
    Request,
    Unexpected
}

public sealed record PingResult(int DelayMs, PingFailure Failure = PingFailure.None, string Detail = "")
{
    public static PingResult Success(int delayMs) => new(delayMs);

    public static PingResult Failed(PingFailure failure, string detail = "") => new(-1, failure, detail);

    public string Message => Failure switch
    {
        PingFailure.MissingCore => "Не найдено ядро VPN",
        PingFailure.Configuration => "Ошибка конфигурации локации",
        PingFailure.RelayStart => "Не запустилось ядро соединения",
        PingFailure.CoreStart => "Не запустилось ядро проверки",
        PingFailure.Timeout => "Время ожидания истекло",
        PingFailure.HttpStatus => "HTTP-ошибка при проверке",
        PingFailure.ProxyTunnel => "Прокси не установил соединение",
        PingFailure.Request => "Не прошёл запрос через VPN",
        PingFailure.Unexpected => "Ошибка проверки",
        _ => ""
    };
}
