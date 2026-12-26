namespace SqlManager;

/// <summary>
/// Shapes operation results into the anonymous objects that become JSON. Shared by the
/// <c>--json</c> CLI output and the web UI so both surfaces describe a result identically.
/// </summary>
internal static class ResultPayloads
{
    public static object BuildQueryPayload(QueryResultSet resultSet)
        => new
        {
            columns = resultSet.Columns,
            rows = resultSet.Rows,
            recordsAffected = resultSet.RecordsAffected,
            truncated = resultSet.Truncated,
            additionalResults = resultSet.AdditionalResults.Select(result => new
            {
                columns = result.Columns,
                rows = result.Rows,
                recordsAffected = result.RecordsAffected,
                truncated = result.Truncated
            })
        };

    /// <summary>
    /// Everything a front end needs to shape a connection form for one provider. The choices
    /// come from the same normalizers the service validates against, so a form cannot offer a
    /// value the save would reject.
    /// </summary>
    public static object BuildProviderPayload(string provider)
    {
        var normalized = SqlProviders.Normalize(provider);
        return new
        {
            name = normalized,
            displayName = SqlProviders.GetDisplayName(normalized),
            defaultPort = SqlProviders.GetDefaultPort(normalized),
            defaultAdminDatabase = SqlProviders.GetDefaultAdminDatabase(normalized),
            roles = SqlManagerService.GetManagedRoles(normalized),
            security = BuildSecurityPayload(normalized),
            toggles = BuildTogglePayload(normalized)
        };
    }

    private static object BuildSecurityPayload(string provider)
        => provider switch
        {
            SqlProviders.PostgreSql => new
            {
                field = "postgreSqlSslMode",
                label = "SSL mode",
                defaultValue = PostgreSqlSslModes.GetDefaultForNewServers(),
                choices = PostgreSqlSslModes.Choices
                    .Select(choice => new { value = choice, label = PostgreSqlSslModes.GetPickerDisplayName(choice) })
                    .ToList()
            },
            SqlProviders.MySql => new
            {
                field = "mySqlSslMode",
                label = "SSL mode",
                defaultValue = MySqlSslModes.GetDefaultForNewServers(),
                choices = MySqlSslModes.Choices
                    .Select(choice => new { value = choice, label = MySqlSslModes.GetPickerDisplayName(choice) })
                    .ToList()
            },
            _ => new
            {
                field = "sqlServerTrustMode",
                label = "TLS mode",
                defaultValue = SqlServerTrustModes.GetDefaultForNewServers(),
                choices = SqlServerTrustModes.Choices
                    .Select(choice => new { value = choice, label = SqlServerTrustModes.GetPickerDisplayName(choice) })
                    .ToList()
            }
        };

    private static List<object> BuildTogglePayload(string provider)
        => provider switch
        {
            SqlProviders.PostgreSql =>
            [
                new { name = "postgreSqlPooling", label = "Connection pooling", defaultValue = ServerConnectionOptions.GetEffectivePostgreSqlPooling(null) }
            ],
            SqlProviders.MySql =>
            [
                new { name = "mySqlPooling", label = "Connection pooling", defaultValue = ServerConnectionOptions.GetEffectiveMySqlPooling(null) },
                new { name = "mySqlAllowPublicKeyRetrieval", label = "Allow public key retrieval", defaultValue = ServerConnectionOptions.GetEffectiveMySqlAllowPublicKeyRetrieval(null) }
            ],
            _ => []
        };

    /// <summary>
    /// Raw palette colours; the page derives its panel and border shades from them so a theme
    /// does not have to describe a layout it knows nothing about.
    /// </summary>
    public static object BuildPalettePayload(TerminalThemePalette palette)
        => new
        {
            name = palette.Name,
            background = palette.Background,
            foreground = palette.Foreground,
            selection = palette.SelectionBackground,
            black = palette.Black,
            white = palette.White,
            brightBlack = palette.BrightBlack,
            brightWhite = palette.BrightWhite,
            blue = palette.Blue,
            brightBlue = palette.BrightBlue,
            green = palette.BrightGreen,
            yellow = palette.BrightYellow,
            red = palette.BrightRed
        };

    /// <summary>
    /// Version details record what a change was, never a secret: passwords appear as a state
    /// word and stored connection strings are already masked.
    /// </summary>
    public static object BuildHistoryPayload(string subject, IReadOnlyList<EntryVersion> versionHistory)
        => new
        {
            subject,
            versions = versionHistory
                .OrderByDescending(version => version.VersionNumber)
                .Select(version => new
                {
                    versionNumber = version.VersionNumber,
                    changedAtUtc = version.ChangedAtUtc,
                    summary = version.Summary,
                    details = version.Details
                })
                .ToList()
        };

    public static object BuildTrashPayload(TrashEntry entry)
        => new
        {
            trashId = entry.TrashId,
            entryType = entry.EntryType,
            displayName = entry.DisplayName,
            parentServerName = entry.ParentServerName,
            parentDatabaseName = entry.ParentDatabaseName,
            deletedAtUtc = entry.DeletedAtUtc
        };

    public static object BuildUsersPayload(IReadOnlyList<DatabaseUserRow> rows)
        => new { users = rows.Select(row => new { row.UserName, row.LoginName, row.Roles }).ToList() };

    public static object BuildConfigPayload(SqlManagerConfig config, string configPath, bool includeTargetRevision = false)
        => new
        {
            configPath,
            selectedServerName = config.SelectedServerName,
            themeName = config.ThemeName,
            encryptPasswords = config.EncryptPasswords,
            trashRetentionDays = config.TrashRetentionDays,
            timeouts = new
            {
                connectionTimeoutSeconds = config.Timeouts.ConnectionTimeoutSeconds,
                commandTimeoutSeconds = config.Timeouts.CommandTimeoutSeconds
            },
            servers = config.Servers.Select(server => new
            {
                serverIdentifier = ServerConnections.GetIdentifier(server),
                targetRevision = includeTargetRevision ? ServerConnections.GetTargetRevision(server) : null,
                caseSensitiveDatabaseNames = server.DatabaseNameComparer == StringComparer.Ordinal,
                entryId = server.HasTransientEntryId ? null : server.EntryId,
                version = server.VersionHistory.LastOrDefault()?.VersionNumber,
                displayName = ServerConnections.GetDisplayName(server),
                serverName = server.ServerName,
                provider = server.Provider,
                port = server.Port,
                adminDatabase = server.AdminDatabase,
                adminUsername = server.AdminUsername,

                // An edit form has to show what is stored, or saving it would quietly reset
                // these to the defaults for a new connection. None of them are secrets.
                postgreSqlSslMode = server.PostgreSqlSslMode,
                postgreSqlPooling = server.PostgreSqlPooling,
                mySqlSslMode = server.MySqlSslMode,
                mySqlPooling = server.MySqlPooling,
                mySqlAllowPublicKeyRetrieval = server.MySqlAllowPublicKeyRetrieval,
                sqlServerTrustMode = server.SqlServerTrustMode,
                connectionTimeoutSeconds = server.ConnectionTimeoutSeconds,
                commandTimeoutSeconds = server.CommandTimeoutSeconds,
                databases = server.Databases.Select(database => new
                {
                    databaseName = database.DatabaseName,
                    users = database.Users.Select(user => new
                    {
                        username = user.Username,
                        roles = user.Roles
                    }).ToList()
                }).ToList()
            }).ToList(),
            trashCount = config.Trash.Count
        };
}
