using System.Globalization;
using System.Text;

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

    /// <summary>파일을 읽지 못해 이미 오류를 낸 표다. 칸 이름이 없다는 오류를 줄줄이 더 내지 않는다.</summary>
    private bool _unreadable;

    private CsvTable(string name, Dictionary<string, int> columns, bool unreadable = false) { Name = name; _columns = columns; _unreadable = unreadable; }

    public static CsvTable Load(string path, ValidationReport report)
    {
        var name = Path.GetFileName(path);
        string[] lines;
        try
        {
            // UTF-8 이 아닌 바이트를 만나면 글자를 �(U+FFFD)로 바꾸는 대신 예외를 던지게 한다.
            // 한국어 엑셀의 "CSV"(CP949)로 저장하면 이름이 깨진 채 DB 에 들어가는 것을 여기서 막는다.
            lines = File.ReadAllLines(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true));
        }
        catch (DecoderFallbackException)
        {
            report.Error(name, 0, "UTF-8 이 아니다. 편집기에서 'CSV UTF-8' 로 다시 저장해야 한다.");
            return new CsvTable(name, [], unreadable: true);
        }

        if (lines.Length == 0)
        {
            report.Error(name, 0, "빈 파일이다. 최소한 헤더 줄이 있어야 한다.");
            return new CsvTable(name, [], unreadable: true);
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

    /// <summary>필요한 칸이 모두 있으면 true. 없는 칸마다 오류를 한 건씩 낸다.</summary>
    public bool RequireColumns(ValidationReport report, params string[] names)
    {
        if (_unreadable) return false;
        var missing = names.Where(column => !_columns.ContainsKey(column)).ToArray();
        foreach (var column in missing) report.Error(Name, 1, $"필요한 칸이 없다: {column}");
        return missing.Length == 0;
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

    /// <summary>줄 번호 0 은 "줄을 특정할 수 없음"(파일 전체나 맵 자료의 문제)이다. 가짜 번호를 찍지 않고 파일 이름만 쓴다.</summary>
    public void Error(string file, int line, string message) => _errors.Add(line > 0 ? $"{file}:{line}  {message}" : $"{file}  {message}");

    public void Print()
    {
        foreach (var error in _errors) Console.Error.WriteLine(error);
        Console.Error.WriteLine($"검증 실패: 오류 {_errors.Count}건.");
    }
}
