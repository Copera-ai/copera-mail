using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GNative.Core.Store;

/// <summary>One result row, read by column name. Rows are copied out of the reader so a query can run while another is read.</summary>
internal sealed class Row
{
    private readonly Dictionary<string, int> _columns;
    private readonly object?[] _values;

    public Row(Dictionary<string, int> columns, object?[] values)
    {
        _columns = columns;
        _values = values;
    }

    public bool IsNull(string column) => _values[_columns[column]] is null;

    public string String(string column) => (string)_values[_columns[column]]!;

    public string? StringOrNull(string column) => (string?)_values[_columns[column]];

    public long Int64(string column) => Convert.ToInt64(_values[_columns[column]]!, CultureInfo.InvariantCulture);

    public long? Int64OrNull(string column) =>
        _values[_columns[column]] is { } value ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : null;

    public int Int(string column) => checked((int)Int64(column));

    public bool Bool(string column) => Int64(column) != 0;

    public byte[] Bytes(string column) => (byte[])_values[_columns[column]]!;

    /// <summary>The first column as text (single-column queries).</summary>
    public string FirstString() => (string)_values[0]!;

    /// <summary>The first column as an integer (single-column queries).</summary>
    public long FirstInt64() => Convert.ToInt64(_values[0]!, CultureInfo.InvariantCulture);
}

/// <summary>
/// A SQLite connection with the few helpers the store needs. Statements use <c>?</c> or <c>?N</c> placeholders (as the Swift
/// store does); they are rewritten to numbered parameters. One <see cref="Db"/> is used by one thread at a time (the store
/// holds a gate around it).
/// </summary>
internal sealed partial class Db : IDisposable
{
    private const int MaxCachedCommands = 256;

    private readonly Dictionary<string, (SqliteCommand Command, int Count)> _commands = new(StringComparer.Ordinal);

    public Db(SqliteConnection connection)
    {
        Connection = connection;
    }

    public SqliteConnection Connection { get; }

    /// <summary>Rows changed by the last <see cref="Execute"/>.</summary>
    public int ChangesCount { get; private set; }

    public long LastInsertRowId => Scalar<long>("SELECT last_insert_rowid()");

    public static string QuestionMarks(int count) => string.Join(", ", Enumerable.Repeat("?", count));

    public void Execute(string sql, params object?[] arguments)
    {
        using var scope = Prepare(sql, arguments);
        ChangesCount = scope.Command.ExecuteNonQuery();
    }

    public List<Row> Query(string sql, params object?[] arguments)
    {
        using var scope = Prepare(sql, arguments);
        using var reader = scope.Command.ExecuteReader();
        var columns = new Dictionary<string, int>(reader.FieldCount, StringComparer.Ordinal);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns[reader.GetName(i)] = i;
        }

        var rows = new List<Row>();
        while (reader.Read())
        {
            var values = new object?[reader.FieldCount];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(new Row(columns, values));
        }

        return rows;
    }

    public Row? QueryOne(string sql, params object?[] arguments) => Query(sql, arguments).FirstOrDefault();

    /// <summary>The first column of the first row, or <c>default</c> when there is none (or it is NULL).</summary>
    public T? Scalar<T>(string sql, params object?[] arguments)
    {
        using var scope = Prepare(sql, arguments);
        var value = scope.Command.ExecuteScalar();
        return value is null or DBNull ? default : (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
    }

    public List<string> Strings(string sql, params object?[] arguments) =>
        [.. Query(sql, arguments).Select(row => row.FirstString())];

    public List<long> Int64s(string sql, params object?[] arguments) =>
        [.. Query(sql, arguments).Select(row => row.FirstInt64())];

    public bool Exists(string sql, params object?[] arguments) => Scalar<long>(sql, arguments) != 0;

    public void Dispose()
    {
        foreach (var (command, _) in _commands.Values)
        {
            command.Dispose();
        }

        _commands.Clear();
        Connection.Dispose();
    }

    [GeneratedRegex(@"\?(\d*)")]
    private static partial Regex PlaceholderPattern();

    private static object ToParameter(object? value) => value switch
    {
        null => DBNull.Value,
        bool flag => flag ? 1L : 0L,
        int number => (long)number,
        ReadOnlyMemory<byte> bytes => bytes.ToArray(),
        _ => value,
    };

    private CommandScope Prepare(string sql, object?[] arguments)
    {
        if (!_commands.TryGetValue(sql, out var cached))
        {
            if (_commands.Count >= MaxCachedCommands)
            {
                foreach (var (command, _) in _commands.Values)
                {
                    command.Dispose();
                }

                _commands.Clear();
            }

            var next = 0;
            var highest = 0;
            var text = PlaceholderPattern().Replace(sql, match =>
            {
                var number = match.Groups[1].Length == 0 ? ++next : int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                highest = Math.Max(highest, number);
                return "?" + number.ToString(CultureInfo.InvariantCulture);
            });
            var created = Connection.CreateCommand();
            // CA2100: the statements are fixed text authored in this assembly (user text only ever travels as parameters).
#pragma warning disable CA2100
            created.CommandText = text;
#pragma warning restore CA2100
            cached = (created, highest);
            _commands[sql] = cached;
        }

        if (cached.Count != arguments.Length)
        {
            throw new InvalidOperationException($"Statement takes {cached.Count} arguments, {arguments.Length} given.");
        }

        cached.Command.Parameters.Clear();
        for (var i = 0; i < arguments.Length; i++)
        {
            cached.Command.Parameters.AddWithValue("?" + (i + 1).ToString(CultureInfo.InvariantCulture), ToParameter(arguments[i]));
        }

        return new CommandScope(cached.Command);
    }

    private readonly struct CommandScope(SqliteCommand command) : IDisposable
    {
        public SqliteCommand Command { get; } = command;

        // Cached commands stay alive for reuse; this only keeps the call sites tidy.
        public void Dispose()
        {
        }
    }
}
