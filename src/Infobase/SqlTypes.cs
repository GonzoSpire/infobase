namespace Infobase;

/// <summary>PostgreSQL types of the columns of the tables of the registers, of the catalogs and of the document kinds.</summary>
internal static class SqlTypes
{
    /// <summary>The PostgreSQL type for the type of a property of a record, of an element or of a document.</summary>
    public static string FromClr(Type type)
    {
        var declared = Nullable.GetUnderlyingType(type) ?? type;

        // PostgreSQL has no type for an enumeration: it is stored as its underlying integer. A reference is the id of an element, a uuid.
        var t = declared.IsEnum
            ? Enum.GetUnderlyingType(declared)
            : ReferenceType.ElementOf(declared) is not null ? typeof(Guid) : declared;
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
                $"The type '{declared.Name}' is not supported for a field of a record or of an element. Use Guid, string, bool, "
                + "short, int, long, float, double, decimal, DateTimeOffset, DateTime or DateOnly, or an enumeration of short, int or long.");
    }
}
