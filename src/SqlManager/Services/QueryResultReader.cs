using System.Data.Common;
using System.Globalization;

namespace SqlManager;

/// <summary>
/// Materializes an arbitrary result set into plain strings so the CLI and TUI can render
/// provider-agnostic tables without every caller learning the provider reader APIs.
/// </summary>
internal static class QueryResultReader
{
    public const int DefaultMaxRows = 500;
    public const string NullValueText = "NULL";

    public static async Task<QueryResultSet> ReadAsync(DbDataReader reader, int maxRows, CancellationToken cancellationToken)
    {
        var columns = new List<string>(reader.FieldCount);
        for (var index = 0; index < reader.FieldCount; index++)
        {
            columns.Add(reader.GetName(index));
        }

        var rows = new List<IReadOnlyList<string>>();
        var truncated = false;

        while (await reader.ReadAsync(cancellationToken))
        {
            if (rows.Count >= maxRows)
            {
                truncated = true;
                break;
            }

            var values = new string[reader.FieldCount];
            for (var index = 0; index < reader.FieldCount; index++)
            {
                values[index] = await reader.IsDBNullAsync(index, cancellationToken)
                    ? NullValueText
                    : FormatValue(reader.GetValue(index));
            }

            rows.Add(values);
        }

        return new QueryResultSet(columns, rows, reader.RecordsAffected, truncated);
    }

    private static string FormatValue(object value)
        => value switch
        {
            null => NullValueText,
            string text => text,
            DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture),
            byte[] bytes => $"0x{Convert.ToHexString(bytes)}",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
}
