using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;

namespace Infobase.Tests.Samples;

// The tables of the document kinds and of their registers carry the prefix "document_": the examples of the README keep the plain names, and the integration tests share one database, where a table keeps the shape it was made with.

/// <summary>
/// Goods received into a store: a document kind with numbers of 11 characters, unique and
/// numbered within the year of the date, and a requisite which is a reference.
/// </summary>
[Document("document_receipts", NumberLength = 11, NumberPeriodicity = NumberPeriodicity.Year)]
public sealed class Receipt : Document
{
    [Requisite]
    public Ref<Warehouse> Store { get; set; }
}

/// <summary>An invoice for a sale: numbers of 11 characters, unique and numbered within the month of the date.</summary>
[Document("document_sale_invoices", NumberLength = 11, NumberPeriodicity = NumberPeriodicity.Month)]
public sealed class SaleInvoice : Document
{
    [Requisite]
    public Ref<Partner> Customer { get; set; }
}

/// <summary>A payment: numbers of 11 characters, unique and numbered across the whole document kind.</summary>
[Document("document_payments", NumberLength = 11)]
public sealed class Payment : Document
{
}

/// <summary>An adjustment: a document kind without numbers, whose requisites refer to documents of other kinds.</summary>
[Document("document_adjustments")]
public sealed class Adjustment : Document
{
    [Requisite]
    public Ref<Receipt>? Corrects { get; set; }

    [Requisite]
    public Ref<SaleInvoice>? Invoice { get; set; }
}

/// <summary>Goods in stores, written by receipts and by sale invoices, with totals by month.</summary>
[AccumulationRegister("document_stock", TotalsPeriodicity = RegisterPeriodicity.Month, Recorders = [typeof(Receipt), typeof(SaleInvoice)])]
public sealed class DocumentStockMovement : AccumulationRecord
{
    [Dimension]
    public Guid Warehouse { get; set; }

    [Dimension]
    public Guid Nomenclature { get; set; }

    [Resource]
    public decimal Quantity { get; set; }
}

/// <summary>Quantities sold per store, written by sale invoices: a turnover register whose requisite is a reference.</summary>
[AccumulationRegister("document_sales", Kind = AccumulationRegisterKind.Turnover, Recorders = [typeof(SaleInvoice)])]
public sealed class DocumentSale : AccumulationRecord
{
    [Dimension]
    public Guid Warehouse { get; set; }

    [Resource]
    public decimal Quantity { get; set; }

    [Requisite]
    public Ref<Partner>? Customer { get; set; }
}

/// <summary>Goods reserved by a sale invoice for a day, one record per store, goods and day.</summary>
[InformationRegister("document_reserves", Periodicity = RegisterPeriodicity.Day, WriteMode = RegisterWriteMode.RecorderSubordinate, Recorders = [typeof(SaleInvoice)])]
public sealed class DocumentReserve : InformationRecord
{
    [Dimension]
    public Guid Warehouse { get; set; }

    [Dimension]
    public Guid Nomenclature { get; set; }

    [Resource]
    public decimal Quantity { get; set; }
}

/// <summary>Goods received into a store by a tenant: the document kind of the tests of tenants, where every tenant numbers its documents apart.</summary>
[Document("tenant_receipts", NumberLength = 11, NumberPeriodicity = NumberPeriodicity.Year)]
public sealed class TenantReceipt : Document
{
}

/// <summary>Goods in stores with totals by day, written by the receipts of a tenant: the balance register of the tests of tenants.</summary>
[AccumulationRegister("tenant_receipt_stock", TotalsPeriodicity = RegisterPeriodicity.Day, Recorders = [typeof(TenantReceipt)])]
public sealed class TenantReceiptStockMovement : AccumulationRecord
{
    [Dimension]
    public string Store { get; set; } = string.Empty;

    [Resource]
    public decimal Quantity { get; set; }
}
