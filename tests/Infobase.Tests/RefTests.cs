using Infobase.Catalogs;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class RefTests
{
    [Fact]
    public void Two_references_are_one_when_they_name_one_element()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new Ref<Nomenclature>(id), new Ref<Nomenclature>(id));
        Assert.NotEqual(new Ref<Nomenclature>(id), new Ref<Nomenclature>(Guid.NewGuid()));
        Assert.Equal(Ref<Nomenclature>.Empty, default(Ref<Nomenclature>));
        Assert.Equal(Guid.Empty, Ref<Nomenclature>.Empty.Id);
    }

    [Fact]
    public void A_reference_comes_from_an_id_and_from_an_element_and_holds_nothing_but_the_id()
    {
        var element = new Nomenclature { Id = Guid.NewGuid(), Code = "00000000001" };
        Ref<Nomenclature> fromElement = element;
        Ref<Nomenclature> fromNothing = (Nomenclature?)null;
        Ref<Currency> fromId = element.Id;

        Assert.Equal(element.Id, fromElement.Id);
        Assert.Equal(element.Id, fromId.Id);
        Assert.Equal(Ref<Nomenclature>.Empty, fromNothing);
        Assert.Equal(element.Id.ToString(), fromElement.ToString());
    }
}
