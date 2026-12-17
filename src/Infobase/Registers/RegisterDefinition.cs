using System.Reflection;

namespace Infobase.Registers;

/// <summary>
/// One register of a model: its record class, its table, its fields and the rules of its records.
/// </summary>
public sealed class RegisterDefinition : IMappedType
{
    private IReadOnlyList<(string PropertyName, string ColumnName, PropertyInfo Property)>? _mappedProperties;

    private readonly IReadOnlyList<string> _keyColumns;

    internal RegisterDefinition(
        Type recordType,
        string name,
        AccumulationRegisterKind? accumulationKind,
        RegisterPeriodicity periodicity,
        RegisterWriteMode writeMode,
        RegisterPeriodicity? totalsPeriodicity,
        IReadOnlyList<RegisterField> dimensions,
        IReadOnlyList<RegisterField> resources,
        IReadOnlyList<RegisterField> requisites,
        IReadOnlyList<Type> recorderTypes)
    {
        RecordType = recordType;
        Name = name;
        AccumulationKind = accumulationKind;
        Periodicity = periodicity;
        WriteMode = writeMode;
        TotalsPeriodicity = totalsPeriodicity;
        Dimensions = dimensions;
        Resources = resources;
        Requisites = requisites;
        RecorderTypes = recorderTypes;
        Fields = [.. dimensions, .. resources, .. requisites];
        _keyColumns = HasRecorder
            ? ["recorder", "line_number"]
            : IsPeriodic ? ["period", .. dimensions.Select(field => field.ColumnName)] : [.. dimensions.Select(field => field.ColumnName)];
    }

    /// <summary>Class of the records of the register.</summary>
    public Type RecordType { get; }

    /// <summary>Name of the register, which is also the name of its table in the schema <c>reg</c>.</summary>
    public string Name { get; }

    /// <summary>Information or accumulation.</summary>
    public RegisterKind Kind => AccumulationKind is null ? RegisterKind.Information : RegisterKind.Accumulation;

    /// <summary>Balance or turnover. Null for an information register.</summary>
    public AccumulationRegisterKind? AccumulationKind { get; }

    /// <summary>
    /// Periodicity of the records. An accumulation register has the periods of its recorders,
    /// exact to a second.
    /// </summary>
    public RegisterPeriodicity Periodicity { get; }

    /// <summary>Write mode. An accumulation register is always subordinate to a recorder.</summary>
    public RegisterWriteMode WriteMode { get; }

    /// <summary>
    /// Periodicity of the intervals of the totals table, or null when the register keeps no
    /// totals. Only a balance register can keep them.
    /// </summary>
    public RegisterPeriodicity? TotalsPeriodicity { get; }

    /// <summary>Whether the register keeps a totals table.</summary>
    public bool HasTotals => TotalsPeriodicity is not null;

    /// <summary>Whether the table has a period column.</summary>
    public bool IsPeriodic => Kind == RegisterKind.Accumulation || Periodicity != RegisterPeriodicity.NonPeriodic;

    /// <summary>Whether the records of the register belong to a recorder.</summary>
    public bool HasRecorder => Kind == RegisterKind.Accumulation || WriteMode == RegisterWriteMode.RecorderSubordinate;

    /// <summary>Whether the table has a column with the direction of the movement.</summary>
    public bool HasMovement => AccumulationKind == AccumulationRegisterKind.Balance;

    /// <summary>
    /// The document classes the attribute of the register names as its recorders, in their order.
    /// The model checks that each is a document kind of the store.
    /// </summary>
    public IReadOnlyList<Type> RecorderTypes { get; }

    /// <summary>
    /// The document kinds which declare the register among their recorders, as the model knows
    /// them: the documents of which may write the register, and whose posting, unposting, delete
    /// and deletion mark go through it. The model sets it when the store is built; empty when the
    /// register declares none, and then its recorder is any id.
    /// </summary>
    public IReadOnlyList<Documents.DocumentDefinition> Recorders { get; internal set; } = [];

    /// <summary>Dimensions: the key of a record and the grouping of the virtual tables.</summary>
    public IReadOnlyList<RegisterField> Dimensions { get; }

    /// <summary>Resources: the values that balances and turnovers are calculated for.</summary>
    public IReadOnlyList<RegisterField> Resources { get; }

    /// <summary>Requisites: additional data of a record that takes no part in calculations.</summary>
    public IReadOnlyList<RegisterField> Requisites { get; }

    /// <summary>All fields: dimensions, then resources, then requisites.</summary>
    public IReadOnlyList<RegisterField> Fields { get; }

    /// <summary>
    /// The column of the tenant of the store, which every key of the register starts with; null
    /// when the store keeps no tenants. The model sets it when the store is built.
    /// </summary>
    public string? TenantColumn { get; internal set; }

    /// <summary>
    /// Columns of the primary key of the table: the tenant of the store when it keeps tenants,
    /// then the recorder and the line number for a register subordinate to a recorder, otherwise
    /// the period (of a periodic register) and the dimensions.
    /// </summary>
    public IReadOnlyList<string> KeyColumns => TenantColumn is null ? _keyColumns : [TenantColumn, .. _keyColumns];

    /// <summary>The table quoted for SQL, for example <c>"reg"."prices"</c>.</summary>
    public string QuotedTableName => $"{Naming.Quote("reg")}.{Naming.Quote(Name)}";

    /// <summary>
    /// The totals table quoted for SQL, for example <c>"reg"."stock_totals"</c>. Only for a
    /// register that keeps totals.
    /// </summary>
    public string QuotedTotalsTableName => $"{Naming.Quote("reg")}.{Naming.Quote(Name + "_totals")}";

    Type IMappedType.ClrType => RecordType;

    IReadOnlyList<(string PropertyName, string ColumnName, PropertyInfo Property)> IMappedType.MappedProperties =>
        _mappedProperties ??= Fields.Select(stored => (stored.PropertyName, stored.ColumnName, stored.Property)).ToArray();
}
