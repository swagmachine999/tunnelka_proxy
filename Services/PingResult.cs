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
    TargetsFailed,
    Unexpected
}

public sealed record PingResult(int DelayMs, PingFailure Failure = PingFailure.None, string Detail = "", string Source = "")
{
    public static PingResult Success(int delayMs, string source = "") => new(delayMs, Source: source);

    public static PingResult Failed(PingFailure failure, string detail = "") => new(-1, failure, detail);

    public string Message => Failure switch
    {
        PingFailure.MissingCore => "Не найдено ядро VPN",
        PingFailure.Configuration => "Ошибка конфигурации локации",
        PingFailure.RelayStart => "Не запустилось ядро соединения",
        PingFailure.CoreStart => "Не запустилось ядро проверки",
        PingFailure.Timeout => "Время ожидания истекло",
        PingFailure.HttpStatus => "Неожиданный HTTP-ответ",
        PingFailure.ProxyTunnel => "Прокси не установил соединение",
        PingFailure.Request => "Не прошёл запрос через VPN",
        PingFailure.TargetsFailed => "Адреса проверки не ответили",
        PingFailure.Unexpected => "Ошибка проверки",
        _ => ""
    };
}
