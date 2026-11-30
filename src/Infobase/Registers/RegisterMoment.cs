namespace Infobase.Registers;

/// <summary>
/// The moment on which a slice or a balance is built. A record with a period exactly equal to
/// the moment belongs to it (<see cref="At"/>) or not (<see cref="StartOf"/>, a boundary).
/// </summary>
/// <param name="Value">The moment.</param>
/// <param name="IsBoundary">Whether records with the period equal to the moment are left after it.</param>
public readonly record struct RegisterMoment(DateTimeOffset Value, bool IsBoundary)
{
    /// <summary>The moment includes the records with a period equal to it.</summary>
    public static RegisterMoment At(DateTimeOffset moment) => new(moment, IsBoundary: false);

    /// <summary>
    /// The moment is a boundary: the records with a period equal to it come after it. As in
    /// 1C:Enterprise, a date without time means the start of that day.
    /// </summary>
    public static RegisterMoment StartOf(DateTimeOffset boundary) => new(boundary, IsBoundary: true);

    /// <summary>As in 1C:Enterprise: a date without time is the start of that day, a date with time is a moment.</summary>
    public static implicit operator RegisterMoment(DateTimeOffset value) =>
        value.TimeOfDay == TimeSpan.Zero ? StartOf(value) : At(value);
}
