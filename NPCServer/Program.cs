using NPCServer;
using NPCServer.Infrastructure;
using NPCServer.Simulation;
var builder=Host.CreateApplicationBuilder(args);var options=builder.Configuration.GetSection("NPC").Get<NpcOptions>()??new();options.InternalKey=builder.Configuration["NPC:InternalKey"]??options.InternalKey;options.Validate();builder.Services.AddSingleton(options);builder.Services.AddHttpClient<DbWorkerClient>(c=>{c.BaseAddress=new Uri(options.DbWorkerUrl);c.Timeout=TimeSpan.FromSeconds(3);});builder.Services.AddHttpClient("fields",c=>c.Timeout=TimeSpan.FromSeconds(3));builder.Services.AddSingleton<NpcLoop>();builder.Services.AddHostedService(x=>x.GetRequiredService<NpcLoop>());builder.Build().Run();
