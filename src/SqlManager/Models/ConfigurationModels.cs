using System.Text.Json.Serialization;
using System.Globalization;

namespace SqlManager;

internal static class SqlProviders
{
    public const string SqlServer = "sqlserver";
    public const string PostgreSql = "postgresql";
    public const string MySql = "mysql";

    public static int? ParsePort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return ValidatePort(int.TryParse(value, out var port) ? port : 0);
    }

    public static int? ValidatePort(int? port)
        => port is < 1 or > 65535
            ? throw new UserInputException("Port must be a whole number between 1 and 65535.")
            : port;

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? SqlServer
            : value.Trim().ToLowerInvariant() switch
            {
                "sqlserver" or "sql-server" or "mssql" => SqlServer,
                "postgresql" or "postgres" or "pgsql" => PostgreSql,
                "mysql" or "my-sql" or "mariadb" or "maria-db" or "maria" => MySql,
                _ => throw new UserInputException($"Unsupported provider '{value}'. Use sqlserver, postgresql, or mysql.")
            };

    public static string GetDisplayName(string provider)
        => Normalize(provider) switch
        {
            PostgreSql => "PostgreSQL",
            MySql => "MySQL / MariaDB",
            _ => "SQL Server"
        };

    public static int GetDefaultPort(string provider)
        => Normalize(provider) switch
        {
            PostgreSql => 5432,
            MySql => 3306,
            _ => 1433
        };

    public static string GetDefaultAdminDatabase(string provider)
        => Normalize(provider) switch
        {
            PostgreSql => "postgres",
            MySql => "mysql",
            _ => "master"
        };
}

internal sealed class SqlManagerConfig
{
    public string SelectedServerName { get; set; } = string.Empty;
    public string ThemeName { get; set; } = TerminalThemeCatalog.DefaultThemeName;
    public bool EncryptPasswords { get; set; }
    public string EncryptionKey { get; set; } = string.Empty;
    [JsonIgnore]
    public string EncryptedPayload { get; set; } = string.Empty;
    public SqlTimeoutConfig Timeouts { get; set; } = new();

    /// <summary>
    /// How many days of trash the operator wants to keep, remembered so the purge action has a
    /// default. Nothing is ever deleted on its own: zero means keep everything, and any value
    /// only takes effect when a purge is actually asked for.
    /// </summary>
    public int TrashRetentionDays { get; set; }
    public List<ServerConfig> Servers { get; set; } = [];
    public List<TrashEntry> Trash { get; set; } = [];
}

internal sealed class SqlTimeoutConfig
{
    public const int DefaultConnectionTimeoutSeconds = 15;
    public const int DefaultCommandTimeoutSeconds = 30;

    public int ConnectionTimeoutSeconds { get; set; } = DefaultConnectionTimeoutSeconds;
    public int CommandTimeoutSeconds { get; set; } = DefaultCommandTimeoutSeconds;
}

internal sealed class ServerConfig
{
    [JsonIgnore]
    public StringComparer DatabaseNameComparer => SqlProviders.Normalize(Provider) switch
    {
        SqlProviders.PostgreSql => StringComparer.Ordinal,
        SqlProviders.MySql when MySqlLowerCaseTableNames is null or 0 => StringComparer.Ordinal,
        _ => StringComparer.OrdinalIgnoreCase
    };

    [JsonIgnore]
    public StringComparer UserNameComparer => SqlProviders.Normalize(Provider) == SqlProviders.SqlServer
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MySqlLowerCaseTableNames { get; set; }

    [JsonIgnore]
    public bool HasTransientEntryId { get; set; }
    public string EntryId { get; set; } = Guid.NewGuid().ToString("N");
    public string ServerIdentifier { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string Provider { get; set; } = SqlProviders.SqlServer;
    public int? Port { get; set; }
    public string AdminDatabase { get; set; } = string.Empty;
    public string AdminUsername { get; set; } = string.Empty;
    public string AdminPassword { get; set; } = string.Empty;
    public string PostgreSqlSslMode { get; set; } = string.Empty;
    public bool? PostgreSqlPooling { get; set; }
    public string MySqlSslMode { get; set; } = string.Empty;
    public bool? MySqlPooling { get; set; }
    public bool? MySqlAllowPublicKeyRetrieval { get; set; }
    public string SqlServerTrustMode { get; set; } = string.Empty;
    public int? ConnectionTimeoutSeconds { get; set; }
    public int? CommandTimeoutSeconds { get; set; }
    public string DatabasesPayload { get; set; } = string.Empty;
    public bool Encrypted { get; set; }
    public List<DatabaseConfig> Databases { get; set; } = [];
    public List<EntryVersion> VersionHistory { get; set; } = [];

    public bool TracksUser(string? userName)
        => Databases.Any(database => database.Users.Any(user => UserNameComparer.Equals(user.Username, userName)));
}

internal sealed class DatabaseConfig
{
    public string EntryId { get; set; } = Guid.NewGuid().ToString("N");
    public string DatabaseName { get; set; } = string.Empty;
    public List<UserConfig> Users { get; set; } = [];
    public List<EntryVersion> VersionHistory { get; set; } = [];
}

internal sealed class UserConfig
{
    public string EntryId { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool Encrypted { get; set; }
    public List<string> Roles { get; set; } = [];
    public string ConnectionString { get; set; } = string.Empty;
    public List<EntryVersion> VersionHistory { get; set; } = [];
}

internal sealed class EntryVersion
{
    public int VersionNumber { get; set; }
    public string ChangedAtUtc { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
}

internal sealed class TrashEntry
{
    public string TrashId { get; set; } = Guid.NewGuid().ToString("N");
    public string EntryType { get; set; } = string.Empty;
    public string EntryId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ParentServerEntryId { get; set; } = string.Empty;
    public string ParentDatabaseEntryId { get; set; } = string.Empty;
    public string ParentServerName { get; set; } = string.Empty;
    public string ParentDatabaseName { get; set; } = string.Empty;
    public string DeletedAtUtc { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public List<EntryVersion> VersionHistory { get; set; } = [];
}

internal sealed record DatabaseUserRow(string UserName, string LoginName, string Roles);

internal sealed record QueryResultSet(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    int RecordsAffected,
    bool Truncated)
{
    public IReadOnlyList<QueryResultSet> AdditionalResults { get; init; } = [];

    public IEnumerable<QueryResultSet> AllResults() => AdditionalResults.Prepend(this);
}

internal sealed record ResolvedServerContext(
    SqlManagerConfig Config,
    ServerConfig? ServerConfig,
    string ServerIdentifier,
    string ServerDisplayName,
    string ServerName,
    string Provider,
    int? Port,
    string AdminDatabase,
    string AdminUsername,
    string AdminPassword,
    SqlTimeoutConfig Timeouts,
    string PostgreSqlSslMode,
    bool PostgreSqlPooling,
    string MySqlSslMode,
    bool MySqlPooling,
    bool MySqlAllowPublicKeyRetrieval,
    string SqlServerTrustMode,
    string? AdminPasswordToSave = null);

internal static class ServerConnections
{
    // Include the effective target as well as history so hand-edited and legacy
    // configurations (which have no persistent entry ID yet) also detect changes.
    public static string GetTargetRevision(ServerConfig server)
        => System.Text.Json.JsonSerializer.Serialize(new
        {
            entryId = server.HasTransientEntryId ? null : server.EntryId,
            version = server.VersionHistory.LastOrDefault()?.VersionNumber,
            server.ServerIdentifier,
            server.Provider,
            server.ServerName,
            server.Port,
            server.AdminDatabase,
            server.AdminUsername
        });

    public const string TargetChangedMessage = "Connection changed. Refresh and confirm the target before continuing.";

    public static void CheckTarget(ServerConfig? server, string? expectedRevision)
    {
        if (expectedRevision is not null && (server is null || GetTargetRevision(server) != expectedRevision))
        {
            throw new UserInputException(TargetChangedMessage);
        }
    }

    public static string GetIdentifier(ServerConfig server)
        => string.IsNullOrWhiteSpace(server.ServerIdentifier)
            ? string.Empty
            : server.ServerIdentifier.Trim();

    public static string GetDisplayName(ServerConfig server)
        => string.IsNullOrWhiteSpace(server.DisplayName)
            ? (!string.IsNullOrWhiteSpace(server.ServerName) ? server.ServerName : GetIdentifier(server))
            : server.DisplayName;

    public static string GetSelectionDisplay(ServerConfig server)
    {
        var displayName = GetDisplayName(server);
        var identifier = GetIdentifier(server);
        return string.IsNullOrWhiteSpace(identifier) || identifier.Equals(displayName, StringComparison.OrdinalIgnoreCase)
            ? displayName
            : $"{displayName} [{identifier}]";
    }

    public static bool TryParseIdentifier(string? value, out int identifier)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            identifier = parsed;
            return true;
        }

        identifier = 0;
        return false;
    }

    public static string NormalizeExistingIdentifier(string? existingIdentifier, ISet<int> usedIdentifiers)
    {
        if (TryParseIdentifier(existingIdentifier, out var parsedIdentifier)
            && usedIdentifiers.Add(parsedIdentifier))
        {
            return parsedIdentifier.ToString(CultureInfo.InvariantCulture);
        }

        return AllocateNextIdentifier(usedIdentifiers).ToString(CultureInfo.InvariantCulture);
    }

    public static string ReserveIdentifier(string? requestedIdentifier, ISet<int> usedIdentifiers)
    {
        if (TryParseIdentifier(requestedIdentifier, out var parsedIdentifier)
            && usedIdentifiers.Add(parsedIdentifier))
        {
            return parsedIdentifier.ToString(CultureInfo.InvariantCulture);
        }

        return AllocateNextIdentifier(usedIdentifiers).ToString(CultureInfo.InvariantCulture);
    }

    public static string GetNextIdentifier(IEnumerable<ServerConfig> servers)
    {
        var usedIdentifiers = new HashSet<int>();
        foreach (var server in servers)
        {
            if (TryParseIdentifier(server.ServerIdentifier, out var identifier))
            {
                usedIdentifiers.Add(identifier);
            }
        }

        return AllocateNextIdentifier(usedIdentifiers).ToString(CultureInfo.InvariantCulture);
    }

    public static ServerConfig? FindBySelectionKey(IEnumerable<ServerConfig> servers, string? selectionKey)
    {
        if (string.IsNullOrWhiteSpace(selectionKey))
        {
            return null;
        }

        var identifierMatch = servers.FirstOrDefault(server => GetIdentifier(server).Equals(selectionKey, StringComparison.OrdinalIgnoreCase));
        if (identifierMatch is not null)
        {
            return identifierMatch;
        }

        var hostMatches = servers
            .Where(server => string.Equals(server.ServerName, selectionKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return hostMatches.Count == 1 ? hostMatches[0] : null;
    }

    private static int AllocateNextIdentifier(ISet<int> usedIdentifiers)
    {
        var nextIdentifier = 1;
        while (!usedIdentifiers.Add(nextIdentifier))
        {
            nextIdentifier++;
        }

        return nextIdentifier;
    }
}
