/// <summary>종단 검사 실행 인자. 실행 스크립트가 넘기는 인자 이름은 여기 한 곳에서 읽는다.</summary>
sealed record EndToEndOptions(
    string LoginThumbprint,
    Uri LoginUrl,
    string GatewayHost,
    int GatewayPort,
    int SecondaryGatewayPort,
    bool WorldTwoOnly,
    string WorldTwoTicketFile,
    string TicketToConsume,
    long TicketAccountId,
    string DisconnectReadyFile,
    bool SkipOps,
    bool BossOnly,
    bool ExpansionOnly,
    string GameDatabasePath,
    string LogDatabasePath,
    string GatewayThumbprint,
    bool QueuePushCheck,
    string HandoverReadyFile)
{
    public static EndToEndOptions Parse(string[] args)
    {
        var loginThumbprint = GetArgument(args, "--login-thumbprint",
            Environment.GetEnvironmentVariable("MMORPG_LOGIN_THUMBPRINT") ?? string.Empty);
        var defaultLoginUrl = loginThumbprint.Length > 0 ? "https://127.0.0.1:25211/" : "http://127.0.0.1:25211/";

        return new EndToEndOptions(
            LoginThumbprint: loginThumbprint,
            LoginUrl: new Uri(GetArgument(args, "--login-url", defaultLoginUrl)),
            GatewayHost: GetArgument(args, "--gateway-host", "127.0.0.1"),
            GatewayPort: int.Parse(GetArgument(args, "--gateway-port", "25215")),
            SecondaryGatewayPort: int.Parse(GetArgument(args, "--gateway-secondary-port", "25216")),
            WorldTwoOnly: args.Contains("--world2-only", StringComparer.Ordinal),
            WorldTwoTicketFile: GetArgument(args, "--world2-ticket-file", string.Empty),
            TicketToConsume: GetArgument(args, "--ticket", string.Empty),
            TicketAccountId: long.TryParse(GetArgument(args, "--account-id", string.Empty), out var parsedAccountId) ? parsedAccountId : 0,
            DisconnectReadyFile: GetArgument(args, "--disconnect-ready-file", string.Empty),
            SkipOps: args.Contains("--skip-ops", StringComparer.Ordinal),
            BossOnly: args.Contains("--boss-only", StringComparer.Ordinal),
            ExpansionOnly: args.Contains("--expansion-only", StringComparer.Ordinal),
            GameDatabasePath: GetArgument(args, "--game-db", string.Empty),
            LogDatabasePath: GetArgument(args, "--log-db", string.Empty),
            // Gateway 인증서 지문. 주면 손교환을 하고 봉인된 연결로 붙는다 — 실제 클라이언트와 같은 경로다.
            GatewayThumbprint: GetArgument(args, "--gateway-thumbprint", string.Empty),
            // 대기열 순번 밀어 주기만 따로 본다. 정원이 1인 로그인 서버가 필요해 실행 방식이 다르다.
            QueuePushCheck: args.Contains("--queue-push", StringComparer.Ordinal),
            // Gateway 무중단 교체. 스크립트가 이 파일을 보고 Gateway 를 내린다.
            HandoverReadyFile: GetArgument(args, "--handover-ready-file", string.Empty));
    }

    private static string GetArgument(string[] arguments, string name, string fallback)
    {
        var index = Array.IndexOf(arguments, name);
        return index >= 0 && index < arguments.Length - 1 ? arguments[index + 1] : fallback;
    }
}
