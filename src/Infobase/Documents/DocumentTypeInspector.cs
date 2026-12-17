using System.Reflection;
using System.Text.RegularExpressions;
using Infobase.Catalogs;
using Infobase.Registers;

namespace Infobase.Documents;

/// <summary>
/// Reads the attributes of a document class into a <see cref="DocumentDefinition"/> and checks
/// that the document kind can be stored in one table. Its recorders are checked by the model,
/// which knows every document kind of the store.
/// </summary>
public static class DocumentTypeInspector
{
    // The longest name derived from it is "ux_<name>_number", and PostgreSQL cuts an identifier at 63 bytes.
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{0,52}$", RegexOptions.Compiled);

    private static readonly HashSet<string> StandardColumns = ["id", "number", "number_period", "date", "posted", "deletion_mark", "version"];

    /// <exception cref="InvalidOperationException">The class is not a document kind that can be stored.</exception>
    public static DocumentDefinition Inspect(Type type)
    {
        var attribute = type.GetCustomAttribute<DocumentAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"'{type.FullName}' has no [Document] attribute.");

        // A class is one of them: a document class of a document kind, an element class of a catalog or a record class of a register.
        if (type.IsDefined(typeof(CatalogAttribute), inherit: false))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [Document] and [Catalog]; a class is one of them, a document class or an element class.");
        }

        if (type.IsDefined(typeof(InformationRegisterAttribute), inherit: false)
            || type.IsDefined(typeof(AccumulationRegisterAttribute), inherit: false))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [Document] and a register attribute; a class is one of them, a document class or a record class.");
        }

        if (!type.IsClass || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' must be a non-abstract class with a public parameterless constructor.");
        }

        if (!typeof(Document).IsAssignableFrom(type))
        {
            throw new InvalidOperationException($"'{type.FullName}' is a document kind: it must inherit Document.");
        }

        var name = attribute.Name;
        if (!NamePattern.IsMatch(name))
        {
            throw new InvalidOperationException(
                $"The document kind name '{name}' of '{type.FullName}' must start with a lowercase letter and continue "
                + "with lowercase letters, digits or underscores, up to 53 characters: it names the table and its indexes.");
        }

        if (attribute.NumberLength < 0)
        {
            throw new InvalidOperationException(
                $"The document kind '{name}' of '{type.FullName}' has a negative length: NumberLength counts characters from zero.");
        }

        // A period is cut for numbers to be unique and numbered in it: without numbers there is nothing to cut it for.
        if (attribute.NumberLength == 0 && attribute.NumberPeriodicity != NumberPeriodicity.NonPeriodic)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has the number periodicity {attribute.NumberPeriodicity} and no number: set NumberLength, or NonPeriodic.");
        }

        var requisites = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.IsDefined(typeof(FieldAttribute), inherit: false))
            .OrderBy(property => property.MetadataToken)
            .Select(property => CreateField(type, property))
            .ToList();

        var repeatedColumn = requisites.GroupBy(field => field.ColumnName).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedColumn is not null)
        {
            throw new InvalidOperationException($"'{type.FullName}' has more than one field with the column '{repeatedColumn}'.");
        }

        return new DocumentDefinition(type, name, attribute.NumberLength, attribute.NumberPeriodicity, requisites);
    }

    private static DocumentField CreateField(Type type, PropertyInfo property)
    {
        var column = MappedColumn.Of(property, StandardColumns, "every document table");
        if (column.Attribute is not RequisiteAttribute)
        {
            throw new NotSupportedException(
                $"The field '{property.Name}' is marked with '{column.Attribute.GetType().Name}': a field of a document is a requisite.");
        }

        return new DocumentField(column.Property, column.ColumnName, column.SqlType, ReferenceType.ElementOf(column.Property.PropertyType));
    }
}
