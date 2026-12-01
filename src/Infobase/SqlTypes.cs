namespace Infobase;

/// <summary>PostgreSQL types of the columns of the tables of the registers and of the catalogs.</summary>
internal static class SqlTypes
{
    /// <summary>The PostgreSQL type for the type of a property of a record or of an element.</summary>
    public static string FromClr(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t == typeof(Guid) ? "uuid"
            : t == typeof(string) ? "text"
            : t == typeof(bool) ? "boolean"
            : t == typeof(short) ? "smallint"
            : t == typeof(int) ? "integer"
            : t == typeof(long) ? "bigint"
            : t == typeof(float) ? "real"
            : t == typeof(double) ? "double precision"
            : t == typeof(decimal) ? "numeric"
            : t == typeof(DateTimeOffset) || t == typeof(DateTime) ? "timestamptz"
            : t == typeof(DateOnly) ? "date"
            : throw new NotSupportedException(
                $"The type '{type.Name}' is not supported for a field of a record or of an element. Use Guid, string, bool, "
                + "short, int, long, float, double, decimal, DateTimeOffset, DateTime or DateOnly.");
    }
}
