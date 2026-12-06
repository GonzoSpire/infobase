using Infobase.Registers;

namespace Infobase.Tests.Samples;

/// <summary>Prices per nomenclature and price type, one per day, written by anyone.</summary>
[InformationRegister("prices", Periodicity = RegisterPeriodicity.Day)]
public sealed class Price : InformationRecord
{
    [Dimension]
    public Guid Nomenclature { get; set; }

    [Dimension]
    public Guid PriceType { get; set; }

    [Resource]
    public decimal Value { get; set; }

    [Requisite]
    public string? Note { get; set; }
}

/// <summary>Prices written by a document, exact to a second.</summary>
[InformationRegister("document_prices", Periodicity = RegisterPeriodicity.Second, WriteMode = RegisterWriteMode.RecorderSubordinate)]
public sealed class DocumentPrice : InformationRecord
{
    [Dimension]
    public Guid Nomenclature { get; set; }

    [Resource]
    public decimal Value { get; set; }
}

/// <summary>Stock reserved by a document, without a period.</summary>
[InformationRegister("stock_reserves", WriteMode = RegisterWriteMode.RecorderSubordinate)]
public sealed class StockReserve : InformationRecord
{
    [Dimension]
    public Guid Warehouse { get; set; }

    [Dimension]
    public Guid Nomenclature { get; set; }

    [Resource]
    public decimal Quantity { get; set; }
}

/// <summary>Named settings without a period.</summary>
[InformationRegister("settings")]
public sealed class Setting : InformationRecord
{
    [Dimension]
    public string Key { get; set; } = string.Empty;

    [Resource]
    public string Value { get; set; } = string.Empty;
}

/// <summary>Goods in warehouses: a balance register.</summary>
[AccumulationRegister("stock")]
public sealed class StockMovement : AccumulationRecord
{
    [Dimension]
    public Guid Warehouse { get; set; }

    [Dimension]
    public Guid Nomenclature { get; set; }

    [Resource]
    public decimal Quantity { get; set; }

    [Resource]
    public decimal Amount { get; set; }
}

/// <summary>Goods in warehouses with totals by month: a balance register.</summary>
[AccumulationRegister("monthly_stock", TotalsPeriodicity = RegisterPeriodicity.Month)]
public sealed class MonthlyStockMovement : AccumulationRecord
{
    [Dimension]
    public Guid Warehouse { get; set; }

    [Dimension]
    public Guid Nomenclature { get; set; }

    [Resource]
    public decimal Quantity { get; set; }

    [Resource]
    public decimal Amount { get; set; }
}

/// <summary>Goods in stores by batch, with totals by day: a balance register with a text dimension.</summary>
[AccumulationRegister("batch_stock", TotalsPeriodicity = RegisterPeriodicity.Day)]
public sealed class BatchStockMovement : AccumulationRecord
{
    [Dimension]
    public string Store { get; set; } = string.Empty;

    [Dimension]
    public Guid Nomenclature { get; set; }

    [Resource]
    public decimal Quantity { get; set; }
}

/// <summary>Money of a till, with totals by day: a balance register without dimensions.</summary>
[AccumulationRegister("till", TotalsPeriodicity = RegisterPeriodicity.Day)]
public sealed class TillMovement : AccumulationRecord
{
    [Resource]
    public decimal Amount { get; set; }
}

/// <summary>Sales per warehouse: a turnover register.</summary>
[AccumulationRegister("sales", Kind = AccumulationRegisterKind.Turnover)]
public sealed class Sale : AccumulationRecord
{
    [Dimension]
    public Guid Warehouse { get; set; }

    [Resource]
    public decimal Quantity { get; set; }

    [Requisite]
    public Guid? Order { get; set; }
}

/// <summary>A rate of a currency per day: an information register with names of columns of its own.</summary>
[InformationRegister("rates", Periodicity = RegisterPeriodicity.Day)]
public sealed class Rate : InformationRecord
{
    [Dimension(ColumnName = "currency_code")]
    public string Currency { get; set; } = string.Empty;

    [Resource(ColumnName = "rate")]
    public decimal Value { get; set; }
}

/// <summary>Goods at dealers, with totals by day: a balance register with names of columns of its own.</summary>
[AccumulationRegister("dealer_stock", TotalsPeriodicity = RegisterPeriodicity.Day)]
public sealed class DealerStockMovement : AccumulationRecord
{
    [Dimension(ColumnName = "dealer")]
    public Guid Warehouse { get; set; }

    [Dimension(ColumnName = "goods")]
    public Guid Nomenclature { get; set; }

    [Resource(ColumnName = "qty")]
    public decimal Quantity { get; set; }
}
