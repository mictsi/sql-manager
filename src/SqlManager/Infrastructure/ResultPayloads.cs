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
            truncated = resultSet.Truncated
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

    public static object BuildConfigPayload(SqlManagerConfig config, string configPath)
        => new
        {
            configPath,
            selectedServerName = config.SelectedServerName,
            themeName = config.ThemeName,
            encryptPasswords = config.EncryptPasswords,
            servers = config.Servers.Select(server => new
            {
                serverIdentifier = ServerConnections.GetIdentifier(server),
                displayName = ServerConnections.GetDisplayName(server),
                serverName = server.ServerName,
                provider = server.Provider,
                port = server.Port,
                adminDatabase = server.AdminDatabase,
                adminUsername = server.AdminUsername,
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
