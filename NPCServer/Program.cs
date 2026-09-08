using NPCServer;
using NPCServer.Infrastructure;
using NPCServer.Simulation;
using SharedProtocol;
var builder=WebApplication.CreateBuilder(args);var options=builder.Configuration.GetSection("NPC").Get<NpcOptions>()??new();options.InternalKey=builder.Configuration["NPC:InternalKey"]??options.InternalKey;options.Validate();var identity=builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>()??new ServerIdentityOptions();identity.Validate("npc",true);if(identity.WorldId!=options.WorldId)throw new InvalidOperationException("NPC ServiceIdentity world does not match NPC world.");builder.Services.AddSingleton(options);builder.Services.AddSingleton(identity);builder.Services.AddSingleton(new ServerInstance(identity));builder.Services.AddHttpClient<DbWorkerClient>(c=>{c.BaseAddress=new Uri(options.DbWorkerUrl);c.Timeout=TimeSpan.FromSeconds(3);});builder.Services.AddHttpClient("fields",c=>c.Timeout=TimeSpan.FromMilliseconds(500));builder.Services.AddSingleton<NpcCombatQueue>();builder.Services.AddSingleton<NpcLoop>();builder.Services.AddHostedService(x=>x.GetRequiredService<NpcLoop>());

var app = builder.Build();
app.MapPost("/internal/npcs/damage", async (HttpRequest request, NpcDamageRequest damage, NpcCombatQueue queue, CancellationToken token) =>
{
    if (!request.Headers.TryGetValue("X-Npc-Key", out var key) || !string.Equals(key, options.InternalKey, StringComparison.Ordinal)) return Results.Unauthorized();
    if (damage.WorldId != options.WorldId || damage.NpcId <= 0 || damage.Damage <= 0) return Results.BadRequest();
    var result = await queue.EnqueueAsync(damage).WaitAsync(TimeSpan.FromSeconds(3), token);
    return Results.Ok(result);
});
app.Run();
