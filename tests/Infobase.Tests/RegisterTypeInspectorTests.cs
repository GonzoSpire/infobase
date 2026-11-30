using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class RegisterTypeInspectorTests
{
    [Fact]
    public void An_information_register_with_independent_write_has_the_period_and_the_dimensions_as_its_key()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(Price));

        Assert.Equal("prices", definition.Name);
        Assert.Equal(RegisterKind.Information, definition.Kind);
        Assert.Null(definition.AccumulationKind);
        Assert.Equal(RegisterPeriodicity.Day, definition.Periodicity);
        Assert.Equal(RegisterWriteMode.Independent, definition.WriteMode);
        Assert.True(definition.IsPeriodic);
        Assert.False(definition.HasRecorder);
        Assert.False(definition.HasMovement);
        Assert.Equal(new[] { "period", "nomenclature", "price_type" }, definition.KeyColumns);
        Assert.Equal(new[] { "nomenclature", "price_type" }, definition.Dimensions.Select(field => field.ColumnName).ToArray());
        Assert.Equal(new[] { "value" }, definition.Resources.Select(field => field.ColumnName).ToArray());
        Assert.Equal(new[] { "note" }, definition.Requisites.Select(field => field.ColumnName).ToArray());
        Assert.Equal(new[] { "nomenclature", "price_type", "value", "note" }, definition.Fields.Select(field => field.ColumnName).ToArray());
    }

    [Fact]
    public void A_balance_register_is_subordinate_to_a_recorder_and_has_movements()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(StockMovement));

        Assert.Equal(RegisterKind.Accumulation, definition.Kind);
        Assert.Equal(AccumulationRegisterKind.Balance, definition.AccumulationKind);
        Assert.Equal(RegisterPeriodicity.Second, definition.Periodicity);
        Assert.Equal(RegisterWriteMode.RecorderSubordinate, definition.WriteMode);
        Assert.True(definition.IsPeriodic);
        Assert.True(definition.HasRecorder);
        Assert.True(definition.HasMovement);
        Assert.Equal(new[] { "recorder", "line_number" }, definition.KeyColumns);
    }

    [Fact]
    public void A_register_without_periodicity_is_not_periodic()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(Setting));

        Assert.False(definition.IsPeriodic);
        Assert.Equal(new[] { "key" }, definition.KeyColumns);
        Assert.Equal("text", definition.Dimensions[0].SqlType);
        Assert.False(definition.Dimensions[0].IsNullable);
    }

    [Fact]
    public void A_field_without_an_explicit_type_gets_the_PostgreSQL_type_of_its_property()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(Sale));

        Assert.Equal("uuid", definition.Dimensions[0].SqlType);
        Assert.Equal("numeric", definition.Resources[0].SqlType);
        Assert.True(definition.Requisites[0].IsNullable);
        Assert.Equal(AccumulationRegisterKind.Turnover, definition.AccumulationKind);
        Assert.False(definition.HasMovement);
    }

    [Fact]
    public void A_class_with_both_register_attributes_is_rejected() => Assert.Contains("has both", Error(typeof(Both)));

    [Fact]
    public void A_class_without_a_register_attribute_is_rejected() => Assert.Contains("has neither", Error(typeof(Neither)));

    [Fact]
    public void An_accumulation_register_must_inherit_AccumulationRecord() =>
        Assert.Contains("must inherit AccumulationRecord", Error(typeof(WrongBase)));

    [Fact]
    public void An_information_register_must_inherit_InformationRecord() =>
        Assert.Contains("must inherit InformationRecord", Error(typeof(NotARecord)));

    [Fact]
    public void A_register_without_a_parameterless_constructor_is_rejected() =>
        Assert.Contains("public parameterless constructor", Error(typeof(NoConstructor)));

    [Fact]
    public void An_accumulation_register_without_a_resource_is_rejected() =>
        Assert.Contains("at least one [Resource]", Error(typeof(NoResources)));

    [Fact]
    public void A_balance_register_with_a_requisite_is_rejected() =>
        Assert.Contains("only a turnover register stores requisites", Error(typeof(BalanceWithRequisite)));

    [Fact]
    public void An_independent_register_without_any_key_is_rejected() => Assert.Contains("have no key", Error(typeof(NoKey)));

    [Fact]
    public void A_name_that_cannot_name_a_table_is_rejected() =>
        Assert.Contains("must start with a lowercase letter", Error(typeof(BadName)));

    [Fact]
    public void A_field_on_a_standard_column_is_rejected() =>
        Assert.Contains("which every register table uses", Error(typeof(StandardColumn)));

    [Fact]
    public void Two_fields_on_one_column_are_rejected() =>
        Assert.Contains("more than one field with the column 'same'", Error(typeof(RepeatedColumn)));

    [Fact]
    public void A_field_of_an_unsupported_type_is_rejected() =>
        Assert.Throws<NotSupportedException>(() => RegisterTypeInspector.Inspect(typeof(Unsupported)));

    [Fact]
    public void A_field_without_a_setter_is_rejected() => Assert.Contains("public getter and setter", Error(typeof(GetOnly)));

    private static string Error(Type type) =>
        Assert.Throws<InvalidOperationException>(() => RegisterTypeInspector.Inspect(type)).Message;

    [InformationRegister("both"), AccumulationRegister("both")]
    private sealed class Both : InformationRecord;

    private sealed class Neither : InformationRecord;

    [AccumulationRegister("wrong_base")]
    private sealed class WrongBase : InformationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }

        [Resource]
        public decimal Quantity { get; set; }
    }

    [InformationRegister("not_a_record")]
    private sealed class NotARecord;

    [InformationRegister("no_constructor")]
    private sealed class NoConstructor(int code) : InformationRecord
    {
        [Dimension]
        public int Code { get; set; } = code;
    }

    [AccumulationRegister("no_resources")]
    private sealed class NoResources : AccumulationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }
    }

    [AccumulationRegister("with_requisite")]
    private sealed class BalanceWithRequisite : AccumulationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }

        [Resource]
        public decimal Quantity { get; set; }

        [Requisite]
        public string? Note { get; set; }
    }

    [InformationRegister("no_key")]
    private sealed class NoKey : InformationRecord
    {
        [Resource]
        public string Value { get; set; } = string.Empty;
    }

    [InformationRegister("Bad-Name")]
    private sealed class BadName : InformationRecord
    {
        [Dimension]
        public Guid Id { get; set; }
    }

    [InformationRegister("standard_column")]
    private sealed class StandardColumn : InformationRecord
    {
        [Dimension(ColumnName = "recorder")]
        public Guid Owner { get; set; }
    }

    [InformationRegister("repeated_column")]
    private sealed class RepeatedColumn : InformationRecord
    {
        [Dimension(ColumnName = "same")]
        public Guid First { get; set; }

        [Dimension(ColumnName = "same")]
        public Guid Second { get; set; }
    }

    [InformationRegister("unsupported")]
    private sealed class Unsupported : InformationRecord
    {
        [Dimension]
        public Guid Id { get; set; }

        [Resource]
        public Uri Link { get; set; } = null!;
    }

    [InformationRegister("get_only")]
    private sealed class GetOnly : InformationRecord
    {
        [Dimension]
        public Guid Id { get; } = Guid.NewGuid();
    }
}
