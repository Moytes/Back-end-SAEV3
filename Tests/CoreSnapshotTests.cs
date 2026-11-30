using Data;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

public sealed class CoreSchemaFact : FactAttribute
{
    public CoreSchemaFact()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CORE_SCHEMA_TEST_PG")))
            Skip = "Defina CORE_SCHEMA_TEST_PG para contrastar un esquema PostgreSQL de pruebas.";
    }
}

public sealed class CoreSnapshotTests
{
    private static AppDbContext Context(string connection = "Host=localhost;Database=snapshot;Username=postgres") =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).UseSnakeCaseNamingConvention().Options);

    [Fact]
    public void Snapshot_matches_current_model_without_recreating_tables()
    {
        using var context = Context();
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [CoreSchemaFact]
    public async Task Existing_core_schema_contains_the_model_columns()
    {
        var connectionString = Environment.GetEnvironmentVariable("CORE_SCHEMA_TEST_PG");
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        using var context = Context(connectionString);
        await using var connection = new NpgsqlConnection(connectionString);
        var columns = (await connection.QueryAsync<(string TableName, string ColumnName)>("""
            SELECT table_name,column_name FROM information_schema.columns WHERE table_schema='public'
            """)).ToHashSet();
        var model = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var missing = model.Tables.SelectMany(table => table.Columns
            .Where(column => !columns.Contains((table.Name, column.Name)))
            .Select(column => table.Name + "." + column.Name)).ToList();
        Assert.True(missing.Count == 0, "Columnas ausentes: " + string.Join(", ", missing));
    }
}
