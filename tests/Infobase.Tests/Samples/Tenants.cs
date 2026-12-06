using Infobase.Catalogs;
using Infobase.Registers;

namespace Infobase.Tests.Samples;

/// <summary>
/// Prices per nomenclature and price type for one day, written by anyone: the register of the
/// tests of tenants. The price type is a text, so two tenants can hold one key.
/// </summary>
[InformationRegister("tenant_prices", Periodicity = RegisterPeriodicity.Day)]
public sealed class TenantPrice : InformationRecord
{
    [Dimension]
    public Guid Nomenclature { get; set; }

    [Dimension]
    public string PriceType { get; set; } = string.Empty;

    [Resource]
    public decimal Value { get; set; }
}

/// <summary>
/// Goods in stores with totals by day: the balance register of the tests of tenants, with a text
/// dimension too.
/// </summary>
[AccumulationRegister("tenant_stock", TotalsPeriodicity = RegisterPeriodicity.Day)]
public sealed class TenantStockMovement : AccumulationRecord
{
    [Dimension]
    public string Store { get; set; } = string.Empty;

    [Resource]
    public decimal Quantity { get; set; }
}

/// <summary>
/// Goods in groups and elements with a code, numbered by the library: the catalog of the tests
/// of tenants, where every tenant numbers its codes apart.
/// </summary>
[Catalog("tenant_nomenclature", Hierarchy = CatalogHierarchy.GroupsAndElements, CodeLength = 11, Autonumbering = true)]
public sealed class TenantNomenclature : CatalogElement
{
}

/// <summary>
/// Units of measurement: a flat catalog with two predefined elements, which every tenant of the
/// tests of tenants writes its own.
/// </summary>
[Catalog("tenant_units", CodeLength = 3)]
public sealed class TenantUnit : CatalogElement
{
    [Predefined]
    public static TenantUnit Piece => new() { Code = "PCE", Description = "Piece" };

    [Predefined]
    public static TenantUnit Kilogram => new() { Code = "KG", Description = "Kilogram" };
}

/// <summary>
/// Partners of the tests of tenants: the catalog a reference names, whose elements are those of
/// each tenant alone.
/// </summary>
[Catalog("tenant_partners", CodeLength = 9)]
public sealed class TenantPartner : CatalogElement
{
}

/// <summary>
/// Discounts per partner for one day: the register of the tests of tenants whose dimension is a
/// reference, so a tenant finds no element of another behind it.
/// </summary>
[InformationRegister("tenant_discounts", Periodicity = RegisterPeriodicity.Day)]
public sealed class TenantDiscount : InformationRecord
{
    [Dimension]
    public Ref<TenantPartner> Partner { get; set; }

    [Resource]
    public decimal Percent { get; set; }
}
