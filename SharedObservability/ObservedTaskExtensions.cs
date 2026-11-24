using Microsoft.Extensions.Logging;

namespace SharedObservability;

/// <summary>기다리지 않는 작업도 실패를 로그로 남겨 관찰 가능한 실패로 만든다.</summary>
public static class ObservedTaskExtensions
{
    public static void Observe(this Task task, ILogger logger, string operation)
        => _ = ObserveAsync(task, logger, operation);

    private static async Task ObserveAsync(Task task, ILogger logger, string operation)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Background task failed. Operation={Operation}", operation);
        }
    }
}
