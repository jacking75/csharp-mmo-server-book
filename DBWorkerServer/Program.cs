using DBWorkerServer;
using SharedPersistence;
using SharedProtocol;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRelationalPersistence(builder.Configuration);
var options = builder.Configuration.GetSection("DBWorker").Get<DbWorkerOptions>() ?? new DbWorkerOptions();
options.InternalKey = builder.Configuration["DBWorker:InternalKey"] ?? options.InternalKey;
options.Validate();
var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
identity.Validate("db-worker", true);
if (identity.WorldId != options.WorldId)
    throw new InvalidOperationException("DBWorker ServiceIdentity world does not match DBWorker world.");
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(identity);
builder.Services.AddSingleton(new ServerInstance(identity));
var databaseProvider = builder.Configuration[$"{RelationalDatabaseOptions.SectionName}:Provider"] ?? string.Empty;
builder.Services.AddSingleton(new DbRequestLimiter(databaseProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase) ? 8 : 64));
builder.Services.AddScoped<CharacterRepository>();
builder.Services.AddScoped<NpcRepository>();
builder.Services.AddScoped<SkillRepository>();
var app = builder.Build();

app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/internal")
        || !HttpMethods.IsPost(context.Request.Method))
    {
        await next();
        return;
    }

    var limiter = context.RequestServices.GetRequiredService<DbRequestLimiter>();
    if (!limiter.TryEnter(out var lease))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new { result = (int)CharacterServiceResult.Overloaded });
        return;
    }

    using (lease)
    {
        await next();
    }
});

bool Authorized(HttpRequest request) => request.Headers.TryGetValue("X-Internal-Key", out var value)
    && string.Equals(value, options.InternalKey, StringComparison.Ordinal);
bool Valid(HttpRequest request, int world) => Authorized(request) && world == options.WorldId;
IResult UnauthorizedOrWorld(HttpRequest request, int world) => !Authorized(request) ? Results.Unauthorized() : Results.Ok(new { result = (int)CharacterServiceResult.WorldMismatch });

app.MapPost("/internal/characters/list", async (HttpRequest http, CharacterListRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ListAsync(request.AccountId, token)));
app.MapPost("/internal/characters/defaults", async (HttpRequest http, CharacterDefaultsRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.DefaultsAsync(token)));
app.MapPost("/internal/characters/create", async (HttpRequest http, CharacterCreateRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.CreateAsync(request, token)));
app.MapPost("/internal/characters/delete", async (HttpRequest http, CharacterDeleteRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.DeleteAsync(request, token)));
app.MapPost("/internal/characters/entry", async (HttpRequest http, CharacterEntryRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.EntryAsync(request, token)));
app.MapPost("/internal/runtime/acquire", async (HttpRequest http, RuntimeAcquireRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.AcquireAsync(request, token)));
app.MapPost("/internal/runtime/save", async (HttpRequest http, RuntimeSaveRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.SaveAsync(request, token)));
app.MapPost("/internal/runtime/release", async (HttpRequest http, RuntimeLeaseRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ReleaseAsync(request, token)));
app.MapPost("/internal/equipment/load", async (HttpRequest http, EquipmentLoadRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.LoadEquipmentAsync(request, token)));
app.MapPost("/internal/equipment/change", async (HttpRequest http, EquipmentSaveRequest request, CharacterRepository repository, CancellationToken token) =>
    !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ChangeEquipmentAsync(request, token)));
app.MapPost("/internal/npcs/acquire", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.AcquireAsync(request, token)));
app.MapPost("/internal/npcs/renew", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.RenewAsync(request, token)));
app.MapPost("/internal/npcs/load", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.LoadAsync(request, token)));
app.MapPost("/internal/npcs/save", async (HttpRequest http, NpcSaveRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.SaveAsync(request, token)));
app.MapPost("/internal/npcs/release", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ReleaseAsync(request, token)));
app.MapPost("/internal/npcs/owner", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.OwnerAsync(token)));
app.MapPost("/internal/skills/list", async (HttpRequest http, SkillCatalogRequest request, SkillRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ListAsync(token)));
app.Run();
