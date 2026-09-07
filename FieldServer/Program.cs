using FieldServer;
using SharedProtocol;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("Field").Get<FieldOptions>() ?? new FieldOptions();
options.Validate();
var internalKey = builder.Configuration["Field:InternalKey"];
if (string.IsNullOrWhiteSpace(internalKey))
    throw new InvalidOperationException("Field:InternalKey must be supplied by an environment variable.");

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AdmissionRegistry>();
builder.Services.AddHostedService<AdmissionCleanupService>();

var app = builder.Build();
bool Authorized(HttpRequest request) => request.Headers.TryGetValue("X-Internal-Key", out var value)
    && string.Equals(value, internalKey, StringComparison.Ordinal);

app.MapPost("/internal/field/join", (HttpRequest request, FieldJoinRequest join, AdmissionRegistry registry) =>
{
    if (!Authorized(request)) return Results.Unauthorized();
    if (!IsValid(join)) return Results.BadRequest();
    return Results.Ok(registry.Join(join));
});
app.MapPost("/internal/field/leave", (HttpRequest request, FieldLeaveRequest leave, AdmissionRegistry registry) =>
{
    if (!Authorized(request)) return Results.Unauthorized();
    if (!IsGuid(leave.GatewayInstanceId) || !IsGuid(leave.AdmissionId)) return Results.BadRequest();
    registry.Leave(leave.GatewayInstanceId, leave.AdmissionId);
    return Results.Ok(new { result = 0 });
});
app.MapPost("/internal/field/renew", (HttpRequest request, FieldRenewRequest renew, AdmissionRegistry registry) =>
{
    if (!Authorized(request)) return Results.Unauthorized();
    if (!IsGuid(renew.GatewayInstanceId) || renew.AdmissionIds.Count > 200
        || renew.AdmissionIds.Distinct().Count() != renew.AdmissionIds.Count || renew.AdmissionIds.Any(id => !IsGuid(id)))
        return Results.BadRequest();
    return Results.Ok(registry.Renew(renew.GatewayInstanceId, renew.AdmissionIds));
});
app.Run();

static bool IsValid(FieldJoinRequest request) => request.AccountId > 0 && request.CharacterId > 0
    && !string.IsNullOrWhiteSpace(request.NickName) && IsGuid(request.GatewayInstanceId) && IsGuid(request.AdmissionId);
static bool IsGuid(string value) => Guid.TryParseExact(value, "N", out _);
