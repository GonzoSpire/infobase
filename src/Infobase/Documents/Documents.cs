namespace Infobase.Documents;

/// <summary>
/// The span cut from the <c>Date</c> of a document, in the zone of the store, within which the
/// numbers of the documents of a kind are unique and numbered, as the periodicity of the number
/// of a document of 1C:Enterprise does.
/// </summary>
public enum NumberPeriodicity
{
    /// <summary>The numbers are unique and numbered across the whole document kind.</summary>
    NonPeriodic = 0,

    /// <summary>Within the day of the date.</summary>
    Day,

    /// <summary>Within the month of the date.</summary>
    Month,

    /// <summary>Within the quarter of the date.</summary>
    Quarter,

    /// <summary>Within the year of the date.</summary>
    Year,
}
