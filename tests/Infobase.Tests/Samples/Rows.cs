namespace Infobase.Tests.Samples;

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

public sealed class MonthlyTotalsRow
{
    public DateTimeOffset Period { get; set; }

    public Guid Warehouse { get; set; }

    public Guid Nomenclature { get; set; }

    public decimal Quantity { get; set; }

    public decimal Amount { get; set; }
}

public sealed class DailyTotalsRow
{
    public DateTimeOffset Period { get; set; }

    public string Store { get; set; } = string.Empty;

    public Guid Nomenclature { get; set; }

    public decimal Quantity { get; set; }
}

public sealed class DealerTurnoverRow
{
    public Guid Dealer { get; set; }

    public Guid Goods { get; set; }

    public decimal QtyIncome { get; set; }

    public decimal QtyExpense { get; set; }
}

/// <summary>The turnovers of every nomenclature of a warehouse together.</summary>
public sealed class WarehouseTurnoverRow
{
    public DateTimeOffset Period { get; set; }

    public Guid Warehouse { get; set; }

    public decimal QuantityIncome { get; set; }

    public decimal QuantityExpense { get; set; }

    public decimal AmountIncome { get; set; }

    public decimal AmountExpense { get; set; }
}

/// <summary>The balances and the turnovers of every nomenclature of a warehouse together.</summary>
public sealed class WarehouseFlowRow
{
    public DateTimeOffset Period { get; set; }

    public Guid Warehouse { get; set; }

    public decimal QuantityBalanceBegin { get; set; }

    public decimal QuantityIncome { get; set; }

    public decimal QuantityExpense { get; set; }

    public decimal QuantityTurnover { get; set; }

    public decimal QuantityBalanceEnd { get; set; }
}
