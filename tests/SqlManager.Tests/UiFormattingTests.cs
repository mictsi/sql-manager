using System.Reflection;

namespace SqlManager.Tests;

public sealed class UiFormattingTests
{
    [Fact]
    public void RoleLabelsKeepUnderscoresAndDistinctEndings()
    {
        Assert.Equal("data_live", TerminalGuiRunner.FormatDatabaseLabel("data_live"));
        var stage = TerminalGuiRunner.FormatDatabaseLabel("customer_communications_reporting_stage");
        var live = TerminalGuiRunner.FormatDatabaseLabel("customer_communications_reporting_live");
        Assert.Equal(27, stage.Length);
        Assert.EndsWith("_stage", stage);
        Assert.EndsWith("_live", live);
        Assert.NotEqual(stage, live);
    }

    [Fact]
    public void OnlyExplicitRoleChangesAreSubmitted()
    {
        DatabaseRoleAssignment[] rows = [new("untouched", []), new("orchard", ["db_owner"]), new("meadow", [])];
        var create = TerminalGuiRunner.ChangedAssignments(rows, new(StringComparer.Ordinal));
        Assert.Equal("orchard", Assert.Single(create).DatabaseName);

        var edit = TerminalGuiRunner.ChangedAssignments(rows, new(StringComparer.OrdinalIgnoreCase)
        {
            ["Orchard"] = ["db_owner"],
            ["meadow"] = ["db_owner"]
        });
        Assert.Equal("meadow", Assert.Single(edit).DatabaseName);
        Assert.Empty(edit[0].Roles);
    }

    [Fact]
    public void BuildServerChoiceLabel_IncludesActiveMarkerProviderAndAdmin()
    {
        var server = new ServerConfig
        {
            ServerIdentifier = "2",
            DisplayName = "Postgres Admin",
            ServerName = "pg01.contoso.local",
            Provider = SqlProviders.PostgreSql,
            AdminUsername = "postgres"
        };

        var label = InvokePrivateStatic<string>(
            typeof(SqlManagerApplication),
            "BuildServerChoiceLabel",
            server,
            "2");

        Assert.Equal("* Postgres Admin [2] | host: pg01.contoso.local | provider: PostgreSQL | admin: postgres", label);
    }

    [Fact]
    public void BuildServerChoiceLabel_UsesNoneForMissingAdmin()
    {
        var server = new ServerConfig
        {
            ServerIdentifier = "7",
            DisplayName = "Production SQL",
            ServerName = "sql01.contoso.local",
            Provider = SqlProviders.SqlServer,
            AdminUsername = string.Empty
        };

        var label = InvokePrivateStatic<string>(
            typeof(SqlManagerApplication),
            "BuildServerChoiceLabel",
            server,
            "another-server");

        Assert.Equal("Production SQL [7] | host: sql01.contoso.local | provider: SQL Server | admin: <none>", label);
    }

    [Fact]
    public void BuildServerLine_IncludesProviderPasswordStateDatabaseAndUserCounts()
    {
        var server = new ServerConfig
        {
            ServerIdentifier = "2",
            DisplayName = "Postgres Admin",
            ServerName = "pg01.contoso.local",
            Provider = SqlProviders.PostgreSql,
            AdminUsername = "postgres",
            AdminPassword = "secret",
            Databases =
            [
                new DatabaseConfig
                {
                    DatabaseName = "appdb",
                    Users = [ new UserConfig { Username = "reader" } ]
                },
                new DatabaseConfig
                {
                    DatabaseName = "auditdb",
                    Users =
                    [
                        new UserConfig { Username = "writer" },
                        new UserConfig { Username = "owner" }
                    ]
                }
            ]
        };

        var line = InvokePrivateStatic<string>(
            typeof(TerminalGuiRunner),
            "BuildServerLine",
            server);

        Assert.Equal(
            "Postgres Admin [2] | host: pg01.contoso.local | provider: PostgreSQL | admin: postgres | password: saved | dbs: 2 | users: 3",
            line);
    }

    [Fact]
    public void BuildServerLine_ReportsEncryptedPasswordState()
    {
        var server = new ServerConfig
        {
            ServerIdentifier = "7",
            DisplayName = "Production SQL",
            ServerName = "sql01.contoso.local",
            Provider = SqlProviders.SqlServer,
            AdminUsername = "sa",
            AdminPassword = "smenc:v1:placeholder",
            Encrypted = true
        };

        var line = InvokePrivateStatic<string>(
            typeof(TerminalGuiRunner),
            "BuildServerLine",
            server);

        Assert.Equal(
            "Production SQL [7] | host: sql01.contoso.local | provider: SQL Server | admin: sa | password: encrypted | dbs: 0 | users: 0",
            line);
    }

    [Fact]
    public void BuildServerEditorLabels_ReflectPostgreSqlDefaults()
    {
        Assert.Equal("Host:", TerminalGuiRunner.BuildServerEditorServerLabel(SqlProviders.PostgreSql));
        Assert.Equal("Port (default 5432):", TerminalGuiRunner.BuildServerEditorPortLabel(SqlProviders.PostgreSql));
        Assert.Equal("Admin Database (default postgres):", TerminalGuiRunner.BuildServerEditorAdminDatabaseLabel(SqlProviders.PostgreSql));
        Assert.Equal("Admin User:", TerminalGuiRunner.BuildServerEditorAdminUserLabel(SqlProviders.PostgreSql));
        Assert.Contains("postgres admin database", TerminalGuiRunner.BuildServerEditorProviderHint(SqlProviders.PostgreSql), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildServerEditorLabels_ReflectSqlServerDefaults()
    {
        Assert.Equal("Server / Instance:", TerminalGuiRunner.BuildServerEditorServerLabel(SqlProviders.SqlServer));
        Assert.Equal("Port (default 1433):", TerminalGuiRunner.BuildServerEditorPortLabel(SqlProviders.SqlServer));
        Assert.Equal("Admin Database (default master):", TerminalGuiRunner.BuildServerEditorAdminDatabaseLabel(SqlProviders.SqlServer));
        Assert.Equal("Admin Login:", TerminalGuiRunner.BuildServerEditorAdminUserLabel(SqlProviders.SqlServer));
        Assert.Contains("master admin database", TerminalGuiRunner.BuildServerEditorProviderHint(SqlProviders.SqlServer), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildServerEditorLabels_ReflectMySqlDefaults()
    {
        Assert.Equal("Host:", TerminalGuiRunner.BuildServerEditorServerLabel(SqlProviders.MySql));
        Assert.Equal("Port (default 3306):", TerminalGuiRunner.BuildServerEditorPortLabel(SqlProviders.MySql));
        Assert.Equal("Admin Database (default mysql):", TerminalGuiRunner.BuildServerEditorAdminDatabaseLabel(SqlProviders.MySql));
        Assert.Equal("Admin User:", TerminalGuiRunner.BuildServerEditorAdminUserLabel(SqlProviders.MySql));
        Assert.Contains("public key retrieval", TerminalGuiRunner.BuildServerEditorProviderHint(SqlProviders.MySql), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildAboutSummaryText_IncludesCreditsAndBuildLabel()
    {
        var aboutText = InvokePrivateStatic<string>(
            typeof(TerminalGuiRunner),
            "BuildAboutSummaryText");

        Assert.Contains("SQL Manager", aboutText);
        Assert.Contains("Copyright @mictsi", aboutText);
        Assert.Contains("Built:", aboutText);
        Assert.Contains("Terminal.Gui", aboutText);
        Assert.Contains("Spectre.Console", aboutText);
        Assert.Contains("Microsoft.Data.SqlClient", aboutText);
        Assert.Contains("Npgsql", aboutText);
        Assert.Contains("MySqlConnector", aboutText);
    }

    [Fact]
    public void BuildConnectionStringPreview_UsesAzureSqlStyleFormat()
    {
        var server = new ServerConfig
        {
            ServerName = "azimondo.swedencentral.cloudapp.azure.com",
            Provider = SqlProviders.SqlServer,
            Port = 1433,
            SqlServerTrustMode = SqlServerTrustModes.False
        };

        var preview = InvokePrivateStatic<string>(
            typeof(TerminalGuiRunner),
            "BuildConnectionStringPreview",
            server,
            "securejournal",
            "securejournal",
            null);

        Assert.Equal(
            "Server=tcp:azimondo.swedencentral.cloudapp.azure.com,1433;Initial Catalog=securejournal;User ID=securejournal;Password=;Encrypt=False;TrustServerCertificate=False;",
            preview);
    }

    [Fact]
    public void BuildConnectionStringPreview_UsesPostgreSqlFormat()
    {
        var server = new ServerConfig
        {
            ServerName = "pg01.contoso.local",
            Provider = SqlProviders.PostgreSql,
            Port = 5432,
            PostgreSqlSslMode = PostgreSqlSslModes.Prefer,
            PostgreSqlPooling = true,
            ConnectionTimeoutSeconds = 15,
            CommandTimeoutSeconds = 30
        };

        var preview = InvokePrivateStatic<string>(
            typeof(TerminalGuiRunner),
            "BuildConnectionStringPreview",
            server,
            "appdb",
            "app_user",
            null);

        Assert.Equal(
            "Host=pg01.contoso.local;Database=appdb;Username=app_user;Password=<PASSWORD_REQUIRED>;Ssl Mode=Prefer;Port=5432;Timeout=15;Command Timeout=30;Pooling=true;",
            preview);
    }

    [Fact]
    public void BuildUserEntryDetails_RecomputesSqlServerConnectionStringWhenStoredValueIsStale()
    {
        var server = new ServerConfig
        {
            ServerName = "azimondo.swedencentral.cloudapp.azure.com",
            Provider = SqlProviders.SqlServer,
            Port = 1433,
            SqlServerTrustMode = SqlServerTrustModes.False
        };
        var row = new DatabaseUserRow("exchange-migration-toolkit-user", "exchange-migration-toolkit-user", "db_owner");
        var trackedUser = new UserConfig
        {
            Username = "exchange-migration-toolkit-user",
            Password = "Secret123!",
            ConnectionString = "Host=azimondo.swedencentral.cloudapp.azure.com;Database=exchange-migration-toolkit;Username=exchange-migration-toolkit-user;Password=********;Ssl Mode=Prefer;Port=5432;Timeout=15;Command Timeout=30;Pooling=true;"
        };

        var details = InvokePrivateStatic<string>(
            typeof(TerminalGuiRunner),
            "BuildUserEntryDetails",
            server,
            "exchange-migration-toolkit",
            row,
            trackedUser);

        Assert.Contains(
            "Connection String: Server=tcp:azimondo.swedencentral.cloudapp.azure.com,1433;Initial Catalog=exchange-migration-toolkit;User ID=exchange-migration-toolkit-user;Password=********;Encrypt=False;TrustServerCertificate=False;",
            details);
        Assert.DoesNotContain("Host=azimondo.swedencentral.cloudapp.azure.com", details);
        Assert.DoesNotContain("Port=5432", details);
    }
    [Fact]
    public void BuildConnectionStringPreview_UsesMySqlFormat()
    {
        var server = new ServerConfig
        {
            ServerName = "mysql01.contoso.local",
            Provider = SqlProviders.MySql,
            Port = 3306,
            MySqlSslMode = MySqlSslModes.VerifyFull,
            MySqlPooling = false,
            MySqlAllowPublicKeyRetrieval = true,
            ConnectionTimeoutSeconds = 20,
            CommandTimeoutSeconds = 45
        };

        var preview = InvokePrivateStatic<string>(
            typeof(TerminalGuiRunner),
            "BuildConnectionStringPreview",
            server,
            "appdb",
            "app_user",
            null);

        Assert.Equal(
            "Server=mysql01.contoso.local;Database=appdb;User ID=app_user;Password=<PASSWORD_REQUIRED>;Ssl Mode=VerifyFull;Port=3306;Connection Timeout=20;Default Command Timeout=45;Pooling=false;Allow Public Key Retrieval=true;",
            preview);
    }

    [Fact]
    public void HelpContent_CommandReference_IncludesHelpCommandAndDefaultPath()
    {
        var text = HelpContent.BuildCommandReferenceText("C:/temp/sql-config.json");

        Assert.Contains("sql-manager help", text);
        Assert.Contains("Default config path: C:/temp/sql-config.json", text);
    }

    [Fact]
    public void HelpContent_HelpOverview_IncludesFileShortcuts()
    {
        var text = HelpContent.BuildHelpOverviewText("C:/temp/sql-config.json");

        Assert.Contains("Ctrl+S", text);
        Assert.Contains("Ctrl+Q", text);
        Assert.Contains("Help: open version details", text);
    }

    [Fact]
    public void CalculateMessageDialogSize_UsesReadableMinimums()
    {
        var size = InvokePrivateStatic<System.Drawing.Size>(
            typeof(TerminalGuiRunner),
            "CalculateMessageDialogSize",
            "copy me");

        Assert.Equal(48, size.Width);
        Assert.Equal(8, size.Height);
    }

    [Fact]
    public void CalculateMessageDialogSize_ClampsLargeContent()
    {
        var longLine = new string('x', 200);
        var text = string.Join(Environment.NewLine, Enumerable.Repeat(longLine, 40));

        var size = InvokePrivateStatic<System.Drawing.Size>(
            typeof(TerminalGuiRunner),
            "CalculateMessageDialogSize",
            text);

        Assert.Equal(96, size.Width);
        Assert.Equal(24, size.Height);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void ShouldCancelMainWindowStop_OnlyCancelsUnexpectedStops(
        bool isStarting,
        bool exitApproved,
        bool cancellationRequested,
        bool expected)
    {
        var shouldCancel = InvokePrivateStatic<bool>(
            typeof(TerminalGuiRunner),
            "ShouldCancelMainWindowStop",
            isStarting,
            exitApproved,
            cancellationRequested);

        Assert.Equal(expected, shouldCancel);
    }

    private static T InvokePrivateStatic<T>(Type type, string methodName, params object?[] arguments)
    {
        var method = type.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var result = method!.Invoke(null, arguments);
        Assert.NotNull(result);
        return (T)result!;
    }
}
