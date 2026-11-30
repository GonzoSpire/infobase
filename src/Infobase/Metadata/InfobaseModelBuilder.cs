using System.Reflection;
using Infobase.Registers;

namespace Infobase.Metadata;

/// <summary>Collects the registers of a store.</summary>
public sealed class InfobaseModelBuilder
{
    private readonly List<RegisterDefinition> _definitions = [];

    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseModelBuilder Register<T>()
        where T : InformationRecord => Register(typeof(T));

    /// <summary>Adds the register of a record class marked with
    /// <see cref="InformationRegisterAttribute"/> or <see cref="AccumulationRegisterAttribute"/>.
    /// </summary>
    public InfobaseModelBuilder Register(Type recordType)
    {
        _definitions.Add(RegisterTypeInspector.Inspect(recordType));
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

    internal InfobaseModel Build() => new(_definitions);

    private static bool IsRegister(Type type) =>
        type.IsClass && !type.IsAbstract
        && (type.IsDefined(typeof(InformationRegisterAttribute), inherit: false)
            || type.IsDefined(typeof(AccumulationRegisterAttribute), inherit: false));
}
