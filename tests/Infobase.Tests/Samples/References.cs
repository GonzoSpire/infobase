using Infobase.Catalogs;
using Infobase.Registers;

namespace Infobase.Tests.Samples;

/// <summary>Discounts per nomenclature and currency, one per day: a dimension and a requisite that are references.</summary>
[InformationRegister("discounts", Periodicity = RegisterPeriodicity.Day)]
public sealed class Discount : InformationRecord
{
    [Dimension]
    public Ref<Nomenclature> Nomenclature { get; set; }

    [Resource]
    public decimal Percent { get; set; }

    [Requisite]
    public Ref<Currency>? Currency { get; set; }
}

/// <summary>Deals of a partner in a currency: requisites that are references.</summary>
[Catalog("deals", CodeLength = 5)]
public sealed class Deal : CatalogElement
{
    [Requisite]
    public Ref<Partner> Partner { get; set; }

    [Requisite]
    public Ref<Currency>? Currency { get; set; }
}

/// <summary>Goods on hand per partner, with totals by day: a balance register whose dimension is a reference.</summary>
[AccumulationRegister("partner_stock", TotalsPeriodicity = RegisterPeriodicity.Day)]
public sealed class PartnerStockMovement : AccumulationRecord
{
    [Dimension]
    public Ref<Partner> Partner { get; set; }

    [Resource]
    public decimal Quantity { get; set; }
}
