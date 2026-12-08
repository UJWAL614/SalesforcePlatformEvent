using CrmSync.Application.Sync;
using CrmSync.Infrastructure.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;
using CrmSync.Application.Abstractions;

namespace CrmSync.Tests;

// Needs the demo tables and the SourceDb:ConnectionString secret.
// Run on demand:  dotnet test --filter "Category=Database"
[Trait("Category", "Database")]
public class SqlSourceRowReaderTests
{
    private static readonly SyncOptions Sync = new()
    {
        AllowedSourceTables = { "dbo.Customer", "dbo.CustomerContact" }
    };

    private static (SqlServerSchemaReader Schema, SqlSourceRowReader Rows) Create()
    {
        var db = TestConfig.Build().GetSection(SourceDbOptions.SectionName).Get<SourceDbOptions>()
                 ?? throw new InvalidOperationException("SourceDb section not found in user secrets.");
        var options = Options.Create(db);
        return (new SqlServerSchemaReader(options, Options.Create(Sync)), new SqlSourceRowReader(options));
    }

    private static readonly string[] Columns = { "CompanyName", "Status" };

    [Fact]
    public async Task Reads_rows_with_key_values_and_rowversion()
    {
        var (schemaReader, reader) = Create();
        var schema = await schemaReader.ReadAsync("dbo.Customer");

        var rows = await reader.ReadAsync(new SourceRowQuery(schema, Columns, PushFilter.None, 10));

        Assert.NotEmpty(rows);
        var first = rows[0];
        Assert.False(string.IsNullOrEmpty(first.Key));
        Assert.True(first.Values.ContainsKey("CompanyName"));
        Assert.True(first.Values.ContainsKey("CustomerId"));   // the key is always read
        Assert.NotNull(first.RowVersion);
        Assert.Equal(8, first.RowVersion!.Length);
        Assert.DoesNotContain("RowVer", first.Values.Keys);    // the rowversion is not mapped data
    }

    [Fact]
    public async Task Limit_is_respected()
    {
        var (schemaReader, reader) = Create();
        var schema = await schemaReader.ReadAsync("dbo.Customer");

        var rows = await reader.ReadAsync(new SourceRowQuery(schema, Columns, PushFilter.None, 1));

        Assert.Single(rows);
    }

    [Fact]
    public async Task Key_range_past_the_last_row_returns_nothing()
    {
        var (schemaReader, reader) = Create();
        var schema = await schemaReader.ReadAsync("dbo.Customer");

        var rows = await reader.ReadAsync(new SourceRowQuery(schema, Columns, new PushFilter(KeyFrom: "999999999"), 10));

        Assert.Empty(rows);
    }

    [Fact]
    public async Task Changed_since_the_newest_rowversion_returns_nothing()
    {
        var (schemaReader, reader) = Create();
        var schema = await schemaReader.ReadAsync("dbo.Customer");

        var all = await reader.ReadAsync(new SourceRowQuery(schema, Columns, PushFilter.None, 1000));
        var newest = all.Max(r => Convert.ToHexString(r.RowVersion!));

        var rows = await reader.ReadAsync(new SourceRowQuery(schema, Columns,
            new PushFilter(ChangedSinceRowVersion: Convert.FromHexString(newest)), 10));

        Assert.Empty(rows);
    }

    [Fact]
    public async Task Is_active_filter_only_returns_active_rows()
    {
        var (schemaReader, reader) = Create();
        var schema = await schemaReader.ReadAsync("dbo.Customer");

        var rows = await reader.ReadAsync(new SourceRowQuery(schema, new[] { "CompanyName", "IsActive" },
            new PushFilter(IsActive: true), 100));

        Assert.All(rows, r => Assert.Equal(true, r.Values["IsActive"]));
    }

    [Fact]
    public async Task A_key_that_is_not_a_number_is_rejected_before_any_sql_runs()
    {
        var (schemaReader, reader) = Create();
        var schema = await schemaReader.ReadAsync("dbo.Customer");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            reader.ReadAsync(new SourceRowQuery(schema, Columns, new PushFilter(KeyFrom: "1; DROP TABLE x"), 10)));
    }

    [Fact]
    public async Task A_column_that_is_not_in_the_table_is_rejected()
    {
        var (schemaReader, reader) = Create();
        var schema = await schemaReader.ReadAsync("dbo.Customer");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            reader.ReadAsync(new SourceRowQuery(schema, new[] { "Nope]; --" }, PushFilter.None, 10)));
    }
}
