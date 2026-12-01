namespace Infobase;

/// <summary>
/// Base of the attributes that map a property of a class of the model to a column of its table:
/// a field of a record of a register, or a requisite of an element of a catalog.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public abstract class FieldAttribute : Attribute
{
    /// <summary>Column name. The snake_case form of the property name by default.</summary>
    public string? ColumnName { get; init; }

    /// <summary>PostgreSQL type of the column. Derived from the type of the property by default.</summary>
    public string? SqlType { get; init; }
}
