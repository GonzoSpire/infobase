using System.Reflection;

namespace Infobase.Catalogs;

/// <summary>A requisite of an element of a catalog, mapped to a column of the table of the catalog.</summary>
public sealed class CatalogField
{
    internal CatalogField(PropertyInfo property, string columnName, string sqlType)
    {
        Property = property;
        ColumnName = columnName;
        SqlType = sqlType;
    }

    /// <summary>Name of the property of the element class.</summary>
    public string PropertyName => Property.Name;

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
