namespace SqlManager;

internal sealed class SqlManagerApplication
{
    private const string ManualEntryChoice = "<Enter manually>";
    private readonly TerminalUi _ui;
    private readonly SqlManagerService _service;

    public SqlManagerApplication(TerminalUi ui, SqlManagerService service)
    {
        _ui = ui;
        _service = service;
    }

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var defaultConfigPath = Path.Combine(AppContext.BaseDirectory, "sql-config.json");
        var parseResult = CommandLineParser.Parse(args, defaultConfigPath);
        if (!parseResult.Succeeded || parseResult.Value is null)
        {
            if (CommandLineParser.RequestedJsonOutput(args))
            {
                _ui.RenderJson(parseResult);
                return parseResult.ExitCode;
            }

            _ui.RenderResult(parseResult);
            _ui.WriteHelp(defaultConfigPath);
            return parseResult.ExitCode;
        }

        var parsed = parseResult.Value;
        var command = parsed.Command == CommandKind.Launcher ? ResolveLaunchMode() : parsed.Command;
        parsed.Options.Command = command;

        if (parsed.Options.OutputFormat == OutputFormat.Json)
        {
            var version = AppVersion.DisplayVersion;
            if (command == CommandKind.Help)
            {
                _ui.RenderJson(OperationResult.Success("Command help."), new
                {
                    version, defaultConfigPath, commands = HelpContent.GetCommandLines(), notes = HelpContent.GetNoteLines()
                });
                return 0;
            }

            if (command == CommandKind.Version)
            {
                _ui.RenderJson(OperationResult.Success($"sql-manager {version}"), new { version });
                return 0;
            }

            if (command is CommandKind.Tui or CommandKind.WebUi)
            {
                return RenderResult(OperationResult.Failure("Interactive modes do not support JSON output.", 2), parsed.Options);
            }
        }

        if (command == CommandKind.Help)
        {
            _ui.WriteHelp(defaultConfigPath);
            return 0;
        }

        if (command == CommandKind.Version)
        {
            _ui.WriteVersion();
            return 0;
        }

        if (command == CommandKind.Tui)
        {
            if (!_ui.CanPromptInteractively)
            {
                _ui.WriteError("Interactive TUI mode requires an attached console.");
                return 2;
            }

            return new TerminalGuiRunner(_service).Run(parsed.Options.ConfigPath, cancellationToken);
        }

        if (command == CommandKind.WebUi)
        {
            using var webUi = new WebUiServer(
                _service,
                _ui,
                new WebUiLaunchOptions(
                    parsed.Options.ConfigPath,
                    parsed.Options.UiPort,
                    parsed.Options.OpenBrowser,
                    parsed.Options.EncryptionPassword));

            return await webUi.RunAsync(cancellationToken);
        }

        try
        {
            return await RunCommandAsync(parsed.Options, cancellationToken);
        }
        catch (UserInputException exception)
        {
            return RenderResult(OperationResult.Failure(exception.Message, 2), parsed.Options);
        }
    }

    /// <summary>
    /// A bare invocation asks which front end to open. Redirected input has nobody to answer the
    /// prompt, so it keeps the historical behaviour of going straight to the terminal UI.
    /// </summary>
    private CommandKind ResolveLaunchMode()
    {
        if (!_ui.CanPromptInteractively)
        {
            return CommandKind.Tui;
        }

        const string webChoice = "Run in Web UI (opens a browser)";

        var choice = _ui.PromptSelection(
            "How would you like to run sql-manager?",
            ["Run in Terminal", webChoice]);

        return choice == webChoice ? CommandKind.WebUi : CommandKind.Tui;
    }

    private async Task<int> RunTuiAsync(string configPath, CancellationToken cancellationToken)
    {
        string? activeServer = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var summaryResult = await _service.LoadConfigSummaryAsync(configPath, cancellationToken);
            if (!summaryResult.Succeeded || summaryResult.Value is null)
            {
                _ui.RenderResult(summaryResult);
                return summaryResult.ExitCode;
            }

            var config = summaryResult.Value;
            if (string.IsNullOrWhiteSpace(activeServer)
                || config.Servers.All(server => !server.ServerName.Equals(activeServer, StringComparison.OrdinalIgnoreCase)))
            {
                activeServer = ResolveInteractiveServerName(config);
            }

            Console.Clear();
            _ui.RenderConfigSummary(config, configPath);
            _ui.RenderConfiguredServers(config, activeServer);

            var action = _ui.PromptSelection("Choose an operation", new[]
            {
                "View config",
                "Select active server",
                "Initialize config",
                "Add server",
                "Sync server",
                "Create database",
                "Create user",
                "Add role",
                "Show users",
                "Remove user",
                "Update password",
                "Exit application"
            });

            if (action == "Exit application")
            {
                return 0;
            }

            if (action == "Select active server")
            {
                var selectedServer = await PromptActiveServerAsync(configPath, config, activeServer, cancellationToken);
                if (!string.IsNullOrWhiteSpace(selectedServer))
                {
                    activeServer = selectedServer;
                    _ui.Pause();
                }

                continue;
            }

            var options = await PromptForOptionsAsync(action, configPath, config, activeServer, cancellationToken);
            if (options is null)
            {
                continue;
            }

            var exitCode = await RunCommandAsync(options, cancellationToken);
            if (exitCode == 130)
            {
                return exitCode;
            }

            _ui.Pause();
        }

        return 130;
    }

    private async Task<int> RunCommandAsync(CommandOptions options, CancellationToken cancellationToken)
    {
        await TryHydrateStoredAdminCredentialsAsync(options, cancellationToken);
        await EnsurePromptedSecretsAsync(options, cancellationToken);

        switch (options.Command)
        {
            case CommandKind.ViewConfig:
            {
                var summary = await _service.LoadConfigSummaryAsync(options.ConfigPath, options.EncryptionPassword, cancellationToken);
                if (options.OutputFormat == OutputFormat.Json)
                {
                    _ui.RenderJson(summary, summary.Value is null ? null : ResultPayloads.BuildConfigPayload(summary.Value, options.ConfigPath));
                    return summary.ExitCode;
                }

                if (summary.Succeeded && summary.Value is not null)
                {
                    _ui.RenderConfigSummary(summary.Value, options.ConfigPath);
                }
                else
                {
                    _ui.RenderResult(summary);
                }

                return summary.ExitCode;
            }
            case CommandKind.ShowTrash:
            {
                var summary = await _service.LoadConfigSummaryAsync(options.ConfigPath, options.EncryptionPassword, cancellationToken);
                if (!summary.Succeeded || summary.Value is null)
                {
                    return RenderResult(summary, options);
                }

                var trash = (IReadOnlyList<TrashEntry>)summary.Value.Trash;
                var trashResult = OperationResult<IReadOnlyList<TrashEntry>>.Success(
                    trash,
                    trash.Count == 0
                        ? "The trash bin is empty."
                        : $"The trash bin holds {trash.Count} recoverable entry(ies).");

                return RenderValueResult(
                    trashResult,
                    options,
                    entries => new { trash = entries.Select(ResultPayloads.BuildTrashPayload).ToList() },
                    _ui.RenderTrash);
            }
            case CommandKind.RestoreTrash:
                return RenderResult(
                    await _service.RestoreTrashItemAsync(options.ConfigPath, RequireTrashId(options), options.EncryptionPassword, cancellationToken),
                    options);
            case CommandKind.PurgeTrash:
                return RenderValueResult(
                    await _service.PurgeTrashAsync(
                        options.ConfigPath,
                        options.TrashId,
                        options.OlderThanDays,
                        RequirePurgeTarget(options),
                        options.EncryptionPassword,
                        cancellationToken),
                    options,
                    purged => new { purged },
                    _ => { });
            case CommandKind.SetTrashRetention:
                return RenderResult(
                    await _service.UpdateTrashRetentionAsync(
                        options.ConfigPath,
                        RequireRetentionDays(options),
                        options.EncryptionPassword,
                        cancellationToken),
                    options);
            case CommandKind.SetTheme:
                return RenderResult(
                    await _service.UpdateThemePreferenceAsync(options.ConfigPath, options.EncryptionPassword, RequireThemeName(options), cancellationToken),
                    options);
            case CommandKind.InitConfig:
                return RenderResult(await _service.InitializeConfigAsync(options, cancellationToken), options);
            case CommandKind.AddServer:
                return RenderResult(await _service.AddServerAsync(options, cancellationToken), options);
            case CommandKind.EditServer:
                return RenderResult(await UpdateServerFromOptionsAsync(options, cancellationToken), options);
            case CommandKind.RemoveServer:
                return RenderResult(await _service.RemoveServerAsync(options, cancellationToken), options);
            case CommandKind.SelectServer:
                return RenderResult(await _service.SelectServerAsync(options, cancellationToken), options);
            case CommandKind.SyncServer:
                return RenderResult(await _service.SyncServerAsync(options, cancellationToken), options);
            case CommandKind.TestConnection:
                return RenderResult(await _service.TestServerConnectionAsync(options, cancellationToken), options);
            case CommandKind.ShowDatabases:
                return RenderValueResult(
                    await _service.ShowDatabasesAsync(options, cancellationToken),
                    options,
                    databases => new { databases },
                    _ui.RenderDatabases);
            case CommandKind.ShowDatabaseSizes:
                return RenderValueResult(
                    await _service.ShowDatabaseSizesAsync(options, cancellationToken),
                    options,
                    ResultPayloads.BuildQueryPayload,
                    _ui.RenderQueryResult);
            case CommandKind.ShowTables:
                return RenderValueResult(
                    await _service.ShowTablesAsync(options, cancellationToken),
                    options,
                    ResultPayloads.BuildQueryPayload,
                    _ui.RenderQueryResult);
            case CommandKind.ShowConnections:
                return RenderValueResult(
                    await _service.ShowConnectionsAsync(options, cancellationToken),
                    options,
                    ResultPayloads.BuildQueryPayload,
                    _ui.RenderQueryResult);
            case CommandKind.RunQuery:
                return RenderValueResult(
                    await _service.RunQueryAsync(options, cancellationToken),
                    options,
                    ResultPayloads.BuildQueryPayload,
                    _ui.RenderQueryResult);
            case CommandKind.CreateDatabase:
                return RenderResult(await _service.CreateDatabaseAsync(options, cancellationToken), options);
            case CommandKind.RemoveDatabase:
                return RenderResult(await _service.RemoveDatabaseAsync(options, cancellationToken), options);
            case CommandKind.CreateUser:
                return RenderResult(await _service.CreateUserAsync(options, cancellationToken), options);
            case CommandKind.SetUserAccess:
                return RenderResult(await _service.SetUserAccessAsync(options, cancellationToken), options);
            case CommandKind.AddRole:
                return RenderResult(await _service.AddRoleAsync(options, cancellationToken), options);
            case CommandKind.RemoveRole:
                return RenderResult(await _service.RemoveRoleAsync(options, cancellationToken), options);
            case CommandKind.ShowUsers:
                return RenderValueResult(
                    await _service.ShowUsersAsync(options, cancellationToken),
                    options,
                    ResultPayloads.BuildUsersPayload,
                    _ui.RenderUsers);
            case CommandKind.TestUserLogin:
                return RenderResult(await _service.TestUserLoginAsync(options, cancellationToken), options);
            case CommandKind.RemoveUser:
                return RenderResult(await _service.RemoveUserAsync(options, cancellationToken), options);
            case CommandKind.UpdatePassword:
                return RenderResult(await _service.UpdatePasswordAsync(options, cancellationToken), options);
            case CommandKind.EnableConfigEncryption:
                return RenderResult(await _service.ConfigurePasswordEncryptionAsync(options.ConfigPath, true, RequireEncryptionPassword(options), cancellationToken), options);
            case CommandKind.DisableConfigEncryption:
                return RenderResult(await _service.ConfigurePasswordEncryptionAsync(options.ConfigPath, false, RequireEncryptionPassword(options), cancellationToken), options);
            case CommandKind.MigrateConfigEncryptionFormat:
                return RenderResult(await _service.MigrateEncryptedConfigFormatAsync(options.ConfigPath, RequireEncryptionPassword(options), cancellationToken), options);
            default:
                _ui.WriteError("Unsupported command.");
                return 2;
        }
    }

    private Task<OperationResult> UpdateServerFromOptionsAsync(CommandOptions options, CancellationToken cancellationToken)
        => _service.UpdateServerAsync(
            options.ConfigPath,
            options.ServerIdentifier ?? options.ServerName ?? string.Empty,
            options.DisplayName ?? string.Empty,
            options.ServerName ?? string.Empty,
            options.Provider,
            options.Port,
            options.AdminDatabase,
            options.AdminUsername ?? string.Empty,
            options.AdminPassword,
            options.PostgreSqlSslMode,
            options.PostgreSqlPooling,
            options.MySqlSslMode,
            options.MySqlPooling,
            options.MySqlAllowPublicKeyRetrieval,
            options.SqlServerTrustMode,
            options.ConnectionTimeoutSeconds,
            options.CommandTimeoutSeconds,
            options.EncryptionPassword,
            cancellationToken, preserveOmittedSettings: true, resetPort: options.ResetPort);

    /// <summary>
    /// Text mode prints the message unless <c>--quiet</c> asked for silence; failures always
    /// report. JSON mode always emits exactly one document so callers can parse unconditionally.
    /// </summary>
    private int RenderResult(OperationResult result, CommandOptions options)
    {
        if (options.OutputFormat == OutputFormat.Json)
        {
            _ui.RenderJson(result);
            return result.ExitCode;
        }

        if (!options.Quiet || !result.Succeeded)
        {
            _ui.RenderResult(result);
        }

        return result.ExitCode;
    }

    private int RenderValueResult<T>(OperationResult<T> result, CommandOptions options, Func<T, object> buildPayload, Action<T> renderText)
    {
        if (options.OutputFormat == OutputFormat.Json)
        {
            _ui.RenderJson(result, result.Value is null ? null : buildPayload(result.Value));
            return result.ExitCode;
        }

        if (!options.Quiet || !result.Succeeded)
        {
            _ui.RenderResult(result);
        }

        if (result.Succeeded && result.Value is not null)
        {
            renderText(result.Value);
        }

        return result.ExitCode;
    }


    private static string RequireTrashId(CommandOptions options)
        => string.IsNullOrWhiteSpace(options.TrashId)
            ? throw new UserInputException("TrashId is required for this command.")
            : options.TrashId!;

    /// <summary>
    /// The service refuses a purge that names no target, but it cannot know the flag names, so
    /// this repeats the check to say which switch is missing. Emptying the whole bin has to be
    /// asked for by name: a bare 'purge-trash' must never delete every recoverable entry.
    /// </summary>
    private static bool RequirePurgeTarget(CommandOptions options)
    {
        if (!options.PurgeAllTrash
            && options.OlderThanDays is null
            && string.IsNullOrWhiteSpace(options.TrashId))
        {
            throw new UserInputException(
                "Choose what to delete: --trash-id <id>, --older-than-days <days>, or --all to empty the bin.");
        }

        return options.PurgeAllTrash;
    }

    private static int RequireRetentionDays(CommandOptions options)
        => options.TrashRetentionDays
            ?? throw new UserInputException("RetentionDays is required for this command.");

    private static string RequireThemeName(CommandOptions options)
        => string.IsNullOrWhiteSpace(options.ThemeName)
            ? throw new UserInputException("ThemeName is required for this command.")
            : options.ThemeName!;

    private async Task EnsurePromptedSecretsAsync(CommandOptions options, CancellationToken cancellationToken)
    {
        if (options.NonInteractive || !_ui.CanPromptInteractively)
        {
            return;
        }

        var summary = await _service.LoadConfigSummaryAsync(options.ConfigPath, cancellationToken);
        var needsEncryptionPassword = summary.Succeeded
            && summary.Value is not null
            && summary.Value.EncryptPasswords
            && string.IsNullOrWhiteSpace(options.EncryptionPassword)
            && options.Command is not CommandKind.Help and not CommandKind.Version and not CommandKind.Tui and not CommandKind.ViewConfig and not CommandKind.ShowDatabases and not CommandKind.ShowUsers and not CommandKind.EnableConfigEncryption;


        if (needsEncryptionPassword)
        {
            options.EncryptionPassword = _ui.PromptSecret("Config encryption password:");
        }

        if (options.Command == CommandKind.MigrateConfigEncryptionFormat && string.IsNullOrWhiteSpace(options.EncryptionPassword))
        {
            options.EncryptionPassword = _ui.PromptSecret("Config encryption password:");
        }

        if (options.Command == CommandKind.EnableConfigEncryption && string.IsNullOrWhiteSpace(options.EncryptionPassword))
        {
            options.EncryptionPassword = _ui.PromptSecret("New config encryption password:");
        }

        var needsAdminPassword = options.Command is CommandKind.SyncServer
            or CommandKind.TestConnection
            or CommandKind.CreateDatabase
            or CommandKind.CreateUser
            or CommandKind.SetUserAccess
            or CommandKind.AddRole
            or CommandKind.RemoveRole
            or CommandKind.ShowUsers
            or CommandKind.ShowDatabaseSizes
            or CommandKind.ShowTables
            or CommandKind.ShowConnections
            or CommandKind.RunQuery
            or CommandKind.RemoveUser
            or CommandKind.UpdatePassword;

        if (needsAdminPassword && string.IsNullOrWhiteSpace(options.AdminPassword))
        {
            options.AdminPassword = _ui.PromptSecret("SQL admin password:");
        }

        if (options.Command is CommandKind.CreateUser or CommandKind.UpdatePassword)
        {
            if (string.IsNullOrWhiteSpace(options.NewUserPassword) && _ui.Confirm("Supply a specific user password?", false))
            {
                options.NewUserPassword = _ui.PromptSecret("User password:");
            }
        }

        if (options.Command == CommandKind.TestUserLogin && string.IsNullOrWhiteSpace(options.NewUserPassword))
        {
            var suppliedPassword = _ui.PromptSecret("SQL user password (leave blank to use stored password):", allowEmpty: true);
            options.NewUserPassword = string.IsNullOrWhiteSpace(suppliedPassword) ? null : suppliedPassword;
        }

        await Task.CompletedTask;
    }

    private async Task TryHydrateStoredAdminCredentialsAsync(CommandOptions options, CancellationToken cancellationToken)
    {
        if (options.Command is CommandKind.AddServer or CommandKind.EditServer or CommandKind.Help or CommandKind.Tui or CommandKind.ViewConfig or CommandKind.SelectServer
            or CommandKind.RemoveServer or CommandKind.SetTheme or CommandKind.ShowTrash or CommandKind.RestoreTrash
            or CommandKind.PurgeTrash or CommandKind.SetTrashRetention
            or CommandKind.EnableConfigEncryption or CommandKind.DisableConfigEncryption or CommandKind.MigrateConfigEncryptionFormat)
        {
            return;
        }

        var summary = await _service.LoadConfigSummaryAsync(options.ConfigPath, options.EncryptionPassword, cancellationToken);
        if (!summary.Succeeded || summary.Value is null)
        {
            return;
        }

        var config = summary.Value;
        var serverSelection = options.ServerIdentifier ?? options.ServerName;
        if (string.IsNullOrWhiteSpace(serverSelection))
        {
            if (!string.IsNullOrWhiteSpace(config.SelectedServerName))
            {
                serverSelection = config.SelectedServerName;
            }
            else if (config.Servers.Count == 1)
            {
                serverSelection = ServerConnections.GetIdentifier(config.Servers[0]);
            }
        }

        if (string.IsNullOrWhiteSpace(serverSelection))
        {
            return;
        }

        var server = ServerConnections.FindBySelectionKey(config.Servers, serverSelection);
        if (server is null)
        {
            return;
        }

        options.ServerIdentifier ??= ServerConnections.GetIdentifier(server);
        options.DisplayName ??= ServerConnections.GetDisplayName(server);
        options.ServerName ??= server.ServerName;
        options.Provider ??= server.Provider;
        options.Port ??= server.Port;
        options.AdminDatabase ??= string.IsNullOrWhiteSpace(server.AdminDatabase) ? null : server.AdminDatabase;
        if (string.IsNullOrWhiteSpace(options.AdminUsername))
        {
            options.AdminUsername = server.AdminUsername;
        }

        if (string.IsNullOrWhiteSpace(options.AdminPassword))
        {
            options.AdminPassword = server.AdminPassword;
        }
    }

    private static string RequireEncryptionPassword(CommandOptions options)
        => string.IsNullOrWhiteSpace(options.EncryptionPassword)
            ? throw new UserInputException("EncryptionPassword is required for this command.")
            : options.EncryptionPassword!;

    private async Task<CommandOptions?> PromptForOptionsAsync(string action, string configPath, SqlManagerConfig config, string? activeServer, CancellationToken cancellationToken)
    {
        switch (action)
        {
            case "View config":
                return new CommandOptions { Command = CommandKind.ViewConfig, ConfigPath = configPath };
            case "Initialize config":
                return await PromptInitializeConfigAsync(configPath, activeServer);
            case "Add server":
                return await PromptAddServerAsync(configPath, config, activeServer);
            case "Sync server":
                return await PromptSyncServerAsync(configPath, config, activeServer);
            case "Create database":
                return await PromptCreateDatabaseAsync(configPath, config, activeServer);
            case "Create user":
                return await PromptCreateUserAsync(configPath, config, activeServer);
            case "Add role":
                return await PromptAddRoleAsync(configPath, config, activeServer);
            case "Show users":
                return await PromptShowUsersAsync(configPath, config, activeServer);
            case "Remove user":
                return await PromptRemoveUserAsync(configPath, config, activeServer);
            case "Update password":
                return await PromptUpdatePasswordAsync(configPath, config, activeServer);
            default:
                _ui.WriteWarning("Unknown action.");
                return null;
        }
    }

    private string ResolveInteractiveServerName(SqlManagerConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.SelectedServerName))
        {
            return config.SelectedServerName;
        }

        return config.Servers.Count == 1 ? ServerConnections.GetIdentifier(config.Servers[0]) : string.Empty;
    }

    private async Task<string?> PromptActiveServerAsync(string configPath, SqlManagerConfig config, string? activeServer, CancellationToken cancellationToken)
    {
        if (config.Servers.Count == 0)
        {
            _ui.WriteWarning("No servers are configured. Add a server first.");
            return null;
        }

        var labelMap = config.Servers.ToDictionary(
            server => BuildServerChoiceLabel(server, activeServer),
            server => ServerConnections.GetIdentifier(server),
            StringComparer.Ordinal);
        var response = _ui.PromptSelectionWithNavigation("Select active server", labelMap.Keys);
        if (response.Navigation != PromptNavigation.Submit || response.Value is null)
        {
            return null;
        }

        var serverIdentifier = labelMap[response.Value];
        var result = await _service.SelectServerAsync(
            new CommandOptions
            {
                Command = CommandKind.SelectServer,
                ConfigPath = configPath,
                ServerIdentifier = serverIdentifier
            },
            cancellationToken);
        _ui.RenderResult(result);
        return result.Succeeded ? serverIdentifier : null;
    }

    private async Task<CommandOptions?> PromptInitializeConfigAsync(string configPath, string? activeServer)
    {
        var options = new CommandOptions
        {
            Command = CommandKind.InitConfig,
            ConfigPath = configPath
        };

        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Initial server name (leave blank for empty config):", activeServer, true);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.ServerName = string.IsNullOrWhiteSpace(response.Value) ? null : response.Value;
                    if (string.IsNullOrWhiteSpace(options.ServerName))
                    {
                        return options;
                    }

                    step++;
                    continue;
                }
                case 1:
                {
                    var response = PromptProviderWithNavigation(options.Provider);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.Provider = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username (leave blank to skip):", null, true);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = string.IsNullOrWhiteSpace(response.Value) ? null : response.Value;
                    step++;
                    continue;
                }
                case 3:
                {
                    var response = PromptPortWithNavigation(null);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.Port = response.Value;
                    step++;
                    continue;
                }
                case 4:
                {
                    var defaultAdminDatabase = string.IsNullOrWhiteSpace(options.Provider)
                        ? null
                        : SqlProviders.GetDefaultAdminDatabase(options.Provider);
                    var response = _ui.PromptTextWithNavigation("Admin database (leave blank for provider default):", defaultAdminDatabase, true);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminDatabase = string.IsNullOrWhiteSpace(response.Value) ? null : response.Value;
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptAddServerAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        var options = new CommandOptions
        {
            Command = CommandKind.AddServer,
            ConfigPath = configPath
        };

        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Server name:", null, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.ServerName = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptTextWithNavigation("Display name:", options.ServerName, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.DisplayName = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = PromptProviderWithNavigation(null);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.Provider = response.Value;
                    step++;
                    continue;
                }
                case 3:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username (leave blank to skip):", null, true);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = string.IsNullOrWhiteSpace(response.Value) ? null : response.Value;
                    step++;
                    continue;
                }
                case 4:
                {
                    var response = _ui.PromptSecretWithNavigation("Admin password (leave blank to skip):");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = string.IsNullOrWhiteSpace(response.Value) ? null : response.Value;
                    step++;
                    continue;
                }
                case 5:
                {
                    var response = PromptPortWithNavigation(null);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.Port = response.Value;
                    step++;
                    continue;
                }
                case 6:
                {
                    var provider = SqlProviders.Normalize(options.Provider);
                    var defaultAdminDatabase = SqlProviders.GetDefaultAdminDatabase(provider);
                    var response = _ui.PromptTextWithNavigation("Admin database (leave blank for provider default):", defaultAdminDatabase, true);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminDatabase = string.IsNullOrWhiteSpace(response.Value) ? null : response.Value;
                    step++;
                    continue;
                }
                case 7:
                {
                    var provider = SqlProviders.Normalize(options.Provider);
                    if (provider == SqlProviders.PostgreSql)
                    {
                        var response = PromptPostgreSqlSslModeWithNavigation(options.PostgreSqlSslMode);
                                            if (HandlePromptNavigation(response, ref step, out var exitWizard))
                        {
                            if (exitWizard)
                            {
                                return null;
                            }

                            continue;
                        }

                        options.PostgreSqlSslMode = response.Value;
                        step++;
                        continue;
                    }

                    if (provider == SqlProviders.MySql)
                    {
                        var response = PromptMySqlSslModeWithNavigation(options.MySqlSslMode);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                        {
                            if (exitWizard)
                            {
                                return null;
                            }

                            continue;
                        }

                        options.MySqlSslMode = response.Value;
                        step++;
                        continue;
                    }

                    var trustModeResponse = PromptSqlServerTrustModeWithNavigation(options.SqlServerTrustMode);
                                        if (HandlePromptNavigation(trustModeResponse, ref step, out var exitWizard2))
                    {
                        if (exitWizard2)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.SqlServerTrustMode = trustModeResponse.Value;
                    return options;
                }
                case 8:
                {
                    var response = PromptOptionalPositiveIntegerWithNavigation(
                        "Timeout (seconds, leave blank for default):",
                        options.ConnectionTimeoutSeconds ?? SqlTimeoutConfig.DefaultConnectionTimeoutSeconds);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.ConnectionTimeoutSeconds = response.Value;
                    step++;
                    continue;
                }
                case 9:
                {
                    var response = PromptOptionalPositiveIntegerWithNavigation(
                        "Command timeout (seconds, leave blank for default):",
                        options.CommandTimeoutSeconds ?? SqlTimeoutConfig.DefaultCommandTimeoutSeconds);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.CommandTimeoutSeconds = response.Value;
                    step++;
                    continue;
                }
                case 10:
                {
                    var provider = SqlProviders.Normalize(options.Provider);
                    var response = _ui.PromptConfirmWithNavigation(
                        provider == SqlProviders.MySql
                            ? "Enable MySQL / MariaDB pooling?"
                            : "Enable PostgreSQL pooling?",
                        provider == SqlProviders.MySql
                            ? options.MySqlPooling ?? true
                            : options.PostgreSqlPooling ?? true);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    if (provider == SqlProviders.MySql)
                    {
                        options.MySqlPooling = response.Value;
                        step++;
                        continue;
                    }

                    options.PostgreSqlPooling = response.Value;
                    return options;
                }
                case 11:
                {
                    var response = _ui.PromptConfirmWithNavigation(
                        "Allow public key retrieval for local non-TLS auth?",
                        options.MySqlAllowPublicKeyRetrieval ?? false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.MySqlAllowPublicKeyRetrieval = response.Value;
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptSyncServerAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        if (!TryGetActiveServer(config, activeServer, out var serverConfig))
        {
            return null;
        }

        var options = CreateServerScopedOptions(CommandKind.SyncServer, configPath, serverConfig);
        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username:", serverConfig.AdminUsername, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptSecretWithNavigation("SQL admin password:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = response.Value;
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptCreateDatabaseAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        if (!TryGetActiveServer(config, activeServer, out var serverConfig))
        {
            return null;
        }

        var options = CreateServerScopedOptions(CommandKind.CreateDatabase, configPath, serverConfig);
        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username:", serverConfig.AdminUsername, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptSecretWithNavigation("SQL admin password:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = _ui.PromptTextWithNavigation("Database name:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.DatabaseName = response.Value;
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptCreateUserAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        if (!TryGetActiveServer(config, activeServer, out var serverConfig))
        {
            return null;
        }

        var options = CreateServerScopedOptions(CommandKind.CreateUser, configPath, serverConfig);
        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username:", serverConfig.AdminUsername, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptSecretWithNavigation("SQL admin password:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = PromptDatabaseWithNavigation(serverConfig);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.DatabaseName = response.Value;
                    step++;
                    continue;
                }
                case 3:
                {
                    var response = _ui.PromptTextWithNavigation("SQL user name:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.UserName = response.Value;
                    step++;
                    continue;
                }
                case 4:
                {
                    var response = PromptRolesWithNavigation(serverConfig.Provider);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.Roles = response.Value ?? Array.Empty<string>();
                    step++;
                    continue;
                }
                case 5:
                {
                    var response = _ui.PromptConfirmWithNavigation("Specify user password manually?", false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    if (!response.Value)
                    {
                        return options;
                    }

                    step++;
                    continue;
                }
                case 6:
                {
                    var response = _ui.PromptSecretWithNavigation("User password:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.NewUserPassword = response.Value;
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptAddRoleAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        if (!TryGetActiveServer(config, activeServer, out var serverConfig))
        {
            return null;
        }

        var options = CreateServerScopedOptions(CommandKind.AddRole, configPath, serverConfig);
        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username:", serverConfig.AdminUsername, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptSecretWithNavigation("SQL admin password:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = PromptDatabaseWithNavigation(serverConfig);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.DatabaseName = response.Value;
                    step++;
                    continue;
                }
                case 3:
                {
                    var response = _ui.PromptTextWithNavigation("Existing SQL user name:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.UserName = response.Value;
                    step++;
                    continue;
                }
                case 4:
                {
                    var response = PromptRolesWithNavigation(serverConfig.Provider);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.Roles = response.Value ?? Array.Empty<string>();
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptShowUsersAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        if (!TryGetActiveServer(config, activeServer, out var serverConfig))
        {
            return null;
        }

        var options = CreateServerScopedOptions(CommandKind.ShowUsers, configPath, serverConfig);
        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username:", serverConfig.AdminUsername, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptSecretWithNavigation("SQL admin password:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = PromptDatabaseWithNavigation(serverConfig);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.DatabaseName = response.Value;
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptRemoveUserAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        if (!TryGetActiveServer(config, activeServer, out var serverConfig))
        {
            return null;
        }

        var options = CreateServerScopedOptions(CommandKind.RemoveUser, configPath, serverConfig);
        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username:", serverConfig.AdminUsername, false);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptSecretWithNavigation("SQL admin password:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = PromptRemovalScopeWithNavigation();
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.RemovalScope = response.Value;
                    if (options.RemovalScope == RemovalScope.Database)
                    {
                        step++;
                    }
                    else
                    {
                        step = 4;
                    }

                    continue;
                }
                case 3:
                {
                    var response = PromptDatabaseWithNavigation(serverConfig);
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.DatabaseName = response.Value;
                    step++;
                    continue;
                }
                case 4:
                {
                    var response = _ui.PromptTextWithNavigation("SQL user name:");
                                        if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.UserName = response.Value;
                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private async Task<CommandOptions?> PromptUpdatePasswordAsync(string configPath, SqlManagerConfig config, string? activeServer)
    {
        if (!TryGetActiveServer(config, activeServer, out var serverConfig))
        {
            return null;
        }

        var options = CreateServerScopedOptions(CommandKind.UpdatePassword, configPath, serverConfig);
        var manualPassword = false;
        var step = 0;
        while (true)
        {
            switch (step)
            {
                case 0:
                {
                    var response = _ui.PromptTextWithNavigation("Admin username:", serverConfig.AdminUsername, false);
                    if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminUsername = response.Value;
                    step++;
                    continue;
                }
                case 1:
                {
                    var response = _ui.PromptSecretWithNavigation("SQL admin password:");
                    if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.AdminPassword = response.Value;
                    step++;
                    continue;
                }
                case 2:
                {
                    var response = _ui.PromptTextWithNavigation("SQL user name:");
                    if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    options.UserName = response.Value;
                    step++;
                    continue;
                }
                case 3:
                {
                    var response = _ui.PromptConfirmWithNavigation("Specify new password manually?", false);
                    if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    manualPassword = response.Value;
                    if (!manualPassword && serverConfig.TracksUser(options.UserName))
                    {
                        return options;
                    }

                    step++;
                    continue;
                }
                case 4:
                {
                    var response = manualPassword
                        ? _ui.PromptSecretWithNavigation("New user password:")
                        : PromptDatabaseWithNavigation(serverConfig);
                    if (HandlePromptNavigation(response, ref step, out var exitWizard))
                    {
                        if (exitWizard)
                        {
                            return null;
                        }

                        continue;
                    }

                    if (manualPassword)
                    {
                        options.NewUserPassword = response.Value;
                    }
                    else
                    {
                        options.DatabaseName = response.Value;
                    }

                    return options;
                }
                default:
                    return options;
            }
        }
    }

    private PromptResponse<string> PromptDatabaseWithNavigation(ServerConfig serverConfig)
    {
        var databaseNames = serverConfig.Databases
            .Select(database => database.DatabaseName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(serverConfig.DatabaseNameComparer)
            .ToList();
        if (databaseNames.Count == 0)
        {
            return _ui.PromptTextWithNavigation("Database name:");
        }

        databaseNames.Add(ManualEntryChoice);
        var response = _ui.PromptSelectionWithNavigation("Database", databaseNames);
        if (response.Navigation != PromptNavigation.Submit)
        {
            return response;
        }

        if (string.Equals(response.Value, ManualEntryChoice, StringComparison.Ordinal))
        {
            return _ui.PromptTextWithNavigation("Database name:");
        }

        return response;
    }

    private PromptResponse<IReadOnlyList<string>> PromptRolesWithNavigation(string provider)
    {
        var prompt = SqlProviders.Normalize(provider) == SqlProviders.SqlServer
            ? "Roles (comma separated):"
            : "Roles (comma separated, PostgreSQL and MySQL / MariaDB support db_owner only):";
        var response = _ui.PromptTextWithNavigation(prompt, "db_owner", false);
        return response.Navigation switch
        {
            PromptNavigation.Back => PromptResponse<IReadOnlyList<string>>.Back(),
            PromptNavigation.Cancel => PromptResponse<IReadOnlyList<string>>.Cancel(),
            _ => PromptResponse<IReadOnlyList<string>>.Submitted(
                response.Value?
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    ?? Array.Empty<string>())
        };
    }

    private PromptResponse<string> PromptProviderWithNavigation(string? currentProvider)
    {
        var preferredProvider = SqlProviders.Normalize(currentProvider);
        var choices = preferredProvider switch
        {
            SqlProviders.PostgreSql => new[] { "PostgreSQL", "SQL Server", "MySQL / MariaDB" },
            SqlProviders.MySql => new[] { "MySQL / MariaDB", "SQL Server", "PostgreSQL" },
            _ => new[] { "SQL Server", "PostgreSQL", "MySQL / MariaDB" }
        };
        var response = _ui.PromptSelectionWithNavigation("Provider", choices);
        return response.Navigation switch
        {
            PromptNavigation.Back => PromptResponse<string>.Back(),
            PromptNavigation.Cancel => PromptResponse<string>.Cancel(),
            _ => PromptResponse<string>.Submitted(response.Value switch
            {
                "PostgreSQL" => SqlProviders.PostgreSql,
                "MySQL / MariaDB" => SqlProviders.MySql,
                _ => SqlProviders.SqlServer
            })
        };
    }

    private PromptResponse<int?> PromptPortWithNavigation(int? currentPort)
    {
        while (true)
        {
            var response = _ui.PromptTextWithNavigation("Port (leave blank for provider default):", currentPort?.ToString(), true);
            switch (response.Navigation)
            {
                case PromptNavigation.Back:
                    return PromptResponse<int?>.Back();
                case PromptNavigation.Cancel:
                    return PromptResponse<int?>.Cancel();
            }

            if (string.IsNullOrWhiteSpace(response.Value))
            {
                return PromptResponse<int?>.Submitted(null);
            }

            if (int.TryParse(response.Value, out var port) && port > 0)
            {
                return PromptResponse<int?>.Submitted(port);
            }

            _ui.WriteWarning("Port must be a positive integer.");
        }
    }

    private PromptResponse<string> PromptPostgreSqlSslModeWithNavigation(string? currentSslMode)
    {
        var preferredMode = PostgreSqlSslModes.GetEffective(currentSslMode);
        var orderedModes = new[] { preferredMode }
            .Concat(PostgreSqlSslModes.Choices.Where(mode => !mode.Equals(preferredMode, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var choices = orderedModes
            .Select(PostgreSqlSslModes.GetPickerDisplayName)
            .ToArray();
        var response = _ui.PromptSelectionWithNavigation("PostgreSQL SSL mode", choices);
        return response.Navigation switch
        {
            PromptNavigation.Back => PromptResponse<string>.Back(),
            PromptNavigation.Cancel => PromptResponse<string>.Cancel(),
            _ => PromptResponse<string>.Submitted(orderedModes[Math.Max(0, Array.IndexOf(choices, response.Value))])
        };
    }

    private PromptResponse<string> PromptMySqlSslModeWithNavigation(string? currentSslMode)
    {
        var preferredMode = MySqlSslModes.GetEffective(currentSslMode);
        var orderedModes = new[] { preferredMode }
            .Concat(MySqlSslModes.Choices.Where(mode => !mode.Equals(preferredMode, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var choices = orderedModes
            .Select(MySqlSslModes.GetPickerDisplayName)
            .ToArray();
        var response = _ui.PromptSelectionWithNavigation("MySQL / MariaDB SSL mode", choices);
        return response.Navigation switch
        {
            PromptNavigation.Back => PromptResponse<string>.Back(),
            PromptNavigation.Cancel => PromptResponse<string>.Cancel(),
            _ => PromptResponse<string>.Submitted(orderedModes[Math.Max(0, Array.IndexOf(choices, response.Value))])
        };
    }

    private PromptResponse<string> PromptSqlServerTrustModeWithNavigation(string? currentTrustMode)
    {
        var preferredMode = SqlServerTrustModes.GetEffective(currentTrustMode);
        var orderedModes = new[] { preferredMode }
            .Concat(SqlServerTrustModes.Choices.Where(mode => !mode.Equals(preferredMode, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var choices = orderedModes
            .Select(SqlServerTrustModes.GetPickerDisplayName)
            .ToArray();
        var response = _ui.PromptSelectionWithNavigation("SQL Server trust mode", choices);
        return response.Navigation switch
        {
            PromptNavigation.Back => PromptResponse<string>.Back(),
            PromptNavigation.Cancel => PromptResponse<string>.Cancel(),
            _ => PromptResponse<string>.Submitted(orderedModes[Math.Max(0, Array.IndexOf(choices, response.Value))])
        };
    }

    private PromptResponse<int?> PromptOptionalPositiveIntegerWithNavigation(string prompt, int? currentValue)
    {
        while (true)
        {
            var response = _ui.PromptTextWithNavigation(prompt, currentValue?.ToString(), true);
            switch (response.Navigation)
            {
                case PromptNavigation.Back:
                    return PromptResponse<int?>.Back();
                case PromptNavigation.Cancel:
                    return PromptResponse<int?>.Cancel();
            }

            if (string.IsNullOrWhiteSpace(response.Value))
            {
                return PromptResponse<int?>.Submitted(null);
            }

            if (int.TryParse(response.Value, out var value) && value > 0)
            {
                return PromptResponse<int?>.Submitted(value);
            }

            _ui.WriteWarning("Value must be a positive integer.");
        }
    }

    private PromptResponse<RemovalScope> PromptRemovalScopeWithNavigation()
    {
        var response = _ui.PromptSelectionWithNavigation("Removal scope", Enum.GetNames<RemovalScope>());
        return response.Navigation switch
        {
            PromptNavigation.Back => PromptResponse<RemovalScope>.Back(),
            PromptNavigation.Cancel => PromptResponse<RemovalScope>.Cancel(),
            _ => PromptResponse<RemovalScope>.Submitted(ParseScope(response.Value ?? nameof(RemovalScope.Database)))
        };
    }

    private static bool HandlePromptNavigation<T>(PromptResponse<T> response, ref int step, out bool exitWizard)
    {
        exitWizard = false;

        switch (response.Navigation)
        {
            case PromptNavigation.Submit:
                return false;
            case PromptNavigation.Back:
                if (step == 0)
                {
                    exitWizard = true;
                    return true;
                }

                step--;
                return true;
            case PromptNavigation.Cancel:
                exitWizard = true;
                return true;
            default:
                exitWizard = true;
                return true;
        }
    }

    private bool TryGetActiveServer(SqlManagerConfig config, string? activeServer, out ServerConfig serverConfig)
    {
        serverConfig = ServerConnections.FindBySelectionKey(config.Servers, activeServer)!;
        if (serverConfig is not null)
        {
            return true;
        }

        _ui.WriteWarning("Select an active server from the main menu first.");
        return false;
    }

    private static CommandOptions CreateServerScopedOptions(CommandKind command, string configPath, ServerConfig server)
        => new()
        {
            Command = command,
            ConfigPath = configPath,
            ServerIdentifier = ServerConnections.GetIdentifier(server),
            DisplayName = ServerConnections.GetDisplayName(server),
            ServerName = server.ServerName
        };

    private static string BuildServerChoiceLabel(ServerConfig server, string? activeServer)
    {
        var activeMarker = !string.IsNullOrWhiteSpace(activeServer)
            && ServerConnections.GetIdentifier(server).Equals(activeServer, StringComparison.OrdinalIgnoreCase)
            ? "* "
            : string.Empty;
        var adminUser = string.IsNullOrWhiteSpace(server.AdminUsername) ? "<none>" : server.AdminUsername;
        return $"{activeMarker}{ServerConnections.GetSelectionDisplay(server)} | host: {server.ServerName} | provider: {SqlProviders.GetDisplayName(server.Provider)} | admin: {adminUser}";
    }

    private static RemovalScope ParseScope(string value)
        => Enum.TryParse<RemovalScope>(value, true, out var scope) ? scope : RemovalScope.Database;
}

