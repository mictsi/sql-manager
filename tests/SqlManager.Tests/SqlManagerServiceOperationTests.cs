namespace SqlManager.Tests;

public sealed class SqlManagerServiceOperationTests
{
    [Fact]
    public async Task RemoveServerAsync_MovesConnectionToTrashWithoutTouchingTheLiveServer()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        var result = await fixture.Service.RemoveServerAsync(
            fixture.Options(CommandKind.RemoveServer, options => options.ServerIdentifier = "1"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);

        var stored = await fixture.LoadAsync();
        Assert.Empty(stored.Servers);

        var trashEntry = Assert.Single(stored.Trash);
        Assert.Equal("server", trashEntry.EntryType);
        Assert.Contains("Primary SQL", trashEntry.DisplayName);

        Assert.Empty(fixture.Gateway.NonQueries);
        Assert.Empty(fixture.Gateway.ScalarQueries);
    }

    [Fact]
    public async Task RemoveServerAsync_ClearsSelectionWhenTheSelectedConnectionIsRemoved()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        await fixture.Service.RemoveServerAsync(
            fixture.Options(CommandKind.RemoveServer, options => options.ServerIdentifier = "1"),
            TestContext.Current.CancellationToken);

        var stored = await fixture.LoadAsync();
        Assert.Equal(string.Empty, stored.SelectedServerName);
    }

    [Fact]
    public async Task RemoveServerAsync_SelectsARemainingConnectionWhenOneExists()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config => config.Servers.Add(new ServerConfig
        {
            ServerIdentifier = "2",
            DisplayName = "Secondary SQL",
            ServerName = "sql02.contoso.local",
            Provider = SqlProviders.SqlServer,
            AdminDatabase = "master",
            AdminUsername = "sa"
        }));

        await fixture.Service.RemoveServerAsync(
            fixture.Options(CommandKind.RemoveServer, options => options.ServerIdentifier = "1"),
            TestContext.Current.CancellationToken);

        var stored = await fixture.LoadAsync();
        Assert.Equal("2", stored.SelectedServerName);
    }

    [Fact]
    public async Task RemoveServerAsync_FailsForAnUnknownConnection()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        var result = await fixture.Service.RemoveServerAsync(
            fixture.Options(CommandKind.RemoveServer, options => options.ServerIdentifier = "99"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("was not found", result.Message, StringComparison.OrdinalIgnoreCase);

        var stored = await fixture.LoadAsync();
        Assert.Single(stored.Servers);
    }

    [Fact]
    public async Task RestoreTrashItemAsync_RoundTripsARemovedConnection()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        await fixture.Service.RemoveServerAsync(
            fixture.Options(CommandKind.RemoveServer, options => options.ServerIdentifier = "1"),
            TestContext.Current.CancellationToken);

        var removed = await fixture.LoadAsync();
        var trashId = Assert.Single(removed.Trash).TrashId;

        var restoreResult = await fixture.Service.RestoreTrashItemAsync(fixture.ConfigPath, trashId, null, TestContext.Current.CancellationToken);
        Assert.True(restoreResult.Succeeded, restoreResult.Message);

        var stored = await fixture.LoadAsync();
        var server = Assert.Single(stored.Servers);
        Assert.Equal("sql01.contoso.local", server.ServerName);
        Assert.Equal("LabDB", Assert.Single(server.Databases).DatabaseName);
        Assert.Empty(stored.Trash);
    }

    [Fact]
    public async Task RemoveDatabaseAsync_DropsTheDatabaseAndKeepsARecoverableSnapshot()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(1);

        var result = await fixture.Service.RemoveDatabaseAsync(
            fixture.Options(CommandKind.RemoveDatabase, options => options.DatabaseName = "LabDB"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains(fixture.Gateway.NonQueries, entry => entry.Query.Contains("DROP DATABASE", StringComparison.OrdinalIgnoreCase));

        var stored = await fixture.LoadAsync();
        Assert.Empty(Assert.Single(stored.Servers).Databases);

        var trashEntry = Assert.Single(stored.Trash);
        Assert.Equal("database", trashEntry.EntryType);
        Assert.Equal("LabDB", trashEntry.DisplayName);
    }

    [Fact]
    public async Task RemoveDatabaseAsync_FailsWhenTheDatabaseIsMissingOnTheServer()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(0);

        var result = await fixture.Service.RemoveDatabaseAsync(
            fixture.Options(CommandKind.RemoveDatabase, options => options.DatabaseName = "LabDB"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(fixture.Gateway.NonQueries, entry => entry.Query.Contains("DROP DATABASE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateUserAsync_CreatesTheLoginAndStoresTheUserWithItsRoles()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(0);

        var result = await fixture.Service.CreateUserAsync(
            fixture.Options(CommandKind.CreateUser, options =>
            {
                options.DatabaseName = "LabDB";
                options.UserName = "lab_writer";
                options.Roles = ["db_datawriter"];
                options.NewUserPassword = "Str0ng!Password";
            }),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains(fixture.Gateway.NonQueries, entry => entry.Query.Contains("CREATE LOGIN", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(fixture.Gateway.NonQueries, entry => entry.Query.Contains("db_datawriter", StringComparison.OrdinalIgnoreCase));

        var stored = await fixture.LoadAsync();
        var database = Assert.Single(Assert.Single(stored.Servers).Databases);
        var user = Assert.Single(database.Users, candidate => candidate.Username == "lab_writer");
        Assert.Equal(["db_datawriter"], user.Roles);
        Assert.Equal("Str0ng!Password", user.Password);
        Assert.Contains("lab_writer", user.ConnectionString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateUserAsync_RejectsARoleTheProviderDoesNotSupport()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config => config.Servers[0].Provider = SqlProviders.PostgreSql);

        var result = await fixture.Service.CreateUserAsync(
            fixture.Options(CommandKind.CreateUser, options =>
            {
                options.DatabaseName = "LabDB";
                options.UserName = "lab_writer";
                options.Roles = ["db_datawriter"];
            }),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Empty(fixture.Gateway.NonQueries);
    }

    [Fact]
    public async Task SetUserAccessAsync_RemovesTheUserFromADatabaseWhenNoRolesAreSelected()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(1);

        var result = await fixture.Service.SetUserAccessAsync(
            fixture.Options(CommandKind.SetUserAccess, options =>
            {
                options.UserName = "lab_reader";
                options.DatabaseRoleAssignments = [new DatabaseRoleAssignment("LabDB", [])];
            }),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);

        var stored = await fixture.LoadAsync();
        Assert.Empty(Assert.Single(Assert.Single(stored.Servers).Databases).Users);
        Assert.Contains(stored.Trash, entry => entry.EntryType == "user" && entry.DisplayName == "lab_reader");
    }

    [Fact]
    public async Task SetUserAccessAsync_SyncsRoleMembershipForTheRequestedDatabase()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(1);

        var result = await fixture.Service.SetUserAccessAsync(
            fixture.Options(CommandKind.SetUserAccess, options =>
            {
                options.UserName = "lab_reader";
                options.DatabaseRoleAssignments = [new DatabaseRoleAssignment("LabDB", ["db_owner"])];
            }),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains(fixture.Gateway.NonQueries, entry => entry.Query.Contains("db_owner", StringComparison.OrdinalIgnoreCase));

        var stored = await fixture.LoadAsync();
        var user = Assert.Single(Assert.Single(Assert.Single(stored.Servers).Databases).Users);
        Assert.Equal(["db_owner"], user.Roles);
    }

    [Fact]
    public async Task ShowTablesAsync_RunsTheProviderQueryAgainstTheRequestedDatabase()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ResultSet = new QueryResultSet(
            ["table", "rows", "size_kb"],
            [["dbo.Orders", "42", "128"]],
            -1,
            false);

        var result = await fixture.Service.ShowTablesAsync(
            fixture.Options(CommandKind.ShowTables, options => options.DatabaseName = "LabDB"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(["table", "rows", "size_kb"], result.Value!.Columns);

        var query = Assert.Single(fixture.Gateway.ResultSetQueries);
        Assert.Equal("LabDB", query.Database);
        Assert.Equal(QueryResultReader.DefaultMaxRows, query.MaxRows);
        Assert.Contains("sys.tables", query.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunQueryAsync_UsesTheAdminDatabaseAndRowCapWhenNoneAreSupplied()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        var result = await fixture.Service.RunQueryAsync(
            fixture.Options(CommandKind.RunQuery, options =>
            {
                options.Query = "SELECT 1;";
                options.MaxRows = 25;
            }),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);

        var query = Assert.Single(fixture.Gateway.ResultSetQueries);
        Assert.Equal("SELECT 1;", query.Query);
        Assert.Equal("master", query.Database);
        Assert.Equal(25, query.MaxRows);
    }

    [Fact]
    public async Task RunQueryAsync_ReportsTruncationSoCallersKnowRowsWereDropped()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ResultSet = new QueryResultSet(["id"], [["1"]], -1, true);

        var result = await fixture.Service.RunQueryAsync(
            fixture.Options(CommandKind.RunQuery, options =>
            {
                options.Query = "SELECT id FROM big_table;";
                options.MaxRows = 1;
            }),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains(result.Details, detail => detail.Contains("truncated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RunQueryAsync_FailsWhenNoStatementIsSupplied()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        var result = await fixture.Service.RunQueryAsync(
            fixture.Options(CommandKind.RunQuery),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Empty(fixture.Gateway.ResultSetQueries);
    }

    [Fact]
    public async Task RunQueryAsync_RunsAgainstTheDatabaseTheCallerNamed()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        var result = await fixture.Service.RunQueryAsync(
            fixture.Options(CommandKind.RunQuery, options =>
            {
                options.DatabaseName = "LabDB";
                options.Query = "SELECT 1;";
            }),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("LabDB", Assert.Single(fixture.Gateway.ResultSetQueries).Database);
    }

    [Theory]
    [InlineData(SqlProviders.SqlServer, "sys.master_files")]
    [InlineData(SqlProviders.PostgreSql, "pg_database_size")]
    [InlineData(SqlProviders.MySql, "information_schema.tables")]
    public void BuildDatabaseSizesQuery_UsesTheProviderCatalog(string provider, string expectedFragment)
        => Assert.Contains(expectedFragment, SqlManagerService.BuildDatabaseSizesQuery(provider), StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData(SqlProviders.SqlServer, "sys.dm_exec_sessions")]
    [InlineData(SqlProviders.PostgreSql, "pg_stat_activity")]
    [InlineData(SqlProviders.MySql, "information_schema.processlist")]
    public void BuildShowConnectionsQuery_UsesTheProviderSessionView(string provider, string expectedFragment)
        => Assert.Contains(expectedFragment, SqlManagerService.BuildShowConnectionsQuery(provider), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void BuildShowTablesQuery_QuotesTheDatabaseNameForMySql()
    {
        var query = SqlManagerService.BuildShowTablesQuery(SqlProviders.MySql, "lab'db");

        Assert.Contains("'lab''db'", query, StringComparison.Ordinal);
    }

    private sealed class ConfigFixture : IAsyncDisposable
    {
        private readonly string _directory;

        private ConfigFixture(string directory, string configPath, RecordingSqlServerGateway gateway)
        {
            _directory = directory;
            ConfigPath = configPath;
            Gateway = gateway;
            Service = TestServiceFactory.Create(gateway);
        }

        public string ConfigPath { get; }

        public RecordingSqlServerGateway Gateway { get; }

        public SqlManagerService Service { get; }

        public static async Task<ConfigFixture> CreateAsync(Action<SqlManagerConfig>? customize = null)
        {
            var directory = Path.Combine(Path.GetTempPath(), $"sql-manager-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);

            var configPath = Path.Combine(directory, "sql-config.json");
            var config = CreateConfig();
            customize?.Invoke(config);
            await new ConfigStore().SaveAsync(configPath, config, TestContext.Current.CancellationToken);

            return new ConfigFixture(directory, configPath, new RecordingSqlServerGateway());
        }

        public CommandOptions Options(CommandKind command, Action<CommandOptions>? customize = null)
        {
            var options = new CommandOptions
            {
                Command = command,
                ConfigPath = ConfigPath,
                NonInteractive = true
            };

            customize?.Invoke(options);
            return options;
        }

        public Task<SqlManagerConfig> LoadAsync()
            => new ConfigStore().LoadAsync(ConfigPath, TestContext.Current.CancellationToken);

        public ValueTask DisposeAsync()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory must not fail the test run.
            }

            return ValueTask.CompletedTask;
        }

        private static SqlManagerConfig CreateConfig()
            => new()
            {
                SelectedServerName = "1",
                Servers =
                [
                    new ServerConfig
                    {
                        ServerIdentifier = "1",
                        DisplayName = "Primary SQL",
                        ServerName = "sql01.contoso.local",
                        Provider = SqlProviders.SqlServer,
                        AdminDatabase = "master",
                        AdminUsername = "sa",
                        AdminPassword = "ServerAdminSecret123!",
                        Databases =
                        [
                            new DatabaseConfig
                            {
                                DatabaseName = "LabDB",
                                Users =
                                [
                                    new UserConfig
                                    {
                                        Username = "lab_reader",
                                        Password = "reader-password",
                                        Roles = ["db_datareader"]
                                    }
                                ]
                            }
                        ]
                    }
                ]
            };
    }
}
