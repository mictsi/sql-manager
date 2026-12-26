namespace SqlManager;

internal static class HelpContent
{
    private static readonly string[] CommandLines =
    [
        "sql-manager version",
        "sql-manager --version",
        "sql-manager                 (no arguments: choose Terminal or Web UI)",
        "sql-manager -term           (start the terminal UI directly; also tui)",
        "sql-manager -ui [--ui-port <port>] [--no-browser] [--encryption-password <password>]",
        "sql-manager view-config --config-path <path>",
        "sql-manager init-config --config-path <path> --server-name <server> --provider sqlserver|postgresql|mysql --admin-username <user> [--admin-password <password>] [--port <port>] [--admin-database <database>]",
        "sql-manager add-server --server-name <server> --provider sqlserver|postgresql|mysql --admin-username <user> [--admin-password <password>] [--port <port>] [--admin-database <database>]",
        "sql-manager edit-server --server-identifier <id> --server-name <server> --admin-username <user> [--admin-password <password>] [--port <port>] [--admin-database <database>]",
        "sql-manager remove-server --server-identifier <id>",
        "sql-manager select-server --server-name <server>",
        "sql-manager sync-server --server-name <server> --admin-username <user> --admin-password <password>",
        "sql-manager test-connection --server-identifier <id> --admin-password <password>",
        "sql-manager set-theme --theme-name <theme>",
        "sql-manager show-trash",
        "sql-manager restore-trash --trash-id <id>",
        "sql-manager purge-trash --trash-id <id> | --older-than-days <days> | --all",
        "sql-manager set-trash-retention --retention-days <days>",
        "sql-manager show-databases --admin-password <password>",
        "sql-manager show-database-sizes --admin-password <password> [--max-rows <count>]",
        "sql-manager show-tables --database-name <database> --admin-password <password> [--max-rows <count>]",
        "sql-manager show-connections --admin-password <password> [--max-rows <count>]",
        "sql-manager run-query --query \"<sql>\" | --query-file <path> [--database-name <database>] --admin-password <password> [--max-rows <count>]",
        "sql-manager create-database --database-name <database> --admin-password <password>",
        "sql-manager remove-database --database-name <database> --admin-password <password>",
        "sql-manager create-user --database-name <database> --user-name <user> --roles db_owner --admin-password <password> [--new-user-password <password>]",
        "sql-manager add-role --database-name <database> --user-name <user> --roles db_owner --admin-password <password>",
        "sql-manager remove-role --database-name <database> --user-name <user> --roles db_owner --admin-password <password>",
        "sql-manager show-users --database-name <database> --admin-password <password>",
        "sql-manager test-user-login --database-name <database> --user-name <user> [--user-password <password>]",
        "sql-manager remove-user --user-name <user> --database-name <database> [--database-name <database>] [--removal-scope Database] --admin-password <password>",
        "sql-manager remove-user --user-name <user> --removal-scope Server --admin-password <password>",
        "sql-manager set-user-access --user-name <user> --access <database>=<roles> [--access <database>=] --admin-password <password> [--new-user-password <password>]",
        "sql-manager update-password --user-name <user> --admin-password <password> [--new-user-password <password>]",
        "sql-manager enable-config-encryption --config-path <path> [--encryption-password <password>]",
        "sql-manager disable-config-encryption --config-path <path> [--encryption-password <password>]",
        "sql-manager migrate-config-encryption-format --config-path <path> [--encryption-password <password>]",
        "sql-manager help"
    ];

    private static readonly string[] NoteLines =
    [
        "PowerShell-style compatibility is also supported: --action CreateUser or -Action CreateUser.",
        "Roles vary by provider: SQL Server supports db_owner, db_datareader, db_datawriter; PostgreSQL and MySQL/MariaDB support db_owner only.",
        "Encrypted configs can be unlocked for CLI operations with --encryption-password <password>.",
        "Use --json for one result document, including help, version and validation errors. Use --quiet for failures and data only.",
        "A database port must be between 1 and 65535. Leave it blank for the provider default.",
        "Each --database-name names one database, including any commas. Only remove-user accepts repeated database names.",
        "Create User grants selected roles and keeps existing access. Use set-user-access to replace roles.",
        "remove-user keeps the login by default. Server, Both or --remove-server-login removes the login and all database access.",
        "Conflicting scope and login flags are rejected. Sync preserves the selected connection.",
        "set-user-access takes repeatable --access database=role,role pairs; an empty role list removes the user from that database.",
        "purge-trash needs exactly one target: --trash-id, --older-than-days, or --all (also spelled 'empty-trash').",
        "Purged entries cannot be restored from the config, though the sibling .bak file holds the previous config until the next save.",
        "set-trash-retention remembers a default window for the terminal and web UIs; purge-trash always needs an explicit target.",
        "-ui opens the browser UI on loopback only, guarded by a one-off token printed with the URL.",
        "Running with no arguments asks which front end to open; redirected input starts the terminal UI."
    ];

    public static IReadOnlyList<string> GetCommandLines() => CommandLines;

    public static IReadOnlyList<string> GetNoteLines() => NoteLines;

    public static string BuildCommandReferenceText(string defaultConfigPath)
    {
        var lines = new List<string>
        {
            $"sql-manager {AppVersion.DisplayVersion}",
            string.Empty,
            "Commands"
        };

        lines.AddRange(CommandLines.Select(command => $"  {command}"));
        lines.Add(string.Empty);
        lines.Add($"Default config path: {defaultConfigPath}");
        lines.AddRange(NoteLines);
        return string.Join(Environment.NewLine, lines);
    }

    public static string BuildHelpOverviewText(string configPath)
        => string.Join(Environment.NewLine,
        [
            "SQL Manager Help",
            "",
            "Navigation",
            "- Use Up and Down to move within a column.",
            "- Use Left and Right to move across the main columns.",
            "- Use Tab to cycle focus and Enter to run the selected action.",
            "",
            "Menus",
            "- File: save the current config with Ctrl+S or exit with Ctrl+Q.",
            "- Configuration: view config, initialize config, toggle password encryption, inspect trash, and refresh.",
            "- Server Insights: database sizes, table listings, active sessions, and the query console.",
            "- Run 'sql-manager -ui' instead for the same operations in a browser.",
            "- Help: open version details, this overview, or the full command reference.",
            "- About: review app metadata and copy the repository URL.",
            "",
            "Current Config Path",
            configPath,
            "",
            "Open Help > Command Reference for the full CLI command list."
        ]);

    public static string BuildVersionText()
        => string.Join(Environment.NewLine,
        [
            "SQL Manager",
            $"Version: {AppVersion.DisplayVersion}",
            $"Built: {AppVersion.BuildDate}",
            $"Repository: {AppVersion.RepositoryUrl}"
        ]);
}
