using System.Globalization;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace Infobase;

/// <summary>SQL text with its parameters, ready to run on PostgreSQL.</summary>
public sealed class SqlStatement
{
    internal SqlStatement(string text, IReadOnlyList<NpgsqlParameter> parameters)
    {
        Text = text;
        Parameters = parameters;
    }

    /// <summary>The SQL text. Parameters are referenced by name, like <c>@p0</c>.</summary>
    public string Text { get; }

    /// <summary>The parameters of the text.</summary>
    public IReadOnlyList<NpgsqlParameter> Parameters { get; }

    /// <summary>A command on an open connection, or in its transaction when there is one.</summary>
    public NpgsqlCommand ToCommand(NpgsqlConnection connection, NpgsqlTransaction? transaction = null)
    {
        var command = new NpgsqlCommand(Text, connection, transaction);
        foreach (var parameter in Parameters)
        {
            command.Parameters.Add(parameter.Clone());
        }

        return command;
    }
}

/// <summary>
/// Builds a <see cref="SqlStatement"/> piece by piece; every parameter gets the next free name.
/// </summary>
internal sealed class SqlText
{
    private readonly StringBuilder _sql = new();
    private readonly List<NpgsqlParameter> _parameters = [];

    public SqlText Append(string text)
    {
        _sql.Append(text);
        return this;
    }

    public SqlText Append(char character)
    {
        _sql.Append(character);
        return this;
    }

    public SqlText AppendLine(string text = "")
    {
        _sql.Append(text).Append('\n');
        return this;
    }

    /// <summary>Adds a parameter with the next free name and answers the reference to it.</summary>
    public string Param(object? value)
    {
        var name = NextName();
        _parameters.Add(new NpgsqlParameter(name, value is null or DBNull ? DBNull.Value : Converted(value)));
        return name;
    }

    /// <summary>
    /// Adds an array as a parameter: the values of one column for every row of a set, each
    /// converted as the parameter of a single row is. A null stays a null element.
    /// </summary>
    public string ParamArray(Type elementType, IReadOnlyList<object?> values)
    {
        var array = System.Array.CreateInstance(elementType, values.Count);
        for (var index = 0; index < values.Count; index++)
        {
            array.SetValue(Converted(values[index]), index);
        }

        var name = NextName();
        _parameters.Add(new NpgsqlParameter(name, array));
        return name;
    }

    /// <summary>Adds a date and time without time zone: the wall clock of a moment in a time zone.</summary>
    public string ParamLocal(DateTime local)
    {
        var name = NextName();
        _parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Timestamp) { Value = local });
        return name;
    }

    public SqlStatement Build() => new(_sql.ToString(), _parameters);

    private string NextName() => "@p" + _parameters.Count.ToString(CultureInfo.InvariantCulture);

    // The value as PostgreSQL takes it; a null is left to the caller, which knows whether it is a NULL or a null element.
    private static object? Converted(object? value)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        if (value is Enum enumeration)
        {
            // PostgreSQL has no type for a .NET enumeration: it goes as its underlying integer.
            var underlying = Enum.GetUnderlyingType(enumeration.GetType());
            return Convert.ChangeType(Convert.ToInt64(enumeration, CultureInfo.InvariantCulture), underlying, CultureInfo.InvariantCulture)!;
        }

        // A reference is the id of the element it names: the column holds a uuid, whatever the type of the field says.
        if (ReferenceType.IdOf(value) is { } id)
        {
            return id;
        }

        if (value is DateTimeOffset instant)
        {
            // Npgsql writes a timestamptz only from an offset of zero: the instant is what matters.
            return instant.ToUniversalTime();
        }

        if (value is DateTime dateTime)
        {
            // A moment without a kind is read as UTC, as Npgsql requires for timestamptz.
            return dateTime.Kind switch
            {
                DateTimeKind.Utc => dateTime,
                DateTimeKind.Local => dateTime.ToUniversalTime(),
                _ => DateTime.SpecifyKind(dateTime, DateTimeKind.Utc),
            };
        }

        return value;
    }
}
