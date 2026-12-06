using System.Reflection;

namespace Infobase.Catalogs;

/// <summary>A requisite of an element of a catalog, mapped to a column of the table of the catalog.</summary>
public sealed class CatalogField
{
    internal CatalogField(PropertyInfo property, string columnName, string sqlType, Type? reference)
    {
        Property = property;
        ColumnName = columnName;
        SqlType = sqlType;
        Reference = reference;
    }

    /// <summary>Name of the property of the element class.</summary>
    public string PropertyName => Property.Name;

    /// <summary>
    /// The element class of the catalog the requisite refers to, or null when the requisite is no
    /// reference: its type is <see cref="Ref{TElement}"/>, which stores the id of an element.
    /// </summary>
    public Type? Reference { get; }

    /// <summary>Name of the column.</summary>
    public string ColumnName { get; }

    /// <summary>PostgreSQL type of the column.</summary>
    public string SqlType { get; }

    /// <summary>Type of the property of the element class.</summary>
    public Type ClrType => Property.PropertyType;

    /// <summary>The column quoted for SQL, for example <c>"article"</c>.</summary>
    public string QuotedColumnName => Naming.Quote(ColumnName);

    internal PropertyInfo Property { get; }
}
