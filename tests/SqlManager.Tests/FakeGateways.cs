namespace SqlManager.Tests;

/// <summary>
/// Records every statement the service sends so orchestration tests can assert on the work
/// that would reach a real server, without needing one.
/// </summary>
internal sealed class RecordingSqlServerGateway : SqlServerGateway
{
    public List<(string Query, string Database)> NonQueries { get; } = [];
    public List<(string Query, string Database)> ScalarQueries { get; } = [];
    public List<(string Query, string Database, int MaxRows)> ResultSetQueries { get; } = [];
    public Queue<int> ScalarResults { get; } = new();
    public int? FailNonQueryNumber { get; set; }
    public string? LastListingPassword { get; private set; }
    public IReadOnlyList<string> DatabaseNames { get; set; } = [];
    public IReadOnlyList<DatabaseUserRow> UserRows { get; set; } = [];
    public QueryResultSet ResultSet { get; set; } = new([], [], 0, false);

    public override Task ExecuteNonQueryAsync(string server, int? port, string username, string password, string query, string database, SqlTimeoutConfig timeouts, string trustMode, CancellationToken cancellationToken)
    {
        NonQueries.Add((query, database));
        if (NonQueries.Count == FailNonQueryNumber)
        {
            throw new TimeoutException("Simulated database timeout.");
        }
        return Task.CompletedTask;
    }

    public override Task<int> ExecuteScalarIntAsync(string server, int? port, string username, string password, string query, string database, SqlTimeoutConfig timeouts, string trustMode, CancellationToken cancellationToken)
    {
        ScalarQueries.Add((query, database));
        return Task.FromResult(ScalarResults.Count > 0 ? ScalarResults.Dequeue() : 0);
    }

    public override Task<IReadOnlyList<string>> QueryNamesAsync(string server, int? port, string username, string password, string query, string database, SqlTimeoutConfig timeouts, string trustMode, CancellationToken cancellationToken)
    {
        LastListingPassword = password;
        return Task.FromResult(DatabaseNames);
    }

    public override Task<IReadOnlyList<DatabaseUserRow>> QueryDatabaseUsersAsync(string server, int? port, string username, string password, string database, SqlTimeoutConfig timeouts, string trustMode, CancellationToken cancellationToken)
        => Task.FromResult(UserRows);

    public override Task<QueryResultSet> QueryResultSetAsync(string server, int? port, string username, string password, string query, string database, SqlTimeoutConfig timeouts, string trustMode, int maxRows, CancellationToken cancellationToken)
    {
        ResultSetQueries.Add((query, database, maxRows));
        return Task.FromResult(ResultSet);
    }
}

internal static class TestServiceFactory
{
    public static SqlManagerService Create(RecordingSqlServerGateway gateway)
        => new(
            new ConfigStore(),
            new ConfigPasswordProtector(),
            new PasswordGenerator(),
            gateway,
            new PostgreSqlGateway(),
            new MySqlGateway());
}
