using System.Data;

namespace Infobase.Tests;

public sealed class MaterializerTests
{
    private sealed class Row
    {
        public Guid Id { get; set; }

        public string? Name { get; set; }

        public decimal Amount { get; set; }

        public int? Count { get; set; }

        public string Untouched { get; set; } = "default";
    }

    private sealed class Stranger
    {
        public string Something { get; set; } = string.Empty;
    }

    [Fact]
    public async Task A_column_fills_the_property_with_the_matching_name()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("amount", typeof(decimal));
        table.Columns.Add("count", typeof(int));
        table.Columns.Add("extra", typeof(string));
        var id = Guid.NewGuid();
        table.Rows.Add(id, DBNull.Value, 12.5m, 7, "ignored");
        table.Rows.Add(Guid.NewGuid(), "second", -1.25m, DBNull.Value, "ignored");

        var rows = await Materializer.ReadAsync<Row>(table.CreateDataReader(), TestContext.Current.CancellationToken);

        Assert.Equal(2, rows.Count);
        Assert.Equal(id, rows[0].Id);
        Assert.Null(rows[0].Name);
        Assert.Equal(12.5m, rows[0].Amount);
        Assert.Equal(7, rows[0].Count);
        Assert.Null(rows[1].Count);
        Assert.Equal("second", rows[1].Name);
        Assert.All(rows, row => Assert.Equal("default", row.Untouched));
    }

    [Fact]
    public async Task A_row_type_without_any_matching_property_is_a_mistake()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Rows.Add(Guid.NewGuid());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Materializer.ReadAsync<Stranger>(table.CreateDataReader(), TestContext.Current.CancellationToken));

        Assert.Contains("has no property that matches a column of the query: id", error.Message);
    }
}
