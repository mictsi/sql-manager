using System.Text.Json;

namespace SqlManager;

/// <summary>
/// Maps web UI routes onto <see cref="SqlManagerService"/>. Every route builds the same
/// <see cref="CommandOptions"/> the CLI builds, so the two front ends cannot drift apart.
/// </summary>
internal sealed class WebUiEndpoints
{
    private readonly SqlManagerService _service;
    private readonly string _configPath;
    private readonly ProtectedSessionSecret _encryptionPassword;

    public WebUiEndpoints(SqlManagerService service, string configPath, ProtectedSessionSecret encryptionPassword)
    {
        _service = service;
        _configPath = configPath;
        _encryptionPassword = encryptionPassword;
    }

    public async Task<(int Status, OperationResult Result, object? Data)> DispatchAsync(
        string path,
        string method,
        string rawBody,
        CancellationToken cancellationToken)
    {
        try
        {
            var body = WebUiJson.ParseBody(rawBody);
            return await RouteAsync(path, method, body, cancellationToken);
        }
        catch (UserInputException exception)
        {
            return (400, OperationResult.Failure(exception.Message, 2), null);
        }
        catch (OperationCanceledException)
        {
            return (503, OperationResult.Failure("The operation was cancelled.", 130), null);
        }
    }

    private async Task<(int, OperationResult, object?)> RouteAsync(
        string path,
        string method,
        JsonElement body,
        CancellationToken cancellationToken)
    {
        switch (path)
        {
            case "/api/state":
                return await BuildStateAsync(cancellationToken);

            case "/api/session/unlock":
            {
                var password = WebUiJson.GetString(body, "encryptionPassword")
                    ?? throw new UserInputException("An encryption password is required.");

                // Prove the password before keeping it, so a typo surfaces immediately rather
                // than on the next write.
                var probe = await _service.LoadConfigSummaryAsync(_configPath, password, cancellationToken);
                if (!probe.Succeeded)
                {
                    return (400, probe, null);
                }

                _encryptionPassword.Set(password);
                return Ok(OperationResult.Success("Config unlocked for this session."));
            }

            case "/api/session/lock":
                _encryptionPassword.Clear();
                return Ok(OperationResult.Success("Config locked."));

            case "/api/config/init":
                return Ok(await _service.InitializeConfigAsync(BuildOptions(CommandKind.InitConfig, body), cancellationToken));

            case "/api/config/backup":
                return Value(
                    await _service.BackupConfigAsync(_configPath, cancellationToken),
                    backupPath => new { backupPath });

            case "/api/config/save":
                return Ok(await _service.SaveConfigAsync(_configPath, Password(), cancellationToken));

            case "/api/config/encryption/enable":
            {
                var password = RequireString(body, "encryptionPassword", "An encryption password is required.");
                var result = await _service.ConfigurePasswordEncryptionAsync(_configPath, true, password, cancellationToken);

                // The caller just proved they know the password, so hold it the way the TUI does.
                // Without this the very next write fails against the config they just encrypted.
                if (result.Succeeded)
                {
                    _encryptionPassword.Set(password);
                }

                return Ok(result);
            }

            case "/api/config/encryption/disable":
            {
                var password = RequireString(body, "encryptionPassword", "An encryption password is required.");
                var result = await _service.ConfigurePasswordEncryptionAsync(_configPath, false, password, cancellationToken);
                if (result.Succeeded)
                {
                    _encryptionPassword.Clear();
                }

                return Ok(result);
            }

            case "/api/config/encryption/migrate":
            {
                var password = RequireString(body, "encryptionPassword", "An encryption password is required.");
                var result = await _service.MigrateEncryptedConfigFormatAsync(_configPath, password, cancellationToken);
                if (result.Succeeded)
                {
                    _encryptionPassword.Set(password);
                }

                return Ok(result);
            }

            case "/api/theme":
                return Ok(await _service.UpdateThemePreferenceAsync(
                    _configPath,
                    Password(),
                    RequireString(body, "themeName", "A theme name is required."),
                    cancellationToken));

            case "/api/servers/add":
                return Ok(await _service.AddServerAsync(BuildOptions(CommandKind.AddServer, body), cancellationToken));

            case "/api/servers/update":
                return Ok(await UpdateServerAsync(body, cancellationToken));

            case "/api/servers/remove":
                return Ok(await _service.RemoveServerAsync(BuildOptions(CommandKind.RemoveServer, body), cancellationToken));

            case "/api/servers/select":
                return Ok(await _service.SelectServerAsync(BuildOptions(CommandKind.SelectServer, body), cancellationToken));

            case "/api/servers/sync":
                return Ok(await _service.SyncServerAsync(BuildOptions(CommandKind.SyncServer, body), cancellationToken));

            case "/api/servers/test":
                return Ok(await _service.TestServerConnectionAsync(BuildOptions(CommandKind.TestConnection, body), cancellationToken));

            case "/api/databases":
                return Value(
                    await _service.ShowDatabasesAsync(BuildOptions(CommandKind.ShowDatabases, body), cancellationToken),
                    databases => new { databases });

            case "/api/databases/sizes":
                return Value(
                    await _service.ShowDatabaseSizesAsync(BuildOptions(CommandKind.ShowDatabaseSizes, body), cancellationToken),
                    ResultPayloads.BuildQueryPayload);

            case "/api/databases/tables":
                return Value(
                    await _service.ShowTablesAsync(BuildOptions(CommandKind.ShowTables, body), cancellationToken),
                    ResultPayloads.BuildQueryPayload);

            case "/api/databases/connections":
                return Value(
                    await _service.ShowConnectionsAsync(BuildOptions(CommandKind.ShowConnections, body), cancellationToken),
                    ResultPayloads.BuildQueryPayload);

            case "/api/databases/create":
                return Ok(await _service.CreateDatabaseAsync(BuildOptions(CommandKind.CreateDatabase, body), cancellationToken));

            case "/api/databases/remove":
                return Ok(await _service.RemoveDatabaseAsync(BuildOptions(CommandKind.RemoveDatabase, body), cancellationToken));

            case "/api/query":
                return Value(
                    await _service.RunQueryAsync(BuildOptions(CommandKind.RunQuery, body), cancellationToken),
                    ResultPayloads.BuildQueryPayload);

            case "/api/users":
                return Value(
                    await _service.ShowUsersAsync(BuildOptions(CommandKind.ShowUsers, body), cancellationToken),
                    ResultPayloads.BuildUsersPayload);

            case "/api/users/create":
                return Ok(await _service.CreateUserAsync(BuildOptions(CommandKind.CreateUser, body), cancellationToken));

            case "/api/users/access":
                return Ok(await _service.SetUserAccessAsync(BuildOptions(CommandKind.SetUserAccess, body), cancellationToken));

            case "/api/users/roles/add":
                return Ok(await _service.AddRoleAsync(BuildOptions(CommandKind.AddRole, body), cancellationToken));

            case "/api/users/roles/remove":
                return Ok(await _service.RemoveRoleAsync(BuildOptions(CommandKind.RemoveRole, body), cancellationToken));

            case "/api/users/test-login":
                return Ok(await _service.TestUserLoginAsync(BuildOptions(CommandKind.TestUserLogin, body), cancellationToken));

            case "/api/users/remove":
                return Ok(await _service.RemoveUserAsync(BuildOptions(CommandKind.RemoveUser, body), cancellationToken));

            case "/api/users/password":
                return Ok(await _service.UpdatePasswordAsync(BuildOptions(CommandKind.UpdatePassword, body), cancellationToken));

            case "/api/history":
                return await BuildHistoryAsync(body, cancellationToken);

            case "/api/trash":
            {
                var summary = await _service.LoadConfigSummaryAsync(_configPath, Password(), cancellationToken);
                if (!summary.Succeeded || summary.Value is null)
                {
                    return (400, summary, null);
                }

                var trash = summary.Value.Trash;
                return Ok(
                    OperationResult.Success(trash.Count == 0
                        ? "The trash bin is empty."
                        : $"The trash bin holds {trash.Count} recoverable entry(ies)."),
                    new { trash = trash.Select(ResultPayloads.BuildTrashPayload).ToList() });
            }

            case "/api/trash/purge":
                return Value(
                    await _service.PurgeTrashAsync(
                        _configPath,
                        WebUiJson.GetString(body, "trashId"),
                        WebUiJson.GetRequiredIntOrNull(body, "olderThanDays"),
                        WebUiJson.GetBool(body, "purgeAll") ?? false,
                        Password(),
                        cancellationToken),
                    purged => new { purged });

            case "/api/trash/retention":
                return Ok(await _service.UpdateTrashRetentionAsync(
                    _configPath,
                    WebUiJson.GetRequiredIntOrNull(body, "retentionDays") ?? 0,
                    Password(),
                    cancellationToken));

            case "/api/trash/restore":
                return Ok(await _service.RestoreTrashItemAsync(
                    _configPath,
                    RequireString(body, "trashId", "A trash id is required."),
                    Password(),
                    cancellationToken));

            default:
                return (404, OperationResult.Failure($"Unknown endpoint '{path}'.", 2), null);
        }
    }

    private async Task<(int, OperationResult, object?)> BuildStateAsync(CancellationToken cancellationToken)
    {
        var summary = await _service.LoadConfigSummaryAsync(_configPath, Password(), cancellationToken);
        if (!summary.Succeeded || summary.Value is null)
        {
            // A locked or missing config is a normal first-run state, so the shell still needs
            // enough context to render its unlock and initialise flows.
            return (200, summary, new
            {
                configPath = _configPath,
                locked = true,
                unlocked = _encryptionPassword.HasValue,
                themes = TerminalThemeCatalog.GetThemeNames(),
                palettes = BuildPalettes(),
                providers = BuildProviders()
            });
        }

        var config = summary.Value;
        return Ok(summary, new
        {
            config = ResultPayloads.BuildConfigPayload(config, _configPath),
            trash = config.Trash.Select(ResultPayloads.BuildTrashPayload).ToList(),
            locked = false,
            unlocked = _encryptionPassword.HasValue,
            themes = TerminalThemeCatalog.GetThemeNames(),
            palettes = BuildPalettes(),
            providers = BuildProviders()
        });
    }

    private static List<object> BuildProviders()
        => new[] { SqlProviders.SqlServer, SqlProviders.PostgreSql, SqlProviders.MySql }
            .Select(ResultPayloads.BuildProviderPayload)
            .ToList();

    private static List<object> BuildPalettes()
        => TerminalThemeCatalog.GetPalettes().Select(ResultPayloads.BuildPalettePayload).ToList();

    /// <summary>
    /// Reads the version history the config already records for a connection, a database, a
    /// user, or a trash entry, narrowing by whichever of those the body names.
    /// </summary>
    private async Task<(int, OperationResult, object?)> BuildHistoryAsync(JsonElement body, CancellationToken cancellationToken)
    {
        var summary = await _service.LoadConfigSummaryAsync(_configPath, Password(), cancellationToken);
        if (!summary.Succeeded || summary.Value is null)
        {
            return (400, summary, null);
        }

        var config = summary.Value;
        var trashId = WebUiJson.GetString(body, "trashId");
        if (trashId is not null)
        {
            var entry = config.Trash.FirstOrDefault(item => string.Equals(item.TrashId, trashId, StringComparison.Ordinal))
                ?? throw new UserInputException($"Trash entry '{trashId}' was not found.");
            return History($"{entry.EntryType} '{entry.DisplayName}'", entry.VersionHistory);
        }

        var serverIdentifier = RequireString(body, "serverIdentifier", "A server identifier is required.");
        var server = ServerConnections.FindBySelectionKey(config.Servers, serverIdentifier)
            ?? throw new UserInputException($"Connection '{serverIdentifier}' was not found.");

        var databaseName = WebUiJson.GetString(body, "databaseName");
        if (databaseName is null)
        {
            return History($"Connection '{ServerConnections.GetDisplayName(server)}'", server.VersionHistory);
        }

        var database = server.Databases.FirstOrDefault(item =>
                string.Equals(item.DatabaseName, databaseName, StringComparison.OrdinalIgnoreCase))
            ?? throw new UserInputException($"Database '{databaseName}' is not recorded for this connection. Sync it first.");

        var userName = WebUiJson.GetString(body, "userName");
        if (userName is null)
        {
            return History($"Database '{database.DatabaseName}'", database.VersionHistory);
        }

        var user = database.Users.FirstOrDefault(item =>
                string.Equals(item.Username, userName, StringComparison.OrdinalIgnoreCase))
            ?? throw new UserInputException($"User '{userName}' is not recorded in '{database.DatabaseName}'. Sync it first.");
        return History($"User '{user.Username}' in '{database.DatabaseName}'", user.VersionHistory);
    }

    private static (int, OperationResult, object?) History(string subject, IReadOnlyList<EntryVersion> versionHistory)
        => Ok(
            OperationResult.Success(versionHistory.Count == 0
                ? $"No version history is recorded for {subject}."
                : $"{subject} has {versionHistory.Count} recorded version(s)."),
            ResultPayloads.BuildHistoryPayload(subject, versionHistory));

    /// <summary>
    /// A blank admin password field is sent as nothing at all, which the service reads as
    /// "leave the stored password alone".
    /// </summary>
    private Task<OperationResult> UpdateServerAsync(JsonElement body, CancellationToken cancellationToken)
        => _service.UpdateServerAsync(
            _configPath,
            RequireString(body, "serverIdentifier", "A server identifier is required."),
            WebUiJson.GetString(body, "displayName") ?? string.Empty,
            RequireString(body, "serverName", "A server name is required."),
            WebUiJson.GetString(body, "provider"),
            WebUiJson.GetInt(body, "port"),
            WebUiJson.GetString(body, "adminDatabase"),
            RequireString(body, "adminUsername", "An admin username is required."),
            WebUiJson.GetString(body, "adminPassword"),
            WebUiJson.GetString(body, "postgreSqlSslMode"),
            WebUiJson.GetBool(body, "postgreSqlPooling"),
            WebUiJson.GetString(body, "mySqlSslMode"),
            WebUiJson.GetBool(body, "mySqlPooling"),
            WebUiJson.GetBool(body, "mySqlAllowPublicKeyRetrieval"),
            WebUiJson.GetString(body, "sqlServerTrustMode"),
            WebUiJson.GetInt(body, "connectionTimeoutSeconds"),
            WebUiJson.GetInt(body, "commandTimeoutSeconds"),
            Password(),
            cancellationToken);

    private CommandOptions BuildOptions(CommandKind command, JsonElement body)
        => new()
        {
            Command = command,
            ConfigPath = _configPath,
            ServerIdentifier = WebUiJson.GetString(body, "serverIdentifier"),
            DisplayName = WebUiJson.GetString(body, "displayName"),
            ServerName = WebUiJson.GetString(body, "serverName"),
            Provider = WebUiJson.GetString(body, "provider"),
            Port = WebUiJson.GetInt(body, "port"),
            AdminDatabase = WebUiJson.GetString(body, "adminDatabase"),
            AdminUsername = WebUiJson.GetString(body, "adminUsername"),
            AdminPassword = command is CommandKind.AddServer or CommandKind.InitConfig ? WebUiJson.GetString(body, "adminPassword") : null,
            SessionAdminPassword = WebUiJson.GetString(body, "adminPassword"),
            PostgreSqlSslMode = WebUiJson.GetString(body, "postgreSqlSslMode"),
            PostgreSqlPooling = WebUiJson.GetBool(body, "postgreSqlPooling"),
            MySqlSslMode = WebUiJson.GetString(body, "mySqlSslMode"),
            MySqlPooling = WebUiJson.GetBool(body, "mySqlPooling"),
            MySqlAllowPublicKeyRetrieval = WebUiJson.GetBool(body, "mySqlAllowPublicKeyRetrieval"),
            SqlServerTrustMode = WebUiJson.GetString(body, "sqlServerTrustMode"),
            ConnectionTimeoutSeconds = WebUiJson.GetInt(body, "connectionTimeoutSeconds"),
            CommandTimeoutSeconds = WebUiJson.GetInt(body, "commandTimeoutSeconds"),
            DatabaseName = WebUiJson.GetString(body, "databaseName"),
            DatabaseNames = WebUiJson.GetStringList(body, "databaseNames"),
            UserName = WebUiJson.GetString(body, "userName"),
            Roles = WebUiJson.GetStringList(body, "roles"),
            DatabaseRoleAssignments = WebUiJson.GetRoleAssignments(body, "access"),
            NewUserPassword = WebUiJson.GetString(body, "newUserPassword"),
            EncryptionPassword = Password(),
            Query = WebUiJson.GetString(body, "query"),
            MaxRows = WebUiJson.GetInt(body, "maxRows"),
            TrashId = WebUiJson.GetString(body, "trashId"),
            ThemeName = WebUiJson.GetString(body, "themeName"),
            RemovalScope = ParseRemovalScope(WebUiJson.GetString(body, "removalScope")),
            RemoveServerLogin = WebUiJson.GetBool(body, "removeServerLogin") ?? false,

            // The browser can never answer a console prompt, so every request must be complete
            // on arrival rather than falling back to interactive input.
            NonInteractive = true
        };

    private static RemovalScope ParseRemovalScope(string? rawScope)
        => string.IsNullOrWhiteSpace(rawScope)
            ? RemovalScope.Both
            : rawScope.Trim().ToLowerInvariant() switch
            {
                "database" => RemovalScope.Database,
                "server" => RemovalScope.Server,
                "both" => RemovalScope.Both,
                _ => throw new UserInputException("Removal scope must be Database, Server, or Both.")
            };

    private static string RequireString(JsonElement body, string name, string message)
        => WebUiJson.GetString(body, name) ?? throw new UserInputException(message);

    private string? Password() => _encryptionPassword.HasValue ? _encryptionPassword.Reveal() : null;

    private static (int, OperationResult, object?) Ok(OperationResult result, object? data = null)
        => (result.Succeeded ? 200 : 400, result, data);

    private static (int, OperationResult, object?) Value<T>(OperationResult<T> result, Func<T, object> buildPayload)
        => (result.Succeeded ? 200 : 400, result, result.Succeeded && result.Value is not null ? buildPayload(result.Value) : null);
}
