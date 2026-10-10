using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Koukei.Data;

internal sealed class SqliteQueryFunctions : DbConnectionInterceptor
{
    public static string SearchKey(string value) => SqliteSearchIndex.Normalize(value);
    public static long? UtcTicks(DateTimeOffset? value) => value?.UtcTicks;
    private static readonly Func<long, DateTimeOffset> ReadTimestamp =
        new DateTimeOffsetToBinaryConverter().ConvertFromProviderExpression.Compile();
    public static bool AfterId(Guid left, Guid right) => throw new InvalidOperationException("SQL only.");
    public static bool AfterText(string left, string right) => throw new InvalidOperationException("SQL only.");
    public static bool BeforeText(string left, string right) => throw new InvalidOperationException("SQL only.");
    internal static readonly SqliteQueryFunctions Instance = new();
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Register(connection);
    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Register(connection); return Task.CompletedTask;
    }
    internal static void Register(DbConnection connection)
    {
        if (connection is SqliteConnection sqlite)
        {
            var scorer = new NameSimilarityScorer();
            sqlite.CreateFunction<string, string, int>("koukei_name_similarity", scorer.Evaluate, isDeterministic: true);
            sqlite.CreateFunction<string, string>("koukei_search_key", SqliteSearchIndex.Normalize, isDeterministic: true);
            sqlite.CreateFunction<string?, string>("koukei_role_key", KoukeiDbContext.NormalizeRoleName, isDeterministic: true);
            sqlite.CreateFunction<long?, long?>("koukei_utc_ticks",
                value => value.HasValue ? ReadTimestamp(value.Value).UtcTicks : null, isDeterministic: true);
            sqlite.CreateFunction<string, string>("koukei_storage_root", path =>
            {
                if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("An absolute file location is required.");
                return FileLocationPreparation.RootPath(Path.GetPathRoot(path)!);
            }, isDeterministic: true);
            sqlite.CreateFunction<string, string>("koukei_relative_path", path => Path.GetRelativePath(Path.GetPathRoot(path)!, path), isDeterministic: true);
            sqlite.CreateFunction<string, string>("koukei_relative_key", path => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path, isDeterministic: true);
            sqlite.CreateFunction<string, bool>("koukei_valid_storage_root", path =>
            {
                try { return Path.IsPathFullyQualified(path) && FileLocationPreparation.RootPath(path) == path; }
                catch (ArgumentException) { return false; }
                catch (NotSupportedException) { return false; }
            }, isDeterministic: true);
        }
    }
    public static int NameSimilarity(string first, string second)
    {
        return Score(Tokens(first), Tokens(second));
    }

    private static HashSet<string> Tokens(string value) => value.Split([' ', '-', '_', ':', '.', ',', '·', '—', '–'], StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x.Trim()).Where(x => x.Length > 1).Select(x => x.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);

    private static int Score(HashSet<string> left, HashSet<string> right)
    {
        if (left.Count == 0 || right.Count == 0) return 0;
        return left.SetEquals(right) ? 8 : Math.Min(7, left.Count(right.Contains) * 2);
    }

    // Per-connection, bounded memoization avoids parsing the source once per candidate
    // and benefits repeated names without retaining an entire library in memory.
    private sealed class NameSimilarityScorer
    {
        private string? _source;
        private HashSet<string> _tokens = [];
        private readonly Dictionary<string, int> _scores = new(StringComparer.Ordinal);
        public int Evaluate(string source, string candidate)
        {
            if (!string.Equals(_source, source, StringComparison.Ordinal))
            {
                _source = source;
                _tokens = Tokens(source);
                _scores.Clear();
            }
            if (_scores.TryGetValue(candidate, out var cached)) return cached;
            var score = Score(_tokens, Tokens(candidate));
            if (_scores.Count < 2048) _scores.Add(candidate, score);
            return score;
        }
    }
}
