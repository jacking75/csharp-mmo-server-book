using System.Text;

namespace DatabaseMigrator;

/// <summary>
/// 마이그레이션 스크립트를 문장 단위로 쪼갠다. MySQL에서 문장마다 진행을 기록하려고 쓴다.
/// 작은따옴표·큰따옴표·백틱 안의 세미콜론과 주석(<c>--</c> 줄 주석, <c>/* */</c>)은 문장 경계가 아니다.
/// 주석은 결과에서 뺀다 — 주석만 고친 스크립트가 "이미 적용된 문장이 바뀌었다"로 걸리지 않게.
/// 저장 프로시저·트리거(<c>DELIMITER</c>)는 지원하지 않는다. 이 저장소의 마이그레이션은 쓰지 않는다.
/// </summary>
public static class SqlScriptSplitter
{
    public static IReadOnlyList<string> Split(string script)
    {
        var statements = new List<string>();
        var current = new StringBuilder();

        void EndStatement()
        {
            var statement = current.ToString().Trim();
            if (statement.Length > 0)
            {
                statements.Add(statement);
            }

            current.Clear();
        }

        for (var index = 0; index < script.Length; index++)
        {
            var character = script[index];
            if (character == '-' && index + 1 < script.Length && script[index + 1] == '-')
            {
                while (index < script.Length && script[index] != '\n')
                {
                    index++;
                }

                current.Append('\n');
            }
            else if (character == '/' && index + 1 < script.Length && script[index + 1] == '*')
            {
                var end = script.IndexOf("*/", index + 2, StringComparison.Ordinal);
                index = end < 0 ? script.Length : end + 1;
                current.Append(' ');
            }
            else if (character is '\'' or '"' or '`')
            {
                index = CopyQuoted(script, index, current);
            }
            else if (character == ';')
            {
                EndStatement();
            }
            else
            {
                current.Append(character);
            }
        }

        EndStatement();
        return statements;
    }

    /// <summary><paramref name="index"/>의 여는 따옴표부터 닫는 따옴표까지 옮기고, 닫는 따옴표의 위치를 돌려준다.</summary>
    private static int CopyQuoted(string script, int index, StringBuilder current)
    {
        var quote = script[index];
        current.Append(quote);

        // 따옴표 안은 그대로 옮긴다. 같은 따옴표를 두 번 쓰면(''), 또는 \ 뒤의 문자는 닫는 따옴표가 아니다.
        while (++index < script.Length)
        {
            current.Append(script[index]);
            if (script[index] == '\\' && quote != '`' && index + 1 < script.Length)
            {
                current.Append(script[++index]);
            }
            else if (script[index] == quote)
            {
                if (index + 1 < script.Length && script[index + 1] == quote)
                {
                    current.Append(script[++index]);
                }
                else
                {
                    break;
                }
            }
        }

        return index;
    }
}
