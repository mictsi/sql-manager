using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console;

namespace SqlManager;

internal enum PromptNavigation
{
    Submit,
    Back,
    Cancel
}

internal readonly record struct PromptResponse<T>(PromptNavigation Navigation, T? Value)
{
    public static PromptResponse<T> Submitted(T value) => new(PromptNavigation.Submit, value);

    public static PromptResponse<T> Back() => new(PromptNavigation.Back, default);

    public static PromptResponse<T> Cancel() => new(PromptNavigation.Cancel, default);
}

internal sealed class TerminalUi
{
    private const string BackChoice = "<Back>";
    private const string CancelChoice = "<Cancel>";

    private static readonly JsonSerializerOptions JsonOutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

        // Terminal output is never interpolated into HTML, so the strict escaping only makes
        // ordinary punctuation such as apostrophes unreadable in messages.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IAnsiConsole _console;

    public TerminalUi(IAnsiConsole console)
    {
        _console = console;
    }

    public bool CanPromptInteractively => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    public void WriteSuccess(string message) => _console.MarkupLine($"[green]{Markup.Escape(message)}[/]");

    public void WriteInfo(string message) => _console.MarkupLine($"[deepskyblue1]{Markup.Escape(message)}[/]");

    public void WriteWarning(string message) => _console.MarkupLine($"[yellow]{Markup.Escape(message)}[/]");

    public void WriteError(string message) => _console.MarkupLine($"[red]{Markup.Escape(message)}[/]");

    public void WriteFatal(string message) => _console.MarkupLine($"[bold red]{Markup.Escape(message)}[/]");

    public void RenderResult(OperationResult result)
    {
        if (result.Succeeded)
        {
            WriteSuccess(result.Message);
        }
        else
        {
            WriteError(result.Message);
        }

        foreach (var detail in result.Details)
        {
            WriteInfo(detail);
        }
    }

    /// <summary>
    /// Emits the whole command outcome as a single JSON document so the CLI can be scripted.
    /// Written straight to stdout to keep Spectre markup and line wrapping out of the payload.
    /// </summary>
    public void RenderJson(OperationResult result, object? data = null)
    {
        var payload = new CommandJsonResult
        {
            Success = result.Succeeded,
            ExitCode = result.ExitCode,
            Message = result.Message,
            Details = result.Details,
            Data = data
        };

        WritePlainLine(JsonSerializer.Serialize(payload, JsonOutputOptions));
    }

    public void RenderQueryResult(QueryResultSet resultSet)
    {
        var index = 0;
        foreach (var result in resultSet.AllResults())
        {
            if (resultSet.AdditionalResults.Count > 0)
            {
                WritePlainLine($"Result {++index} ({result.Rows.Count} rows)");
            }
            RenderQueryTable(result);
        }
    }

    private void RenderQueryTable(QueryResultSet resultSet)
    {
        if (resultSet.Columns.Count == 0)
        {
            return;
        }

        var table = new Table().Border(TableBorder.Rounded);
        foreach (var column in resultSet.Columns)
        {
            table.AddColumn(Markup.Escape(column));
        }

        foreach (var row in resultSet.Rows)
        {
            table.AddRow(row.Select(value => Markup.Escape(QueryResultReader.DisplayValue(value))).ToArray());
        }

        _console.Write(table);
    }

    public void RenderTrash(IReadOnlyList<TrashEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Trash Id")
            .AddColumn("Type")
            .AddColumn("Name")
            .AddColumn("Server")
            .AddColumn("Database")
            .AddColumn("Deleted (UTC)");

        foreach (var entry in entries)
        {
            table.AddRow(
                Markup.Escape(entry.TrashId),
                Markup.Escape(entry.EntryType),
                Markup.Escape(entry.DisplayName),
                Markup.Escape(entry.ParentServerName),
                Markup.Escape(string.IsNullOrWhiteSpace(entry.ParentDatabaseName) ? "-" : entry.ParentDatabaseName),
                Markup.Escape(entry.DeletedAtUtc));
        }

        _console.Write(table);
    }

    public void RenderUsers(IReadOnlyList<DatabaseUserRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var table = new Table().Border(TableBorder.Rounded).AddColumn("UserName").AddColumn("LoginName").AddColumn("Roles");
        foreach (var row in rows)
        {
            table.AddRow(row.UserName, row.LoginName, row.Roles);
        }

        _console.Write(table);
    }

    public void RenderDatabases(IReadOnlyList<string> databaseNames)
    {
        if (databaseNames.Count == 0)
        {
            return;
        }

        var table = new Table().Border(TableBorder.Rounded).AddColumn("Database");
        foreach (var databaseName in databaseNames)
        {
            table.AddRow(databaseName);
        }

        _console.Write(table);
    }

    public void RenderConfigSummary(SqlManagerConfig config, string configPath)
    {
        var totalDatabases = config.Servers.Sum(server => server.Databases.Count);
        var totalUsers = config.Servers.Sum(server => server.Databases.Sum(database => database.Users.Count));
        var protectionState = config.EncryptPasswords ? "encrypted" : "plaintext";
        var grid = new Grid();
        grid.AddColumn();
        grid.AddColumn();
        var selectedServer = ServerConnections.FindBySelectionKey(config.Servers, config.SelectedServerName);
        grid.AddRow("Config Path", configPath);
        grid.AddRow("Selected Server", selectedServer is null ? "<none>" : ServerConnections.GetSelectionDisplay(selectedServer));
        grid.AddRow("Password Storage", protectionState);
        grid.AddRow("Configured Servers", config.Servers.Count.ToString());
        grid.AddRow("Tracked Databases", totalDatabases.ToString());
        grid.AddRow("Tracked Users", totalUsers.ToString());

        _console.Write(new Panel(grid)
            .Header($"SQL Manager v{AppVersion.DisplayVersion}")
            .RoundedBorder()
            .BorderColor(Color.Grey));
    }

    public void RenderConfiguredServers(SqlManagerConfig config, string? activeServer)
    {
        if (config.Servers.Count == 0)
        {
            WriteWarning("No servers are configured.");
            return;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Active")
            .AddColumn("Connection")
            .AddColumn("Host")
            .AddColumn("Provider")
            .AddColumn("Admin User")
            .AddColumn("Databases")
            .AddColumn("Users");

        foreach (var server in config.Servers)
        {
            var isActive = !string.IsNullOrWhiteSpace(activeServer)
                && ServerConnections.GetIdentifier(server).Equals(activeServer, StringComparison.OrdinalIgnoreCase);
            table.AddRow(
                isActive ? "*" : string.Empty,
                ServerConnections.GetSelectionDisplay(server),
                server.ServerName,
                SqlProviders.GetDisplayName(server.Provider),
                string.IsNullOrWhiteSpace(server.AdminUsername) ? "<none>" : server.AdminUsername,
                server.Databases.Count.ToString(),
                server.Databases.Sum(database => database.Users.Count).ToString());
        }

        _console.Write(new Panel(table)
            .Header("Configured Servers")
            .RoundedBorder()
            .BorderColor(Color.Grey));
    }

    public PromptResponse<string> PromptTextWithNavigation(string prompt, string? defaultValue = null, bool allowEmpty = false)
    {
        var textPrompt = new TextPrompt<string>($"{Markup.Escape(prompt)} [grey](type :back or :cancel)[/]");
        if (!string.IsNullOrWhiteSpace(defaultValue))
        {
            textPrompt.DefaultValue(defaultValue);
            textPrompt.ShowDefaultValue();
        }

        if (allowEmpty)
        {
            textPrompt.AllowEmpty();
        }

        textPrompt.Validate(value =>
        {
            if (IsNavigationCommand(value))
            {
                return ValidationResult.Success();
            }

            if (!allowEmpty && string.IsNullOrWhiteSpace(value))
            {
                return ValidationResult.Error("Value is required.");
            }

            return ValidationResult.Success();
        });

        var value = _console.Prompt(textPrompt);
        if (IsBackCommand(value))
        {
            return PromptResponse<string>.Back();
        }

        if (IsCancelCommand(value))
        {
            return PromptResponse<string>.Cancel();
        }

        return PromptResponse<string>.Submitted(value);
    }

    public PromptResponse<string> PromptSecretWithNavigation(string prompt, bool allowEmpty = false)
    {
        var secretPrompt = new TextPrompt<string>($"{Markup.Escape(prompt)} [grey](type :back or :cancel)[/]").Secret();
        if (allowEmpty)
        {
            secretPrompt.AllowEmpty();
        }

        secretPrompt.Validate(value =>
        {
            if (IsNavigationCommand(value))
            {
                return ValidationResult.Success();
            }

            if (!allowEmpty && string.IsNullOrWhiteSpace(value))
            {
                return ValidationResult.Error("Value is required.");
            }

            return ValidationResult.Success();
        });

        var value = _console.Prompt(secretPrompt);
        if (IsBackCommand(value))
        {
            return PromptResponse<string>.Back();
        }

        if (IsCancelCommand(value))
        {
            return PromptResponse<string>.Cancel();
        }

        return PromptResponse<string>.Submitted(value);
    }

    public PromptResponse<string> PromptSelectionWithNavigation(string title, IEnumerable<string> choices, bool includeBack = true, bool includeCancel = true)
    {
        var allChoices = choices.ToList();
        if (includeBack)
        {
            allChoices.Add(BackChoice);
        }

        if (includeCancel)
        {
            allChoices.Add(CancelChoice);
        }

        var prompt = new SelectionPrompt<string>().Title(title).AddChoices(allChoices);
        var selected = _console.Prompt(prompt);
        return selected switch
        {
            BackChoice => PromptResponse<string>.Back(),
            CancelChoice => PromptResponse<string>.Cancel(),
            _ => PromptResponse<string>.Submitted(selected)
        };
    }

    public PromptResponse<bool> PromptConfirmWithNavigation(string prompt, bool defaultValue = true)
    {
        var yes = "Yes";
        var no = "No";
        var choices = defaultValue
            ? new[] { yes, no }
            : new[] { no, yes };
        var selected = PromptSelectionWithNavigation(prompt, choices);
        return selected.Navigation switch
        {
            PromptNavigation.Back => PromptResponse<bool>.Back(),
            PromptNavigation.Cancel => PromptResponse<bool>.Cancel(),
            _ => PromptResponse<bool>.Submitted(string.Equals(selected.Value, yes, StringComparison.OrdinalIgnoreCase))
        };
    }

    public string PromptText(string prompt, string? defaultValue = null, bool allowEmpty = false)
    {
        var textPrompt = new TextPrompt<string>(prompt);
        if (!string.IsNullOrWhiteSpace(defaultValue))
        {
            textPrompt.DefaultValue(defaultValue);
            textPrompt.ShowDefaultValue();
        }

        if (allowEmpty)
        {
            textPrompt.AllowEmpty();
        }
        else
        {
            textPrompt.Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("Value is required."));
        }

        return _console.Prompt(textPrompt);
    }

    public string PromptSecret(string prompt, bool allowEmpty = false)
    {
        var secretPrompt = new TextPrompt<string>(prompt).Secret();
        if (allowEmpty)
        {
            secretPrompt.AllowEmpty();
        }
        else
        {
            secretPrompt.Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("Value is required."));
        }

        return _console.Prompt(secretPrompt);
    }

    public string PromptSelection(string title, IEnumerable<string> choices)
    {
        var prompt = new SelectionPrompt<string>().Title(title).AddChoices(choices);
        return _console.Prompt(prompt);
    }

    public bool Confirm(string prompt, bool defaultValue = true)
        => _console.Confirm(prompt, defaultValue);

    public void Pause()
    {
        if (!CanPromptInteractively)
        {
            return;
        }

        _console.MarkupLine("[grey]Press Enter to continue...[/]");
        Console.ReadLine();
    }

    public void WriteVersion()
    {
        WriteInfo($"sql-manager {AppVersion.DisplayVersion}");
    }

    public void WriteHelp(string defaultConfigPath)
    {
        _console.MarkupLine($"[grey]sql-manager {Markup.Escape(AppVersion.DisplayVersion)}[/]");
        _console.Write(new Rule("Commands"));
        foreach (var commandLine in HelpContent.GetCommandLines())
        {
            WritePlainLine($"  {commandLine}");
        }

        _console.MarkupLine($"[grey]Default config path: {Markup.Escape(defaultConfigPath)}[/]");
        foreach (var noteLine in HelpContent.GetNoteLines())
        {
            _console.MarkupLine($"[grey]{Markup.Escape(noteLine)}[/]");
        }
    }

    private static void WritePlainLine(string text)
    {
        Console.WriteLine(text);
    }

    private sealed class CommandJsonResult
    {
        public bool Success { get; init; }
        public int ExitCode { get; init; }
        public string Message { get; init; } = string.Empty;
        public IReadOnlyList<string> Details { get; init; } = Array.Empty<string>();
        public object? Data { get; init; }
    }

    private static bool IsBackCommand(string value)
        => string.Equals(value.Trim(), ":back", StringComparison.OrdinalIgnoreCase);

    private static bool IsCancelCommand(string value)
        => string.Equals(value.Trim(), ":cancel", StringComparison.OrdinalIgnoreCase);

    private static bool IsNavigationCommand(string value)
        => IsBackCommand(value) || IsCancelCommand(value);
}
