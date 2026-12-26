using System.Diagnostics;
using System.Text.Json;

namespace SqlManager.Tests;

public sealed class CommandOutputTests
{
    [Theory]
    [InlineData("version --json", 0)]
    [InlineData("help --output json", 0)]
    [InlineData("set-theme --json", 2)]
    [InlineData("set-trash-retention --json", 2)]
    [InlineData("enable-config-encryption --json", 2)]
    [InlineData("purge-trash --json", 2)]
    [InlineData("restore-trash --json", 2)]
    [InlineData("add-server --port 65536 --output-format=json", 2)]
    [InlineData("unknown --format json", 2)]
    [InlineData("show-users --json", 2)]
    public async Task JsonOutputIsOneDocumentWithMatchingExitStatus(string command, int expectedExitCode)
    {
        var token = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(SqlManagerApplication).Assembly.Location);
        foreach (var argument in command.Split(' ')) start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--config-path");
        start.ArgumentList.Add(Path.Combine(Path.GetTempPath(), $"sql-manager-output-{Guid.NewGuid():N}.json"));

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);

        Assert.Equal("", await errors);
        Assert.Equal(expectedExitCode, process.ExitCode);
        using var document = JsonDocument.Parse(await output);
        var result = document.RootElement;
        Assert.Equal(expectedExitCode, result.GetProperty("exitCode").GetInt32());
        Assert.Equal(expectedExitCode == 0, result.GetProperty("success").GetBoolean());
        if (expectedExitCode == 0)
        {
            var data = result.GetProperty("data");
            Assert.False(string.IsNullOrEmpty(data.GetProperty("version").GetString()));
            if (command.StartsWith("help")) Assert.NotEmpty(data.GetProperty("commands").EnumerateArray());
        }
    }
}
