using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using Infobase.Catalogs;
using Infobase.Registers;

namespace Infobase;

/// <summary>
/// Reads the rows of a query into objects: a column fills the property whose name is the
/// PascalCase form of the column name. Into a record class, an element class or a document
/// class, a column of its table fills the field that stores it, whatever the name of its
/// property: a custom <c>ColumnName</c> reads back. A property without a column keeps its
/// default value.
/// </summary>
internal static class Materializer
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();

    // By record class, element class or document class: the columns of its table follow from the attributes of the class, whatever the store.
    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> FieldColumns = new();

    /// <summary>Reads every row of a reader into a new object.</summary>
    /// <param name="reader">The rows to read.</param>
    /// <param name="register">The register of the rows when they are records, or null for a class of the application.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static Task<List<TRow>> ReadAsync<TRow>(DbDataReader reader, RegisterDefinition? register, CancellationToken cancellationToken) =>
        ReadAsync<TRow>(reader, (IMappedType?)register, cancellationToken);

    /// <summary>Reads every row of a reader into a new object.</summary>
    /// <param name="reader">The rows to read.</param>
    /// <param name="catalog">The catalog of the rows when they are elements, or null for a class of the application.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static Task<List<TRow>> ReadAsync<TRow>(DbDataReader reader, CatalogDefinition? catalog, CancellationToken cancellationToken) =>
        ReadAsync<TRow>(reader, (IMappedType?)catalog, cancellationToken);

    /// <summary>
    /// Reads every row of a reader into a new object.
    /// </summary>
    /// <param name="reader">The rows to read.</param>
    /// <param name="mapped">The register, the catalog or the document kind of the rows when they are records, elements or documents, or null for a class of the application.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static async Task<List<TRow>> ReadAsync<TRow>(DbDataReader reader, IMappedType? mapped, CancellationToken cancellationToken)
    {
        var properties = Properties.GetOrAdd(typeof(TRow), type =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetMethod is { IsPublic: true } && property.SetMethod is { IsPublic: true })
                .ToArray());
        var fields = mapped is null
            ? null
            : FieldColumns.GetOrAdd(mapped.ClrType, _ => mapped.MappedProperties.ToDictionary(field => field.ColumnName, field => field.Property, StringComparer.Ordinal));
        var columns = new List<(int Ordinal, Action<object, object?> Set, Func<DbDataReader, object?> Read)>();
        for (var ordinal = 0; ordinal < reader.FieldCount; ordinal++)
        {
            var name = reader.GetName(ordinal);

            // A column of the register goes to its field, whatever its property is called; any other column goes to the property of its name.
            var property = fields is not null && fields.TryGetValue(name, out var field)
                ? field
                : properties.FirstOrDefault(candidate => Naming.SnakeCase(candidate.Name) == name);
            if (property is not null)
            {
                columns.Add((ordinal, Setter(property), Reader(property.PropertyType, ordinal)));
            }
        }

        if (columns.Count == 0 && reader.FieldCount > 0)
        {
            var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName);
            throw new InvalidOperationException(
                $"'{typeof(TRow).FullName}' has no property that matches a column of the query: {string.Join(", ", names)}.");
        }

        var rows = new List<TRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = Activator.CreateInstance<TRow>();
            foreach (var column in columns)
            {
                column.Set(row!, column.Read(reader));
            }

            rows.Add(row);
        }

        return rows;
    }

    private static Action<object, object?> Setter(PropertyInfo property)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var value = Expression.Parameter(typeof(object), "value");
        return Expression.Lambda<Action<object, object?>>(
                Expression.Call(
                    Expression.Convert(instance, property.DeclaringType!),
                    property.SetMethod!,
                    Expression.Convert(value, property.PropertyType)),
                instance, value)
            .Compile();
    }

    private static Func<DbDataReader, object?> Reader(Type type, int ordinal)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        var read = Typed(underlying ?? type, ordinal);
        // A NULL column reads as null for a nullable value type or a reference type.
        return underlying is not null || !type.IsValueType ? reader => reader.IsDBNull(ordinal) ? null : read(reader) : read;
    }

    private static Func<DbDataReader, object?> Typed(Type type, int ordinal)
    {
        if (type.IsEnum)
        {
            // The column holds the underlying integer of the enumeration.
            var readInteger = Typed(Enum.GetUnderlyingType(type), ordinal);
            return reader => Enum.ToObject(type, readInteger(reader)!);
        }

        if (ReferenceType.ElementOf(type) is not null)
        {
            // The column holds the id of the element the reference names.
            var reader = Expression.Parameter(typeof(DbDataReader), "reader");
            var constructor = type.GetConstructor([typeof(Guid)])!;
            var getId = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetGuid), [typeof(int)])!;
            return Expression.Lambda<Func<DbDataReader, object?>>(
                    Expression.Convert(
                        Expression.New(constructor, Expression.Call(reader, getId, Expression.Constant(ordinal))),
                        typeof(object)),
                    reader)
                .Compile();
        }

        return type == typeof(Guid) ? reader => reader.GetGuid(ordinal)
            : type == typeof(string) ? reader => reader.GetString(ordinal)
        : type == typeof(bool) ? reader => reader.GetBoolean(ordinal)
        : type == typeof(short) ? reader => reader.GetInt16(ordinal)
        : type == typeof(int) ? reader => reader.GetInt32(ordinal)
        : type == typeof(long) ? reader => reader.GetInt64(ordinal)
        : type == typeof(float) ? reader => reader.GetFloat(ordinal)
        : type == typeof(double) ? reader => reader.GetDouble(ordinal)
        : type == typeof(decimal) ? reader => reader.GetDecimal(ordinal)
        : type == typeof(DateTimeOffset) ? reader => reader.GetFieldValue<DateTimeOffset>(ordinal)
        : type == typeof(DateTime) ? reader => reader.GetFieldValue<DateTime>(ordinal)
        : type == typeof(DateOnly) ? reader => reader.GetFieldValue<DateOnly>(ordinal)
        : throw new NotSupportedException($"The type '{type.Name}' cannot be read from a column of a query of a register or of a catalog.");
    }
}
