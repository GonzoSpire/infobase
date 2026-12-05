using System.Reflection;
using System.Text.RegularExpressions;
using Infobase.Registers;

namespace Infobase.Catalogs;

/// <summary>
/// Reads the attributes of an element class into a <see cref="CatalogDefinition"/> and checks
/// that the catalog can be stored in one table. The owner of the catalog is checked by the
/// model, which knows every catalog of the store.
/// </summary>
public static class CatalogTypeInspector
{
    // The longest name derived from it is "ix_<name>_parent", and PostgreSQL cuts an identifier at 63 bytes.
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{0,52}$", RegexOptions.Compiled);

    private static readonly HashSet<string> StandardColumns = ["id", "code", "description", "parent", "is_group", "owner", "deletion_mark", "version"];

    // The reader of a hierarchy selects every column of the catalog into a recursive query, and gives names of its own
    // to what it adds there: the path that orders the tree, and the mark and the trail of its CYCLE clause. PostgreSQL
    // refuses the query when a column of the table carries one of these names, so the name is refused here instead.
    private static readonly HashSet<string> QueryColumns = ["path", "visited", "trail"];

    /// <exception cref="InvalidOperationException">The class is not a catalog that can be stored.</exception>
    public static CatalogDefinition Inspect(Type type)
    {
        var attribute = type.GetCustomAttribute<CatalogAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"'{type.FullName}' has no [Catalog] attribute.");

        // A class is one of them: an element class of a catalog or a record class of a register.
        if (type.IsDefined(typeof(InformationRegisterAttribute), inherit: false)
            || type.IsDefined(typeof(AccumulationRegisterAttribute), inherit: false))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [Catalog] and a register attribute; a class is one of them, an element class or a record class.");
        }

        if (!type.IsClass || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' must be a non-abstract class with a public parameterless constructor.");
        }

        if (!typeof(CatalogElement).IsAssignableFrom(type))
        {
            throw new InvalidOperationException($"'{type.FullName}' is a catalog: it must inherit CatalogElement.");
        }

        var name = attribute.Name;
        if (!NamePattern.IsMatch(name))
        {
            throw new InvalidOperationException(
                $"The catalog name '{name}' of '{type.FullName}' must start with a lowercase letter and continue "
                + "with lowercase letters, digits or underscores, up to 53 characters: it names the table and its indexes.");
        }

        if (attribute.CodeLength < 0 || attribute.DescriptionLength < 0)
        {
            throw new InvalidOperationException(
                $"The catalog '{name}' of '{type.FullName}' has a negative length: CodeLength and DescriptionLength count characters from zero.");
        }

        // A series says where codes are unique, and a catalog without a code has none to check.
        if (attribute.CodeLength == 0 && attribute.CodeSeries is CodeSeries.WithinOwner or CodeSeries.WithinParent)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has the code series {attribute.CodeSeries} and no code: set CodeLength, or another series.");
        }

        if (attribute.CodeSeries == CodeSeries.WithinOwner && attribute.Owner is null)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has the code series WithinOwner and no owner: set Owner, or another series.");
        }

        if (attribute.CodeSeries == CodeSeries.WithinParent && attribute.Hierarchy == CatalogHierarchy.None)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has the code series WithinParent and no hierarchy: set Hierarchy, or another series.");
        }

        // A number is given where codes are unique, and it is read from the codes stored: the catalog needs both.
        if (attribute.Autonumbering && attribute.CodeLength == 0)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has autonumbering and no code: set CodeLength, or turn autonumbering off.");
        }

        if (attribute.Autonumbering && attribute.CodeLength > 0 && attribute.CodeSeries == CodeSeries.None)
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has autonumbering and the code series None: a number is given where codes are unique. "
                + "Set CodeSeries, or turn autonumbering off.");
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

        // Without a code there is nothing to be unique: WholeCatalog is the default of the attribute, not a choice.
        var codeSeries = attribute.CodeLength > 0 ? attribute.CodeSeries : CodeSeries.None;
        return new CatalogDefinition(
            type, name, attribute.Hierarchy, attribute.Owner, attribute.CodeLength, attribute.DescriptionLength, codeSeries, attribute.Autonumbering, requisites);
    }

    private static CatalogField CreateField(Type type, PropertyInfo property)
    {
        var column = MappedColumn.Of(property, StandardColumns, "every catalog table");
        if (QueryColumns.Contains(column.ColumnName))
        {
            throw new InvalidOperationException(
                $"The field '{property.Name}' of '{type.FullName}' maps to the column '{column.ColumnName}', which the reader of a hierarchy "
                + "of the library gives to a column of its own query: give the field another ColumnName.");
        }

        if (column.Attribute is not RequisiteAttribute)
        {
            throw new NotSupportedException(
                $"The field '{property.Name}' is marked with '{column.Attribute.GetType().Name}': a field of an element is a requisite.");
        }

        return new CatalogField(column.Property, column.ColumnName, column.SqlType);
    }
}
