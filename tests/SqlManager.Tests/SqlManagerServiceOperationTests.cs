namespace SqlManager.Tests;

public sealed class SqlManagerServiceOperationTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("missing", false)]
    [InlineData("LabDB", true)]
    public async Task UpdatePassword_RequiresStorageBeforeGeneratingForAnUntrackedLogin(string? database, bool exists)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(1);
        fixture.Gateway.ScalarResults.Enqueue(exists ? 1 : 0);
        var options = fixture.Options(CommandKind.UpdatePassword, options =>
        {
            options.UserName = "external_login";
            options.DatabaseName = database;
        });

        var result = await fixture.Service.UpdatePasswordAsync(options, TestContext.Current.CancellationToken);

        Assert.Equal(exists, result.Succeeded);
        var users = (await fixture.LoadAsync()).Servers.Single().Databases.Single().Users;
        if (exists)
        {
            var user = Assert.Single(users, u => u.Username == options.UserName);
            Assert.False(string.IsNullOrEmpty(user.Password));
            Assert.Single(fixture.Gateway.NonQueries);
            Assert.Empty(user.Roles);
        }
        else
        {
            Assert.Empty(fixture.Gateway.NonQueries);
            Assert.DoesNotContain(users, u => u.Username == options.UserName);
        }
    }

    [Fact]
    public async Task RunQueryPayload_KeepsNullsArraysAndLaterResultSetsWhenTheFirstIsTruncated()
    {
        using var first = new System.Data.DataTable();
        first.Columns.Add("matrix", typeof(int[,]));
        first.Columns.Add("optional", typeof(string));
        first.Columns.Add("literal", typeof(string));
        first.Rows.Add(new int[,] { { 1, 2 }, { 3, 4 } }, DBNull.Value, "NULL");
        first.Rows.Add(new int[0, 0], "extra", "row");
        using var second = new System.Data.DataTable();
        second.Columns.Add("id", typeof(long));
        second.Rows.Add(9007199254740993L);
        await using var reader = new System.Data.DataTableReader([first, second]);

        var results = await QueryResultReader.ReadAsync(reader, 1, TestContext.Current.CancellationToken);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(ResultPayloads.BuildQueryPayload(results));

        Assert.True(json.GetProperty("truncated").GetBoolean());
        var row = json.GetProperty("rows")[0];
        Assert.Equal("[[1,2],[3,4]]", row[0].GetRawText());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, row[1].ValueKind);
        Assert.Equal("NULL", row[2].GetString());
        var next = Assert.Single(json.GetProperty("additionalResults").EnumerateArray());
        Assert.False(next.GetProperty("truncated").GetBoolean());
        Assert.Equal("9007199254740993", next.GetProperty("rows")[0][0].GetString());
    }

    [Fact]
    public async Task FailedDatabaseListing_PreservesTheRecoveryBackup()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config => config.Servers[0].AdminPassword = "");
        var token = TestContext.Current.CancellationToken;
        var backup = fixture.ConfigPath + ConfigStore.BackupSuffix;
        await File.WriteAllTextAsync(backup, """{"servers":[]}""", token);
        var before = await File.ReadAllBytesAsync(backup, token);
        var result = await fixture.Service.ShowDatabasesAsync(fixture.Options(CommandKind.ShowDatabases), token);

        Assert.False(result.Succeeded);
        Assert.Equal(before, await File.ReadAllBytesAsync(backup, token));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void MySqlNameComparison_UsesServerModeForDatabasesAndExactCaseForUsers(int mode, bool equal)
    {
        var server = new ServerConfig { Provider = SqlProviders.MySql, MySqlLowerCaseTableNames = mode };
        Assert.Equal(equal, server.DatabaseNameComparer.Equals("ledger", "LEDGER"));
        Assert.False(server.UserNameComparer.Equals("reader", "READER"));
    }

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
        fixture.Gateway.ScalarResults.Enqueue(1); // Database exists.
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
        fixture.Gateway.ScalarResults.Enqueue(1); // Database exists.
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
        fixture.Gateway.ScalarResults.Enqueue(1); // Database exists.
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

    /// <summary>
    /// Sync used to rebuild the tracked databases from scratch, which threw away entry ids and
    /// version history on every run, even when nothing had changed.
    /// </summary>
    [Fact]
    public async Task SyncServerAsync_KeepsWhatTheConfigAlreadyKnowsAboutADatabaseItStillSees()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.DatabaseNames = ["LabDB"];
        fixture.Gateway.UserRows = [new DatabaseUserRow("lab_reader", "lab_reader", "db_datareader")];

        var before = await fixture.LoadAsync();
        var databaseIdBefore = before.Servers[0].Databases[0].EntryId;
        var userIdBefore = before.Servers[0].Databases[0].Users[0].EntryId;
        var historyBefore = before.Servers[0].Databases[0].VersionHistory.Count;

        var result = await fixture.Service.SyncServerAsync(
            fixture.Options(CommandKind.SyncServer),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);

        var stored = await fixture.LoadAsync();
        var database = Assert.Single(stored.Servers[0].Databases);
        var user = Assert.Single(database.Users);

        Assert.Equal("reader-password", user.Password);
        Assert.Equal(databaseIdBefore, database.EntryId);
        Assert.Equal(userIdBefore, user.EntryId);
        Assert.True(database.VersionHistory.Count >= historyBefore);
        Assert.Empty(stored.Trash);
    }

    /// <summary>
    /// A database the server stops reporting takes its user records — and the only written copy
    /// of their passwords — with it, so it has to be recoverable rather than simply dropped.
    /// </summary>
    [Fact]
    public async Task SyncServerAsync_MovesADatabaseTheServerNoLongerReportsToTheTrash()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.DatabaseNames = ["OtherDB"];
        fixture.Gateway.UserRows = [];

        var result = await fixture.Service.SyncServerAsync(
            fixture.Options(CommandKind.SyncServer),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains(result.Details, detail => detail.Contains("moved to the trash bin"));

        var stored = await fixture.LoadAsync();
        Assert.DoesNotContain(stored.Servers[0].Databases, database => database.DatabaseName == "LabDB");

        var trashEntry = Assert.Single(stored.Trash, entry => entry.DisplayName == "LabDB");
        Assert.Equal("database", trashEntry.EntryType);

        // Recovering it has to bring the stored password back with it.
        var restore = await fixture.Service.RestoreTrashItemAsync(
            fixture.ConfigPath, trashEntry.TrashId, null, TestContext.Current.CancellationToken);
        Assert.True(restore.Succeeded, restore.Message);

        var recovered = await fixture.LoadAsync();
        var database = Assert.Single(recovered.Servers[0].Databases, item => item.DatabaseName == "LabDB");
        Assert.Equal("reader-password", Assert.Single(database.Users).Password);
    }

    [Theory]
    [InlineData(SqlProviders.PostgreSql, true)]
    [InlineData(SqlProviders.SqlServer, false)]
    public async Task RestoreDatabase_UsesTheProvidersIdentifierComparison(string provider, bool shouldRestore)
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
        {
            var server = config.Servers[0];
            server.Provider = provider;
            config.Trash.Add(new TrashEntry
            {
                TrashId = "restore-database",
                ParentServerEntryId = server.EntryId,
                EntryType = "database",
                PayloadJson = """{"DatabaseName":"LABDB"}"""
            });
        });

        var result = await fixture.Service.RestoreTrashItemAsync(
            fixture.ConfigPath, "restore-database", null, TestContext.Current.CancellationToken);

        Assert.Equal(shouldRestore, result.Succeeded);
        var config = await fixture.LoadAsync();
        Assert.Equal(shouldRestore, config.Servers[0].Databases.Any(db => db.DatabaseName == "LABDB"));
        Assert.Contains(config.Servers[0].Databases, db => db.DatabaseName == "LabDB");
    }

    [Theory]
    [InlineData("""{"userName":"lab_reader","databaseName":"LabDB"}""", true)]
    [InlineData("""{"userName":"lab_reader","databaseName":"LabDB","removeServerLogin":false}""", true)]
    [InlineData("""{"userName":"lab_reader"}""", false)]
    [InlineData("""{"userName":"lab_reader","removalScope":"Server","removeServerLogin":false}""", false)]
    [InlineData("""{"userName":"lab_reader","removalScope":"Server","removeServerLogin":"invalid"}""", false)]
    public async Task WebRemovalDefaultsToNamedDatabasesAndRejectsConflicts(string body, bool valid)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        using var secret = new ProtectedSessionSecret();
        var endpoints = new WebUiEndpoints(fixture.Service, fixture.ConfigPath, secret);
        fixture.Gateway.ScalarResults.Enqueue(1); // LabDB exists.
        var (_, result, _) = await endpoints.DispatchAsync("/api/users/remove", "POST", body, TestContext.Current.CancellationToken);

        Assert.Equal(valid, result.Succeeded);
        if (valid)
        {
            var command = Assert.Single(fixture.Gateway.NonQueries);
            Assert.Equal("LabDB", command.Database);
            Assert.Contains("DROP USER [lab_reader]", command.Query);
        }
        else
        {
            Assert.Empty(fixture.Gateway.NonQueries);
        }
    }

    [Fact]
    public async Task SyncingAnotherConnectionPreservesTheSelection()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config => config.Servers.Add(new ServerConfig
        {
            ServerName = "another", ServerIdentifier = "2", AdminUsername = "admin", AdminPassword = "test"
        }));
        fixture.Gateway.DatabaseNames = ["NewDB"];
        var result = await fixture.Service.SyncServerAsync(
            fixture.Options(CommandKind.SyncServer, options => options.ServerIdentifier = "2"), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        var stored = await fixture.LoadAsync();
        Assert.Equal("1", stored.SelectedServerName);
        Assert.Equal("NewDB", Assert.Single(stored.Servers[1].Databases).DatabaseName);
        Assert.Null(stored.Servers[1].ConnectionTimeoutSeconds);
        Assert.Null(stored.Servers[1].CommandTimeoutSeconds);
        Assert.Equal("LabDB", Assert.Single(stored.Servers[0].Databases).DatabaseName);
    }

    [Fact]
    public async Task RestoringUnderANewNumberPreservesChildTrashAndSelection()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        var originalId = (await fixture.LoadAsync()).Servers[0].EntryId;
        Assert.True((await fixture.Service.SyncServerAsync(fixture.Options(CommandKind.SyncServer), token)).Succeeded);
        Assert.True((await fixture.Service.RemoveServerAsync(
            fixture.Options(CommandKind.RemoveServer, options => options.ServerIdentifier = "1"), token)).Succeeded);
        var removed = (await fixture.LoadAsync()).Trash;
        Assert.True((await fixture.Service.AddServerAsync(
            fixture.Options(CommandKind.AddServer, options => options.ServerName = "replacement"), token)).Succeeded);

        foreach (var type in new[] { "server", "database" })
        {
            var entry = Assert.Single(removed, item => item.EntryType == type);
            var result = await fixture.Service.RestoreTrashItemAsync(fixture.ConfigPath, entry.TrashId, null, token);
            Assert.True(result.Succeeded, result.Message);
        }

        var restored = await fixture.LoadAsync();
        Assert.Equal("1", restored.SelectedServerName);
        Assert.Empty(restored.Servers[0].Databases);
        Assert.Equal(originalId, restored.Servers[1].EntryId);
        Assert.Equal("2", restored.Servers[1].ServerIdentifier);
        Assert.Equal("LabDB", Assert.Single(restored.Servers[1].Databases).DatabaseName);
        Assert.Empty(restored.Trash);
    }

    [Theory]
    [InlineData("entry")]
    [InlineData("version")]
    [InlineData("database")]
    [InlineData("host")]
    public async Task StaleQueryTargetFailsBeforeDispatch(string change)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        using var secret = new ProtectedSessionSecret();
        var endpoints = new WebUiEndpoints(fixture.Service, fixture.ConfigPath, secret);
        var (_, _, data) = await endpoints.DispatchAsync("/api/state", "POST", "{}", token);
        var state = System.Text.Json.JsonSerializer.SerializeToElement(data);
        var revision = state.GetProperty("config").GetProperty("servers")[0].GetProperty("targetRevision").GetString();
        var request = System.Text.Json.JsonSerializer.Serialize(new
        {
            serverIdentifier = "1", targetRevision = revision, databaseName = "master", query = "SELECT 1"
        });
        var (ok, _, _) = await endpoints.DispatchAsync("/api/query", "POST", request, token);
        Assert.Equal(200, ok);
        Assert.Equal("master", Assert.Single(fixture.Gateway.ResultSetQueries).Database);

        var config = await fixture.LoadAsync();
        var server = config.Servers[0];
        switch (change)
        {
            case "entry": server.EntryId = Guid.NewGuid().ToString("N"); break;
            case "version": server.VersionHistory.Add(new EntryVersion { VersionNumber = 100 }); break;
            case "database": server.AdminDatabase = "other"; break;
            case "host": server.ServerName = "newhost"; break;
        }
        await new ConfigStore().SaveAsync(fixture.ConfigPath, config, token);
        var (status, result, _) = await endpoints.DispatchAsync("/api/query", "POST", request, token);
        Assert.Equal(409, status);
        Assert.False(result.Succeeded);
        Assert.Single(fixture.Gateway.ResultSetQueries);
    }

    [Theory]
    [InlineData("70000")]
    [InlineData("0")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    [InlineData("\"invalid\"")]
    public async Task WebPortValidationDoesNotWriteInvalidEdits(string value)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        using var secret = new ProtectedSessionSecret();
        var endpoints = new WebUiEndpoints(fixture.Service, fixture.ConfigPath, secret);
        var token = TestContext.Current.CancellationToken;
        var before = await File.ReadAllBytesAsync(fixture.ConfigPath, token);
        var body = $$"""{"serverIdentifier":"1","serverName":"other","adminUsername":"sa","port":{{value}}}""";
        foreach (var path in new[] { "/api/servers/add", "/api/servers/update" })
        {
            var (status, _, _) = await endpoints.DispatchAsync(path, "POST", body, token);
            Assert.Equal(400, status);
        }
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.ConfigPath, token));
    }

    [Fact]
    public async Task RemoveServerLogin_RemovesSqlServerDatabasePrincipalsBeforeDroppingTheLogin()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.DatabaseNames = ["LabDB"];
        var result = await fixture.Service.RemoveUserAsync(fixture.Options(CommandKind.RemoveUser, options =>
        {
            options.RemovalScope = RemovalScope.Server;
            options.UserName = "lab_reader";
        }), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Collection(fixture.Gateway.NonQueries,
            command => Assert.Contains("DROP USER [lab_reader]", command.Query),
            command => Assert.Contains("DROP LOGIN [lab_reader]", command.Query));
        var stored = await fixture.LoadAsync();
        Assert.Empty(stored.Servers[0].Databases[0].Users);
        Assert.Equal("lab_reader", Assert.Single(stored.Trash).DisplayName);
    }

    [Fact]
    public async Task SyncServerAsync_MovesAUserTheServerNoLongerReportsToTheTrash()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.DatabaseNames = ["LabDB"];
        fixture.Gateway.UserRows = [];

        await fixture.Service.SyncServerAsync(
            fixture.Options(CommandKind.SyncServer),
            TestContext.Current.CancellationToken);

        var stored = await fixture.LoadAsync();
        var database = Assert.Single(stored.Servers[0].Databases);

        Assert.Equal("LabDB", database.DatabaseName);
        Assert.Empty(database.Users);

        var trashEntry = Assert.Single(stored.Trash);
        Assert.Equal("user", trashEntry.EntryType);
        Assert.Equal("lab_reader", trashEntry.DisplayName);
    }

    [Fact]
    public async Task SyncServerAsync_TracksWhatItFindsForTheFirstTime()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.DatabaseNames = ["LabDB", "NewDB"];
        fixture.Gateway.UserRows = [new DatabaseUserRow("lab_reader", "lab_reader", "db_datareader")];

        var result = await fixture.Service.SyncServerAsync(
            fixture.Options(CommandKind.SyncServer),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains(result.Details, detail => detail.Contains("Newly tracked"));

        var stored = await fixture.LoadAsync();
        Assert.Equal(2, stored.Servers[0].Databases.Count);

        var discovered = Assert.Single(stored.Servers[0].Databases, database => database.DatabaseName == "NewDB");
        Assert.Contains(discovered.VersionHistory, version => version.Summary == "Discovered on the server.");

        // The database that was already tracked keeps the password it was holding.
        var existing = Assert.Single(stored.Servers[0].Databases, database => database.DatabaseName == "LabDB");
        Assert.Equal("reader-password", Assert.Single(existing.Users).Password);
        Assert.Empty(stored.Trash);
    }

    [Fact]
    public async Task PurgeTrashAsync_DeletesOneEntryAndLeavesTheRestRecoverable()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
        {
            config.Trash.Add(Trashed("keep-me", DateTimeOffset.UtcNow));
            config.Trash.Add(Trashed("delete-me", DateTimeOffset.UtcNow));
        });

        var target = fixture.LoadedTrashId("delete-me");

        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, target, null, false, null, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(1, result.Value);

        var stored = await fixture.LoadAsync();
        Assert.Equal("keep-me", Assert.Single(stored.Trash).DisplayName);
    }

    [Fact]
    public async Task PurgeTrashAsync_FailsForAnUnknownTrashId()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
            config.Trash.Add(Trashed("keep-me", DateTimeOffset.UtcNow)));

        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, "not-a-real-id", null, false, null, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("was not found", result.Message, StringComparison.OrdinalIgnoreCase);

        var stored = await fixture.LoadAsync();
        Assert.Single(stored.Trash);
    }

    [Fact]
    public async Task PurgeTrashAsync_EmptiesTheBinOnlyWhenAskedForExplicitly()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
        {
            config.Trash.Add(Trashed("old", DateTimeOffset.UtcNow.AddDays(-90)));
            config.Trash.Add(Trashed("new", DateTimeOffset.UtcNow));
        });

        // Naming no target at all must be refused rather than treated as "everything".
        var unspecified = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, null, null, false, null, TestContext.Current.CancellationToken);
        Assert.False(unspecified.Succeeded);
        Assert.Equal(2, (await fixture.LoadAsync()).Trash.Count);

        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, null, null, true, null, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(2, result.Value);

        var stored = await fixture.LoadAsync();
        Assert.Empty(stored.Trash);
    }

    [Fact]
    public async Task PurgeTrashAsync_KeepsEntriesInsideTheRetentionWindow()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
        {
            config.Trash.Add(Trashed("old", DateTimeOffset.UtcNow.AddDays(-40)));
            config.Trash.Add(Trashed("recent", DateTimeOffset.UtcNow.AddDays(-2)));
        });

        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, null, 30, false, null, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(1, result.Value);

        var stored = await fixture.LoadAsync();
        Assert.Equal("recent", Assert.Single(stored.Trash).DisplayName);
    }

    [Fact]
    public async Task PurgeTrashAsync_KeepsAnEntryWhoseTimestampCannotBeRead()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
        {
            var undated = Trashed("undated", DateTimeOffset.UtcNow.AddDays(-90));
            undated.DeletedAtUtc = "not a timestamp";
            config.Trash.Add(undated);
        });

        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, null, 1, false, null, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(0, result.Value);

        var stored = await fixture.LoadAsync();
        Assert.Equal("undated", Assert.Single(stored.Trash).DisplayName);
    }

    [Fact]
    public async Task PurgeTrashAsync_AcceptsALargeWindowWithoutOverflow()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
            config.Trash.Add(Trashed("keep-me", DateTimeOffset.UtcNow.AddDays(-90))));
        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, null, int.MaxValue, false, null, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(0, result.Value);
        Assert.Single((await fixture.LoadAsync()).Trash);
    }

    [Fact]
    public async Task PurgeTrashAsync_RejectsANegativeRetentionWindow()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
            config.Trash.Add(Trashed("keep-me", DateTimeOffset.UtcNow.AddDays(-90))));

        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, null, -1, false, null, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);

        var stored = await fixture.LoadAsync();
        Assert.Single(stored.Trash);
    }

    [Fact]
    public async Task UpdateTrashRetentionAsync_RemembersTheWindowWithoutDeletingAnything()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
            config.Trash.Add(Trashed("old", DateTimeOffset.UtcNow.AddDays(-90))));

        var result = await fixture.Service.UpdateTrashRetentionAsync(
            fixture.ConfigPath, 30, null, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);

        var stored = await fixture.LoadAsync();
        Assert.Equal(30, stored.TrashRetentionDays);
        Assert.Single(stored.Trash);
    }

    [Fact]
    public async Task UpdateTrashRetentionAsync_RejectsANegativeWindow()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        var result = await fixture.Service.UpdateTrashRetentionAsync(
            fixture.ConfigPath, -1, null, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);

        var stored = await fixture.LoadAsync();
        Assert.Equal(0, stored.TrashRetentionDays);
    }

    [Fact]
    public async Task PurgeTrashAsync_ValidatesTheWindowEvenWhenTheBinIsEmpty()
    {
        await using var fixture = await ConfigFixture.CreateAsync();

        // The bin being empty must not mask a bad request; the same call has to fail either way.
        foreach (var window in new[] { -1, 0 })
        {
            var result = await fixture.Service.PurgeTrashAsync(
                fixture.ConfigPath, null, window, false, null, TestContext.Current.CancellationToken);

            Assert.False(result.Succeeded);
        }
    }

    [Fact]
    public async Task PurgeTrashAsync_RefusesConflictingTargets()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config =>
        {
            config.Trash.Add(Trashed("old", DateTimeOffset.UtcNow.AddDays(-90)));
            config.Trash.Add(Trashed("recent", DateTimeOffset.UtcNow));
        });

        var result = await fixture.Service.PurgeTrashAsync(
            fixture.ConfigPath, null, 30, true, null, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(2, (await fixture.LoadAsync()).Trash.Count);
    }

    [Fact]
    public async Task ConcurrentAddsRetainEveryConnection()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        var operations = Enumerable.Range(1, 8).Select(index => fixture.Service.AddServerAsync(
            fixture.Options(CommandKind.AddServer, options => options.ServerName = $"host-{index}"), token));
        var results = await Task.WhenAll(operations);
        Assert.All(results, result => Assert.True(result.Succeeded, result.Message));
        var config = await fixture.LoadAsync();
        Assert.Equal(9, config.Servers.Count);
        Assert.Equal(9, config.Servers.Select(server => server.ServerIdentifier).Distinct().Count());
    }

    [Fact]
    public async Task SelectingAnIdentifierWinsOverAnEarlierNumericHostname()
    {
        await using var fixture = await ConfigFixture.CreateAsync(config => config.Servers[0].ServerName = "2");
        var added = await fixture.Service.AddServerAsync(
            fixture.Options(CommandKind.AddServer, options => options.ServerName = "wanted"),
            TestContext.Current.CancellationToken);
        Assert.True(added.Succeeded, added.Message);
        var result = await fixture.Service.SelectServerAsync(
            fixture.Options(CommandKind.SelectServer, options => options.ServerIdentifier = "2"),
            TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("2", (await fixture.LoadAsync()).SelectedServerName);
    }

    [Fact]
    public async Task RestoreRefusesAReplacementParentWithTheSameSelectionKey()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        fixture.Gateway.ScalarResults.Enqueue(1);
        var removed = await fixture.Service.RemoveDatabaseAsync(
            fixture.Options(CommandKind.RemoveDatabase, options => options.DatabaseName = "LabDB"), token);
        Assert.True(removed.Succeeded, removed.Message);
        var trash = Assert.Single((await fixture.LoadAsync()).Trash);
        Assert.NotEmpty(trash.ParentServerEntryId);
        await fixture.Service.RemoveServerAsync(fixture.Options(CommandKind.RemoveServer, options => options.ServerIdentifier = "1"), token);
        await fixture.Service.AddServerAsync(fixture.Options(CommandKind.AddServer, options => options.ServerName = "replacement"), token);
        var result = await fixture.Service.RestoreTrashItemAsync(fixture.ConfigPath, trash.TrashId, null, token);
        Assert.False(result.Succeeded);
        var stored = await fixture.LoadAsync();
        Assert.Empty(Assert.Single(stored.Servers).Databases);
        Assert.Contains(stored.Trash, entry => entry.TrashId == trash.TrashId);
    }

    [Fact]
    public async Task WebSyncUsesTheHeaderPasswordWithoutSavingIt()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        using var secret = new ProtectedSessionSecret();
        var endpoints = new WebUiEndpoints(fixture.Service, fixture.ConfigPath, secret);
        var (_, result, _) = await endpoints.DispatchAsync("/api/servers/sync", "POST",
            """{"serverIdentifier":"1","adminPassword":"override-for-this-call"}""", TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("override-for-this-call", fixture.Gateway.LastListingPassword);
        Assert.Equal("ServerAdminSecret123!", Assert.Single((await fixture.LoadAsync()).Servers).AdminPassword);
        Assert.DoesNotContain("override-for-this-call", await File.ReadAllTextAsync(fixture.ConfigPath + ".bak", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RotatingAnExistingLoginRefreshesPasswordsInOtherDatabases(bool createUser)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        fixture.Gateway.ScalarResults.Enqueue(1); // Database exists.
        fixture.Gateway.ScalarResults.Enqueue(1);
        var options = fixture.Options(createUser ? CommandKind.CreateUser : CommandKind.SetUserAccess, o =>
        {
            o.UserName = "lab_reader";
            o.DatabaseName = "OtherDB";
            o.Roles = ["db_owner"];
            o.DatabaseRoleAssignments = [new DatabaseRoleAssignment("OtherDB", ["db_owner"])];
            o.NewUserPassword = "new-password";
        });
        var result = createUser
            ? await fixture.Service.CreateUserAsync(options, token)
            : await fixture.Service.SetUserAccessAsync(options, token);
        Assert.True(result.Succeeded, result.Message);
        var databases = Assert.Single((await fixture.LoadAsync()).Servers).Databases;
        Assert.Equal(2, databases.Count);
        Assert.All(databases, database => Assert.Equal("new-password", Assert.Single(database.Users).Password));
    }

    [Fact]
    public async Task EditingAnInactiveConnectionPreservesSelectionAndRejectsAReusedIdentifier()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        var added = await fixture.Service.AddServerAsync(fixture.Options(CommandKind.AddServer, o =>
        {
            o.ServerName = "second";
            o.AdminUsername = "sa";
        }), token);
        Assert.True(added.Succeeded, added.Message);

        Task<OperationResult> EditAsync(string revision)
            => fixture.Service.UpdateServerAsync(fixture.ConfigPath, "2", "Second", "updated", SqlProviders.SqlServer,
                null, "master", "sa", null, null, null, null, null, null, null, null, null, null, token,
                expectedTargetRevision: revision);

        var edit = await EditAsync(ServerConnections.GetTargetRevision((await fixture.LoadAsync()).Servers[1]));
        Assert.True(edit.Succeeded, edit.Message);
        var config = await fixture.LoadAsync();
        Assert.Equal("1", config.SelectedServerName);
        var revision = ServerConnections.GetTargetRevision(config.Servers[1]);
        config.Servers[1].EntryId = Guid.NewGuid().ToString("N");
        config.Servers[1].ServerName = "replacement";
        await new ConfigStore().SaveAsync(fixture.ConfigPath, config, token);

        var stale = await EditAsync(revision);
        Assert.False(stale.Succeeded);
        Assert.Equal(ServerConnections.TargetChangedMessage, stale.Message);
        var saved = await fixture.LoadAsync();
        Assert.Equal("1", saved.SelectedServerName);
        Assert.Equal("replacement", saved.Servers[1].ServerName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreatingAccessKeepsExistingRolesInTheSameDatabase(bool singleDatabase)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(1);
        fixture.Gateway.ScalarResults.Enqueue(1);
        var options = fixture.Options(CommandKind.CreateUser, o =>
        {
            o.UserName = "lab_reader";
            o.DatabaseName = "LabDB";
            o.Roles = ["db_datawriter"];
            o.DatabaseRoleAssignments = [new("LabDB", o.Roles)];
        });
        var token = TestContext.Current.CancellationToken;
        var result = singleDatabase
            ? await fixture.Service.CreateUserAsync(options, token)
            : await fixture.Service.SetUserAccessAsync(options, token);

        Assert.True(result.Succeeded, result.Message);
        var query = Assert.Single(fixture.Gateway.NonQueries).Query;
        Assert.DoesNotContain("DROP MEMBER", query);
        Assert.Contains("ALTER ROLE [db_datawriter] ADD MEMBER", query);
        Assert.Equal(["db_datareader", "db_datawriter"], (await fixture.LoadAsync()).Servers[0].Databases[0].Users[0].Roles);
    }

    [Theory]
    [InlineData("create-user")]
    [InlineData("set-user-access")]
    [InlineData("remove-user")]
    [InlineData("add-role")]
    public async Task MissingDatabaseStopsAllChangesBeforeTheFirstWrite(string command)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        var before = await File.ReadAllBytesAsync(fixture.ConfigPath, token);
        if (command is "set-user-access" or "remove-user") fixture.Gateway.ScalarResults.Enqueue(1);
        fixture.Gateway.ScalarResults.Enqueue(0);
        var options = CommandLineParser.Parse([command], fixture.ConfigPath).Value!.Options;
        options.UserName = "lab_reader";
        options.NewUserPassword = "unused-password";
        options.DatabaseName = "missing";
        options.Roles = ["db_owner"];
        options.DatabaseNames = ["LabDB", "missing"];
        options.DatabaseRoleAssignments = [new("LabDB", ["db_owner"]), new("missing", ["db_owner"])];
        var result = command switch
        {
            "create-user" => await fixture.Service.CreateUserAsync(options, token),
            "set-user-access" => await fixture.Service.SetUserAccessAsync(options, token),
            "add-role" => await fixture.Service.AddRoleAsync(options, token),
            _ => await fixture.Service.RemoveUserAsync(options, token)
        };

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("missing", result.Message);
        Assert.Empty(fixture.Gateway.NonQueries);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.ConfigPath, token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsDuplicateAssignmentsUsingTheDatabaseComparer(bool reverse)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        DatabaseRoleAssignment[] changes = [new("LabDB", ["db_owner"]), new("labdb", [])];
        var options = fixture.Options(CommandKind.SetUserAccess, o =>
        {
            o.UserName = "lab_reader";
            o.DatabaseRoleAssignments = reverse ? changes.Reverse().ToList() : changes;
        });
        var result = await fixture.Service.SetUserAccessAsync(options, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("one assignment", result.Message);
        Assert.Empty(fixture.Gateway.ScalarQueries);
        Assert.Empty(fixture.Gateway.NonQueries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureAfterValidationRecordsCompletedTargetsAndReportsTheRest(bool remove)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        for (var index = 0; index < 4; index++) fixture.Gateway.ScalarResults.Enqueue(1);
        fixture.Gateway.FailNonQueryNumber = 2;
        var options = fixture.Options(remove ? CommandKind.RemoveUser : CommandKind.SetUserAccess, o =>
        {
            o.UserName = "lab_reader";
            o.DatabaseNames = ["LabDB", "second", "third"];
            o.DatabaseRoleAssignments = o.DatabaseNames.Select(db => new DatabaseRoleAssignment(db, ["db_owner"])).ToList();
        });
        var result = remove
            ? await fixture.Service.RemoveUserAsync(options, token)
            : await fixture.Service.SetUserAccessAsync(options, token);

        Assert.False(result.Succeeded);
        Assert.Equal(2, fixture.Gateway.NonQueries.Count);
        Assert.Contains(result.Details, d => d.StartsWith("Completed") && d.Contains("LabDB"));
        Assert.Contains(result.Details, d => d.StartsWith("Failed") && d.Contains("second"));
        Assert.Contains(result.Details, d => d.StartsWith("Not attempted") && d.Contains("third"));
        var config = await fixture.LoadAsync();
        var database = Assert.Single(config.Servers[0].Databases);
        if (remove)
        {
            Assert.Empty(database.Users);
            Assert.Equal("lab_reader", Assert.Single(config.Trash).DisplayName);
        }
        else
        {
            Assert.Equal(["db_owner"], Assert.Single(database.Users).Roles);
        }
    }

    [Fact]
    public async Task LoginCredentialsRemainRecoverableIfTheFirstGrantFails()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(1);
        fixture.Gateway.ScalarResults.Enqueue(0);
        fixture.Gateway.FailNonQueryNumber = 2;
        var result = await fixture.Service.CreateUserAsync(fixture.Options(CommandKind.CreateUser, o =>
        {
            o.UserName = "new_user";
            o.DatabaseName = "LabDB";
            o.Roles = ["db_owner"];
        }), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Details, d => d.Contains("Completed: login creation"));
        var user = Assert.Single((await fixture.LoadAsync()).Servers[0].Databases[0].Users, u => u.Username == "new_user");
        Assert.Empty(user.Roles);
        Assert.NotEmpty(user.Password);
        Assert.DoesNotContain(user.Password, string.Join(" ", result.Details));
    }

    [Theory]
    [InlineData("\"orchard,meadow\"")]
    [InlineData("[\"orchard,meadow\"]")]
    public async Task WebUserRemovalKeepsOneLiteralIdentifierAndReportsFinalState(string names)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.ScalarResults.Enqueue(1);
        using var secret = new ProtectedSessionSecret();
        var endpoints = new WebUiEndpoints(fixture.Service, fixture.ConfigPath, secret);
        var (_, result, _) = await endpoints.DispatchAsync("/api/users/remove", "POST",
            $$"""{"userName":"absent","databaseNames":{{names}}}""", TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("orchard,meadow", Assert.Single(fixture.Gateway.NonQueries).Database);
        Assert.Contains("is absent", result.Message);
        Assert.Empty((await fixture.LoadAsync()).Trash);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public async Task WebRejectsInvalidLimitsBeforeQuerying(string limit)
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        using var secret = new ProtectedSessionSecret();
        var endpoints = new WebUiEndpoints(fixture.Service, fixture.ConfigPath, secret);
        var revision = ServerConnections.GetTargetRevision((await fixture.LoadAsync()).Servers[0]);
        var encoded = System.Text.Json.JsonSerializer.Serialize(revision);
        var body = $$"""{"serverIdentifier":"1","targetRevision":{{encoded}},"databaseName":"LabDB","query":"SELECT 1","maxRows":{{limit}}}""";
        foreach (var path in new[] { "/api/databases/tables", "/api/query" })
        {
            var (status, error, _) = await endpoints.DispatchAsync(path, "POST", body, TestContext.Current.CancellationToken);
            Assert.Equal(400, status);
            Assert.Contains("max", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Empty(fixture.Gateway.ResultSetQueries);
    }

    [Fact]
    public async Task WebSyncSuppliesCountsWithoutStoringCredentialsInActivity()
    {
        await using var fixture = await ConfigFixture.CreateAsync();
        fixture.Gateway.DatabaseNames = ["OtherDB"];
        using var secret = new ProtectedSessionSecret();
        var endpoints = new WebUiEndpoints(fixture.Service, fixture.ConfigPath, secret);
        var (_, result, data) = await endpoints.DispatchAsync("/api/servers/sync", "POST",
            """{"serverIdentifier":"1"}""", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(new SqlManagerService.SyncSummary(1, 0, 1, 0), data);
        Assert.DoesNotContain("reader-password", WebUiJson.SerializeResult(result, data));
    }

    private static TrashEntry Trashed(string displayName, DateTimeOffset deletedAt)
        => new()
        {
            EntryType = "database",
            EntryId = displayName,
            DisplayName = displayName,
            ParentServerName = "1",
            DeletedAtUtc = deletedAt.ToString("O"),
            PayloadJson = "{}"
        };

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

        public string LoadedTrashId(string displayName)
            => LoadAsync().GetAwaiter().GetResult().Trash.Single(entry => entry.DisplayName == displayName).TrashId;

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
