using System.Reflection;
using Infobase.Metadata;
using Infobase.Registers;

namespace Infobase;

public sealed partial class InfobaseStoreOptions
{
    private readonly InfobaseModelBuilder _registers = new();

    internal InfobaseModelBuilder Registers => _registers;


    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseStoreOptions Register<T>()
        where T : InformationRecord
    {
        _registers.Register<T>();
        return this;
    }

    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseStoreOptions Register(Type recordType)
    {
        _registers.Register(recordType);
        return this;
    }

    /// <summary>Adds every marked record class of an assembly.</summary>
    public InfobaseStoreOptions RegisterFrom(Assembly assembly)
    {
        _registers.RegisterFrom(assembly);
        return this;
    }
}
