using System.Reflection;
using System.Text.RegularExpressions;
using Infobase.Documents;
using Infobase.Registers;

namespace Infobase.Catalogs;

/// <summary>
/// Reads the attributes of an element class into a <see cref="CatalogDefinition"/> and checks
/// that the catalog can be stored in one table. The owner of the catalog is checked by the
/// model, which knows every catalog of the store.
/// </summary>
public static class CatalogTypeInspector
{
    // The longest name derived from it is "ux_<name>_predef", and PostgreSQL cuts an identifier at 63 bytes.
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{0,52}$", RegexOptions.Compiled);

    private static readonly HashSet<string> StandardColumns =
        ["id", "code", "description", "parent", "is_group", "owner", "deletion_mark", "predefined", "version"];

    // The reader of a hierarchy selects every column of the catalog into a recursive query, and gives names of its own
    // to what it adds there: the path that orders the tree, and the mark and the trail of its CYCLE clause. PostgreSQL
    // refuses the query when a column of the table carries one of these names, so the name is refused here instead.
    private static readonly HashSet<string> QueryColumns = ["path", "visited", "trail"];

    /// <exception cref="InvalidOperationException">The class is not a catalog that can be stored.</exception>
    public static CatalogDefinition Inspect(Type type)
    {
        var attribute = type.GetCustomAttribute<CatalogAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"'{type.FullName}' has no [Catalog] attribute.");

        // A class is one of them: an element class of a catalog, a record class of a register or a document class of a document kind.
        if (type.IsDefined(typeof(InformationRegisterAttribute), inherit: false)
            || type.IsDefined(typeof(AccumulationRegisterAttribute), inherit: false))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [Catalog] and a register attribute; a class is one of them, an element class or a record class.");
        }

        if (type.IsDefined(typeof(DocumentAttribute), inherit: false))
        {
            throw new InvalidOperationException(
                $"'{type.FullName}' has both [Catalog] and [Document]; a class is one of them, an element class or a document class.");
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
        var catalog = new CatalogDefinition(
            type, name, attribute.Hierarchy, attribute.Owner, attribute.CodeLength, attribute.DescriptionLength, codeSeries, attribute.Autonumbering,
            requisites, CreatePredefined(type));
        CheckPredefined(catalog);
        return catalog;
    }

    /// <summary>
    /// The predefined elements the class declares: its properties marked with
    /// <see cref="PredefinedAttribute"/>, in the order of the class. A property that cannot
    /// declare one is refused rather than left out: nothing would tell that it declares nothing.
    /// </summary>
    private static List<PredefinedElement> CreatePredefined(Type type)
    {
        var declared = new List<PredefinedElement>();
        var marked = type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Where(property => property.IsDefined(typeof(PredefinedAttribute), inherit: false))
            .OrderBy(property => property.MetadataToken);
        foreach (var property in marked)
        {
            if (property.GetMethod is not { IsPublic: true, IsStatic: true } || !type.IsAssignableFrom(property.PropertyType))
            {
                throw new InvalidOperationException(
                    $"The predefined element '{property.Name}' of '{type.FullName}' must be a public static property "
                    + "with a public getter that answers an element of the class.");
            }

            // The declaration is read here, once: every write of the predefined elements copies what the property answered now.
            CatalogElement? answered;
            try
            {
                answered = property.GetValue(null) as CatalogElement;
            }
            catch (Exception error)
            {
                throw new InvalidOperationException(
                    $"The predefined element '{property.Name}' of '{type.FullName}' cannot be read from its property: "
                    + $"{error.InnerException?.Message ?? error.Message}", error);
            }

            if (answered is not CatalogElement element)
            {
                throw new InvalidOperationException(
                    $"The predefined element '{property.Name}' of '{type.FullName}' answers null: it is an element of the class, as an insert takes it.");
            }

            var declaration = property.GetCustomAttribute<PredefinedAttribute>(inherit: false)!;
            declared.Add(new PredefinedElement(property.Name, element, declaration.Parent, declaration.Owner));
        }

        return declared;
    }

    /// <summary>
    /// Checks the declarations of the predefined elements against the catalog and against one
    /// another. The owner given by a name is checked by the model, which knows the declarations
    /// of the owner of the catalog.
    /// </summary>
    /// <exception cref="InvalidOperationException">A declaration cannot be written.</exception>
    private static void CheckPredefined(CatalogDefinition catalog)
    {
        var declared = catalog.Predefined;
        if (declared.Count == 0)
        {
            return;
        }

        var byName = declared.ToDictionary(element => element.Name, StringComparer.Ordinal);
        foreach (var element in declared)
        {
            // A parent or an owner stands above an element once: by a name among the predefined elements, or by the id of a stored one.
            if (element.Parent is { } parent)
            {
                if (!catalog.IsHierarchical)
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' has the parent '{parent}', and the catalog is not hierarchical.");
                }

                if (element.Element.Parent is { })
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' gives a parent in its attribute and in its element: one of them.");
                }

                if (!byName.TryGetValue(parent, out var above))
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' has the parent '{parent}', "
                        + "which is not a predefined element of the catalog.");
                }

                if (parent == element.Name)
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' cannot be its own parent.");
                }

                if (catalog.HasGroups && !above.Element.IsGroup)
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' has the parent '{parent}', "
                        + "which is not a group of the catalog: only a group can be a parent there.");
                }
            }

            if (element.Owner is { } owner)
            {
                if (!catalog.IsOwned)
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' has the owner '{owner}', and the catalog has no owner.");
                }

                if (element.Element.Owner is { })
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' gives an owner in its attribute and in its element: one of them.");
                }
            }
        }

        // Every parent is a declared name by now, so the walk from each element ends at the root or comes back to where it started.
        foreach (var element in declared)
        {
            var chain = new List<string>();
            for (var above = element; above is not null; above = above.Parent is { } parent ? byName[parent] : null)
            {
                var start = chain.IndexOf(above.Name);
                if (start >= 0)
                {
                    var circle = chain.Skip(start).ToList();
                    throw new InvalidOperationException(
                        $"The predefined elements of the catalog '{catalog.Name}' are parents of one another in a circle: "
                        + string.Join(" and ", circle.Select((name, index) => $"'{name}' {(index == 0 ? "is " : string.Empty)}under '{circle[(index + 1) % circle.Count]}'")) + ".");
                }

                chain.Add(above.Name);
            }
        }

        // One id, one element: an id a declaration gives is the id its element is written with.
        var oneId = declared.Where(element => element.Element.Id != Guid.Empty).GroupBy(element => element.Element.Id).FirstOrDefault(group => group.Count() > 1);
        if (oneId is not null)
        {
            throw new InvalidOperationException(
                $"The predefined elements '{oneId.First().Name}' and '{oneId.Last().Name}' of the catalog '{catalog.Name}' have one id '{oneId.Key}': one id, one element.");
        }

        if (catalog.HasCode && catalog.CodeSeries != CodeSeries.None)
        {
            // The key of a code is that of the index of the series, with a name where the owner or the parent is declared by one.
            var coded = declared.Where(element => !string.IsNullOrEmpty(element.Element.Code)).ToList();
            var oneCode = coded.GroupBy(element => (Series(catalog, element), element.Element.Code)).FirstOrDefault(group => group.Count() > 1);
            if (oneCode is not null)
            {
                throw new InvalidOperationException(
                    $"The predefined elements '{oneCode.First().Name}' and '{oneCode.Last().Name}' of the catalog '{catalog.Name}' have one code "
                    + $"'{oneCode.Key.Item2}': one code, one element in its code series.");
            }
        }

        foreach (var element in declared)
        {
            // The declaration is checked as an insert checks an element, on a copy: a name given for its owner stands for an element of the owner.
            var copy = InfobaseSession.CopyOf(catalog, element.Element);
            if (element.Owner is not null)
            {
                copy.Owner = Guid.NewGuid();
            }

            try
            {
                InfobaseSession.Prepare(catalog, copy, inserting: true);
            }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException(
                    $"The predefined element '{element.Name}' of the catalog '{catalog.Name}' cannot be written: {error.Message}", error);
            }
        }

        static string? Series(CatalogDefinition catalog, PredefinedElement element) => catalog.CodeSeries switch
        {
            CodeSeries.WithinOwner => element.Owner ?? element.Element.Owner?.ToString(),
            CodeSeries.WithinParent => element.Parent ?? element.Element.Parent?.ToString(),
            _ => string.Empty,
        };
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

        return new CatalogField(column.Property, column.ColumnName, column.SqlType, ReferenceType.ElementOf(column.Property.PropertyType));
    }
}
