using System.Reflection;
using Infobase.Catalogs;
using Infobase.Registers;

namespace Infobase.Metadata;

/// <summary>Collects the registers and the catalogs of a store.</summary>
public sealed class InfobaseModelBuilder
{
    private readonly List<RegisterDefinition> _registers = [];
    private readonly List<CatalogDefinition> _catalogs = [];

    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseModelBuilder Register<T>()
        where T : InformationRecord => Register(typeof(T));

    /// <summary>Adds the register of a record class marked with
    /// <see cref="InformationRegisterAttribute"/> or <see cref="AccumulationRegisterAttribute"/>.
    /// </summary>
    public InfobaseModelBuilder Register(Type recordType)
    {
        _registers.Add(RegisterTypeInspector.Inspect(recordType));
        return this;
    }

    /// <summary>Adds every marked record class of an assembly.</summary>
    public InfobaseModelBuilder RegisterFrom(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes().Where(IsRegister).OrderBy(type => type.FullName ?? string.Empty, StringComparer.Ordinal))
        {
            Register(type);
        }

        return this;
    }

    /// <summary>Adds the catalog of an element class marked with its catalog attribute.</summary>
    public InfobaseModelBuilder Catalog<T>()
        where T : CatalogElement => Catalog(typeof(T));

    /// <summary>Adds the catalog of an element class marked with <see cref="CatalogAttribute"/>.</summary>
    public InfobaseModelBuilder Catalog(Type elementType)
    {
        _catalogs.Add(CatalogTypeInspector.Inspect(elementType));
        return this;
    }

    /// <summary>Adds every marked element class of an assembly.</summary>
    public InfobaseModelBuilder CatalogFrom(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes().Where(IsCatalog).OrderBy(type => type.FullName ?? string.Empty, StringComparer.Ordinal))
        {
            Catalog(type);
        }

        return this;
    }

    internal InfobaseModel Build(InfobaseTenancy? tenancy) => new(_registers, _catalogs, tenancy);

    private static bool IsRegister(Type type) =>
        type.IsClass && !type.IsAbstract
        && (type.IsDefined(typeof(InformationRegisterAttribute), inherit: false)
            || type.IsDefined(typeof(AccumulationRegisterAttribute), inherit: false));

    private static bool IsCatalog(Type type) =>
        type.IsClass && !type.IsAbstract && type.IsDefined(typeof(CatalogAttribute), inherit: false);
}
