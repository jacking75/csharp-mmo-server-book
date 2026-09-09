using System.Globalization;

namespace DataPipeline;

/// <summary>
/// 기획 CSV 한 장. 헤더 이름으로 칸을 읽고, 잘못된 값은 파일·줄 번호와 함께 오류로 모은다.
///
/// 파서를 직접 쓴 이유는 이 저장소의 기획 자료가 따옴표·줄바꿈 없는 단순한 표이기 때문이다.
/// 값에 쉼표가 들어가야 할 만큼 자료가 복잡해지면 그때 CSV 라이브러리로 갈아탄다.
/// </summary>
public sealed class CsvTable
{
    private readonly Dictionary<string, int> _columns;
    private readonly List<string[]> _rows = [];

    public string Name { get; }
    public IReadOnlyList<string[]> Rows => _rows;

    private CsvTable(string name, Dictionary<string, int> columns) { Name = name; _columns = columns; }

    public static CsvTable Load(string path, ValidationReport report)
    {
        var lines = File.ReadAllLines(path);
        var name = Path.GetFileName(path);
        if (lines.Length == 0)
        {
            report.Error(name, 0, "빈 파일이다. 최소한 헤더 줄이 있어야 한다.");
            return new CsvTable(name, []);
        }

        var header = Split(lines[0]);
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < header.Length; index++)
        {
            if (!columns.TryAdd(header[index], index)) report.Error(name, 1, $"헤더에 같은 이름이 두 번 있다: {header[index]}");
        }

        var table = new CsvTable(name, columns);
        for (var line = 1; line < lines.Length; line++)
        {
            if (string.IsNullOrWhiteSpace(lines[line])) continue;
            var values = Split(lines[line]);
            if (values.Length != header.Length)
            {
                report.Error(name, line + 1, $"칸 수가 헤더와 다르다. 헤더 {header.Length}칸, 이 줄 {values.Length}칸.");
                continue;
            }

            table._rows.Add(values);
        }

        return table;
    }

    public void RequireColumns(ValidationReport report, params string[] names)
    {
        foreach (var column in names.Where(column => !_columns.ContainsKey(column)))
            report.Error(Name, 1, $"필요한 칸이 없다: {column}");
    }

    public string Text(string[] row, string column) => _columns.TryGetValue(column, out var index) ? row[index] : string.Empty;

    public long Integer(string[] row, string column, int line, ValidationReport report)
    {
        var text = Text(row, column);
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return value;
        report.Error(Name, line, $"{column} 은 정수여야 한다: '{text}'");
        return 0;
    }

    public double Number(string[] row, string column, int line, ValidationReport report)
    {
        var text = Text(row, column);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return value;
        report.Error(Name, line, $"{column} 은 숫자여야 한다: '{text}'");
        return 0;
    }

    /// <summary>줄 번호는 헤더를 1로 세므로 첫 자료 줄이 2다. 기획자가 편집기에서 보는 번호와 같다.</summary>
    public int LineOf(int rowIndex) => rowIndex + 2;

    private static string[] Split(string line) => [.. line.Split(',').Select(value => value.Trim())];
}

/// <summary>
/// 검증 결과를 모은다. 첫 오류에서 멈추지 않는 것이 중요하다 —
/// 기획자가 열 개를 고치려고 열 번 돌리게 되면 이 도구를 쓰지 않게 된다.
/// </summary>
public sealed class ValidationReport
{
    private readonly List<string> _errors = [];

    public bool HasErrors => _errors.Count > 0;
    public IReadOnlyList<string> Errors => _errors;

    public void Error(string file, int line, string message) => _errors.Add($"{file}:{line}  {message}");

    public void Print()
    {
        foreach (var error in _errors) Console.Error.WriteLine(error);
        Console.Error.WriteLine($"검증 실패: 오류 {_errors.Count}건.");
    }
}
