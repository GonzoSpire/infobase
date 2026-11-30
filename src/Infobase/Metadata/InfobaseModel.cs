using Infobase.Registers;

namespace Infobase.Metadata;

/// <summary>The registers of a store: their record classes, tables and fields.</summary>
public sealed class InfobaseModel
{
    private readonly Dictionary<Type, RegisterDefinition> _byRecordType;

    internal InfobaseModel(IReadOnlyCollection<RegisterDefinition> definitions)
    {
        var repeatedType = definitions.GroupBy(definition => definition.RecordType).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedType is not null)
        {
            throw new InvalidOperationException($"'{repeatedType.FullName}' is registered more than once.");
        }

        var repeatedName = definitions.GroupBy(definition => definition.Name).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedName is not null)
        {
            throw new InvalidOperationException($"The register name '{repeatedName}' is used by more than one record class.");
        }

        // The totals table of a register is named after it, which another register may be named after too.
        foreach (var definition in definitions.Where(definition => definition.HasTotals))
        {
            var table = definition.Name + "_totals";
            var other = definitions.FirstOrDefault(candidate => candidate.Name == table);
            if (other is not null)
            {
                throw new InvalidOperationException(
                    $"The totals table of '{definition.Name}' is named '{table}', "
                    + $"which is the name of the register '{other.RecordType.FullName}'.");
            }
        }

        _byRecordType = definitions.ToDictionary(definition => definition.RecordType);
        Registers = [.. definitions];
    }

    /// <summary>Every register of the model.</summary>
    public IReadOnlyCollection<RegisterDefinition> Registers { get; }

    /// <summary>The register of a record class.</summary>
    /// <exception cref="InvalidOperationException">The class is not a register of the model.</exception>
    public RegisterDefinition Get(Type recordType) =>
        Find(recordType) ?? throw new InvalidOperationException(
            $"'{recordType.FullName}' is not a register of this store. Add it with Register<T>() or RegisterFrom().");

    /// <inheritdoc cref="Get(Type)" />
    public RegisterDefinition Get<T>()
        where T : InformationRecord => Get(typeof(T));

    /// <summary>The register of a record class, or null when the class is not a register of the model.</summary>
    internal RegisterDefinition? Find(Type recordType) =>
        _byRecordType.TryGetValue(recordType, out var definition) ? definition : null;

    /// <summary>The register of a record class, checked to be of the given kind.</summary>
    internal RegisterDefinition Get(Type recordType, RegisterKind kind)
    {
        var definition = Get(recordType);
        if (definition.Kind != kind)
        {
            throw new InvalidOperationException(
                $"'{recordType.FullName}' is a register of kind {definition.Kind}; the operation needs kind {kind}.");
        }

        return definition;
    }
}
