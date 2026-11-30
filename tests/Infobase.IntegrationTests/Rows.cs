namespace Infobase.IntegrationTests;

public sealed class StockTurnoverRow
{
    public DateTimeOffset Period { get; set; }

    public Guid Warehouse { get; set; }

    public Guid Nomenclature { get; set; }

    public decimal QuantityIncome { get; set; }

    public decimal QuantityExpense { get; set; }

    public decimal AmountIncome { get; set; }

    public decimal AmountExpense { get; set; }
}

public sealed class StockByRecorderRow
{
    public DateTimeOffset Period { get; set; }

    public Guid? Recorder { get; set; }

    public Guid Warehouse { get; set; }

    public Guid Nomenclature { get; set; }

    public decimal QuantityIncome { get; set; }

    public decimal QuantityExpense { get; set; }
}

public sealed class StockFlowRow
{
    public DateTimeOffset Period { get; set; }

    public Guid Warehouse { get; set; }

    public Guid Nomenclature { get; set; }

    public decimal QuantityBalanceBegin { get; set; }

    public decimal QuantityIncome { get; set; }

    public decimal QuantityExpense { get; set; }

    public decimal QuantityTurnover { get; set; }

    public decimal QuantityBalanceEnd { get; set; }

    public decimal AmountBalanceBegin { get; set; }

    public decimal AmountIncome { get; set; }

    public decimal AmountExpense { get; set; }

    public decimal AmountTurnover { get; set; }

    public decimal AmountBalanceEnd { get; set; }
}

public sealed class SaleTurnoverRow
{
    public Guid Warehouse { get; set; }

    public decimal QuantityTurnover { get; set; }
}
