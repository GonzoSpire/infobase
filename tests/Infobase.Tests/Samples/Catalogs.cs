using Infobase.Catalogs;

namespace Infobase.Tests.Samples;

/// <summary>Goods in groups and elements, with a code of 11 characters.</summary>
[Catalog("nomenclature", Hierarchy = CatalogHierarchy.GroupsAndElements, CodeLength = 11)]
public sealed class Nomenclature : CatalogElement
{
    [Requisite]
    public string? Article { get; set; }

    [Requisite]
    public Guid DefaultUnit { get; set; }

    [Requisite]
    public bool Service { get; set; }
}

/// <summary>
/// Units of goods: owned by the nomenclature, with a code of 5 characters unique within the
/// owner, and numbered by the library: a unit written without a code gets the next one of its owner.
/// </summary>
[Catalog("units", Owner = typeof(Nomenclature), CodeLength = 5, CodeSeries = CodeSeries.WithinOwner, Autonumbering = true)]
public sealed class Unit : CatalogElement
{
    [Requisite]
    public decimal Factor { get; set; }
}

/// <summary>Warehouses: a flat catalog numbered by the library across the whole catalog, with a code of 6 characters.</summary>
[Catalog("warehouses", CodeLength = 6, Autonumbering = true)]
public sealed class Warehouse : CatalogElement
{
}

/// <summary>Divisions in groups and elements, numbered by the library: a group written without a code gets one too.</summary>
[Catalog("divisions", Hierarchy = CatalogHierarchy.GroupsAndElements, CodeLength = 4, Autonumbering = true)]
public sealed class Division : CatalogElement
{
}

/// <summary>Projects in a hierarchy of elements, numbered by the library within the parent, where the root is one series.</summary>
[Catalog("projects", Hierarchy = CatalogHierarchy.Elements, CodeLength = 6, CodeSeries = CodeSeries.WithinParent, Autonumbering = true)]
public sealed class Project : CatalogElement
{
}

/// <summary>Packages of a unit: owned by the units, two levels under the nomenclature.</summary>
[Catalog("packages", Owner = typeof(Unit))]
public sealed class Package : CatalogElement
{
    [Requisite]
    public int Pieces { get; set; }
}

/// <summary>Jobs in a hierarchy of elements: an element can be the parent of another, and a code is unique within the parent.</summary>
[Catalog("jobs", Hierarchy = CatalogHierarchy.Elements, CodeLength = 8, CodeSeries = CodeSeries.WithinParent)]
public sealed class Job : CatalogElement
{
    [Requisite]
    public DateOnly? Due { get; set; }
}

/// <summary>Countries: a flat catalog with a description alone.</summary>
[Catalog("countries")]
public sealed class Country : CatalogElement
{
}

/// <summary>Partners: a flat catalog with a code and a requisite stored under a name of its own.</summary>
[Catalog("partners", CodeLength = 9)]
public sealed class Partner : CatalogElement
{
    [Requisite(ColumnName = "manager_id")]
    public Guid Lead { get; set; }
}

/// <summary>Contracts of partners: owned by the partners and in groups and elements, with a code unique within the owner.</summary>
[Catalog("contracts", Owner = typeof(Partner), Hierarchy = CatalogHierarchy.GroupsAndElements, CodeLength = 7, CodeSeries = CodeSeries.WithinOwner)]
public sealed class Contract : CatalogElement
{
    [Requisite]
    public DateOnly Signed { get; set; }
}

/// <summary>What an offer is about: a fixed set of values.</summary>
public enum OfferKind
{
    Goods,
    Work,
    Service,
}

/// <summary>How an offer is delivered: a fixed set of values over a short.</summary>
public enum DeliveryWay : short
{
    Pickup,
    Courier,
}

/// <summary>Offers of partners: a flat catalog whose requisites are enumerations, one of them nullable.</summary>
[Catalog("offers", CodeLength = 9)]
public sealed class Offer : CatalogElement
{
    [Requisite]
    public OfferKind Kind { get; set; }

    [Requisite]
    public DeliveryWay? Delivery { get; set; }
}

/// <summary>
/// Currencies: a flat catalog with a code of 3 characters and two predefined elements, declared
/// in the class and written where they are absent.
/// </summary>
[Catalog("currencies", CodeLength = 3)]
public sealed class Currency : CatalogElement
{
    [Predefined]
    public static Currency Usd => new() { Code = "USD", Description = "US dollar" };

    [Predefined]
    public static Currency Eur => new() { Code = "EUR", Description = "Euro" };
}

/// <summary>
/// Categories in groups and elements, with a code of 4 characters: a predefined group and a
/// predefined element under it.
/// </summary>
[Catalog("categories", Hierarchy = CatalogHierarchy.GroupsAndElements, CodeLength = 4)]
public sealed class Category : CatalogElement
{
    [Predefined]
    public static Category Office => new() { IsGroup = true, Description = "Office" };

    [Predefined(Parent = nameof(Office))]
    public static Category Paper => new() { Code = "0001", Description = "Paper" };
}

/// <summary>
/// Vehicles: a flat catalog with a code of 5 characters and a predefined element, which owns a
/// predefined wheel.
/// </summary>
[Catalog("vehicles", CodeLength = 5)]
public sealed class Vehicle : CatalogElement
{
    [Requisite]
    public int Axes { get; set; }

    [Predefined]
    public static Vehicle Truck => new() { Code = "TRUCK", Description = "Truck", Axes = 3 };
}

/// <summary>
/// Wheels of a vehicle: owned by the vehicles, with a code of 4 characters unique within the
/// owner and numbered by the library, and a predefined wheel of the truck declared without a code.
/// </summary>
[Catalog("wheels", Owner = typeof(Vehicle), CodeLength = 4, CodeSeries = CodeSeries.WithinOwner, Autonumbering = true)]
public sealed class Wheel : CatalogElement
{
    [Predefined(Owner = nameof(Vehicle.Truck))]
    public static Wheel Front => new() { Description = "Front" };
}
