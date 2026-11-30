using System.Reflection;
using System.Text.RegularExpressions;

namespace Infobase.Registers;

/// <summary>
/// Reads the attributes of a record class into a <see cref="RegisterDefinition"/> and checks
/// that the register can be stored in one table.
/// </summary>
public static class RegisterTypeInspector
{
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{0,58}$", RegexOptions.Compiled);

    private static readonly HashSet<string> StandardColumns = ["period", "recorder", "line_number", "movement"];

    /// <exception cref="InvalidOperationException">The class is not a register that can be stored.</exception>
    public static RegisterDefinition Inspect(Type type)
    {
        var information = type.GetCustomAttribute<InformationRegisterAttribute>(inherit: false);
        var accumulation = type.GetCustomAttribute<AccumulationRegisterAttribute>(inherit: false);
        if (information is not null && accumulation is not null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [InformationRegister] and [AccumulationRegister]; a register is one of them.");
        }

        if (information is null && accumulation is null)
        {
            throw new InvalidOperationException($"'{type.FullName}' has neither [InformationRegister] nor [AccumulationRegister].");
        }

        if (!type.IsClass || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' must be a non-abstract class with a public parameterless constructor.");
        }

        if (accumulation is not null)
        {
            if (!typeof(AccumulationRecord).IsAssignableFrom(type))
            {
                throw new InvalidOperationException(
                    $"'{type.FullName}' is an accumulation register: it must inherit AccumulationRecord.");
            }
        }
        else if (!typeof(InformationRecord).IsAssignableFrom(type) || typeof(AccumulationRecord).IsAssignableFrom(type))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' is an information register: it must inherit InformationRecord.");
        }

        var name = accumulation is not null ? accumulation.Name : information!.Name;
        if (!NamePattern.IsMatch(name))
        {
            throw new InvalidOperationException(
                $"The register name '{name}' of '{type.FullName}' must start with a lowercase letter and continue "
                + "with lowercase letters, digits or underscores, up to 59 characters: it names the table and its constraints.");
        }

        var periodicity = accumulation is not null ? RegisterPeriodicity.Second : information!.Periodicity;
        var writeMode = accumulation is not null ? RegisterWriteMode.RecorderSubordinate : information!.WriteMode;

        // The dimensions of a register with independent write mode are part of the key of every record.
        var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.IsDefined(typeof(RegisterFieldAttribute), inherit: false))
            .OrderBy(property => property.MetadataToken)
            .Select(property => CreateField(property, keyDimension: writeMode == RegisterWriteMode.Independent))
            .ToList();

        var repeatedColumn = fields.GroupBy(field => field.ColumnName).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedColumn is not null)
        {
            throw new InvalidOperationException($"'{type.FullName}' has more than one field with the column '{repeatedColumn}'.");
        }

        var dimensions = fields.Where(field => field.Kind == RegisterFieldKind.Dimension).ToList();
        var resources = fields.Where(field => field.Kind == RegisterFieldKind.Resource).ToList();
        var requisites = fields.Where(field => field.Kind == RegisterFieldKind.Requisite).ToList();

        if (accumulation is not null && resources.Count == 0)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' is an accumulation register: it needs at least one [Resource].");
        }

        if (accumulation is { Kind: AccumulationRegisterKind.Balance } && requisites.Count > 0)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' is a balance register and has a [Requisite]: only a turnover register stores requisites.");
        }

        if (accumulation is null
            && writeMode == RegisterWriteMode.Independent
            && periodicity == RegisterPeriodicity.NonPeriodic
            && dimensions.Count == 0)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has independent write mode, no periodicity and no dimension, so its records have no key. "
                + "Add a [Dimension] or a periodicity.");
        }

        return new RegisterDefinition(type, name, accumulation?.Kind, periodicity, writeMode, dimensions, resources, requisites);
    }

    private static RegisterField CreateField(PropertyInfo property, bool keyDimension)
    {
        if (property.GetMethod is not { IsPublic: true } || property.SetMethod is not { IsPublic: true })
        {
            throw new InvalidOperationException(
                $"The field '{property.Name}' must be a public property with a public getter and setter.");
        }

        var attribute = property.GetCustomAttribute<RegisterFieldAttribute>(inherit: false)!;
        var columnName = attribute.ColumnName ?? Naming.SnakeCase(property.Name);
        if (StandardColumns.Contains(columnName))
        {
            throw new InvalidOperationException(
                $"The field '{property.Name}' maps to the column '{columnName}', which every register table uses for its own columns.");
        }

        var type = property.PropertyType;
        var isKey = keyDimension && attribute.Kind == RegisterFieldKind.Dimension;
        return new RegisterField(
            attribute.Kind,
            property,
            columnName,
            attribute.SqlType ?? SqlTypes.FromClr(type),
            // A dimension of a key cannot be NULL: the primary key of the table rejects it.
            !isKey && (Nullable.GetUnderlyingType(type) is not null || !type.IsValueType));
    }
}
