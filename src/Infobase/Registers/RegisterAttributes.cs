namespace Infobase.Registers;

/// <summary>Marks a record class as an information register and names its table.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class InformationRegisterAttribute(string name) : Attribute
{
    /// <summary>
    /// Table name in the schema <c>reg</c>: a lowercase letter, then lowercase letters, digits or
    /// underscores, up to 59 characters. A periodic register with dimensions has an index
    /// <c>ix_&lt;name&gt;_dims</c> too: keep the name to 55 characters, as PostgreSQL cuts an
    /// identifier at 63 bytes.
    /// </summary>
    public string Name { get; } = name;

    /// <summary>Periodicity of the register. Periods of written records are rounded down to it.</summary>
    public RegisterPeriodicity Periodicity { get; init; }

    /// <summary>Write mode of the register. Independent by default.</summary>
    public RegisterWriteMode WriteMode { get; init; }
}

/// <summary>Marks a record class as an accumulation register and names its table.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AccumulationRegisterAttribute(string name) : Attribute
{
    /// <summary>
    /// Table name in the schema <c>reg</c>: a lowercase letter, then lowercase letters, digits or
    /// underscores, up to 59 characters. An accumulation register is always periodic, so with
    /// dimensions it has an index <c>ix_&lt;name&gt;_dims</c>: keep the name to 55 characters, as
    /// PostgreSQL cuts an identifier at 63 bytes.
    /// </summary>
    public string Name { get; } = name;

    /// <summary>Balance or turnover. Balance by default.</summary>
    public AccumulationRegisterKind Kind { get; init; }

    /// <summary>
    /// Periodicity of the intervals of the totals table of a balance register, or
    /// <see cref="RegisterPeriodicity.NonPeriodic"/>, the default, when the register keeps no
    /// totals. The totals carry the balance of every combination of dimensions at the start of
    /// an interval: a write corrects them by the difference of its records, and
    /// <c>RecalculateTotalsAsync</c> builds them.
    /// </summary>
    public RegisterPeriodicity TotalsPeriodicity { get; init; }
}

/// <summary>
/// Base of the attributes that map a property of a record to a column of the table of its
/// register: a dimension, a resource or a requisite.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public abstract class RegisterFieldAttribute : Attribute
{
    /// <summary>Role of the field in the register.</summary>
    public abstract RegisterFieldKind Kind { get; }

    /// <summary>Column name. The snake_case form of the property name by default.</summary>
    public string? ColumnName { get; init; }

    /// <summary>PostgreSQL type of the column. Derived from the type of the property by default.</summary>
    public string? SqlType { get; init; }
}

/// <summary>A dimension of a register: part of the key of a record and the grouping of the virtual tables.</summary>
public sealed class DimensionAttribute : RegisterFieldAttribute
{
    /// <inheritdoc />
    public override RegisterFieldKind Kind => RegisterFieldKind.Dimension;
}

/// <summary>A resource of a register: the value that balances and turnovers are calculated for.</summary>
public sealed class ResourceAttribute : RegisterFieldAttribute
{
    /// <inheritdoc />
    public override RegisterFieldKind Kind => RegisterFieldKind.Resource;
}

/// <summary>A requisite of a register: additional data of a record that takes no part in calculations.</summary>
public sealed class RequisiteAttribute : RegisterFieldAttribute
{
    /// <inheritdoc />
    public override RegisterFieldKind Kind => RegisterFieldKind.Requisite;
}
