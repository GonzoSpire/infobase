using Infobase.Catalogs;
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

    // A register subordinate to a recorder has a key whatever its periodicity: the recorder and the line number.
    [Fact]
    public void An_information_register_subordinate_to_a_recorder_needs_no_periodicity()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(StockReserve));

        Assert.Equal(RegisterPeriodicity.NonPeriodic, definition.Periodicity);
        Assert.Equal(RegisterWriteMode.RecorderSubordinate, definition.WriteMode);
        Assert.False(definition.IsPeriodic);
        Assert.True(definition.HasRecorder);
        Assert.Equal(new[] { "recorder", "line_number" }, definition.KeyColumns);
    }

    [Fact]
    public void An_information_register_subordinate_to_a_recorder_needs_no_dimension_either()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(ReserveWithoutDimensions));

        Assert.False(definition.IsPeriodic);
        Assert.Empty(definition.Dimensions);
        Assert.Equal(new[] { "recorder", "line_number" }, definition.KeyColumns);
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
    public void An_enumeration_can_be_a_dimension_and_a_requisite_and_is_stored_as_its_underlying_integer()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(EnumeratedTariff));

        Assert.Equal("integer", definition.Dimensions[1].SqlType);
        Assert.False(definition.Dimensions[1].IsNullable);
        Assert.Equal("smallint", definition.Requisites[0].SqlType);
        Assert.True(definition.Requisites[0].IsNullable);
    }

    [Theory]
    [InlineData(typeof(EnumeratedResource))]
    [InlineData(typeof(NullableEnumeratedResource))]
    public void A_resource_of_an_enumeration_type_is_rejected(Type type) =>
        Assert.Contains("has the resource 'Kind' of an enumeration type: a resource is summed", Error(type));

    [Fact]
    public void A_reference_is_a_dimension_or_a_requisite_stored_as_a_uuid_and_naming_its_catalog()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(Discount));

        Assert.Equal("uuid", definition.Dimensions[0].SqlType);
        Assert.False(definition.Dimensions[0].IsNullable);
        Assert.Equal(typeof(Nomenclature), definition.Dimensions[0].Reference);
        Assert.Equal("uuid", definition.Requisites[0].SqlType);
        Assert.True(definition.Requisites[0].IsNullable);
        Assert.Equal(typeof(Currency), definition.Requisites[0].Reference);
        Assert.Null(definition.Resources[0].Reference);
    }

    [Fact]
    public void A_field_that_is_no_reference_names_no_catalog() =>
        Assert.All(RegisterTypeInspector.Inspect(typeof(Price)).Fields, field => Assert.Null(field.Reference));

    [Fact]
    public void A_reference_cannot_be_a_resource() =>
        Assert.Contains("has the resource 'Partner' of a reference type: a resource is summed", Error(typeof(ReferredResource)));

    [Fact]
    public void A_class_with_both_register_attributes_is_rejected() => Assert.Contains("has both", Error(typeof(Both)));

    [Fact]
    public void A_class_with_a_catalog_and_a_register_attribute_is_rejected() =>
        Assert.Contains("has both [Catalog] and [InformationRegister]", Error(typeof(AlsoACatalog)));

    [Fact]
    public void A_requisite_is_a_field_of_a_record_whatever_namespace_its_attribute_lives_in() =>
        Assert.Equal(RegisterFieldKind.Requisite, RegisterTypeInspector.Inspect(typeof(Price)).Requisites[0].Kind);

    [Fact]
    public void A_property_with_two_roles_is_rejected() => Assert.Contains("is marked with 2 field attributes", Error(typeof(TwoRoles)));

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

    [Fact]
    public void A_balance_register_can_keep_totals_by_month()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(MonthlyStockMovement));

        Assert.Equal(RegisterPeriodicity.Month, definition.TotalsPeriodicity);
        Assert.True(definition.HasTotals);
        Assert.Equal("\"reg\".\"monthly_stock_totals\"", definition.QuotedTotalsTableName);
    }

    [Fact]
    public void A_register_without_totals_periodicity_keeps_none()
    {
        var definition = RegisterTypeInspector.Inspect(typeof(StockMovement));

        Assert.Null(definition.TotalsPeriodicity);
        Assert.False(definition.HasTotals);
    }

    [Fact]
    public void A_turnover_register_cannot_keep_totals() =>
        Assert.Contains("only a balance register keeps totals", Error(typeof(TotalsOnTurnover)));

    [Fact]
    public void Totals_cannot_be_kept_by_second() =>
        Assert.Contains("cannot be kept by Second", Error(typeof(TotalsBySecond)));

    [Fact]
    public void A_register_that_keeps_totals_cannot_have_a_nullable_dimension() =>
        Assert.Contains("nullable dimension 'Batch'", Error(typeof(TotalsWithNullableDimension)));

    [Fact]
    public void A_register_that_keeps_totals_needs_numeric_resources() =>
        Assert.Contains("resource 'Note' of the type 'String': a register that keeps totals needs numeric resources", Error(typeof(TotalsWithText)));

    [Fact]
    public void A_register_with_a_name_too_long_cannot_keep_totals() =>
        Assert.Contains("has more than 50 characters", Error(typeof(TotalsWithLongName)));

    private static string Error(Type type) =>
        Assert.Throws<InvalidOperationException>(() => RegisterTypeInspector.Inspect(type)).Message;

    [InformationRegister("reserves_without_dimensions", WriteMode = RegisterWriteMode.RecorderSubordinate)]
    private sealed class ReserveWithoutDimensions : InformationRecord
    {
        [Resource]
        public decimal Quantity { get; set; }
    }

    [Catalog("also_a_catalog"), InformationRegister("also_a_register")]
    private sealed class AlsoACatalog : InformationRecord
    {
    }

    [InformationRegister("two_roles")]
    private sealed class TwoRoles : InformationRecord
    {
        [Requisite]
        [Dimension]
        public Guid Warehouse { get; set; }
    }

    [InformationRegister("referred_resources")]
    private sealed class ReferredResource : InformationRecord
    {
        [Dimension]
        public string Key { get; set; } = string.Empty;

        [Resource]
        public Ref<Partner> Partner { get; set; }
    }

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

    [AccumulationRegister("turnover_totals", Kind = AccumulationRegisterKind.Turnover, TotalsPeriodicity = RegisterPeriodicity.Month)]
    private sealed class TotalsOnTurnover : AccumulationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }

        [Resource]
        public decimal Quantity { get; set; }
    }

    [AccumulationRegister("totals_by_second", TotalsPeriodicity = RegisterPeriodicity.Second)]
    private sealed class TotalsBySecond : AccumulationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }

        [Resource]
        public decimal Quantity { get; set; }
    }

    [AccumulationRegister("nullable_dimension", TotalsPeriodicity = RegisterPeriodicity.Day)]
    private sealed class TotalsWithNullableDimension : AccumulationRecord
    {
        [Dimension]
        public Guid? Batch { get; set; }

        [Resource]
        public decimal Quantity { get; set; }
    }

    [AccumulationRegister("text_resource", TotalsPeriodicity = RegisterPeriodicity.Year)]
    private sealed class TotalsWithText : AccumulationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }

        [Resource]
        public string Note { get; set; } = string.Empty;
    }

    [AccumulationRegister("movements_of_goods_of_every_warehouse_of_the_company", TotalsPeriodicity = RegisterPeriodicity.Month)]
    private sealed class TotalsWithLongName : AccumulationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }

        [Resource]
        public decimal Quantity { get; set; }
    }

    private enum CustomerKind
    {
        Retail,
        Wholesale,
    }

    private enum DeliveryWay : short
    {
        Pickup,
        Courier,
    }

    [InformationRegister("enumerated_tariffs", Periodicity = RegisterPeriodicity.Day)]
    private sealed class EnumeratedTariff : InformationRecord
    {
        [Dimension]
        public Guid Nomenclature { get; set; }

        [Dimension]
        public CustomerKind Kind { get; set; }

        [Resource]
        public decimal Value { get; set; }

        [Requisite]
        public DeliveryWay? Delivery { get; set; }
    }

    [AccumulationRegister("enumerated_resource")]
    private sealed class EnumeratedResource : AccumulationRecord
    {
        [Dimension]
        public Guid Warehouse { get; set; }

        [Resource]
        public decimal Quantity { get; set; }

        [Resource]
        public CustomerKind Kind { get; set; }
    }

    [InformationRegister("nullable_enumerated_resource")]
    private sealed class NullableEnumeratedResource : InformationRecord
    {
        [Dimension]
        public Guid Nomenclature { get; set; }

        [Resource]
        public CustomerKind? Kind { get; set; }
    }
}
