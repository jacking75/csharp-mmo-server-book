namespace SharedPersistence;

/// <summary>쓰기 트랜잭션이 Serializable이 아니다. DB에 닿지 못한 것과 구분해, 시작 검사가 이것만 치명으로 다루게 한다.</summary>
public sealed class WriteIsolationException(string message) : InvalidOperationException(message);
