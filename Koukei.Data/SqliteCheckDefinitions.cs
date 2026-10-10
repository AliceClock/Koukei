using System.Text;
using System.Text.Json;

namespace Koukei.Data;

/// <summary>Extract CHECK expressions without treating quoted text or comments as SQL syntax.</summary>
internal static class SqliteCheckDefinitions
{
    private sealed record Token(string Value, bool Keyword = false);

    public static IReadOnlyList<string> Read(string sql)
    {
        var tokens = Lex(sql); var checks = new List<string>();
        for (var index = 0; index < tokens.Count; index++)
        {
            if (!tokens[index].Keyword || tokens[index].Value != "I:CHECK" ||
                index + 1 >= tokens.Count || tokens[index + 1].Value != "P:(") continue;
            var expression = new List<string>(); var depth = 1; index += 2;
            for (; index < tokens.Count; index++)
            {
                var value = tokens[index].Value;
                if (value == "P:(") depth++;
                if (value == "P:)") depth--;
                if (depth == 0) break;
                expression.Add(value);
            }
            if (depth != 0) throw new InvalidDataException("Unbalanced CHECK expression.");
            checks.Add(JsonSerializer.Serialize(expression));
        }
        return checks.Order(StringComparer.Ordinal).ToArray();
    }

    private static List<Token> Lex(string sql)
    {
        var result = new List<Token>();
        for (var index = 0; index < sql.Length;)
        {
            var value = sql[index];
            if (char.IsWhiteSpace(value)) { index++; continue; }
            if (value == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
            { index += 2; while (index < sql.Length && sql[index] != '\n') index++; continue; }
            if (value == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
            {
                var end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (end < 0) throw new InvalidDataException("Unterminated SQL comment.");
                index = end + 2; continue;
            }
            if (value is '\'' or '"' or '`' or '[')
            {
                var close = value == '[' ? ']' : value; var literal = value == '\'';
                var text = new StringBuilder(); var closed = false; index++;
                while (index < sql.Length)
                {
                    var current = sql[index++];
                    if (current != close) { text.Append(current); continue; }
                    if (index < sql.Length && sql[index] == close && value != '[')
                    { text.Append(close); index++; continue; }
                    closed = true; break;
                }
                if (!closed) throw new InvalidDataException("Unterminated SQL quotation.");
                result.Add(new((literal ? "L:" : "I:") + (literal ? text.ToString() : text.ToString().ToUpperInvariant())));
                continue;
            }
            if (char.IsLetterOrDigit(value) || value is '_' or '$')
            {
                var start = index++;
                while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] is '_' or '$')) index++;
                result.Add(new("I:" + sql[start..index].ToUpperInvariant(), true)); continue;
            }
            result.Add(new("P:" + value)); index++;
        }
        return result;
    }
}
