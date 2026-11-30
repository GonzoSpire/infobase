namespace Infobase.Registers;

/// <summary>Kind of a register: what it stores and how its records are written.</summary>
public enum RegisterKind
{
    /// <summary>Information register: a value per combination of dimensions.</summary>
    Information,

    /// <summary>Accumulation register: movements written by a recorder.</summary>
    Accumulation,
}

/// <summary>Kind of an accumulation register.</summary>
public enum AccumulationRegisterKind
{
    /// <summary>Balance register: movements have a direction and leave a balance per dimensions.</summary>
    Balance,

    /// <summary>Turnover register: movements only add up, there is no balance.</summary>
    Turnover,
}

/// <summary>Write mode of an information register.</summary>
public enum RegisterWriteMode
{
    /// <summary>A written record replaces the stored record with the same key: period and dimensions.</summary>
    Independent,

    /// <summary>Records belong to a recorder; writing its set replaces all records of that recorder.</summary>
    RecorderSubordinate,
}

/// <summary>
/// Periodicity of an information register. The period of a written record is rounded down to
/// the start of the interval, so a combination of dimensions has at most one record per interval.
/// </summary>
public enum RegisterPeriodicity
{
    /// <summary>No period: one record per combination of dimensions.</summary>
    NonPeriodic,

    /// <summary>Period exact to a second.</summary>
    Second,

    /// <summary>Day.</summary>
    Day,

    /// <summary>Week, starting on Monday.</summary>
    Week,

    /// <summary>Decade: days 1 to 10, 11 to 20 and 21 to the end of the month.</summary>
    Decade,

    /// <summary>Month.</summary>
    Month,

    /// <summary>Quarter.</summary>
    Quarter,

    /// <summary>Half of a year.</summary>
    HalfYear,

    /// <summary>Year.</summary>
    Year,
}

/// <summary>Rows of a turnover table: one per recorder, per interval, or one for the whole period.</summary>
public enum TurnoverPeriodicity
{
    /// <summary>One row per dimensions for the whole period.</summary>
    None,

    /// <summary>A row per recorder.</summary>
    Record,

    /// <summary>A row per day.</summary>
    Day,

    /// <summary>A row per week, starting on Monday.</summary>
    Week,

    /// <summary>A row per decade: days 1 to 10, 11 to 20 and 21 to the end of the month.</summary>
    Decade,

    /// <summary>A row per month.</summary>
    Month,

    /// <summary>A row per quarter.</summary>
    Quarter,

    /// <summary>A row per half of a year.</summary>
    HalfYear,

    /// <summary>A row per year.</summary>
    Year,
}

/// <summary>Role of a field of a register record.</summary>
public enum RegisterFieldKind
{
    /// <summary>Dimension: part of the key of a record; the virtual tables group by dimensions.</summary>
    Dimension,

    /// <summary>Resource: the value that balances and turnovers are calculated for.</summary>
    Resource,

    /// <summary>Requisite: additional data of a record that takes no part in calculations.</summary>
    Requisite,
}

/// <summary>Direction of a movement of a balance register.</summary>
public enum MovementType : short
{
    /// <summary>Income: adds to the balance.</summary>
    Income = 1,

    /// <summary>Expense: subtracts from the balance.</summary>
    Expense = 2,
}
