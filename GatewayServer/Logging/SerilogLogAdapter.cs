using System;

using SuperSocketLite.SocketBase.Logging;

using Serilog;
// SuperSocketLite 에도 같은 이름의 LogEventLevel 이 있어 Serilog 쪽에 별칭을 붙인다.
using SerilogLevel = Serilog.Events.LogEventLevel;

namespace GatewayServer.Logging;

// SuperSocketLite의 ILog를 Serilog로 연결하는 어댑터.
public sealed class SerilogLogAdapter : ILog
{
    private readonly ILogger _logger;

    public SerilogLogAdapter(string name)
    {
        _logger = Log.ForContext("SourceContext", name);
    }

    public bool IsDebugEnabled => _logger.IsEnabled(SerilogLevel.Debug);
    public bool IsErrorEnabled => _logger.IsEnabled(SerilogLevel.Error);
    public bool IsFatalEnabled => _logger.IsEnabled(SerilogLevel.Fatal);
    public bool IsInfoEnabled => _logger.IsEnabled(SerilogLevel.Information);
    public bool IsWarnEnabled => _logger.IsEnabled(SerilogLevel.Warning);

    public void Debug(string message) => _logger.Debug(message);
    public void Error(string message) => _logger.Error(message);
    public void Error(string message, Exception exception) => _logger.Error(exception, message);
    public void Fatal(string message) => _logger.Fatal(message);
    public void Fatal(string message, Exception exception) => _logger.Fatal(exception, message);
    public void Info(string message) => _logger.Information(message);
    public void Warn(string message) => _logger.Warning(message);
}
