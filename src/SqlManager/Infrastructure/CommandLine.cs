using System.Collections.ObjectModel;

namespace SqlManager;

internal enum CommandKind
{
    Help,
    Version,
    Launcher,
    Tui,
    WebUi,
    ViewConfig,
    InitConfig,
    AddServer,
    EditServer,
    RemoveServer,
    SelectServer,
    SyncServer,
    TestConnection,
    SetTheme,
    ShowTrash,
    RestoreTrash,
    PurgeTrash,
    SetTrashRetention,
    ShowDatabases,
    ShowDatabaseSizes,
    ShowTables,
    ShowConnections,
    RunQuery,
    CreateDatabase,
    RemoveDatabase,
    CreateUser,
    AddRole,
    RemoveRole,
    ShowUsers,
    TestUserLogin,
    RemoveUser,
    SetUserAccess,
    UpdatePassword,
    EnableConfigEncryption,
    DisableConfigEncryption,
    MigrateConfigEncryptionFormat
}

internal enum OutputFormat
{
    Text,
    Json
}

internal enum RemovalScope
{
    Database,
    Server,
    Both
}

internal sealed record DatabaseRoleAssignment(string DatabaseName, IReadOnlyList<string> Roles);

internal sealed class CommandOptions
{
    public required CommandKind Command { get; set; }
    public required string ConfigPath { get; set; }
    public string? ServerIdentifier { get; set; }
    public string? DisplayName { get; set; }
    public string? ServerName { get; set; }
    public string? Provider { get; set; }
    public int? Port { get; set; }
    public bool ResetPort { get; set; }
    public string? AdminDatabase { get; set; }
    public string? AdminUsername { get; set; }
    public string? AdminPassword { get; set; }
    public string? SessionAdminPassword { get; set; }
    public string? PostgreSqlSslMode { get; set; }
    public bool? PostgreSqlPooling { get; set; }
    public string? MySqlSslMode { get; set; }
    public bool? MySqlPooling { get; set; }
    public bool? MySqlAllowPublicKeyRetrieval { get; set; }
    public string? SqlServerTrustMode { get; set; }
    public int? ConnectionTimeoutSeconds { get; set; }
    public int? CommandTimeoutSeconds { get; set; }
    public string? DatabaseName { get; set; }
    public IReadOnlyList<string> DatabaseNames { get; set; } = Array.Empty<string>();
    public string? UserName { get; set; }
    public IReadOnlyList<string> Roles { get; set; } = Array.Empty<string>();
    public IReadOnlyList<DatabaseRoleAssignment> DatabaseRoleAssignments { get; set; } = Array.Empty<DatabaseRoleAssignment>();
    public string? NewUserPassword { get; set; }
    public string? EncryptionPassword { get; set; }
    public string? Query { get; set; }
    public int? MaxRows { get; set; }
    public string? TrashId { get; set; }
    public int? OlderThanDays { get; set; }
    public bool PurgeAllTrash { get; set; }
    public int? TrashRetentionDays { get; set; }
    public string? ThemeName { get; set; }
    public int? UiPort { get; set; }
    public bool OpenBrowser { get; set; } = true;
    public OutputFormat OutputFormat { get; set; } = OutputFormat.Text;
    public bool Quiet { get; set; }
    public RemovalScope RemovalScope { get; set; } = RemovalScope.Database;
    public string? ExpectedTargetRevision { get; set; }
    public bool RemoveServerLogin => RemovalScope is RemovalScope.Server or RemovalScope.Both;
    public bool NonInteractive { get; set; }
}

internal sealed class ParsedArguments
{
    public required CommandKind Command { get; init; }
    public required CommandOptions Options { get; init; }
}

internal static class CommandLineParser
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "access", "action", "admindatabase", "adminpassword", "adminuser", "adminusername", "commandtimeout",
        "config", "configpassword", "configpath", "connectiontimeout", "database", "databasename",
        "databaseroles", "displayname", "encryptionpassword", "entryid", "file", "format", "identifier",
        "maintenancedatabase", "maintenancedb", "maxrows", "mysqlsslmode", "newuserpassword", "olderthan",
        "olderthandays", "output", "outputformat", "port", "provider", "query", "queryfile", "removalscope",
        "retention", "retentiondays", "roles", "server", "serverid", "serveridentifier", "servername",
        "serverprovider", "sql", "sqladmin", "sqlfile", "sslmode", "statement", "theme", "themename",
        "timeout", "top", "trashid", "trashretentiondays", "trustmode", "trustservercertificate", "uiport",
        "unlockpassword", "user", "username", "userpassword", "webport",
    };

    private static readonly HashSet<string> BooleanOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "allowpublickey", "allowpublickeyretrieval", "alltrash", "emptytrash", "json", "nobrowser",
        "noninteractive", "pooling", "quiet", "removeserverlogin", "term", "ui", "v", "version",
    };

    public static OperationResult<ParsedArguments> Parse(string[] args, string defaultConfigPath)
    {
        try
        {
            if (args.Length == 0)
            {
                return OperationResult<ParsedArguments>.Success(
                    new ParsedArguments
                    {
                        Command = CommandKind.Launcher,
                        Options = new CommandOptions
                        {
                            Command = CommandKind.Launcher,
                            ConfigPath = defaultConfigPath
                        }
                    },
                    "No command line arguments supplied.");
            }

            var optionMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            string? rawCommand = null;

            for (var index = 0; index < args.Length; index++)
            {
                var token = args[index];
                if (IsOptionToken(token))
                {
                    ParseOption(token, args, ref index, optionMap);
                    continue;
                }

                if (rawCommand is not null)
                {
                    throw new InvalidOperationException("Unexpected positional argument. Supply option values with their option.");
                }
                rawCommand = token;
            }

            if (TryGetSingle(optionMap, "action", out var actionValue))
            {
                rawCommand = actionValue;
            }

            if (string.IsNullOrWhiteSpace(rawCommand)
                && GetBooleanOption(optionMap, "version", "v") == true)
            {
                rawCommand = "version";
            }

            if (string.IsNullOrWhiteSpace(rawCommand) && GetBooleanOption(optionMap, "ui") == true)
            {
                rawCommand = "ui";
            }

            if (string.IsNullOrWhiteSpace(rawCommand) && GetBooleanOption(optionMap, "term") == true)
            {
                rawCommand = "term";
            }

            // 'empty-trash' is a command word, so it never lands in optionMap the way
            // '--empty-trash' does. Without this it would resolve to PurgeTrash and then be
            // rejected for naming no target.
            var emptyTrashCommand = !string.IsNullOrWhiteSpace(rawCommand)
                && NormalizeKey(rawCommand) == "emptytrash";
            var command = ResolveCommand(rawCommand);
            if (command is null)
            {
                return OperationResult<ParsedArguments>.Failure(
                    "Unknown command. Use 'help' to see valid commands.",
                    2);
            }

            var configPath = GetSingleOrDefault(optionMap, defaultConfigPath, "configpath", "config") ?? defaultConfigPath;
            var roles = ParseRoles(optionMap);
            var databaseNames = ParseDatabaseNames(optionMap);
            if (databaseNames.Count > 1 && command != CommandKind.RemoveUser)
            {
                throw new InvalidOperationException("Specify only one database name for this command.");
            }
            var removeLogin = GetBooleanOption(optionMap, "removeserverlogin");
            var removalScope = ParseRemovalScope(GetSingleOrDefault(optionMap, null, "removalscope"), removeLogin);
            var provider = ParseProvider(GetSingleOrDefault(optionMap, null, "provider", "serverprovider"));
            var port = SqlProviders.ParsePort(GetSingleOrDefault(optionMap, null, "port"));
            var connectionTimeout = ParseNullableInt(GetSingleOrDefault(optionMap, null, "connectiontimeout", "timeout"), "Connection timeout must be a positive integer.");
            var commandTimeout = ParseNullableInt(GetSingleOrDefault(optionMap, null, "commandtimeout"), "Command timeout must be a positive integer.");
            var pooling = GetBooleanOption(optionMap, "pooling");
            var allowPublicKeyRetrieval = GetBooleanOption(optionMap, "allowpublickeyretrieval", "allowpublickey");
            var maxRows = ParseNullableInt(GetSingleOrDefault(optionMap, null, "maxrows", "top"), "MaxRows must be a positive integer.");
            const string uiPortError = "UI port must be between 1 and 65535.";
            var uiPort = ParseNullableInt(GetSingleOrDefault(optionMap, null, "uiport", "webport"), uiPortError);
            if (uiPort > 65535)
            {
                throw new InvalidOperationException(uiPortError);
            }

            var purgeAll = GetBooleanOption(optionMap, "all", "alltrash", "emptytrash");
            var olderThanDays = ParseNullableInt(GetSingleOrDefault(optionMap, null, "olderthandays", "olderthan"), "OlderThanDays must be a positive integer.");
            var trashRetentionDays = ParseNullableNonNegativeInt(GetSingleOrDefault(optionMap, null, "retentiondays", "trashretentiondays", "retention"), "RetentionDays cannot be negative.");
            var outputFormat = ParseOutputFormat(optionMap);
            var query = ParseQuery(optionMap);
            var databaseRoleAssignments = ParseDatabaseRoleAssignments(optionMap);
            var parsed = new ParsedArguments
            {
                Command = command.Value,
                Options = new CommandOptions
                {
                    Command = command.Value,
                    ConfigPath = configPath,
                    ServerIdentifier = GetSingleOrDefault(optionMap, null, "serveridentifier", "identifier", "serverid"),
                    DisplayName = GetSingleOrDefault(optionMap, null, "displayname"),
                    ServerName = GetSingleOrDefault(optionMap, null, "servername", "server"),
                    Provider = provider,
                    Port = port,
                    ResetPort = port is null && optionMap.ContainsKey("port"),
                    AdminDatabase = GetSingleOrDefault(optionMap, null, "admindatabase", "maintenanceDatabase", "maintenanceDb"),
                    AdminUsername = GetSingleOrDefault(optionMap, null, "adminusername", "adminuser", "sqladmin"),
                    AdminPassword = GetSingleOrDefault(optionMap, null, "adminpassword"),
                    PostgreSqlSslMode = GetSingleOrDefault(optionMap, null, "sslmode"),
                    PostgreSqlPooling = pooling,
                    MySqlSslMode = GetSingleOrDefault(optionMap, null, "mysqlsslmode", "sslmode"),
                    MySqlPooling = pooling,
                    MySqlAllowPublicKeyRetrieval = allowPublicKeyRetrieval,
                    SqlServerTrustMode = GetSingleOrDefault(optionMap, null, "trustservercertificate", "trustmode"),
                    ConnectionTimeoutSeconds = connectionTimeout,
                    CommandTimeoutSeconds = commandTimeout,
                    DatabaseName = databaseNames.Count == 1 ? databaseNames[0] : null,
                    DatabaseNames = databaseNames,
                    UserName = GetSingleOrDefault(optionMap, null, "username", "user"),
                    Roles = roles,
                    NewUserPassword = GetSingleOrDefault(optionMap, null, "newuserpassword", "userpassword"),
                    EncryptionPassword = GetSingleOrDefault(optionMap, null, "encryptionpassword", "configpassword", "unlockpassword"),
                    DatabaseRoleAssignments = databaseRoleAssignments,
                    Query = query,
                    MaxRows = maxRows,
                    TrashId = GetSingleOrDefault(optionMap, null, "trashid", "entryid"),
                    OlderThanDays = olderThanDays,
                    PurgeAllTrash = purgeAll ?? emptyTrashCommand,
                    TrashRetentionDays = trashRetentionDays,
                    ThemeName = GetSingleOrDefault(optionMap, null, "themename", "theme"),
                    UiPort = uiPort,
                    OpenBrowser = GetBooleanOption(optionMap, "nobrowser") != true,
                    OutputFormat = outputFormat,
                    Quiet = GetBooleanOption(optionMap, "quiet") == true,
                    RemovalScope = removalScope,
                    NonInteractive = GetBooleanOption(optionMap, "noninteractive") == true || outputFormat == OutputFormat.Json
                }
            };

            return OperationResult<ParsedArguments>.Success(parsed, "Command line parsed.");
        }
        catch (Exception exception)
        {
            return OperationResult<ParsedArguments>.Failure($"Invalid command line: {exception.Message}", 2);
        }
    }

    /// <summary>
    /// Slash-prefixed switches are a Windows convention only. Treating them as options on
    /// Linux and macOS would swallow every absolute path passed as an option value.
    /// </summary>
    private static bool IsOptionToken(string token)
        => token.StartsWith("--", StringComparison.Ordinal)
            || token.StartsWith("-", StringComparison.Ordinal)
            || (OperatingSystem.IsWindows() && token.StartsWith("/", StringComparison.Ordinal));

    private static void ParseOption(string token, string[] args, ref int index, Dictionary<string, List<string>> optionMap)
    {
        var trimmed = token.TrimStart('-', '/');
        var equalsIndex = trimmed.IndexOf('=');
        var name = equalsIndex < 0 ? trimmed : trimmed[..equalsIndex];
        var key = NormalizeKey(name);
        var isBoolean = BooleanOptions.Contains(key);
        if (!isBoolean && !ValueOptions.Contains(key))
        {
            throw new InvalidOperationException($"Unknown option '{token.Split('=')[0]}'.");
        }

        string value;
        if (equalsIndex >= 0)
        {
            value = trimmed[(equalsIndex + 1)..];
        }
        else if (index + 1 < args.Length && !IsOptionToken(args[index + 1])
            && (!isBoolean || ParseBooleanLiteral(args[index + 1]).HasValue))
        {
            value = args[++index];
        }
        else if (isBoolean)
        {
            value = "true";
        }
        else
        {
            throw new InvalidOperationException($"Option '{name}' requires a value.");
        }

        if (isBoolean && !ParseBooleanLiteral(value).HasValue)
        {
            throw new InvalidOperationException($"Option '{name}' must be true or false.");
        }

        if (!optionMap.TryGetValue(key, out var values))
        {
            values = new List<string>();
            optionMap[key] = values;
        }

        if ((key is "removeserverlogin" or "removalscope") && values.Count > 0)
        {
            throw new InvalidOperationException($"Specify '{name}' only once.");
        }
        values.Add(value);
    }

    private static bool? ParseBooleanLiteral(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            "true" or "yes" or "1" => true,
            "false" or "no" or "0" => false,
            _ => null
        };

    private static bool? GetBooleanOption(IReadOnlyDictionary<string, List<string>> options, params string[] keys)
        => ParseBooleanLiteral(GetSingleOrDefault(options, null, keys));

    private static string NormalizeKey(string key)
        => string.Concat(key.Where(character => character is not '-' and not '_')).ToLowerInvariant();

    private static CommandKind? ResolveCommand(string? rawCommand)
    {
        if (string.IsNullOrWhiteSpace(rawCommand))
        {
            return CommandKind.Tui;
        }

        return NormalizeKey(rawCommand) switch
        {
            "help" or "h" or "?" => CommandKind.Help,
            "version" or "ver" => CommandKind.Version,
            "tui" or "interactive" or "term" or "terminal" => CommandKind.Tui,
            "ui" or "webui" or "web" => CommandKind.WebUi,
            "viewconfig" or "status" => CommandKind.ViewConfig,
            "initconfig" => CommandKind.InitConfig,
            "addserver" => CommandKind.AddServer,
            "editserver" or "updateserver" => CommandKind.EditServer,
            "removeserver" or "deleteserver" => CommandKind.RemoveServer,
            "selectserver" => CommandKind.SelectServer,
            "syncserver" => CommandKind.SyncServer,
            "testconnection" or "testserverconnection" => CommandKind.TestConnection,
            "settheme" => CommandKind.SetTheme,
            "showtrash" or "viewtrash" => CommandKind.ShowTrash,
            "restoretrash" or "recovertrash" => CommandKind.RestoreTrash,
            "purgetrash" or "emptytrash" or "deletetrash" => CommandKind.PurgeTrash,
            "settrashretention" or "trashretention" => CommandKind.SetTrashRetention,
            "showdatabases" => CommandKind.ShowDatabases,
            "showdatabasesizes" or "databasesizes" => CommandKind.ShowDatabaseSizes,
            "showtables" => CommandKind.ShowTables,
            "showconnections" or "showsessions" => CommandKind.ShowConnections,
            "runquery" or "query" => CommandKind.RunQuery,
            "createdatabase" => CommandKind.CreateDatabase,
            "removedatabase" => CommandKind.RemoveDatabase,
            "createuser" => CommandKind.CreateUser,
            "addrole" => CommandKind.AddRole,
            "removerole" => CommandKind.RemoveRole,
            "showusers" => CommandKind.ShowUsers,
            "testuserlogin" or "testlogin" or "testuserconnection" => CommandKind.TestUserLogin,
            "removeuser" => CommandKind.RemoveUser,
            "setuseraccess" or "manageaccess" => CommandKind.SetUserAccess,
            "updatepassword" => CommandKind.UpdatePassword,
            "enableconfigencryption" or "encryptconfig" => CommandKind.EnableConfigEncryption,
            "disableconfigencryption" or "decryptconfig" => CommandKind.DisableConfigEncryption,
            "migrateconfigencryptionformat" or "migrateencryptedconfigformat" or "migrateconfigencryption" => CommandKind.MigrateConfigEncryptionFormat,
            _ => null
        };
    }

    private static bool TryGetSingle(IReadOnlyDictionary<string, List<string>> optionMap, string key, out string value)
    {
        if (optionMap.TryGetValue(key, out var values) && values.Count > 0)
        {
            value = values[^1];
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static string? GetSingleOrDefault(IReadOnlyDictionary<string, List<string>> optionMap, string? defaultValue, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (TryGetSingle(optionMap, key, out var value))
            {
                return value;
            }
        }

        return defaultValue;
    }

    private static ReadOnlyCollection<string> ParseRoles(IReadOnlyDictionary<string, List<string>> optionMap)
    {
        if (!optionMap.TryGetValue("roles", out var values))
        {
            return Array.Empty<string>().AsReadOnly();
        }

        var roles = values
            .SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return roles.AsReadOnly();
    }

    private static ReadOnlyCollection<string> ParseDatabaseNames(IReadOnlyDictionary<string, List<string>> optionMap)
    {
        var values = new List<string>();
        foreach (var key in new[] { "databasename", "database" })
        {
            if (!optionMap.TryGetValue(key, out var keyValues))
            {
                continue;
            }

            // Commas are legal in identifiers. Each occurrence names one database.
            foreach (var value in keyValues)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new InvalidOperationException("Database name cannot be blank.");
                }
                values.Add(value.Trim());
            }
        }

        return values.AsReadOnly();
    }

    // A parse error can occur before the output switch is processed.
    internal static bool RequestedJsonOutput(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (!IsOptionToken(args[index])) continue;
            var parts = args[index].TrimStart('-', '/').Split('=', 2);
            var key = NormalizeKey(parts[0]);
            var value = parts.Length == 2 ? parts[1] : args.ElementAtOrDefault(index + 1);
            if ((key == "json" && ParseBooleanLiteral(value) != false)
                || ((key is "output" or "outputformat" or "format") && string.Equals(value, "json", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static OutputFormat ParseOutputFormat(IReadOnlyDictionary<string, List<string>> optionMap)
    {
        if (GetBooleanOption(optionMap, "json") == true)
        {
            return OutputFormat.Json;
        }

        var rawFormat = GetSingleOrDefault(optionMap, null, "output", "outputformat", "format");
        if (string.IsNullOrWhiteSpace(rawFormat))
        {
            return OutputFormat.Text;
        }

        return NormalizeKey(rawFormat) switch
        {
            "json" => OutputFormat.Json,
            "text" or "table" => OutputFormat.Text,
            _ => throw new InvalidOperationException("Output must be text or json.")
        };
    }

    private static string? ParseQuery(IReadOnlyDictionary<string, List<string>> optionMap)
    {
        var queryFile = GetSingleOrDefault(optionMap, null, "queryfile", "sqlfile", "file");
        if (!string.IsNullOrWhiteSpace(queryFile))
        {
            if (!File.Exists(queryFile))
            {
                throw new InvalidOperationException($"Query file '{queryFile}' was not found.");
            }

            return File.ReadAllText(queryFile);
        }

        return GetSingleOrDefault(optionMap, null, "query", "sql", "statement");
    }

    /// <summary>
    /// Parses repeatable <c>--access database=role,role</c> pairs. An empty role list revokes
    /// the user from that database, matching the TUI role matrix.
    /// </summary>
    private static ReadOnlyCollection<DatabaseRoleAssignment> ParseDatabaseRoleAssignments(IReadOnlyDictionary<string, List<string>> optionMap)
    {
        var assignments = new List<DatabaseRoleAssignment>();
        foreach (var key in new[] { "access", "databaseroles" })
        {
            if (!optionMap.TryGetValue(key, out var values))
            {
                continue;
            }

            foreach (var value in values)
            {
                var separatorIndex = value.IndexOf('=');
                if (separatorIndex <= 0)
                {
                    throw new InvalidOperationException($"Access assignment '{value}' must use the form database=role,role.");
                }

                var databaseName = value[..separatorIndex].Trim();
                var roles = value[(separatorIndex + 1)..]
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (string.IsNullOrWhiteSpace(databaseName))
                {
                    throw new InvalidOperationException($"Access assignment '{value}' must use the form database=role,role.");
                }

                assignments.Add(new DatabaseRoleAssignment(databaseName, roles));
            }
        }

        return assignments.AsReadOnly();
    }

    internal static RemovalScope ParseRemovalScope(string? rawScope, bool? removeLogin)
    {
        if (string.IsNullOrWhiteSpace(rawScope))
        {
            return removeLogin == true ? RemovalScope.Both : RemovalScope.Database;
        }

        var scope = NormalizeKey(rawScope) switch
        {
            "database" => RemovalScope.Database,
            "server" => RemovalScope.Server,
            "both" => RemovalScope.Both,
            _ => throw new UserInputException("RemovalScope must be Database, Server, or Both.")
        };
        if (removeLogin.HasValue && removeLogin.Value != (scope != RemovalScope.Database))
        {
            throw new UserInputException("--remove-server-login conflicts with the requested removal scope.");
        }

        return scope;
    }

    private static string? ParseProvider(string? rawProvider)
        => string.IsNullOrWhiteSpace(rawProvider) ? null : SqlProviders.Normalize(rawProvider);

    private static int? ParseNullableInt(string? rawValue, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return null;
        }

        if (!int.TryParse(rawValue, out var value) || value <= 0)
        {
            throw new InvalidOperationException(errorMessage);
        }

        return value;
    }

    /// <summary>
    /// Zero is a meaningful retention window — it means keep everything — so this accepts it
    /// where <see cref="ParseNullableInt"/> would reject it.
    /// </summary>
    private static int? ParseNullableNonNegativeInt(string? rawValue, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return null;
        }

        if (!int.TryParse(rawValue, out var value) || value < 0)
        {
            throw new InvalidOperationException(errorMessage);
        }

        return value;
    }
}
