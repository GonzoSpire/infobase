using System.Reflection;

namespace Infobase;

/// <summary>
/// A class of the model whose marked properties are stored in the columns of a table: a record
/// class of a register, or an element class of a catalog.
/// </summary>
internal interface IMappedType
{
    /// <summary>The class of the model.</summary>
    Type ClrType { get; }

    /// <summary>
    /// Its marked properties: the name of each, the column that stores it and the property itself.
    /// </summary>
    IReadOnlyList<(string PropertyName, string ColumnName, PropertyInfo Property)> MappedProperties { get; }
}

/// <summary>A property of a class of the model with the column that stores it.</summary>
internal sealed record MappedColumn(
    PropertyInfo Property,
    string ColumnName,
    string SqlType,
    bool IsNullable,
    FieldAttribute Attribute)
{
    /// <summary>
    /// Reads the field attribute of a property: the column it maps to, the PostgreSQL type of the
    /// column, and whether the column can hold NULL by the type of the property.
    /// </summary>
    /// <param name="property">The marked property.</param>
    /// <param name="standardColumns">The columns that every table of the area uses for its own columns.</param>
    /// <param name="everyTable">How a message names them, like "every register table".</param>
    /// <exception cref="InvalidOperationException">
    /// The property is not a public property with a public getter and setter, carries more than
    /// one field attribute, or maps to a standard column.
    /// </exception>
    public static MappedColumn Of(PropertyInfo property, HashSet<string> standardColumns, string everyTable)
    {
        if (property.GetMethod is not { IsPublic: true } || property.SetMethod is not { IsPublic: true })
        {
            throw new InvalidOperationException(
                $"The field '{property.Name}' must be a public property with a public getter and setter.");
        }

        // A property with two roles would be two columns of one table, or one column under two names.
        var marked = property.GetCustomAttributes<FieldAttribute>(inherit: false).ToArray();
        if (marked.Length != 1)
        {
            throw new InvalidOperationException(
                $"The field '{property.Name}' is marked with {marked.Length} field attributes: a property is one field, with one role.");
        }

        var attribute = marked[0];
        var columnName = attribute.ColumnName ?? Naming.SnakeCase(property.Name);
        if (standardColumns.Contains(columnName))
        {
            throw new InvalidOperationException(
                $"The field '{property.Name}' maps to the column '{columnName}', which {everyTable} uses for its own columns.");
        }

        var type = property.PropertyType;
        return new MappedColumn(
            property,
            columnName,
            attribute.SqlType ?? SqlTypes.FromClr(type),
            Nullable.GetUnderlyingType(type) is not null || !type.IsValueType,
            attribute);
    }
}
