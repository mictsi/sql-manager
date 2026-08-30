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

    [Fact]
    public void Parse_RejectsANonNumericUiPort()
    {
        var result = CommandLineParser.Parse(["-ui", "--ui-port", "abc"], "sql-config.json");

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
}
