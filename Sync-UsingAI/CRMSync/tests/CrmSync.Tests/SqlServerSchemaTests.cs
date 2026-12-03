using CrmSync.Infrastructure.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrmSync.Tests;

// Needs the demo tables from section 7 and the SourceDb:ConnectionString secret.
// Run on demand:  dotnet test --filter "Category=Database"
[Trait("Category", "Database")]
public class SqlServerSchemaTests
{
    private static readonly SyncOptions Sync = new()
    {
        AllowedSourceTables = { "dbo.Customer", "dbo.CustomerContact" }
    };

    private static SqlServerSchemaReader CreateReader()
    {
        var db = TestConfig.Build().GetSection(SourceDbOptions.SectionName).Get<SourceDbOptions>()
                 ?? throw new InvalidOperationException("SourceDb section not found in user secrets.");
        return new SqlServerSchemaReader(Options.Create(db), Options.Create(Sync));
    }

    [Fact]
    public async Task Reads_customer_columns_into_common_model()
    {
        var schema = await CreateReader().ReadAsync("dbo.Customer");

        Assert.Equal("dbo.Customer", schema.Name);
        Assert.Equal("CustomerId", schema.KeyField);

        var id = schema.Fields.Single(f => f.Name == "CustomerId");
        Assert.True(id.IsPrimaryKey);
        Assert.False(id.Required);              // identity column, the database generates it

        var company = schema.Fields.Single(f => f.Name == "CompanyName");
        Assert.Equal("nvarchar", company.DataType);
        Assert.Equal(120, company.Length);      // 240 bytes / 2
        Assert.True(company.Required);

        var status = schema.Fields.Single(f => f.Name == "Status");
        Assert.Equal("char", status.DataType);
        Assert.Equal(1, status.Length);
        Assert.True(status.Nullable);

        var notes = schema.Fields.Single(f => f.Name == "InternalNotes");
        Assert.Null(notes.Length);              // nvarchar(max)

        var rowVer = schema.Fields.Single(f => f.Name == "RowVer");
        Assert.Equal("rowversion", rowVer.DataType);
        Assert.False(rowVer.Updateable);
    }

    [Fact]
    public async Task Reads_contact_table()
    {
        var schema = await CreateReader().ReadAsync("dbo.CustomerContact");

        Assert.Equal("ContactId", schema.KeyField);
        Assert.True(schema.Fields.Single(f => f.Name == "LastName").Required);
    }

    [Fact]
    public async Task Rejects_table_not_on_the_allow_list()
    {
        // No database needed: the check happens before any connection is opened.
        var reader = new SqlServerSchemaReader(Options.Create(new SourceDbOptions()), Options.Create(Sync));

        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync("dbo.SomethingElse"));
    }
}