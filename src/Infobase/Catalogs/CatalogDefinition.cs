using System.Reflection;

namespace Infobase.Catalogs;

/// <summary>
/// One catalog of a model: its element class, its table, its requisites and the rules of its
/// elements.
/// </summary>
public sealed class CatalogDefinition : IMappedType
{
    private IReadOnlyList<(string PropertyName, string ColumnName, PropertyInfo Property)>? _mappedProperties;

    internal CatalogDefinition(
        Type elementType,
        string name,
        CatalogHierarchy hierarchy,
        Type? ownerType,
        int codeLength,
        int descriptionLength,
        CodeSeries codeSeries,
        bool autonumbering,
        IReadOnlyList<CatalogField> requisites)
    {
        ElementType = elementType;
        Name = name;
        Hierarchy = hierarchy;
        OwnerType = ownerType;
        CodeLength = codeLength;
        DescriptionLength = descriptionLength;
        CodeSeries = codeSeries;
        HasAutonumbering = autonumbering;
        Requisites = requisites;

        var columns = new List<string> { "id" };
        if (HasCode)
        {
            columns.Add("code");
        }

        if (HasDescription)
        {
            columns.Add("description");
        }

        if (IsHierarchical)
        {
            columns.Add("parent");
        }

        if (HasGroups)
        {
            columns.Add("is_group");
        }

        if (IsOwned)
        {
            columns.Add("owner");
        }

        columns.Add("deletion_mark");
        Columns = [.. columns, .. requisites.Select(field => field.ColumnName)];
    }

    /// <summary>Class of the elements of the catalog.</summary>
    public Type ElementType { get; }

    /// <summary>Name of the catalog, which is also the name of its table in the schema <c>cat</c>.</summary>
    public string Name { get; }

    /// <summary>Hierarchy of the catalog.</summary>
    public CatalogHierarchy Hierarchy { get; }

    /// <summary>Class of the elements of the owner of the catalog, or null when the catalog is not owned.</summary>
    public Type? OwnerType { get; }

    /// <summary>
    /// The catalog that owns the elements of this one, or null when the catalog is not owned. The
    /// model sets it when the store is built.
    /// </summary>
    public CatalogDefinition? Owner { get; internal set; }

    /// <summary>Maximum length of the code of an element. Zero: the catalog has no code.</summary>
    public int CodeLength { get; }

    /// <summary>Maximum length of the description of an element. Zero: no description.</summary>
    public int DescriptionLength { get; }

    /// <summary>The scope in which the codes of the catalog are unique.</summary>
    public CodeSeries CodeSeries { get; }

    /// <summary>
    /// Whether the library gives a code to an element written without one: the prefix of the
    /// element and the next number of the code series in all the remaining digits.
    /// </summary>
    public bool HasAutonumbering { get; }

    /// <summary>Whether an element can stand above another.</summary>
    public bool IsHierarchical => Hierarchy != CatalogHierarchy.None;

    /// <summary>Whether the catalog has groups, and only a group can be a parent.</summary>
    public bool HasGroups => Hierarchy == CatalogHierarchy.GroupsAndElements;

    /// <summary>Whether the catalog has an owner.</summary>
    public bool IsOwned => OwnerType is not null;

    /// <summary>Whether the catalog has a code.</summary>
    public bool HasCode => CodeLength > 0;

    /// <summary>Whether the catalog has a description.</summary>
    public bool HasDescription => DescriptionLength > 0;

    /// <summary>Requisites: the data of an element beyond its standard attributes.</summary>
    public IReadOnlyList<CatalogField> Requisites { get; }

    /// <summary>
    /// The columns every statement selects or inserts: the standard ones the catalog stores,
    /// then the requisites.
    /// </summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>The table quoted for SQL, for example <c>"cat"."nomenclature"</c>.</summary>
    public string QuotedTableName => $"{Naming.Quote("cat")}.{Naming.Quote(Name)}";

    Type IMappedType.ClrType => ElementType;

    // The version is no column of the table: the readers answer the version of the row under the name "version".
    private static readonly PropertyInfo VersionProperty = typeof(CatalogElement).GetProperty(nameof(CatalogElement.Version))!;

    IReadOnlyList<(string PropertyName, string ColumnName, PropertyInfo Property)> IMappedType.MappedProperties =>
        _mappedProperties ??=
        [
            (nameof(CatalogElement.Version), "version", VersionProperty),
            .. Requisites.Select(stored => (stored.PropertyName, stored.ColumnName, stored.Property)),
        ];
}
