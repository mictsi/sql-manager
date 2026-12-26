using System.Text.Json;

namespace SqlManager.Tests;

public sealed class WebUiCommandLineTests
{
    [Theory]
    [InlineData("-ui")]
    [InlineData("--ui")]
    [InlineData("ui")]
    [InlineData("webui")]
    [InlineData("web")]
    public void Parse_RecognizesEveryWebUiForm(string token)
    {
        var result = CommandLineParser.Parse([token], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(CommandKind.WebUi, result.Value!.Command);
    }

    [Theory]
    [InlineData("-term")]
    [InlineData("--term")]
    [InlineData("term")]
    [InlineData("terminal")]
    [InlineData("tui")]
    public void Parse_RecognizesEveryTerminalForm(string token)
    {
        var result = CommandLineParser.Parse([token], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(CommandKind.Tui, result.Value!.Command);
    }

    /// <summary>
    /// A bare invocation defers the choice to the launcher prompt rather than assuming a front end.
    /// </summary>
    [Fact]
    public void Parse_LeavesAnEmptyCommandLineForTheLauncher()
    {
        var result = CommandLineParser.Parse([], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(CommandKind.Launcher, result.Value!.Command);
        Assert.Equal(CommandKind.Launcher, result.Value.Options.Command);
        Assert.Equal("sql-config.json", result.Value.Options.ConfigPath);
    }

    [Fact]
    public void Parse_PrefersTheWebUiWhenBothFrontEndFlagsAreGiven()
    {
        var result = CommandLineParser.Parse(["-ui", "-term"], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(CommandKind.WebUi, result.Value!.Command);
    }

    [Fact]
    public void Parse_LetsAnExplicitCommandWinOverTheTerminalFlag()
    {
        var result = CommandLineParser.Parse(["show-databases", "--term"], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(CommandKind.ShowDatabases, result.Value!.Command);
    }

    [Fact]
    public void Parse_DefaultsToOpeningABrowserOnAPortTheServerPicks()
    {
        var result = CommandLineParser.Parse(["-ui"], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Null(result.Value!.Options.UiPort);
        Assert.True(result.Value.Options.OpenBrowser);
    }

    [Fact]
    public void Parse_ReadsUiPortAndNoBrowser()
    {
        var result = CommandLineParser.Parse(["-ui", "--ui-port", "9100", "--no-browser"], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(9100, result.Value!.Options.UiPort);
        Assert.False(result.Value.Options.OpenBrowser);
    }

    /// <summary>
    /// --port already means the database port, so the two must never bleed into each other.
    /// </summary>
    [Fact]
    public void Parse_KeepsTheUiPortSeparateFromTheDatabasePort()
    {
        var result = CommandLineParser.Parse(["-ui", "--ui-port", "9100", "--port", "5432"], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(9100, result.Value!.Options.UiPort);
        Assert.Equal(5432, result.Value.Options.Port);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("65536")]
    public void Parse_RejectsAnInvalidUiPort(string port)
    {
        var result = CommandLineParser.Parse(["-ui", "--ui-port", port], "sql-config.json");

        Assert.False(result.Succeeded);
    }

    [Fact]
    public void Parse_LetsAnExplicitCommandWinOverTheUiFlag()
    {
        var result = CommandLineParser.Parse(["show-databases", "--ui"], "sql-config.json");

        Assert.True(result.Succeeded);
        Assert.Equal(CommandKind.ShowDatabases, result.Value!.Command);
    }
}

public sealed class WebUiJsonTests
{
    private static JsonElement Body(string json) => WebUiJson.ParseBody(json);

    [Fact]
    public void ParseBody_RejectsMalformedJson()
        => Assert.Throws<UserInputException>(() => WebUiJson.ParseBody("{not json"));

    [Fact]
    public void ParseBody_TreatsAnEmptyBodyAsNoValues()
    {
        var body = WebUiJson.ParseBody("   ");

        Assert.Null(WebUiJson.GetString(body, "serverName"));
        Assert.Null(WebUiJson.GetInt(body, "port"));
        Assert.Empty(WebUiJson.GetStringList(body, "roles"));
    }

    [Fact]
    public void GetString_TreatsBlankAndNullAsAbsent()
    {
        var body = Body("""{"a":"  ","b":null,"c":"kept"}""");

        Assert.Null(WebUiJson.GetString(body, "a"));
        Assert.Null(WebUiJson.GetString(body, "b"));
        Assert.Equal("kept", WebUiJson.GetString(body, "c"));
    }

    [Fact]
    public void GetInt_AcceptsNumbersAndNumericStrings()
    {
        var body = Body("""{"a":5432,"b":"5433","c":"nope"}""");

        Assert.Equal(5432, WebUiJson.GetInt(body, "a"));
        Assert.Equal(5433, WebUiJson.GetInt(body, "b"));
        Assert.Null(WebUiJson.GetInt(body, "c"));
    }

    [Fact]
    public void GetBool_AcceptsBooleansAndBooleanStrings()
    {
        var body = Body("""{"a":true,"b":"false","c":"maybe"}""");

        Assert.True(WebUiJson.GetBool(body, "a"));
        Assert.False(WebUiJson.GetBool(body, "b"));
        Assert.Null(WebUiJson.GetBool(body, "c"));
    }

    [Fact]
    public void GetStringList_AcceptsArraysAndCommaSeparatedText()
    {
        var body = Body("""{"a":["db_owner"," db_datareader "],"b":"db_owner, db_datawriter","c":[]}""");

        Assert.Equal(["db_owner", "db_datareader"], WebUiJson.GetStringList(body, "a"));
        Assert.Equal(["db_owner", "db_datawriter"], WebUiJson.GetStringList(body, "b"));
        Assert.Empty(WebUiJson.GetStringList(body, "c"));
    }

    [Fact]
    public void GetRoleAssignments_ReadsTheRoleMatrix()
    {
        var body = Body("""{"access":[{"databaseName":"LabDB","roles":["db_owner","DB_OWNER"]},{"databaseName":"ScratchDB","roles":[]}]}""");

        var assignments = WebUiJson.GetRoleAssignments(body, "access");

        Assert.Equal(2, assignments.Count);
        Assert.Equal("LabDB", assignments[0].DatabaseName);
        Assert.Equal(["db_owner"], assignments[0].Roles);

        // An empty role list is the revoke signal, so it must survive rather than be dropped.
        Assert.Equal("ScratchDB", assignments[1].DatabaseName);
        Assert.Empty(assignments[1].Roles);
    }

    [Fact]
    public void GetRoleAssignments_PreservesCommaSeparatedRoleNames()
    {
        var body = Body("""{"access":[{"databaseName":"LabDB","roles":"reader, writer"}]}""");
        Assert.Equal(["reader", "writer"], Assert.Single(WebUiJson.GetRoleAssignments(body, "access")).Roles);
    }

    [Theory]
    [InlineData("""{"databaseName":"LabDB"}""")]
    [InlineData("""{"databaseName":"LabDB","roles":null}""")]
    [InlineData("""{"databaseName":"LabDB","roles":false}""")]
    [InlineData("""{"databaseName":"LabDB","roles":[42]}""")]
    [InlineData("""{"databaseName":"LabDB","roles":[" "]}""")]
    [InlineData("""{"databaseName":"LabDB","roles":","}""")]
    [InlineData("null")]
    public void GetRoleAssignments_RejectsMalformedAssignments(string assignment)
    {
        var body = Body($$"""{"access":[{"databaseName":"Valid","roles":["reader"]},{{assignment}}]}""");
        Assert.Throws<UserInputException>(() => WebUiJson.GetRoleAssignments(body, "access"));
    }

    [Fact]
    public void GetRoleAssignments_RequiresADatabaseName()
    {
        var body = Body("""{"access":[{"roles":["db_owner"]}]}""");

        Assert.Throws<UserInputException>(() => WebUiJson.GetRoleAssignments(body, "access"));
    }

    [Fact]
    public void SerializeResult_MatchesTheCliResultEnvelope()
    {
        var json = WebUiJson.SerializeResult(OperationResult.Failure("Nope.", 2, "detail one"), null);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal(2, root.GetProperty("exitCode").GetInt32());
        Assert.Equal("Nope.", root.GetProperty("message").GetString());
        Assert.Equal("detail one", root.GetProperty("details")[0].GetString());
    }
}

public sealed class WebUiEndpointRoutingTests
{
    private static WebUiEndpoints CreateEndpoints(ProtectedSessionSecret secret, string? configPath = null)
        => new(
            new SqlManagerService(
                new ConfigStore(),
                new ConfigPasswordProtector(),
                new PasswordGenerator(),
                new SqlServerGateway(),
                new PostgreSqlGateway(),
                new MySqlGateway()),
            configPath ?? "sql-config.json",
            secret);

    [Fact]
    public async Task DispatchAsync_ReturnsNotFoundForAnUnknownRoute()
    {
        using var secret = new ProtectedSessionSecret();
        var endpoints = CreateEndpoints(secret);

        var (status, result, _) = await endpoints.DispatchAsync(
            "/api/nope", "POST", "{}", TestContext.Current.CancellationToken);

        Assert.Equal(404, status);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task DispatchAsync_TurnsMalformedJsonIntoABadRequest()
    {
        using var secret = new ProtectedSessionSecret();
        var endpoints = CreateEndpoints(secret);

        var (status, result, _) = await endpoints.DispatchAsync(
            "/api/theme", "POST", "{oops", TestContext.Current.CancellationToken);

        Assert.Equal(400, status);
        Assert.Contains("valid JSON", result.Message);
    }

    [Fact]
    public async Task DispatchAsync_ReportsMissingRequiredFields()
    {
        using var secret = new ProtectedSessionSecret();
        var endpoints = CreateEndpoints(secret);

        var (status, result, _) = await endpoints.DispatchAsync(
            "/api/trash/restore", "POST", "{}", TestContext.Current.CancellationToken);

        Assert.Equal(400, status);
        Assert.Contains("trash id", result.Message);
    }

    [Theory]
    [InlineData("{\"olderThanDays\":1.5}")]          // a fraction is not a whole number of days
    [InlineData("{\"olderThanDays\":3000000000}")]   // and neither is a value past Int32
    [InlineData("{\"olderThanDays\":\"soon\"}")]
    public async Task DispatchAsync_RefusesAnUnparsablePurgeWindowInsteadOfEmptyingTheBin(string body)
    {
        await WithTrashEndpointsAsync(async (endpoints, configPath, cancellationToken) =>
        {
            var (status, result, _) = await endpoints.DispatchAsync(
                "/api/trash/purge", "POST", body, cancellationToken);

            Assert.Equal(400, status);
            Assert.False(result.Succeeded);

            var stored = await new ConfigStore().LoadAsync(configPath, cancellationToken);
            Assert.Equal(2, stored.Trash.Count);
        });
    }

    [Theory]
    [InlineData("{}")]                        // no target named at all
    [InlineData("{\"trashId\":\"   \"}")]        // a blank id is not a target either
    [InlineData("{\"olderThanDays\":0}")]          // zero means "keep everything", never "delete everything"
    [InlineData("{\"purgeAll\":false}")]
    public async Task DispatchAsync_RefusesAPurgeThatNamesNoTarget(string body)
    {
        await WithTrashEndpointsAsync(async (endpoints, configPath, cancellationToken) =>
        {
            var (status, result, _) = await endpoints.DispatchAsync(
                "/api/trash/purge", "POST", body, cancellationToken);

            Assert.Equal(400, status);
            Assert.False(result.Succeeded);

            var stored = await new ConfigStore().LoadAsync(configPath, cancellationToken);
            Assert.Equal(2, stored.Trash.Count);
        });
    }

    [Fact]
    public async Task DispatchAsync_EmptiesTheBinOnlyWhenPurgeAllIsAskedFor()
    {
        await WithTrashEndpointsAsync(async (endpoints, configPath, cancellationToken) =>
        {
            var (status, result, _) = await endpoints.DispatchAsync(
                "/api/trash/purge", "POST", "{\"purgeAll\":true}", cancellationToken);

            Assert.Equal(200, status);
            Assert.True(result.Succeeded, result.Message);

            var stored = await new ConfigStore().LoadAsync(configPath, cancellationToken);
            Assert.Empty(stored.Trash);
        });
    }

    [Fact]
    public async Task DispatchAsync_RefusesConflictingPurgeTargets()
    {
        await WithTrashEndpointsAsync(async (endpoints, configPath, cancellationToken) =>
        {
            var (status, _, _) = await endpoints.DispatchAsync(
                "/api/trash/purge", "POST", "{\"purgeAll\":true,\"olderThanDays\":30}", cancellationToken);

            Assert.Equal(400, status);
            Assert.Equal(2, (await new ConfigStore().LoadAsync(configPath, cancellationToken)).Trash.Count);
        });
    }

    private static async Task WithTrashEndpointsAsync(
        Func<WebUiEndpoints, string, CancellationToken, Task> body)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var configPath = Path.Combine(Path.GetTempPath(), $"sql-manager-trash-{Guid.NewGuid():N}.json");
        await new ConfigStore().SaveAsync(
            configPath,
            new SqlManagerConfig
            {
                SelectedServerName = "1",
                Trash =
                [
                    new TrashEntry
                    {
                        TrashId = "old",
                        DisplayName = "old",
                        DeletedAtUtc = DateTimeOffset.UtcNow.AddDays(-90).ToString("O")
                    },
                    new TrashEntry
                    {
                        TrashId = "new",
                        DisplayName = "new",
                        DeletedAtUtc = DateTimeOffset.UtcNow.ToString("O")
                    }
                ]
            },
            cancellationToken);

        using var secret = new ProtectedSessionSecret();
        try
        {
            await body(CreateEndpoints(secret, configPath), configPath, cancellationToken);
        }
        finally
        {
            if (File.Exists(configPath))
            {
                File.Delete(configPath);
            }
        }
    }

    [Fact]
    public async Task DispatchAsync_LocksAndUnlocksTheSessionSecret()
    {
        using var secret = new ProtectedSessionSecret();
        secret.Set("VaultPass1!");
        var endpoints = CreateEndpoints(secret);

        var (status, result, _) = await endpoints.DispatchAsync(
            "/api/session/lock", "POST", "{}", TestContext.Current.CancellationToken);

        Assert.Equal(200, status);
        Assert.True(result.Succeeded);
        Assert.False(secret.HasValue);
    }
}

public sealed class WebUiEncryptionSessionTests
{
    private static WebUiEndpoints CreateEndpoints(ProtectedSessionSecret secret, string configPath)
        => new(
            new SqlManagerService(
                new ConfigStore(),
                new ConfigPasswordProtector(),
                new PasswordGenerator(),
                new SqlServerGateway(),
                new PostgreSqlGateway(),
                new MySqlGateway()),
            configPath,
            secret);

    private static async Task<string> CreateConfigAsync(CancellationToken cancellationToken)
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"sql-manager-webui-{Guid.NewGuid():N}.json");
        await new ConfigStore().SaveAsync(
            filePath,
            new SqlManagerConfig
            {
                SelectedServerName = "1",
                Servers =
                [
                    new ServerConfig
                    {
                        ServerIdentifier = "1",
                        DisplayName = "Primary",
                        ServerName = "sql01.contoso.local",
                        Provider = SqlProviders.SqlServer,
                        AdminDatabase = "master",
                        AdminUsername = "sa",
                        AdminPassword = "ServerAdminSecret123!"
                    }
                ]
            },
            cancellationToken);

        return filePath;
    }

    /// <summary>
    /// Enabling encryption used to leave the session locked, so the next write was refused
    /// against the config the caller had just encrypted.
    /// </summary>
    [Fact]
    public async Task EnablingEncryptionKeepsTheSessionUsable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var filePath = await CreateConfigAsync(cancellationToken);

        try
        {
            using var secret = new ProtectedSessionSecret();
            var endpoints = CreateEndpoints(secret, filePath);

            var (status, result, _) = await endpoints.DispatchAsync(
                "/api/config/encryption/enable",
                "POST",
                """{"encryptionPassword":"VaultPass1!"}""",
                cancellationToken);

            Assert.Equal(200, status);
            Assert.True(result.Succeeded);
            Assert.True(secret.HasValue);
            Assert.Equal("VaultPass1!", secret.Reveal());

            // The session secret is what lets the very next write through.
            var (writeStatus, writeResult, _) = await endpoints.DispatchAsync(
                "/api/servers/select",
                "POST",
                """{"serverIdentifier":"1"}""",
                cancellationToken);

            Assert.Equal(200, writeStatus);
            Assert.True(writeResult.Succeeded);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public async Task DisablingEncryptionClearsTheSessionSecret()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var filePath = await CreateConfigAsync(cancellationToken);

        try
        {
            using var secret = new ProtectedSessionSecret();
            var endpoints = CreateEndpoints(secret, filePath);

            await endpoints.DispatchAsync(
                "/api/config/encryption/enable", "POST", """{"encryptionPassword":"VaultPass1!"}""", cancellationToken);
            Assert.True(secret.HasValue);

            var (status, result, _) = await endpoints.DispatchAsync(
                "/api/config/encryption/disable", "POST", """{"encryptionPassword":"VaultPass1!"}""", cancellationToken);

            Assert.Equal(200, status);
            Assert.True(result.Succeeded);
            Assert.False(secret.HasValue);
        }
        finally
        {
            File.Delete(filePath);
        }
    }
}

public sealed class WebUiConnectionAndBackupTests
{
    private static WebUiEndpoints CreateEndpoints(ProtectedSessionSecret secret, string configPath)
        => new(
            new SqlManagerService(
                new ConfigStore(),
                new ConfigPasswordProtector(),
                new PasswordGenerator(),
                new SqlServerGateway(),
                new PostgreSqlGateway(),
                new MySqlGateway()),
            configPath,
            secret);

    private static async Task<string> CreateConfigAsync(CancellationToken cancellationToken)
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"sql-manager-form-{Guid.NewGuid():N}.json");
        await new ConfigStore().SaveAsync(
            filePath,
            new SqlManagerConfig
            {
                SelectedServerName = "1",
                Servers =
                [
                    new ServerConfig
                    {
                        ServerIdentifier = "1",
                        DisplayName = "Primary",
                        ServerName = "pg01.contoso.local",
                        Provider = SqlProviders.PostgreSql,
                        Port = 5432,
                        AdminDatabase = "postgres",
                        AdminUsername = "postgres",
                        AdminPassword = "ServerAdminSecret123!",
                        PostgreSqlSslMode = PostgreSqlSslModes.VerifyFull,
                        PostgreSqlPooling = false
                    }
                ]
            },
            cancellationToken);

        return filePath;
    }

    private static async Task WithEndpointsAsync(Func<WebUiEndpoints, string, CancellationToken, Task> body)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var filePath = await CreateConfigAsync(cancellationToken);
        try
        {
            using var secret = new ProtectedSessionSecret();
            await body(CreateEndpoints(secret, filePath), filePath, cancellationToken);
        }
        finally
        {
            foreach (var leftover in Directory.GetFiles(
                Path.GetDirectoryName(filePath)!,
                Path.GetFileNameWithoutExtension(filePath) + "*"))
            {
                File.Delete(leftover);
            }
        }
    }

    /// <summary>
    /// UpdateServer takes the whole state of a connection, so a form that does not make the
    /// operator retype the password has to send the stored one back. This used to clear it.
    /// </summary>
    [Fact]
    public Task UpdatingAConnectionWithoutAPasswordKeepsTheStoredOne()
        => WithEndpointsAsync(async (endpoints, filePath, cancellationToken) =>
        {
            var (status, result, _) = await endpoints.DispatchAsync(
                "/api/servers/update",
                "POST",
                """{"serverIdentifier":"1","serverName":"pg01.contoso.local","adminUsername":"postgres","provider":"postgresql","port":5433}""",
                cancellationToken);

            Assert.Equal(200, status);
            Assert.True(result.Succeeded);

            var saved = await new ConfigStore().LoadAsync(filePath, cancellationToken);
            Assert.Equal("ServerAdminSecret123!", saved.Servers[0].AdminPassword);
            Assert.Equal(5433, saved.Servers[0].Port);
        });

    [Fact]
    public Task UpdatingAConnectionWithAPasswordReplacesIt()
        => WithEndpointsAsync(async (endpoints, filePath, cancellationToken) =>
        {
            var (status, _, _) = await endpoints.DispatchAsync(
                "/api/servers/update",
                "POST",
                """{"serverIdentifier":"1","serverName":"pg01.contoso.local","adminUsername":"postgres","adminPassword":"Rotated456!"}""",
                cancellationToken);

            Assert.Equal(200, status);

            var saved = await new ConfigStore().LoadAsync(filePath, cancellationToken);
            Assert.Equal("Rotated456!", saved.Servers[0].AdminPassword);
        });

    /// <summary>
    /// The edit form can only show what it is told, and saving writes back what it shows.
    /// </summary>
    [Fact]
    public Task StateCarriesTheStoredConnectionSettings()
        => WithEndpointsAsync(async (endpoints, _, cancellationToken) =>
        {
            var (_, _, data) = await endpoints.DispatchAsync("/api/state", "POST", "{}", cancellationToken);
            var server = JsonSerializer.SerializeToElement(data).GetProperty("config").GetProperty("servers")[0];

            Assert.Equal(PostgreSqlSslModes.VerifyFull, server.GetProperty("postgreSqlSslMode").GetString());
            Assert.False(server.GetProperty("postgreSqlPooling").GetBoolean());
        });

    /// <summary>
    /// Each provider describes its own form, from the same normalizers the save validates
    /// against, so the page cannot offer a value the service would reject.
    /// </summary>
    [Fact]
    public Task StateDescribesEveryProvidersForm()
        => WithEndpointsAsync(async (endpoints, _, cancellationToken) =>
        {
            var (_, _, data) = await endpoints.DispatchAsync("/api/state", "POST", "{}", cancellationToken);
            var providers = JsonSerializer.SerializeToElement(data).GetProperty("providers");

            Assert.Equal(3, providers.GetArrayLength());
            foreach (var provider in providers.EnumerateArray())
            {
                var name = provider.GetProperty("name").GetString()!;
                Assert.Equal(SqlProviders.GetDefaultPort(name), provider.GetProperty("defaultPort").GetInt32());
                Assert.Equal(SqlProviders.GetDefaultAdminDatabase(name), provider.GetProperty("defaultAdminDatabase").GetString());

                string[] expectedRoles = name == SqlProviders.SqlServer ? ["db_owner", "db_datareader", "db_datawriter"] : ["db_owner"];
                Assert.Equal(expectedRoles, provider.GetProperty("roles").EnumerateArray().Select(role => role.GetString()));

                var security = provider.GetProperty("security");
                Assert.NotEmpty(security.GetProperty("field").GetString()!);
                Assert.True(security.GetProperty("choices").GetArrayLength() > 0);

                // Every offered value has to survive the normalizer the save runs.
                foreach (var choice in security.GetProperty("choices").EnumerateArray())
                {
                    var value = choice.GetProperty("value").GetString();
                    var normalized = name switch
                    {
                        SqlProviders.PostgreSql => PostgreSqlSslModes.Normalize(value),
                        SqlProviders.MySql => MySqlSslModes.Normalize(value),
                        _ => SqlServerTrustModes.Normalize(value)
                    };
                    Assert.Equal(value, normalized);
                    Assert.NotEmpty(choice.GetProperty("label").GetString()!);
                }
            }

            var toggles = providers.EnumerateArray()
                .First(provider => provider.GetProperty("name").GetString() == SqlProviders.MySql)
                .GetProperty("toggles");
            Assert.Equal(2, toggles.GetArrayLength());
        });

    [Theory]
    [InlineData("""{"serverIdentifier":"1","query":"SELECT 1","databaseName":"postgres"}""")]
    [InlineData("""{"serverIdentifier":"1","query":"SELECT 1","targetRevision":"old"}""")]
    [InlineData("""{"databaseName":"postgres","query":"SELECT 1","targetRevision":"old"}""")]
    public Task BrowserQueriesRequireACompleteTarget(string body)
        => WithEndpointsAsync(async (endpoints, _, cancellationToken) =>
        {
            var (status, result, _) = await endpoints.DispatchAsync("/api/query", "POST", body, cancellationToken);

            Assert.Equal(400, status);
            Assert.Equal(2, result.ExitCode);
        });

    [Fact]
    public Task BackupWritesAStampedCopyBesideTheConfig()
        => WithEndpointsAsync(async (endpoints, filePath, cancellationToken) =>
        {
            var (status, result, data) = await endpoints.DispatchAsync(
                "/api/config/backup", "POST", "{}", cancellationToken);

            Assert.Equal(200, status);
            Assert.True(result.Succeeded);

            var backupPath = JsonSerializer.SerializeToElement(data).GetProperty("backupPath").GetString()!;
            Assert.True(File.Exists(backupPath));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(backupPath));
            }
            Assert.Equal(Path.GetDirectoryName(filePath), Path.GetDirectoryName(backupPath));
            Assert.Matches(@"\.\d{8}T\d{6}Z\.json$", backupPath);
            Assert.Equal(await File.ReadAllBytesAsync(filePath, cancellationToken),
                         await File.ReadAllBytesAsync(backupPath, cancellationToken));

            // The config itself is untouched, and a second backup does not overwrite the first.
            var (_, _, secondData) = await endpoints.DispatchAsync("/api/config/backup", "POST", "{}", cancellationToken);
            var secondPath = JsonSerializer.SerializeToElement(secondData).GetProperty("backupPath").GetString()!;
            Assert.True(File.Exists(secondPath));
            Assert.True(File.Exists(backupPath));
            Assert.True(File.Exists(filePath));
        });

    [Fact]
    public async Task BackupSaysSoWhenThereIsNoConfig()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var secret = new ProtectedSessionSecret();
        var missing = Path.Combine(Path.GetTempPath(), $"sql-manager-missing-{Guid.NewGuid():N}.json");
        var endpoints = CreateEndpoints(secret, missing);

        var (status, result, _) = await endpoints.DispatchAsync("/api/config/backup", "POST", "{}", cancellationToken);

        Assert.Equal(400, status);
        Assert.False(result.Succeeded);
        Assert.Contains("no config", result.Message);
    }
}

public sealed class WebUiHistoryTests
{
    private static WebUiEndpoints CreateEndpoints(ProtectedSessionSecret secret, string configPath)
        => new(
            new SqlManagerService(
                new ConfigStore(),
                new ConfigPasswordProtector(),
                new PasswordGenerator(),
                new SqlServerGateway(),
                new PostgreSqlGateway(),
                new MySqlGateway()),
            configPath,
            secret);

    private static async Task<string> CreateConfigAsync(CancellationToken cancellationToken)
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"sql-manager-history-{Guid.NewGuid():N}.json");
        await new ConfigStore().SaveAsync(
            filePath,
            new SqlManagerConfig
            {
                SelectedServerName = "1",
                Servers =
                [
                    new ServerConfig
                    {
                        ServerIdentifier = "1",
                        DisplayName = "Primary",
                        ServerName = "sql01.contoso.local",
                        Provider = SqlProviders.SqlServer,
                        AdminDatabase = "master",
                        AdminUsername = "sa",
                        AdminPassword = "ServerAdminSecret123!",
                        VersionHistory =
                        [
                            new EntryVersion { VersionNumber = 1, ChangedAtUtc = "2026-01-01T00:00:00Z", Summary = "Server added.", Details = "Password State: saved" },
                            new EntryVersion { VersionNumber = 2, ChangedAtUtc = "2026-01-02T00:00:00Z", Summary = "Server updated.", Details = "Password State: saved" }
                        ],
                        Databases =
                        [
                            new DatabaseConfig
                            {
                                DatabaseName = "LabDB",
                                VersionHistory = [new EntryVersion { VersionNumber = 1, Summary = "Database added to config." }],
                                Users =
                                [
                                    new UserConfig
                                    {
                                        Username = "lab_reader",
                                        Roles = ["db_datareader"],
                                        VersionHistory = [new EntryVersion { VersionNumber = 1, Summary = "User created or updated." }]
                                    }
                                ]
                            }
                        ]
                    }
                ]
            },
            cancellationToken);

        return filePath;
    }

    private static async Task WithEndpointsAsync(Func<WebUiEndpoints, CancellationToken, Task> body)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var filePath = await CreateConfigAsync(cancellationToken);
        try
        {
            using var secret = new ProtectedSessionSecret();
            await body(CreateEndpoints(secret, filePath), cancellationToken);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    private static JsonElement Data(object? data)
        => JsonSerializer.SerializeToElement(data);

    [Fact]
    public Task HistoryReadsAConnectionNewestFirst()
        => WithEndpointsAsync(async (endpoints, cancellationToken) =>
        {
            var (status, result, data) = await endpoints.DispatchAsync(
                "/api/history", "POST", """{"serverIdentifier":"1"}""", cancellationToken);

            Assert.Equal(200, status);
            Assert.True(result.Succeeded);

            var versions = Data(data).GetProperty("versions");
            Assert.Equal(2, versions.GetArrayLength());
            Assert.Equal(2, versions[0].GetProperty("versionNumber").GetInt32());
            Assert.Equal("Server updated.", versions[0].GetProperty("summary").GetString());
        });

    [Fact]
    public Task HistoryNarrowsToADatabaseAndThenAUser()
        => WithEndpointsAsync(async (endpoints, cancellationToken) =>
        {
            var (_, _, databaseData) = await endpoints.DispatchAsync(
                "/api/history", "POST", """{"serverIdentifier":"1","databaseName":"LabDB"}""", cancellationToken);
            Assert.Equal("Database added to config.", Data(databaseData).GetProperty("versions")[0].GetProperty("summary").GetString());

            var (_, _, userData) = await endpoints.DispatchAsync(
                "/api/history", "POST", """{"serverIdentifier":"1","databaseName":"LabDB","userName":"lab_reader"}""", cancellationToken);
            Assert.Equal("User created or updated.", Data(userData).GetProperty("versions")[0].GetProperty("summary").GetString());
        });

    [Fact]
    public Task HistoryExplainsWhatItCouldNotFind()
        => WithEndpointsAsync(async (endpoints, cancellationToken) =>
        {
            var (status, result, _) = await endpoints.DispatchAsync(
                "/api/history", "POST", """{"serverIdentifier":"1","databaseName":"NoSuchDb"}""", cancellationToken);

            Assert.Equal(400, status);
            Assert.False(result.Succeeded);
            Assert.Contains("NoSuchDb", result.Message);
        });

    /// <summary>
    /// The page paints itself from the configured theme, so the palettes travel with the state.
    /// </summary>
    [Fact]
    public Task StateCarriesThePalettesTheThemesName()
        => WithEndpointsAsync(async (endpoints, cancellationToken) =>
        {
            var (status, _, data) = await endpoints.DispatchAsync("/api/state", "POST", "{}", cancellationToken);

            Assert.Equal(200, status);
            var payload = Data(data);
            var themes = payload.GetProperty("themes");
            var palettes = payload.GetProperty("palettes");

            Assert.Equal(themes.GetArrayLength(), palettes.GetArrayLength());
            foreach (var palette in palettes.EnumerateArray())
            {
                Assert.StartsWith("#", palette.GetProperty("background").GetString());
                Assert.StartsWith("#", palette.GetProperty("foreground").GetString());
            }
        });
}

public sealed class WebUiAssetTests
{
    [Fact]
    public void TheFrontEndIsEmbeddedInTheAssembly()
    {
        using var stream = typeof(WebUiAssets).Assembly
            .GetManifestResourceStream("SqlManager.Web.wwwroot.index.html");

        Assert.NotNull(stream);
        Assert.True(stream!.Length > 0);
    }

    /// <summary>
    /// The connection and the database are chosen once, in the context bar, and every panel
    /// works against that choice. A per-panel database box would bring the old drift back.
    /// </summary>
    [Fact]
    public void TheFrontEndChoosesTheConnectionAndDatabaseInOnePlace()
    {
        var page = ReadFrontEnd();

        Assert.Contains("id=\"ctxServer\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"ctxDatabase\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"ctxSummary\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"tablesDb\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"usersDb\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"queryDb\"", page, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every panel restates the target, so a result is never read against the wrong server.
    /// </summary>
    [Fact]
    public void TheFrontEndShowsTheTargetOnEveryPanel()
    {
        var page = ReadFrontEnd();

        Assert.Contains("id=\"scopeDatabases\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"scopeUsers\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"scopeQuery\"", page, StringComparison.Ordinal);
    }

    /// <summary>
    /// The console can do anything the admin login can, so its guards ship with the page.
    /// </summary>
    [Fact]
    public void TheFrontEndCarriesTheConsoleGuards()
    {
        var page = ReadFrontEnd();

        Assert.Contains("id=\"guardToggle\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"readOnlyToggle\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"cancelQueryBtn\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"queryHistory\"", page, StringComparison.Ordinal);
    }

    /// <summary>
    /// Toasts expire and take their details with them, so the page keeps its own record.
    /// </summary>
    [Fact]
    public void TheFrontEndKeepsAnActivityLogAndABusyIndicator()
    {
        var page = ReadFrontEnd();

        Assert.Contains("id=\"activityTable\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"busy\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"healthPill\"", page, StringComparison.Ordinal);
    }

    /// <summary>
    /// Only the front end knows how a result should be worked with, so it owns the CSV,
    /// the filter, and the sort rather than asking the server for another shape of the rows.
    /// </summary>
    [Fact]
    public void TheFrontEndOffersResultsAsSomethingToWorkWith()
    {
        var page = ReadFrontEnd();

        Assert.Contains("Copy CSV", page, StringComparison.Ordinal);
        Assert.Contains("Download CSV", page, StringComparison.Ordinal);
        Assert.Contains("Filter rows", page, StringComparison.Ordinal);
        Assert.Contains("class: \"sortable\"", page, StringComparison.Ordinal);
    }

    private static string ReadFrontEnd()
    {
        using var stream = typeof(WebUiAssets).Assembly
            .GetManifestResourceStream("SqlManager.Web.wwwroot.index.html");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        return reader.ReadToEnd();
    }
}
