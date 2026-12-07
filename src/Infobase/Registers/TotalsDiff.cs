using System.Globalization;

namespace Infobase.Registers;

/// <summary>
/// A row of the totals table that a write changes: the interval, the combination of dimensions
/// and the difference per resource.
/// </summary>
internal sealed record TotalsRowChange(DateTimeOffset Period, IReadOnlyList<object?> Dimensions, IReadOnlyList<object?> Deltas);

/// <summary>
/// What a write changes in the totals of a register: the difference between the records of the
/// set and the stored records of the recorder, per combination of dimensions and period, carried
/// to the start of every interval after the period up to the horizon of the totals.
/// </summary>
internal static class TotalsDiff
{
    /// <summary>
    /// The rows of the totals table that a write changes, ordered by interval and by dimensions
    /// so that two writes take the same rows in the same order.
    /// </summary>
    /// <param name="register">The register that keeps the totals; its periodicity of totals gives the intervals.</param>
    /// <param name="zone">The time zone of the store as PostgreSQL keeps it, in which the intervals start.</param>
    /// <param name="stored">The records of the recorder as they are stored.</param>
    /// <param name="written">The records of the set, prepared.</param>
    /// <param name="horizon">The latest start of an interval the totals cover.</param>
    public static List<TotalsRowChange> Rows(
        RegisterDefinition register,
        RegisterZone zone,
        IReadOnlyList<InformationRecord> stored,
        IReadOnlyList<InformationRecord> written,
        DateTimeOffset horizon)
    {
        var changes = new Dictionary<string, Sum>(StringComparer.Ordinal);
        Add(register, changes, stored, -1);
        Add(register, changes, written, 1);

        // A movement changes the balance of every interval that starts after it, and of no other.
        var periodicity = register.TotalsPeriodicity!.Value;
        var rows = new Dictionary<string, Sum>(StringComparer.Ordinal);
        foreach (var change in changes.Values.Where(change => !change.IsZero()))
        {
            // No interval follows the last one of the clock: a record there is carried nowhere, whatever the horizon.
            var interval = RegisterPeriod.Next(periodicity, RegisterPeriod.Normalize(periodicity, change.Period, zone), zone);
            while (interval is { } within && within <= horizon)
            {
                Add(register, rows, within, change.Dimensions, change);
                interval = RegisterPeriod.Next(periodicity, within, zone);
            }
        }

        return rows.Values
            .Where(row => !row.IsZero())
            .OrderBy(row => row.Period)
            .ThenBy(row => row.Dimensions, DimensionsComparer.Instance)
            .Select(row => new TotalsRowChange(row.Period, row.Dimensions, Deltas(register, row)))
            .ToList();
    }

    /// <summary>Adds the signed resources of records to the change of their combination and period.</summary>
    private static void Add(
        RegisterDefinition register,
        Dictionary<string, Sum> changes,
        IReadOnlyList<InformationRecord> records,
        int sign)
    {
        var resources = register.Resources;
        foreach (var record in records)
        {
            var direction = ((AccumulationRecord)record).Movement == MovementType.Income ? sign : -sign;
            var dimensions = register.Dimensions.Select(field => field.Property.GetValue(record)).ToArray();
            var key = Key(dimensions, record.Period);
            if (!changes.TryGetValue(key, out var change))
            {
                change = new Sum(dimensions, record.Period, resources.Count);
                changes.Add(key, change);
            }

            for (var index = 0; index < resources.Count; index++)
            {
                var value = resources[index].Property.GetValue(record);
                if (value is null)
                {
                    continue;
                }

                // The exact types add up exactly, as a sum does in PostgreSQL; the floating ones add up in double.
                if (resources[index].ClrType == typeof(float) || resources[index].ClrType == typeof(double))
                {
                    change.Floating[index] += direction * Convert.ToDouble(value, CultureInfo.InvariantCulture);
                }
                else
                {
                    change.Exact[index] += direction * Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                }
            }
        }
    }

    /// <summary>Adds a change to the row of an interval, which stands for one combination of dimensions.</summary>
    private static void Add(RegisterDefinition register, Dictionary<string, Sum> rows, DateTimeOffset interval, object?[] dimensions, Sum change)
    {
        var key = Key(dimensions, interval);
        if (!rows.TryGetValue(key, out var row))
        {
            row = new Sum(dimensions, interval, register.Resources.Count);
            rows.Add(key, row);
        }

        for (var index = 0; index < register.Resources.Count; index++)
        {
            row.Exact[index] += change.Exact[index];
            row.Floating[index] += change.Floating[index];
        }
    }

    private static object?[] Deltas(RegisterDefinition register, Sum row) =>
        register.Resources
            .Select((field, index) => field.ClrType == typeof(float) || field.ClrType == typeof(double)
                ? (object?)row.Floating[index]
                : row.Exact[index])
            .ToArray();

    private static string Key(object?[] dimensions, DateTimeOffset period) =>
        period.UtcTicks.ToString(CultureInfo.InvariantCulture)
            + string.Join("\u001f", dimensions.Select(value => value is null
                ? "\0"
                : value.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture)));

    /// <summary>The difference of the resources of one combination of dimensions, by the type of each resource.</summary>
    private sealed class Sum(object?[] dimensions, DateTimeOffset period, int resources)
    {
        public object?[] Dimensions { get; } = dimensions;

        public DateTimeOffset Period { get; } = period;

        public decimal[] Exact { get; } = new decimal[resources];

        public double[] Floating { get; } = new double[resources];

        public bool IsZero() => Exact.All(value => value == 0m) && Floating.All(value => value == 0d);
    }

    /// <summary>Orders combinations of dimensions by their values, column by column: the order does not depend on the culture.</summary>
    private sealed class DimensionsComparer : IComparer<IReadOnlyList<object?>>
    {
        public static readonly DimensionsComparer Instance = new();

        public int Compare(IReadOnlyList<object?>? left, IReadOnlyList<object?>? right)
        {
            for (var index = 0; index < left!.Count; index++)
            {
                if (left[index] is string leftText && right![index] is string rightText)
                {
                    var text = string.CompareOrdinal(leftText, rightText);
                    if (text != 0)
                    {
                        return text;
                    }

                    continue;
                }

                var order = Comparer<object>.Default.Compare(left[index], right![index]);
                if (order != 0)
                {
                    return order;
                }
            }

            return 0;
        }
    }
}
