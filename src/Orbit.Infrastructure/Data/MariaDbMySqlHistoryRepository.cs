using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace Orbit.Infrastructure.Data;

/// <summary>
/// Stand-in for the provider's own history repository, which locks migrations with
/// <c>SELECT GET_LOCK('__EFMigrationsLock',-1)</c> and casts the answer to <see cref="long"/>. MySQL reads a
/// negative timeout as "wait forever"; MariaDB answers <c>NULL</c> with warning 1411 instead, so the cast throws
/// <see cref="InvalidCastException"/> and no migration can ever run. Same advisory lock, finite timeout.
/// </summary>
public sealed class MariaDbMySqlHistoryRepository : HistoryRepository
{
    private const string LockName = "__EFMigrationsLock";
    private const int LockTimeoutSeconds = 60;

    public MariaDbMySqlHistoryRepository(HistoryRepositoryDependencies dependencies)
        : base(dependencies)
    {
    }

    public override LockReleaseBehavior LockReleaseBehavior => LockReleaseBehavior.Connection;

    protected override string ExistsSql
    {
        get
        {
            var schema = TableSchema ?? Dependencies.Connection.DbConnection.Database;
            return "SELECT 1 FROM INFORMATION_SCHEMA.TABLES WHERE "
                   + $"TABLE_SCHEMA={StringLiteral(schema)} AND TABLE_NAME={StringLiteral(TableName)};";
        }
    }

    protected override bool InterpretExistsResult(object? value) => value != null;

    public override string GetCreateIfNotExistsScript()
    {
        var script = GetCreateScript();
        return script.Insert(script.IndexOf("CREATE TABLE", StringComparison.Ordinal) + 12, " IF NOT EXISTS");
    }

    public override string GetBeginIfNotExistsScript(string migrationId)
        => IfScript("NOT EXISTS", migrationId);

    public override string GetBeginIfExistsScript(string migrationId)
        => IfScript("EXISTS", migrationId);

    public override string GetEndIfScript() => "END;" + Environment.NewLine;

    public override IMigrationsDatabaseLock AcquireDatabaseLock()
    {
        Dependencies.MigrationsLogger.AcquiringMigrationLock();
        return InterpretLock(Build($"SELECT GET_LOCK('{LockName}',{LockTimeoutSeconds});").ExecuteScalar(Parameters()));
    }

    public override async Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken cancellationToken = default)
    {
        Dependencies.MigrationsLogger.AcquiringMigrationLock();
        var result = await Build($"SELECT GET_LOCK('{LockName}',{LockTimeoutSeconds});")
            .ExecuteScalarAsync(Parameters(), cancellationToken).ConfigureAwait(false);

        return InterpretLock(result);
    }

    internal void ReleaseLock()
        => Build($"SELECT RELEASE_LOCK('{LockName}');").ExecuteScalar(Parameters());

    internal Task ReleaseLockAsync(CancellationToken cancellationToken)
        => Build($"SELECT RELEASE_LOCK('{LockName}');").ExecuteScalarAsync(Parameters(), cancellationToken);

    private string IfScript(string condition, string migrationId)
        => $"IF {condition}(SELECT * FROM {SqlGenerationHelper.DelimitIdentifier(TableName, TableSchema)}"
           + $" WHERE {SqlGenerationHelper.DelimitIdentifier(MigrationIdColumnName)} = {StringLiteral(migrationId)})"
           + Environment.NewLine + "BEGIN" + Environment.NewLine;

    private string StringLiteral(string value)
        => Dependencies.TypeMappingSource.GetMapping(typeof(string)).GenerateSqlLiteral(value);

    private IRelationalCommand Build(string sql) => Dependencies.RawSqlCommandBuilder.Build(sql);

    private RelationalCommandParameterObject Parameters()
        => new(Dependencies.Connection, null, null, Dependencies.CurrentContext.Context, Dependencies.CommandLogger,
            CommandSource.Migrations);

    private IMigrationsDatabaseLock InterpretLock(object? result)
    {
        var granted = result is null or DBNull ? -1L : Convert.ToInt64(result);

        return granted switch
        {
            1L => new MigrationLock(this),
            0L => throw new TimeoutException($"Another process still holds the '{LockName}' advisory lock."),
            -1L => throw new InvalidOperationException($"The server returned no answer for the '{LockName}' advisory lock."),
            _ => throw new InvalidOperationException($"Unexpected '{LockName}' advisory lock result: {granted}."),
        };
    }

    private sealed class MigrationLock(MariaDbMySqlHistoryRepository repository) : IMigrationsDatabaseLock
    {
        public IHistoryRepository HistoryRepository => repository;

        public void Dispose() => repository.ReleaseLock();

        public ValueTask DisposeAsync() => new(repository.ReleaseLockAsync(CancellationToken.None));
    }
}
