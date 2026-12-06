namespace Infobase.Registers;

/// <summary>
/// Base class of a record of an information register. The period, the recorder and the line
/// number are stored by every register the same way.
/// </summary>
public abstract class InformationRecord
{
    /// <summary>
    /// Period of the record. A register without periodicity does not store it; a register with
    /// periodicity rounds it down to the start of the interval when the record is written.
    /// A periodic information register refuses a record left at the default of
    /// <see cref="DateTimeOffset"/>, which means no period; an accumulation register takes the
    /// period of the set for all its records.
    /// </summary>
    public DateTimeOffset Period { get; set; }

    /// <summary>Recorder that owns the record. Only registers subordinate to a recorder store it.</summary>
    public Guid? Recorder { get; set; }

    /// <summary>Line number of the record in the set of its recorder. Assigned when the set is written.</summary>
    public int LineNumber { get; set; }
}

/// <summary>Base class of a record of an accumulation register.</summary>
public abstract class AccumulationRecord : InformationRecord
{
    /// <summary>Direction of the movement. Only balance registers store it.</summary>
    public MovementType Movement { get; set; }
}
