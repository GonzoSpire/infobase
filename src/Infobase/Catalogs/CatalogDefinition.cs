using System.Reflection;

namespace Infobase.Catalogs;

/// <summary>
/// One catalog of a model: its element class, its table, its requisites, its predefined
/// elements and the rules of its elements.
/// </summary>
public sealed class CatalogDefinition : IObjectType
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
        IReadOnlyList<CatalogField> requisites,
        IReadOnlyList<PredefinedElement> predefined)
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
        Predefined = predefined;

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

        // The table of every catalog has the column, so that declarations can come later: the statements of a catalog name it from its first declaration on.
        if (HasPredefined)
        {
            columns.Add("predefined");
        }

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
    /// The predefined elements the element class declares, by static properties marked with
    /// <see cref="PredefinedAttribute"/>, in the order of their declaration.
    /// </summary>
    public IReadOnlyList<PredefinedElement> Predefined { get; }

    /// <summary>Whether the catalog declares predefined elements, and so stores their names.</summary>
    public bool HasPredefined => Predefined.Count > 0;

    /// <summary>
    /// The columns every statement selects or inserts: the standard ones the catalog stores,
    /// the name of a predefined element among them from the first declaration on, then the
    /// requisites.
    /// </summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>The table quoted for SQL, for example <c>"cat"."nomenclature"</c>.</summary>
    public string QuotedTableName => $"{Naming.Quote("cat")}.{Naming.Quote(Name)}";

    string IObjectType.TypeName => "catalog";

    string IObjectType.Noun => "element";

    // The order of the rows of a catalog: by code, else by description, else by id; the id ends a tie.
    // A row without a code, which only a group can be, comes first, by its description: it sorts as if its code were empty.
    string IObjectType.Order
    {
        get
        {
            if (!HasCode)
            {
                return HasDescription ? "\"description\", \"id\"" : "\"id\"";
            }

            if (HasGroups)
            {
                return $"COALESCE(\"code\", ''){(HasDescription ? ", \"description\"" : string.Empty)}, \"id\"";
            }

            return "\"code\", \"id\"";
        }
    }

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
