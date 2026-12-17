using System.Reflection;
using System.Text.RegularExpressions;
using Infobase.Catalogs;
using Infobase.Documents;

namespace Infobase.Registers;

/// <summary>
/// Reads the attributes of a record class into a <see cref="RegisterDefinition"/> and checks
/// that the register can be stored in one table.
/// </summary>
public static class RegisterTypeInspector
{
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{0,58}$", RegexOptions.Compiled);

    private static readonly HashSet<string> StandardColumns = ["period", "recorder", "line_number", "movement"];

    private static readonly HashSet<Type> NumericResources = [typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal)];

    private const int MaxNameWithTotals = 50;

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

        // A class is one of them: a record class of a register, an element class of a catalog or a document class of a document kind.
        if (type.IsDefined(typeof(CatalogAttribute), inherit: false) && (information is not null || accumulation is not null))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [Catalog] and {(information is not null ? "[InformationRegister]" : "[AccumulationRegister]")}; "
                + "a class is one of them, an element class or a record class.");
        }

        if (type.IsDefined(typeof(DocumentAttribute), inherit: false) && (information is not null || accumulation is not null))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [Document] and {(information is not null ? "[InformationRegister]" : "[AccumulationRegister]")}; "
                + "a class is one of them, a document class or a record class.");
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

        // A register which documents write is subordinate to a recorder: an independent one has no recorder for their documents to be.
        var recorders = accumulation?.Recorders ?? information!.Recorders;
        if (recorders.Length > 0 && writeMode == RegisterWriteMode.Independent)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has Recorders and independent write mode: a register which documents write is subordinate to a recorder. "
                + "Set WriteMode to RecorderSubordinate, or leave Recorders out.");
        }

        // The dimensions of a register with independent write mode are part of the key of every record.
        var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.IsDefined(typeof(FieldAttribute), inherit: false))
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

        // A resource is summed, and the values of an enumeration are not amounts to add up.
        var enumerated = resources.FirstOrDefault(field => IsEnumeration(field.ClrType));
        if (enumerated is not null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has the resource '{enumerated.PropertyName}' of an enumeration type: a resource is summed, "
                + "and the values of an enumeration are not summed. Make it a dimension or a requisite.");
        }

        // A reference is the id of an element, which is not summed either.
        var referred = resources.FirstOrDefault(field => field.Reference is not null);
        if (referred is not null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has the resource '{referred.PropertyName}' of a reference type: a resource is summed, "
                + "and a reference is not summed. Make it a dimension or a requisite.");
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

        // NonPeriodic is the default of the attribute: such a register keeps no totals.
        var keepsTotals = accumulation is { TotalsPeriodicity: not RegisterPeriodicity.NonPeriodic };
        if (keepsTotals)
        {
            CheckTotals(type, name, accumulation!, dimensions, resources);
        }

        return new RegisterDefinition(
            type, name, accumulation?.Kind, periodicity, writeMode,
            keepsTotals ? accumulation!.TotalsPeriodicity : null, dimensions, resources, requisites, recorders);
    }

    /// <summary>
    /// A register that keeps totals is a balance register with intervals of a day at the shortest,
    /// numeric resources, no nullable dimension and a name short enough for its totals table.
    /// </summary>
    private static void CheckTotals(
        Type type,
        string name,
        AccumulationRegisterAttribute register,
        List<RegisterField> dimensions,
        List<RegisterField> resources)
    {
        if (register.Kind != AccumulationRegisterKind.Balance)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' is a turnover register and keeps no totals: only a balance register keeps totals.");
        }

        if (register.TotalsPeriodicity == RegisterPeriodicity.Second)
        {
            throw new InvalidOperationException(
                $"The totals of '{type.FullName}' cannot be kept by Second: the intervals of a totals table run from Day to Year.");
        }

        // The name gives its totals table and its indexes theirs, and PostgreSQL cuts an identifier at 63 bytes.
        if (name.Length > MaxNameWithTotals)
        {
            throw new InvalidOperationException(
                $"The register name '{name}' of '{type.FullName}' has more than {MaxNameWithTotals} characters: "
                + "a register that keeps totals names its totals table and its indexes too.");
        }

        var nullable = dimensions.FirstOrDefault(field => Nullable.GetUnderlyingType(field.ClrType) is not null);
        if (nullable is not null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' keeps totals and has the nullable dimension '{nullable.PropertyName}': "
                + "the totals are kept per combination of dimensions, and NULL is no value of a combination.");
        }

        var notNumber = resources.FirstOrDefault(field => !NumericResources.Contains(field.ClrType));
        if (notNumber is not null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' keeps totals and has the resource '{notNumber.PropertyName}' of the type "
                + $"'{notNumber.ClrType.Name}': a register that keeps totals needs numeric resources.");
        }
    }

    private static bool IsEnumeration(Type type) => (Nullable.GetUnderlyingType(type) ?? type).IsEnum;

    private static RegisterField CreateField(PropertyInfo property, bool keyDimension)
    {
        var column = MappedColumn.Of(property, StandardColumns, "every register table");
        var kind = column.Attribute switch
        {
            RegisterFieldAttribute { Kind: var declared } => declared,
            RequisiteAttribute => RegisterFieldKind.Requisite,
            _ => throw new NotSupportedException(
                $"The field '{property.Name}' is marked with '{column.Attribute.GetType().Name}': "
                + "a field of a record is a dimension, a resource or a requisite."),
        };

        // A dimension of a key cannot be NULL: the primary key of the table rejects it.
        var isKey = keyDimension && kind == RegisterFieldKind.Dimension;
        return new RegisterField(
            kind,
            column.Property,
            column.ColumnName,
            column.SqlType,
            !isKey && column.IsNullable,
            ReferenceType.ElementOf(column.Property.PropertyType));
    }
}
