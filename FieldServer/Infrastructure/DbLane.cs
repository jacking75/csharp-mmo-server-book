namespace FieldServer.Infrastructure;

/// <summary>
/// DBWorker 요청이 서는 줄(R02). 밀렸을 때 먼저 통과해야 하는 요구로 나눈다.
/// </summary>
public enum DbLane { Admission, Save, Content }
