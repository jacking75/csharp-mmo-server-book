using SharedProtocol;

namespace DBWorkerServer;

/// <summary>DBWorker의 내부 HTTP 경로. 호출자 인증·역할 제한·동시성 제한 관문과 경로 등록을 모은다.</summary>
internal static class DbWorkerEndpoints
{
    public static void UseInternalRequestGate(this WebApplication app, DbWorkerOptions options)
    {
        var metrics = app.Services.GetRequiredService<DbWorkerMetrics>();
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/internal")
                || !HttpMethods.IsPost(context.Request.Method))
            {
                await next();
                return;
            }

            // 무인증 요청은 DB를 쓰지 않으므로 한정된 DB 슬롯을 점유할 이유가 없다.
            if (!Authorized(context.Request, options))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            if (!AllowedFor(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var limiter = context.RequestServices.GetRequiredService<DbRequestLimiter>();
            if (!limiter.TryEnter(out var lease))
            {
                metrics.LimiterRejected();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { result = (int)CharacterServiceResult.Overloaded });
                return;
            }

            using (lease)
            {
                await next();
            }
        });
    }

    public static void MapDbWorkerEndpoints(this WebApplication app, DbWorkerOptions options)
    {
        MapCharacterEndpoints(app, options);
        MapNpcEndpoints(app, options);
        MapCombatEndpoints(app, options);
        MapSocialAndEconomyEndpoints(app, options);
        MapQuestAndRankingEndpoints(app, options);
        MapGmEndpoints(app, options);
        MapLogEndpoints(app, options);
    }

    private static void MapCharacterEndpoints(WebApplication app, DbWorkerOptions options)
    {
        app.MapPost("/internal/characters/list",
            async (HttpRequest http, CharacterListRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ListAsync(request.AccountId, token)));
        app.MapPost("/internal/characters/defaults",
            async (HttpRequest http, CharacterDefaultsRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.DefaultsAsync(token)));
        app.MapPost("/internal/characters/create",
            async (HttpRequest http, CharacterCreateRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.CreateAsync(request, token)));
        app.MapPost("/internal/characters/delete",
            async (HttpRequest http, CharacterDeleteRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.DeleteAsync(request, token)));
        app.MapPost("/internal/characters/entry",
            async (HttpRequest http, CharacterEntryRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.EntryAsync(request, token)));

        app.MapPost("/internal/runtime/acquire",
            async (HttpRequest http, RuntimeAcquireRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.AcquireAsync(request, token)));
        app.MapPost("/internal/runtime/save",
            async (HttpRequest http, RuntimeSaveRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.SaveAsync(request, token)));
        app.MapPost("/internal/runtime/release",
            async (HttpRequest http, RuntimeLeaseRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ReleaseAsync(request, token)));

        app.MapPost("/internal/equipment/load",
            async (HttpRequest http, EquipmentLoadRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.LoadEquipmentAsync(request, token)));
        app.MapPost("/internal/equipment/change",
            async (HttpRequest http, EquipmentSaveRequest request, CharacterRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ChangeEquipmentAsync(request, token)));
    }

    private static void MapNpcEndpoints(WebApplication app, DbWorkerOptions options)
    {
        app.MapPost("/internal/npcs/acquire",
            async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.AcquireAsync(request, token)));
        app.MapPost("/internal/npcs/renew",
            async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.RenewAsync(request, token)));
        app.MapPost("/internal/npcs/load",
            async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.LoadAsync(request, token)));
        app.MapPost("/internal/npcs/save",
            async (HttpRequest http, NpcSaveRequest request, NpcRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.SaveAsync(request, token)));
        app.MapPost("/internal/npcs/release",
            async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ReleaseAsync(request, token)));
        app.MapPost("/internal/npcs/owner",
            async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.OwnerAsync(request.MapId, token)));
        app.MapPost("/internal/skills/list",
            async (HttpRequest http, SkillCatalogRequest request, SkillRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ListAsync(token)));
        app.MapPost("/internal/npcs/spawns",
            async (HttpRequest http, NpcSpawnCatalogRequest request, NpcRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.SpawnsAsync(request, token)));
    }

    private static void MapCombatEndpoints(WebApplication app, DbWorkerOptions options)
    {
        app.MapPost("/internal/combat/catalog",
            async (HttpRequest http, CombatCatalogRequest request, CombatRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.CatalogAsync(token)));
        app.MapPost("/internal/combat/reward",
            async (HttpRequest http, CombatRewardRequest request, CombatRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.RewardAsync(request, token)));
        app.MapPost("/internal/items/catalog",
            async (HttpRequest http, ItemCatalogRequest request, ItemRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.CatalogAsync(token)));
        app.MapPost("/internal/items/reserve-ids",
            async (HttpRequest http, ItemIdReserveRequest request, ItemRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ReserveAsync(request, token)));
        app.MapPost("/internal/items/discard",
            async (HttpRequest http, ItemDiscardRequest request, CombatRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.DiscardAsync(request, token)));
    }

    private static void MapSocialAndEconomyEndpoints(WebApplication app, DbWorkerOptions options)
    {
        // 친구·길드. 명령마다 현재 상태 전체를 돌려준다.
        app.MapPost("/internal/social/command",
            async (HttpRequest http, SocialCommandRequestData request, SocialRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ExecuteAsync(request, token)));

        // 상점·우편·거래. 값은 서버가 정하고, 교환은 한 트랜잭션이며, CommandId 로 멱등하다.
        app.MapPost("/internal/shop/command",
            async (HttpRequest http, ShopCommandRequestData request, EconomyRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ShopAsync(request, token)));
        app.MapPost("/internal/mail/list",
            async (HttpRequest http, MailListRequestData request, EconomyRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.MailListAsync(request, token)));
        app.MapPost("/internal/mail/claim",
            async (HttpRequest http, MailClaimRequestData request, EconomyRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.MailClaimAsync(request, token)));
        app.MapPost("/internal/mail/send",
            async (HttpRequest http, MailSendRequestData request, EconomyRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.MailSendAsync(request, token)));
        app.MapPost("/internal/trade/settle",
            async (HttpRequest http, TradeSettleRequestData request, EconomyRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.TradeSettleAsync(request, token)));
    }

    private static void MapQuestAndRankingEndpoints(WebApplication app, DbWorkerOptions options)
    {
        // 퀘스트. 진행도는 처치 보상 트랜잭션이 함께 올린다.
        app.MapPost("/internal/quests/list",
            async (HttpRequest http, QuestListRequestData request, QuestRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.ListAsync(request, token)));
        app.MapPost("/internal/quests/accept",
            async (HttpRequest http, QuestCommandRequestData request, QuestRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.AcceptAsync(request, token)));
        app.MapPost("/internal/quests/complete",
            async (HttpRequest http, QuestCommandRequestData request, QuestRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.CompleteAsync(request, token)));

        // 랭킹.
        app.MapPost("/internal/ranking/query",
            async (HttpRequest http, RankingQueryRequest request, RankingService ranking, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await ranking.QueryAsync(request, token)));
    }

    private static void MapGmEndpoints(WebApplication app, DbWorkerOptions options)
    {
        // GM 명령. 감사 로그는 명령을 받은 LoginServer 쪽이 남긴다 - 누가 시켰는지는 거기만 안다.
        app.MapPost("/internal/gm/character",
            async (HttpRequest http, GmCharacterRequest request, GmRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.CharacterAsync(request, token)));
        app.MapPost("/internal/gm/item",
            async (HttpRequest http, GmItemGrantRequest request, GmRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.GrantItemAsync(request, token)));

        // 계정 이관. 접속 중인 캐릭터는 거절한다 — 그 판단은 저장소가 writer lease 로 한다.
        app.MapPost("/internal/gm/character/transfer",
            async (HttpRequest http, GmCharacterTransferRequest request, GmRepository repository, CancellationToken token) =>
                !Valid(http, request.WorldId, options)
                    ? UnauthorizedOrWorld(http, options)
                    : Results.Ok(await repository.TransferCharacterAsync(request, token)));
    }

    private static void MapLogEndpoints(WebApplication app, DbWorkerOptions options)
    {
        // DB가 없는 서버(Gateway·Field)가 게임 로그를 보내는 자리다. 큐에 넣고 바로 답한다.
        // 사람답지 않은 조작을 봤다는 보고. 제재가 아니라 관찰이고, 검토 목록의 재료가 된다.
        app.MapPost("/internal/anomaly/report",
            async (HttpRequest http, AnomalyReportRequest request, AnomalyRepository anomalies, CancellationToken token) =>
            {
                if (!Valid(http, request.WorldId, options))
                {
                    return UnauthorizedOrWorld(http, options);
                }

                return await anomalies.ReportAsync(request, token) ? Results.Ok(new { result = 0 }) : Results.BadRequest();
            });
        app.MapPost("/internal/logs/append",
            (HttpRequest http, GameLogAppendRequest request, GameLogWriter logs) =>
            {
                if (!Valid(http, request.WorldId, options))
                {
                    return UnauthorizedOrWorld(http, options);
                }

                if (request.Events.Count > 500)
                {
                    return Results.BadRequest();
                }

                return Results.Ok(new { accepted = logs.Enqueue(request.Events) });
            });
    }

    private static bool Authorized(HttpRequest request, DbWorkerOptions options) => options.AcceptedKeys.Matches(
        request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]);

    // 키가 맞아도 아무 경로나 부를 수 있으면 안 된다. 인터넷에 노출된 Gateway 하나가 탈취되었을 때
    // 아이템 지급·캐릭터 이관·캐릭터 생성·삭제·우편 발송까지 번지지 않게, 특권 경로는 부를 수 있는 역할을 좁힌다.
    private static bool AllowedFor(HttpRequest request)
    {
        string caller = request.Headers[InternalSecurity.CallerHeader].ToString();
        if (caller == InternalSecurity.OperatorRole)
        {
            return true;
        }

        if (request.Path.StartsWithSegments("/internal/gm") || request.Path.StartsWithSegments("/internal/characters"))
        {
            return caller == "character-info";
        }

        if (request.Path.StartsWithSegments("/internal/mail/send"))
        {
            return false;
        }

        return true;
    }

    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게.
    private static bool Valid(HttpRequest request, int world, DbWorkerOptions options)
        => Authorized(request, options) && world == options.WorldId;

    private static IResult UnauthorizedOrWorld(HttpRequest request, DbWorkerOptions options)
        => !Authorized(request, options) ? Results.Unauthorized() : Results.Ok(new { result = (int)CharacterServiceResult.WorldMismatch });
}
