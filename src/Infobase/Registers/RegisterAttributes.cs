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

    /// <summary>
    /// The document classes whose documents write the register, as the list of recorders of a
    /// register of 1C:Enterprise does. A register which declares some takes a stored document of
    /// one of them for the recorder of a set, in a store that checks references; one which
    /// declares none takes any id. A register with independent write mode has no recorder and
    /// declares none.
    /// </summary>
    public Type[] Recorders { get; init; } = [];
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
    /// The document classes whose documents write the register, as the list of recorders of a
    /// register of 1C:Enterprise does. In a store that checks references a set of the register is
    /// refused when its recorder names no stored document of one of them; a register which
    /// declares none takes any id.
    /// </summary>
    public Type[] Recorders { get; init; } = [];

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
/// Base of the attributes that give a property of a record its role in the register and map it
/// to a column of the table of the register: a dimension or a resource. A requisite is
/// <see cref="RequisiteAttribute"/>, which a record and an element share.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public abstract class RegisterFieldAttribute : FieldAttribute
{
    /// <summary>Role of the field in the register.</summary>
    public abstract RegisterFieldKind Kind { get; }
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
