using System.Reflection;

namespace Infobase.Registers;

/// <summary>A field of a record of a register, mapped to a column of the table of the register.</summary>
public sealed class RegisterField
{
    internal RegisterField(RegisterFieldKind kind, PropertyInfo property, string columnName, string sqlType, bool isNullable)
    {
        Kind = kind;
        Property = property;
        ColumnName = columnName;
        SqlType = sqlType;
        IsNullable = isNullable;
    }

    /// <summary>Role of the field in the register.</summary>
    public RegisterFieldKind Kind { get; }

    /// <summary>Name of the property of the record class.</summary>
    public string PropertyName => Property.Name;

    /// <summary>Name of the column.</summary>
    public string ColumnName { get; }

    /// <summary>PostgreSQL type of the column.</summary>
    public string SqlType { get; }

    /// <summary>Whether the column can hold NULL.</summary>
    public bool IsNullable { get; }

    /// <summary>Type of the property of the record class.</summary>
    public Type ClrType => Property.PropertyType;

    /// <summary>The column quoted for SQL, for example <c>"price_type"</c>.</summary>
    public string QuotedColumnName => Naming.Quote(ColumnName);

    internal PropertyInfo Property { get; }
}
