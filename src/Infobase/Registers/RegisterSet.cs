using System.Linq.Expressions;

namespace Infobase.Registers;

/// <summary>A set of records of one register written in one call, like a record set of 1C:Enterprise.</summary>
/// <typeparam name="T">Record class of the register.</typeparam>
public sealed class RegisterSet<T>
    where T : InformationRecord
{
    /// <summary>Records of the set. They are written in this order; line numbers start from 1.</summary>
    public List<T> Records { get; } = [];

    /// <summary>Recorder that owns the set. Required for registers subordinate to a recorder.</summary>
    public Guid? Recorder { get; set; }

    /// <summary>
    /// Period of the set. An accumulation register has one period for all its records, so it is
    /// taken from here, and a set with records needs it; an information register takes the period
    /// of every record, and a period set here is refused.
    /// </summary>
    public DateTimeOffset Period { get; set; }

    /// <summary>
    /// Condition on the fields of the record. Only for an information register with independent
    /// write mode: the stored records that match it are deleted before the records of the set
    /// are written.
    /// </summary>
    public Expression<Func<T, bool>>? Filter { get; set; }
}
