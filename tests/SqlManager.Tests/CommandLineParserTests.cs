namespace SqlManager.Tests;

public sealed class CommandLineParserTests
{
    [Theory]
    [InlineData("run-query")]
    [InlineData("remove-database")]
    [InlineData("create-user")]
    [InlineData("show-tables")]
    public void SingleDatabaseCommandsKeepCommasAndRejectMultipleTargets(string command)
    {
        var parsed = CommandLineParser.Parse([command, "--database-name", "orchard,meadow"], "config.json");
        Assert.True(parsed.Succeeded, parsed.Message);
        Assert.Equal("orchard,meadow", parsed.Value!.Options.DatabaseName);

        var multiple = CommandLineParser.Parse([command, "--database-name", "orchard", "--database", "meadow"], "config.json");
        Assert.False(multiple.Succeeded);
        Assert.Equal(2, multiple.ExitCode);
    }

    [Fact]
    public void RemoveUserAcceptsRepeatedLiteralDatabaseNames()
    {
        var parsed = CommandLineParser.Parse(
            ["remove-user", "--database-name", "orchard,meadow", "--database-name", "field"], "config.json");
        Assert.True(parsed.Succeeded, parsed.Message);
        Assert.Equal(["orchard,meadow", "field"], parsed.Value!.Options.DatabaseNames);
        Assert.Null(parsed.Value.Options.DatabaseName);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    [InlineData("65535", true)]
    [InlineData("65536", false)]
    [InlineData("70000", false)]
    [InlineData("1.5", false)]
    [InlineData("", true)]
    public void ConnectionPortIsBlankOrInRange(string value, bool valid)
    {
        var parsed = CommandLineParser.Parse(["edit-server", "--port", value], "config.json");

        Assert.Equal(valid, parsed.Succeeded);
        if (valid)
        {
            Assert.Equal(value == "" ? null : int.Parse(value), parsed.Value!.Options.Port);
            Assert.Equal(value == "", parsed.Value!.Options.ResetPort);
        }
    }

    [Theory]
    [InlineData("remove-user", false)]
    [InlineData("remove-user --remove-server-login false", false)]
    [InlineData("remove-user --remove-server-login", true)]
    [InlineData("remove-user --removal-scope Server", true)]
    [InlineData("remove-user --removal-scope Both", true)]
    public void RemovingALoginRequiresAnExplicitRequest(string args, bool removeLogin)
    {
        var parsed = CommandLineParser.Parse(args.Split(' '), "config.json");

        Assert.True(parsed.Succeeded, parsed.Message);
        Assert.Equal(removeLogin, parsed.Value!.Options.RemoveServerLogin);
    }

    [Theory]
    [InlineData("--removal-scope Both --remove-server-login false")]
    [InlineData("--removal-scope Server --remove-server-login false")]
    [InlineData("--removal-scope Database --remove-server-login true")]
    [InlineData("--remove-server-login false --remove-server-login")]
    [InlineData("--removal-scope Database --removal-scope Server")]
    public void ContradictoryRemovalOptionsFailParsing(string args)
    {
        var parsed = CommandLineParser.Parse(["remove-user", .. args.Split(' ')], "config.json");

        Assert.False(parsed.Succeeded);
        Assert.Equal(2, parsed.ExitCode);
    }

    [Fact]
    public void Parse_AllowsGlobalFlagsBeforeTheCommand()
    {
        var result = CommandLineParser.Parse(["--json", "view-config"], "config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(CommandKind.ViewConfig, result.Value!.Command);
        Assert.Equal(OutputFormat.Json, result.Value.Options.OutputFormat);
    }

    [Fact]
    public void Parse_DistinguishesAnEmptyPasswordFromAMissingArgument()
    {
        var missing = CommandLineParser.Parse(["update-server", "--admin-password"], "config.json");
        var empty = CommandLineParser.Parse(["update-server", "--admin-password", ""], "config.json");

        Assert.False(missing.Succeeded);
        Assert.True(empty.Succeeded);
        Assert.Equal("", empty.Value!.Options.AdminPassword);
    }

    [Fact]
    public void Parse_RejectsMisspelledRemovalScopeBeforeDispatch()
    {
        var result = CommandLineParser.Parse(
            ["remove-user", "--removal-scop", "Database", "--database", "LabDB"], "config.json");

        Assert.False(result.Succeeded);
        Assert.Contains("--removal-scop", result.Message);
    }

    [Fact]
    public void Parse_ReadsProviderPortAndAdminDatabaseOptions()
    {
        var result = CommandLineParser.Parse(
            [
                "add-server",
                "--server-name", "pg01.contoso.local",
                "--provider", "postgresql",
                "--port", "5432",
                "--admin-database", "postgres",
                "--admin-username", "postgres"
            ],
            "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value);
        Assert.Equal(CommandKind.AddServer, result.Value!.Command);
        Assert.Equal("pg01.contoso.local", result.Value.Options.ServerName);
        Assert.Equal(SqlProviders.PostgreSql, result.Value.Options.Provider);
        Assert.Equal(5432, result.Value.Options.Port);
        Assert.Equal("postgres", result.Value.Options.AdminDatabase);
        Assert.Equal("postgres", result.Value.Options.AdminUsername);
    }

    [Fact]
    public void Parse_NormalizesProviderAliases()
    {
        var result = CommandLineParser.Parse(
            ["add-server", "--server-name", "sql01", "--provider", "mssql"],
            "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value);
        Assert.Equal(SqlProviders.SqlServer, result.Value!.Options.Provider);
    }

    [Fact]
    public void Parse_ReadsMySqlSpecificDriverOptions()
    {
        var result = CommandLineParser.Parse(
            [
                "add-server",
                "--server-name", "mysql01.contoso.local",
                "--provider", "mariadb",
                "--port", "3306",
                "--admin-database", "mysql",
                "--admin-username", "dbadmin",
                "--mysql-ssl-mode", "verifyfull",
                "--pooling", "false",
                "--allow-public-key-retrieval", "true"
            ],
            "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value);
        Assert.Equal(SqlProviders.MySql, result.Value!.Options.Provider);
        Assert.Equal(3306, result.Value.Options.Port);
        Assert.Equal("mysql", result.Value.Options.AdminDatabase);
        Assert.Equal("dbadmin", result.Value.Options.AdminUsername);
        Assert.Equal(MySqlSslModes.VerifyFull, result.Value.Options.MySqlSslMode);
        Assert.False(result.Value.Options.MySqlPooling);
        Assert.True(result.Value.Options.MySqlAllowPublicKeyRetrieval);
    }

    [Fact]
    public void Parse_FailsForInvalidPort()
    {
        var result = CommandLineParser.Parse(
            ["add-server", "--server-name", "pg01", "--provider", "postgresql", "--port", "0"],
            "sql-config.json");

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Port must be a whole number between 1 and 65535.", result.Message);
    }

    [Fact]
    public void Parse_ReadsEnableConfigEncryptionCommandAndPassword()
    {
        var result = CommandLineParser.Parse(
            ["enable-config-encryption", "--config-path", "sql-config.json", "--encryption-password", "ComplexPass!123"],
            "fallback.json");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value);
        Assert.Equal(CommandKind.EnableConfigEncryption, result.Value!.Command);
        Assert.Equal("ComplexPass!123", result.Value.Options.EncryptionPassword);
        Assert.Equal("sql-config.json", result.Value.Options.ConfigPath);
    }

    [Fact]
    public void Parse_ReadsDisableConfigEncryptionAlias()
    {
        var result = CommandLineParser.Parse(
            ["decrypt-config"],
            "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value);
        Assert.Equal(CommandKind.DisableConfigEncryption, result.Value!.Command);
    }

    [Fact]
    public void Parse_ReadsMigrateConfigEncryptionFormatCommandAndPassword()
    {
        var result = CommandLineParser.Parse(
            ["migrate-config-encryption-format", "--config-path", "sql-config.json", "--encryption-password", "ComplexPass!123"],
            "fallback.json");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value);
        Assert.Equal(CommandKind.MigrateConfigEncryptionFormat, result.Value!.Command);
        Assert.Equal("ComplexPass!123", result.Value.Options.EncryptionPassword);
        Assert.Equal("sql-config.json", result.Value.Options.ConfigPath);
    }

    [Fact]
    public void Parse_ReadsTestUserLoginCommandAndUserPasswordAlias()
    {
        var result = CommandLineParser.Parse(
            ["test-user-login", "--database-name", "securejournal", "--user-name", "securejournal", "--user-password", "Secret123!"],
            "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value);
        Assert.Equal(CommandKind.TestUserLogin, result.Value!.Command);
        Assert.Equal("securejournal", result.Value.Options.DatabaseName);
        Assert.Equal("securejournal", result.Value.Options.UserName);
        Assert.Equal("Secret123!", result.Value.Options.NewUserPassword);
    }

    [Theory]
    [InlineData("remove-server", nameof(CommandKind.RemoveServer))]
    [InlineData("delete-server", nameof(CommandKind.RemoveServer))]
    [InlineData("edit-server", nameof(CommandKind.EditServer))]
    [InlineData("test-connection", nameof(CommandKind.TestConnection))]
    [InlineData("show-trash", nameof(CommandKind.ShowTrash))]
    [InlineData("restore-trash", nameof(CommandKind.RestoreTrash))]
    [InlineData("purge-trash", nameof(CommandKind.PurgeTrash))]
    [InlineData("empty-trash", nameof(CommandKind.PurgeTrash))]
    [InlineData("set-trash-retention", nameof(CommandKind.SetTrashRetention))]
    [InlineData("set-theme", nameof(CommandKind.SetTheme))]
    [InlineData("show-tables", nameof(CommandKind.ShowTables))]
    [InlineData("show-database-sizes", nameof(CommandKind.ShowDatabaseSizes))]
    [InlineData("show-connections", nameof(CommandKind.ShowConnections))]
    [InlineData("run-query", nameof(CommandKind.RunQuery))]
    [InlineData("set-user-access", nameof(CommandKind.SetUserAccess))]
    public void Parse_ResolvesTheNewCommandVerbs(string verb, string expectedCommand)
    {
        var result = CommandLineParser.Parse([verb], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(expectedCommand, result.Value!.Command.ToString());
    }

    [Fact]
    public void Parse_ReadsRepeatableAccessAssignments()
    {
        var result = CommandLineParser.Parse(
            [
                "set-user-access",
                "--user-name", "lab_writer",
                "--access", "LabDB=db_owner,db_datareader",
                "--access", "ScratchDB="
            ],
            "sql-config.json");

        Assert.True(result.Succeeded, result.Message);

        var assignments = result.Value!.Options.DatabaseRoleAssignments;
        Assert.Equal(2, assignments.Count);
        Assert.Equal("LabDB", assignments[0].DatabaseName);
        Assert.Equal(["db_owner", "db_datareader"], assignments[0].Roles);
        Assert.Equal("ScratchDB", assignments[1].DatabaseName);
        Assert.Empty(assignments[1].Roles);
    }

    [Fact]
    public void Parse_RejectsAnAccessAssignmentWithoutADatabase()
    {
        var result = CommandLineParser.Parse(
            ["set-user-access", "--user-name", "lab_writer", "--access", "db_owner"],
            "sql-config.json");

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public void Parse_JsonOutputImpliesNonInteractive()
    {
        var result = CommandLineParser.Parse(["show-databases", "--json"], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(OutputFormat.Json, result.Value!.Options.OutputFormat);
        Assert.True(result.Value.Options.NonInteractive);
    }

    [Fact]
    public void Parse_ReadsTheOutputFormatOption()
    {
        var result = CommandLineParser.Parse(["show-databases", "--output", "json"], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(OutputFormat.Json, result.Value!.Options.OutputFormat);
    }

    [Fact]
    public void Parse_RejectsAnUnknownOutputFormat()
    {
        var result = CommandLineParser.Parse(["show-databases", "--output", "yaml"], "sql-config.json");

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public void Parse_DefaultsToTextOutputWithoutQuiet()
    {
        var result = CommandLineParser.Parse(["show-databases"], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(OutputFormat.Text, result.Value!.Options.OutputFormat);
        Assert.False(result.Value.Options.Quiet);
    }

    [Fact]
    public void Parse_ReadsQuietAndMaxRows()
    {
        var result = CommandLineParser.Parse(["show-tables", "--database-name", "LabDB", "--quiet", "--max-rows", "50"], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.True(result.Value!.Options.Quiet);
        Assert.Equal(50, result.Value.Options.MaxRows);
    }

    [Fact]
    public void Parse_RejectsANonPositiveMaxRows()
    {
        var result = CommandLineParser.Parse(["show-tables", "--max-rows", "0"], "sql-config.json");

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public void Parse_ReadsTheQueryFromAFile()
    {
        var queryFile = Path.Combine(Path.GetTempPath(), $"sql-manager-query-{Guid.NewGuid():N}.sql");
        File.WriteAllText(queryFile, "SELECT 1;");

        try
        {
            var result = CommandLineParser.Parse(["run-query", "--query-file", queryFile], "sql-config.json");

            Assert.True(result.Succeeded, result.Message);
            Assert.Equal("SELECT 1;", result.Value!.Options.Query);
        }
        finally
        {
            File.Delete(queryFile);
        }
    }

    [Fact]
    public void Parse_FailsWhenTheQueryFileIsMissing()
    {
        var result = CommandLineParser.Parse(
            ["run-query", "--query-file", Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.sql")],
            "sql-config.json");

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public void Parse_ReadsTrashAndThemeOptions()
    {
        var restore = CommandLineParser.Parse(["restore-trash", "--trash-id", "abc123"], "sql-config.json");
        Assert.True(restore.Succeeded, restore.Message);
        Assert.Equal("abc123", restore.Value!.Options.TrashId);

        var theme = CommandLineParser.Parse(["set-theme", "--theme-name", "iTerm2 Tango Dark"], "sql-config.json");
        Assert.True(theme.Succeeded, theme.Message);
        Assert.Equal("iTerm2 Tango Dark", theme.Value!.Options.ThemeName);
    }

    [Fact]
    public void Parse_AcceptsAnAbsolutePathAsAnOptionValue()
    {
        var configPath = Path.Combine(Path.GetTempPath(), "nested", "sql-config.json");

        var result = CommandLineParser.Parse(["view-config", "--config-path", configPath], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(configPath, result.Value!.Options.ConfigPath);
    }

    [Fact]
    public void Parse_ReadsPurgeTrashSelectors()
    {
        var single = CommandLineParser.Parse(["purge-trash", "--trash-id", "abc123"], "sql-config.json");
        Assert.True(single.Succeeded, single.Message);
        Assert.Equal("abc123", single.Value!.Options.TrashId);
        Assert.Null(single.Value.Options.OlderThanDays);
        Assert.False(single.Value.Options.PurgeAllTrash);

        var window = CommandLineParser.Parse(["purge-trash", "--older-than-days", "30"], "sql-config.json");
        Assert.True(window.Succeeded, window.Message);
        Assert.Equal(30, window.Value!.Options.OlderThanDays);

        var all = CommandLineParser.Parse(["purge-trash", "--all"], "sql-config.json");
        Assert.True(all.Succeeded, all.Message);
        Assert.True(all.Value!.Options.PurgeAllTrash);
    }

    [Fact]
    public void Parse_HonorsExplicitFalseForDestructiveFlags()
    {
        var purge = CommandLineParser.Parse(["purge-trash", "--all=false"], "sql-config.json");
        Assert.True(purge.Succeeded, purge.Message);
        Assert.False(purge.Value!.Options.PurgeAllTrash);

        var remove = CommandLineParser.Parse(["remove-user", "--remove-server-login", "false"], "sql-config.json");
        Assert.True(remove.Succeeded, remove.Message);
        Assert.False(remove.Value!.Options.RemoveServerLogin);
    }

    [Fact]
    public void Parse_RejectsAnInvalidPurgeFlag()
    {
        var purge = CommandLineParser.Parse(["purge-trash", "--all=typo"], "sql-config.json");
        Assert.False(purge.Succeeded);
    }

    [Fact]
    public void Parse_RejectsAnOlderThanWindowOfZeroOrLess()
    {
        var result = CommandLineParser.Parse(["purge-trash", "--older-than-days", "0"], "sql-config.json");

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public void Parse_KeepsZeroAsAValidTrashRetentionWindow()
    {
        var zero = CommandLineParser.Parse(["set-trash-retention", "--retention-days", "0"], "sql-config.json");
        Assert.True(zero.Succeeded, zero.Message);
        Assert.Equal(0, zero.Value!.Options.TrashRetentionDays);

        var thirty = CommandLineParser.Parse(["set-trash-retention", "--retention-days", "30"], "sql-config.json");
        Assert.True(thirty.Succeeded, thirty.Message);
        Assert.Equal(30, thirty.Value!.Options.TrashRetentionDays);

        var negative = CommandLineParser.Parse(["set-trash-retention", "--retention-days", "-1"], "sql-config.json");
        Assert.False(negative.Succeeded);
    }

    [Fact]
    public void Parse_TreatsTheEmptyTrashCommandAsAWholeBinPurge()
    {
        // 'empty-trash' is a command word, not an option, so it never reaches optionMap.
        var result = CommandLineParser.Parse(["empty-trash"], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(CommandKind.PurgeTrash, result.Value!.Command);
        Assert.True(result.Value.Options.PurgeAllTrash);
    }

    [Fact]
    public void Parse_DoesNotTreatDeleteTrashAsAWholeBinPurge()
    {
        var result = CommandLineParser.Parse(["delete-trash"], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(CommandKind.PurgeTrash, result.Value!.Command);
        Assert.False(result.Value.Options.PurgeAllTrash);
    }

    [Fact]
    public void Parse_KeepsBothPurgeTargetsSoConflictsCanBeRejected()
    {
        var result = CommandLineParser.Parse(
            ["purge-trash", "--all", "--older-than-days", "30"], "sql-config.json");

        Assert.True(result.Succeeded, result.Message);
        Assert.True(result.Value!.Options.PurgeAllTrash);
        Assert.Equal(30, result.Value.Options.OlderThanDays);
    }
}
