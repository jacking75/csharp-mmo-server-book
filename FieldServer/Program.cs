using FieldServer;
using FieldServer.Infrastructure;
using FieldServer.World;
using FieldServer.Networking;
using SharedProtocol;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("Field").Get<FieldOptions>() ?? new FieldOptions();
options.Validate();
var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
identity.Validate("field", true);
if (identity.WorldId != options.WorldId)
    throw new InvalidOperationException("Field ServiceIdentity world does not match Field world.");
var internalKey = builder.Configuration["Field:InternalKey"];
if (string.IsNullOrWhiteSpace(internalKey))
    throw new InvalidOperationException("Field:InternalKey must be supplied by an environment variable.");
var npcInternalKey = builder.Configuration["Field:NpcInternalKey"];
if (string.IsNullOrWhiteSpace(npcInternalKey))
    throw new InvalidOperationException("Field:NpcInternalKey must be supplied by an environment variable.");

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(identity);
builder.Services.AddSingleton(new ServerInstance(identity));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<FieldWorld>();
builder.Services.AddSingleton<SkillCatalog>();
builder.Services.AddSingleton<AdmissionRegistry>();
builder.Services.AddHttpClient<DbWorkerClient>((services, client) =>
{
    var field = services.GetRequiredService<FieldOptions>();
    if (!Uri.TryCreate(field.DbWorkerUrl, UriKind.Absolute, out var uri)) throw new InvalidOperationException("Field:DbWorkerUrl is invalid.");
    client.BaseAddress = uri;
    client.Timeout = TimeSpan.FromSeconds(3);
});
builder.Services.AddHttpClient<NpcClient>((services, client) =>
{
    var field = services.GetRequiredService<FieldOptions>();
    if (!Uri.TryCreate(field.NpcServerUrl, UriKind.Absolute, out var uri)) throw new InvalidOperationException("Field:NpcServerUrl is invalid.");
    client.BaseAddress = uri;
    client.Timeout = TimeSpan.FromSeconds(3);
    client.DefaultRequestHeaders.Add("X-Npc-Key", npcInternalKey);
});
builder.Services.AddSingleton<FieldRuntime>();
builder.Services.AddSingleton<DbOperationProcessor>();
builder.Services.AddHostedService(services => services.GetRequiredService<DbOperationProcessor>());
builder.Services.AddHostedService(services => services.GetRequiredService<FieldRuntime>());
builder.Services.AddHostedService<AdmissionCleanupService>();
builder.Services.AddHostedService<FieldGameServer>();

var app = builder.Build();
bool Authorized(HttpRequest request) => request.Headers.TryGetValue("X-Internal-Key", out var value)
    && string.Equals(value, internalKey, StringComparison.Ordinal);

app.MapPost("/internal/field/join", async (HttpRequest request, FieldJoinRequest join, FieldRuntime runtime, CancellationToken token) =>
{
    if (!Authorized(request)) return Results.Unauthorized();
    if (!IsValid(join)) return Results.BadRequest();
    return Results.Ok(await runtime.JoinAsync(join, token));
});
app.MapPost("/internal/field/leave", async (HttpRequest request, FieldLeaveRequest leave, FieldRuntime runtime, CancellationToken token) =>
{
    if (!Authorized(request)) return Results.Unauthorized();
    if (!IsGuid(leave.GatewayInstanceId) || !IsGuid(leave.AdmissionId)) return Results.BadRequest();
    return await runtime.LeaveAsync(leave.GatewayInstanceId, leave.AdmissionId, token)
        ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});
app.MapPost("/internal/field/renew", (HttpRequest request, FieldRenewRequest renew, AdmissionRegistry registry) =>
{
    if (!Authorized(request)) return Results.Unauthorized();
    if (!IsGuid(renew.GatewayInstanceId) || renew.AdmissionIds.Count > 200
        || renew.AdmissionIds.Distinct().Count() != renew.AdmissionIds.Count || renew.AdmissionIds.Any(id => !IsGuid(id)))
        return Results.BadRequest();
    return Results.Ok(registry.Renew(renew.GatewayInstanceId, renew.AdmissionIds));
});
app.MapPost("/internal/npcs/snapshot", async (HttpRequest request, NpcFieldSnapshot snapshot, FieldRuntime runtime, DbWorkerClient dbWorker, CancellationToken token) =>
{
    if (!request.Headers.TryGetValue("X-Npc-Key", out var key) || !string.Equals(key, npcInternalKey, StringComparison.Ordinal)) return Results.Unauthorized();
    if (snapshot.WorldId != options.WorldId || !options.ServedMapIds.Contains(snapshot.MapId) || snapshot.OwnerEpoch <= 0 || snapshot.Sequence < 0 || snapshot.Npcs.Length > 16 || snapshot.Npcs.Select(npc => npc.NpcId).Distinct().Count() != snapshot.Npcs.Length || snapshot.Npcs.Any(npc => npc.NpcId <= 0 || !float.IsFinite(npc.X) || !float.IsFinite(npc.Y)) || !snapshot.NpcInstanceId.StartsWith("npc:") || !Guid.TryParseExact(snapshot.NpcInstanceId[4..], "N", out _)) return Results.BadRequest();
    var owner = await dbWorker.NpcOwnerAsync(snapshot.WorldId, token);
    if (owner.Result != 0 || owner.Data is null || owner.Data.OwnerEpoch != snapshot.OwnerEpoch || owner.Data.OwnerId != snapshot.NpcInstanceId) return Results.Unauthorized();
    await runtime.QueueNpcSnapshotAsync(snapshot, token);
    return Results.Ok(new { result = 0 });
});
app.MapPost("/internal/field/transfer/prepare", async (HttpRequest request, FieldTransferPrepareRequest transfer, FieldRuntime runtime, CancellationToken token) =>
{
    if (!Authorized(request)) return Results.Unauthorized();
    return await runtime.PrepareTransferAsync(transfer, token) ? Results.Ok(new { result = 0 }) : Results.BadRequest();
});
app.MapPost("/internal/field/transfer/commit", async (HttpRequest request, FieldTransferCommitRequest transfer, FieldRuntime runtime, CancellationToken token) =>
{
    if (!Authorized(request) || !IsGuid(transfer.TransferId) || !IsGuid(transfer.GatewayInstanceId) || !IsGuid(transfer.AdmissionId)) return Results.Unauthorized();
    return await runtime.CommitTransferAsync(transfer, token) ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status409Conflict);
});
app.MapPost("/internal/field/transfer/cancel", async (HttpRequest request, FieldTransferCommitRequest transfer, FieldRuntime runtime, CancellationToken token) =>
{
    if (!Authorized(request) || !IsGuid(transfer.TransferId) || !IsGuid(transfer.GatewayInstanceId) || !IsGuid(transfer.AdmissionId)) return Results.Unauthorized();
    return await runtime.CancelTransferAsync(transfer, token) ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status409Conflict);
});
app.MapPost("/internal/field/transfer/activate", async (HttpRequest request, FieldTransferCommitRequest transfer, FieldRuntime runtime, CancellationToken token) =>
{
    if (!Authorized(request) || !IsGuid(transfer.TransferId) || !IsGuid(transfer.GatewayInstanceId) || !IsGuid(transfer.AdmissionId)) return Results.Unauthorized();
    var join = new FieldJoinRequest { GatewayInstanceId = transfer.GatewayInstanceId, SessionId = transfer.SessionId, AdmissionId = transfer.AdmissionId, AccountId = transfer.AccountId, CharacterId = transfer.CharacterId, NickName = transfer.NickName, WorldId = transfer.WorldId, ChannelId = transfer.ChannelId, MapId = transfer.TargetMapId, AccountAdmissionId = transfer.AdmissionId, RouteEpoch = transfer.RouteEpoch };
    return Results.Ok(await runtime.ActivateTransferAsync(transfer, join, token));
});
app.Run();

static bool IsValid(FieldJoinRequest request) => request.AccountId > 0 && request.CharacterId > 0
    && !string.IsNullOrWhiteSpace(request.SessionId) && request.MapId > 0 && !string.IsNullOrWhiteSpace(request.AccountAdmissionId)
    && request.NickName is { Length: > 0 and <= 32 } && IsGuid(request.GatewayInstanceId) && IsGuid(request.AdmissionId);
static bool IsGuid(string value) => Guid.TryParseExact(value, "N", out _);
