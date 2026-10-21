using System.Diagnostics;
using System.Text;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace SharedObservability;

public static class GameServerLogging
{
    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{ServiceName}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}";

    // 6개 서버가 같은 방식으로 Serilog를 붙인다.
    // Host.CreateApplicationBuilder(Gateway)와 WebApplication.CreateBuilder(나머지 5개) 둘 다 IHostApplicationBuilder다.
    public static void AddGameServerLogging(this IHostApplicationBuilder builder, string serviceName)
    {
        // 표준 출력을 파일로 받는 쪽(Start-Servers.ps1의 *.stdout.log)이 한글 로그를 UTF-8로 받도록
        // 콘솔 싱크를 만들기 전에 인코딩을 고정한다. 안 하면 Windows 콘솔 코드페이지(949)로 써진다.
        Console.OutputEncoding = Encoding.UTF8;

        // WorldId는 6개 서버가 모두 갖는 ServiceIdentity 설정에서 읽는다.
        var worldId = int.TryParse(builder.Configuration["ServiceIdentity:WorldId"], out var parsed) ? parsed : 0;

        // 부트스트랩 로거를 설정 파일 기반 로거로 교체한다.
        // 로그 레벨은 appsettings의 Serilog 섹션이 정한다 — 레벨을 바꾸려고 재배포하지 않기 위해서다.
        // 싱크는 6개 서버가 같아야 하므로 코드가 정한다. 특히 파일 경로에는 인스턴스마다 고유한 serviceName을 넣는다.
        // 한 바이너리를 여러 프로세스로 띄우기 때문에(Field 4개, Gateway 3개 …) 경로가 같으면 로그가 한 파일에 뒤섞인다.
        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .Enrich.With(new CorrelationIdEnricher())
            .Enrich.WithProperty(LogFields.ServiceName, serviceName)
            .Enrich.WithProperty(LogFields.WorldId, worldId)
            // 동기 콘솔 싱크는 부하 시 모든 처리 스레드를 잠금 앞에 줄 세운다. 배경 스레드가 대신 쓴다.
            .WriteTo.Async(sink => sink.Console(outputTemplate: OutputTemplate))
            .WriteTo.Async(sink => sink.File(
                $"logs/{serviceName}-.log",
                outputTemplate: OutputTemplate,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14))
            .CreateLogger();

        builder.Logging.ClearProviders();
        builder.Services.AddSerilog();
    }

    // 상관 ID는 TraceId다. 로그에서 본 ID를 그대로 Jaeger에 넣으면 그 요청의 span이 나온다.
    // 미들웨어가 아니라 enricher인 이유는 HTTP 요청 바깥(Gateway의 TCP 처리 스레드, 배경 루프)에도 같은 규칙이 필요해서다.
    private sealed class CorrelationIdEnricher : ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory factory)
            => logEvent.AddPropertyIfAbsent(factory.CreateProperty(LogFields.CorrelationId,
                Activity.Current?.TraceId.ToString() ?? string.Empty));
    }
}
