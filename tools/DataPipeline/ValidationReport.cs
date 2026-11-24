namespace DataPipeline;

/// <summary>
/// 검증 결과를 모은다. 첫 오류에서 멈추지 않는 것이 중요하다 —
/// 기획자가 열 개를 고치려고 열 번 돌리게 되면 이 도구를 쓰지 않게 된다.
/// </summary>
public sealed class ValidationReport
{
    private readonly List<string> _errors = [];

    public bool HasErrors => _errors.Count > 0;
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>줄 번호 0 은 "줄을 특정할 수 없음"(파일 전체나 맵 자료의 문제)이다. 가짜 번호를 찍지 않고 파일 이름만 쓴다.</summary>
    public void Error(string file, int line, string message)
        => _errors.Add(line > 0 ? $"{file}:{line}  {message}" : $"{file}  {message}");

    public void Print()
    {
        foreach (var error in _errors)
        {
            Console.Error.WriteLine(error);
        }

        Console.Error.WriteLine($"검증 실패: 오류 {_errors.Count}건.");
    }
}
