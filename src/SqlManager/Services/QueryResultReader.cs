using System.Data.Common;
using System.Globalization;
using System.Text.Json;

namespace SqlManager;

internal static class QueryResultReader
{
    public const int DefaultMaxRows = 500;
    public const string NullValueText = "NULL";

    public static async Task<QueryResultSet> ReadAsync(DbDataReader reader, int maxRows, CancellationToken cancellationToken)
    {
        var first = await ReadCurrentAsync(reader, maxRows, cancellationToken);
        var additional = new List<QueryResultSet>();
        while (await reader.NextResultAsync(cancellationToken))
        {
            additional.Add(await ReadCurrentAsync(reader, maxRows, cancellationToken));
        }

        return first with { AdditionalResults = additional, RecordsAffected = reader.RecordsAffected };
    }

    private static async Task<QueryResultSet> ReadCurrentAsync(DbDataReader reader, int maxRows, CancellationToken cancellationToken)
    {
        var columns = new List<string>(reader.FieldCount);
        for (var index = 0; index < reader.FieldCount; index++)
        {
            columns.Add(reader.GetName(index));
        }

        var rows = new List<IReadOnlyList<object?>>();
        var truncated = false;

        while (await reader.ReadAsync(cancellationToken))
        {
            if (rows.Count >= maxRows)
            {
                truncated = true;
                break;
            }

            var values = new object?[reader.FieldCount];
            for (var index = 0; index < reader.FieldCount; index++)
            {
                values[index] = await reader.IsDBNullAsync(index, cancellationToken)
                    ? null
                    : FormatValue(reader.GetValue(index));
            }

            rows.Add(values);
        }

        return new QueryResultSet(columns, rows, reader.RecordsAffected, truncated);
    }

    public static string DisplayValue(object? value)
        => value switch
        {
            null => NullValueText,
            Array array => JsonSerializer.Serialize(array),
            _ => value.ToString() ?? string.Empty
        };

    private static object? FormatValue(object? value)
        => value switch
        {
            null or DBNull => null,
            string text => text,
            DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture),
            byte[] bytes => $"0x{Convert.ToHexString(bytes)}",
            Array array => FormatArray(array, new int[array.Rank], 0),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };

    private static object?[] FormatArray(Array array, int[] indices, int dimension)
    {
        var items = new object?[array.GetLength(dimension)];
        for (var index = 0; index < items.Length; index++)
        {
            indices[dimension] = array.GetLowerBound(dimension) + index;
            if (dimension + 1 < array.Rank)
            {
                items[index] = FormatArray(array, indices, dimension + 1);
                continue;
            }

            var value = array.GetValue(indices);
            items[index] = value is bool or byte or sbyte or short or ushort or int or uint
                ? value : FormatValue(value);
        }

        return items;
    }
}
