namespace SqlManager.Tests;

public sealed class ConfigStoreAtomicWriteTests
{
    [Fact]
    public async Task SaveAsync_KeepsThePreviousFileAsABackup()
    {
        using var workspace = new TempWorkspace();
        var store = new ConfigStore();

        await store.SaveAsync(workspace.ConfigPath, CreateConfig("sql01.contoso.local"), TestContext.Current.CancellationToken);
        await store.SaveAsync(workspace.ConfigPath, CreateConfig("sql02.contoso.local"), TestContext.Current.CancellationToken);

        var backupPath = workspace.ConfigPath + ConfigStore.BackupSuffix;
        Assert.True(File.Exists(backupPath), "The previous config should be kept as a backup.");

        var current = await store.LoadAsync(workspace.ConfigPath, TestContext.Current.CancellationToken);
        Assert.Equal("sql02.contoso.local", Assert.Single(current.Servers).ServerName);

        var backup = await store.LoadAsync(backupPath, TestContext.Current.CancellationToken);
        Assert.Equal("sql01.contoso.local", Assert.Single(backup.Servers).ServerName);
        if (!OperatingSystem.IsWindows())
        {
            var ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Assert.Equal(ownerOnly, File.GetUnixFileMode(workspace.ConfigPath));
            Assert.Equal(ownerOnly, File.GetUnixFileMode(backupPath));
        }
    }

    [Fact]
    public async Task SaveAsync_LeavesNoTemporaryFileBehind()
    {
        using var workspace = new TempWorkspace();
        var store = new ConfigStore();

        await store.SaveAsync(workspace.ConfigPath, CreateConfig("sql01.contoso.local"), TestContext.Current.CancellationToken);
        await store.SaveAsync(workspace.ConfigPath, CreateConfig("sql02.contoso.local"), TestContext.Current.CancellationToken);

        Assert.Empty(Directory.GetFiles(workspace.Directory, "*.tmp"));
    }

    [Fact]
    public async Task SaveAsync_WritesTheFirstConfigWithoutRequiringABackup()
    {
        using var workspace = new TempWorkspace();
        var store = new ConfigStore();

        await store.SaveAsync(workspace.ConfigPath, CreateConfig("sql01.contoso.local"), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(workspace.ConfigPath));
        Assert.False(File.Exists(workspace.ConfigPath + ConfigStore.BackupSuffix));
    }

    [Fact]
    public async Task SaveAsync_CreatesTheTargetDirectoryWhenItIsMissing()
    {
        using var workspace = new TempWorkspace();
        var nestedPath = Path.Combine(workspace.Directory, "nested", "sql-config.json");

        await new ConfigStore().SaveAsync(nestedPath, CreateConfig("sql01.contoso.local"), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(nestedPath));
    }

    private static SqlManagerConfig CreateConfig(string serverName)
        => new()
        {
            SelectedServerName = "1",
            Servers =
            [
                new ServerConfig
                {
                    ServerIdentifier = "1",
                    DisplayName = serverName,
                    ServerName = serverName,
                    Provider = SqlProviders.SqlServer,
                    AdminDatabase = "master",
                    AdminUsername = "sa"
                }
            ]
        };

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Directory = Path.Combine(Path.GetTempPath(), $"sql-manager-store-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(Directory);
            ConfigPath = Path.Combine(Directory, "sql-config.json");
        }

        public string Directory { get; }

        public string ConfigPath { get; }

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory must not fail the test run.
            }
        }
    }
}
