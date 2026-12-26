using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlManager;

/// <summary>
/// Reads request bodies into <see cref="CommandOptions"/> and writes the same result envelope the
/// CLI's <c>--json</c> mode produces, so both surfaces stay interchangeable.
/// </summary>
internal static class WebUiJson
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static string SerializeResult(OperationResult result, object? data)
        => JsonSerializer.Serialize(
            new
            {
                success = result.Succeeded,
                exitCode = result.ExitCode,
                message = result.Message,
                details = result.Details,
                data
            },
            SerializerOptions);

    public static JsonElement ParseBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new UserInputException("Request body was not valid JSON.");
        }
    }

    public static string? GetString(JsonElement body, string name)
    {
        if (!TryGetProperty(body, name, out var property))
        {
            return null;
        }

        var value = property.ValueKind switch
        {
            JsonValueKind.String => property.GetString(),
            JsonValueKind.Number => property.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static int? GetPort(JsonElement body)
    {
        if (TryGetProperty(body, "port", out var value) && value.ValueKind == JsonValueKind.String)
        {
            return SqlProviders.ParsePort(value.GetString());
        }

        return SqlProviders.ValidatePort(GetRequiredIntOrNull(body, "port"));
    }

    public static int? GetInt(JsonElement body, string name)
    {
        if (!TryGetProperty(body, name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(property.GetString(), out var parsed) => parsed,
            _ => null
        };
    }

    /// <summary>
    /// Reads a whole number, refusing a value that is present but not one — a fraction, or
    /// something past <see cref="int"/>. Returning null for those would be indistinguishable
    /// from the field being absent, and a caller that reads absence as "no limit" would then
    /// treat a typo as a much larger request than the one that was sent.
    /// </summary>
    public static int? GetRequiredIntOrNull(JsonElement body, string name)
    {
        if (!TryGetProperty(body, name, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return GetInt(body, name)
            ?? throw new UserInputException($"'{name}' must be a whole number.");
    }

    public static RemovalScope GetRemovalScope(JsonElement body)
    {
        var removeLogin = GetBool(body, "removeServerLogin");
        if (!removeLogin.HasValue && TryGetProperty(body, "removeServerLogin", out _))
        {
            throw new UserInputException("removeServerLogin must be true or false.");
        }

        return CommandLineParser.ParseRemovalScope(GetString(body, "removalScope"), removeLogin);
    }

    public static bool? GetBool(JsonElement body, string name)
    {
        if (!TryGetProperty(body, name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(property.GetString(), out var parsed) => parsed,
            _ => null
        };
    }

    public static IReadOnlyList<string> GetDatabaseNames(JsonElement body)
    {
        if (!TryGetProperty(body, "databaseNames", out var names)) return [];

        static string ReadName(JsonElement item)
            => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())
                ? item.GetString()!.Trim()
                : throw new UserInputException("Each database name must be a non-empty string.");

        return names.ValueKind == JsonValueKind.Array
            ? names.EnumerateArray().Select(ReadName).ToList()
            : [ReadName(names)];
    }

    public static IReadOnlyList<string> GetStringList(JsonElement body, string name)
    {
        if (!TryGetProperty(body, name, out var property))
        {
            return Array.Empty<string>();
        }

        if (property.ValueKind == JsonValueKind.String)
        {
            return property.GetString()!
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        if (property.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return property.EnumerateArray()
            .Where(element => element.ValueKind == JsonValueKind.String)
            .Select(element => element.GetString()!)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .ToList();
    }

    /// <summary>
    /// Reads the role matrix as <c>[{ databaseName, roles: [] }]</c>. An empty role list revokes
    /// the user from that database, matching <c>set-user-access</c> on the CLI.
    /// </summary>
    public static IReadOnlyList<DatabaseRoleAssignment> GetRoleAssignments(JsonElement body, string name)
    {
        if (!TryGetProperty(body, name, out var property))
        {
            return Array.Empty<DatabaseRoleAssignment>();
        }

        if (property.ValueKind != JsonValueKind.Array)
        {
            throw new UserInputException("Access assignments must be an array.");
        }

        var assignments = new List<DatabaseRoleAssignment>();
        foreach (var element in property.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new UserInputException("Each access assignment must be an object.");
            }

            var databaseName = GetString(element, "databaseName");
            if (string.IsNullOrWhiteSpace(databaseName))
            {
                throw new UserInputException("Each access assignment requires a databaseName.");
            }

            // Only an explicit empty array revokes access.
            element.TryGetProperty("roles", out var roles);
            var roleNames = GetStringList(element, "roles").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var validRoles = roles.ValueKind switch
            {
                JsonValueKind.Array => roles.EnumerateArray().All(role =>
                    role.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(role.GetString())),
                JsonValueKind.String => roleNames.Count > 0,
                _ => false
            };
            if (!validRoles)
            {
                throw new UserInputException("Each access assignment requires role names or an empty roles array to revoke access.");
            }

            assignments.Add(new DatabaseRoleAssignment(databaseName, roleNames));
        }

        return assignments;
    }

    private static bool TryGetProperty(JsonElement body, string name, out JsonElement property)
    {
        property = default;
        if (body.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return body.TryGetProperty(name, out property) && property.ValueKind != JsonValueKind.Null;
    }
}
