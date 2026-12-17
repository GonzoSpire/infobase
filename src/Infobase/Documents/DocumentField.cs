using System.Reflection;

namespace Infobase.Documents;

/// <summary>A requisite of a document, mapped to a column of the table of the document kind.</summary>
public sealed class DocumentField
{
    internal DocumentField(PropertyInfo property, string columnName, string sqlType, Type? reference)
    {
        Property = property;
        ColumnName = columnName;
        SqlType = sqlType;
        Reference = reference;
    }

    /// <summary>Name of the property of the document class.</summary>
    public string PropertyName => Property.Name;

    /// <summary>
    /// The element class of a catalog or the document class of a document kind the requisite
    /// refers to, or null when the requisite is no reference: its type is <see cref="Ref{TElement}"/>,
    /// which stores the id of an element or of a document.
    /// </summary>
    public Type? Reference { get; }

    /// <summary>Name of the column.</summary>
    public string ColumnName { get; }

    /// <summary>PostgreSQL type of the column.</summary>
    public string SqlType { get; }

    /// <summary>Type of the property of the document class.</summary>
    public Type ClrType => Property.PropertyType;

    /// <summary>The column quoted for SQL, for example <c>"note"</c>.</summary>
    public string QuotedColumnName => Naming.Quote(ColumnName);

    internal PropertyInfo Property { get; }
}
