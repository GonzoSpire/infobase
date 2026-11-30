using System.Text.RegularExpressions;

namespace Infobase;

/// <summary>Names of tables and columns: snake_case, quoted where SQL needs it.</summary>
internal static class Naming
{
    private static readonly Regex LowerCaseOrDigitBeforeUpperCase = new("([a-z0-9])([A-Z])", RegexOptions.Compiled);
    private static readonly Regex AcronymBeforeWord = new("([A-Z]+)([A-Z][a-z])", RegexOptions.Compiled);

    /// <summary><c>PriceType</c> becomes <c>price_type</c>, <c>NomenclatureID</c> becomes <c>nomenclature_id</c>.</summary>
    public static string SnakeCase(string name) =>
        AcronymBeforeWord.Replace(LowerCaseOrDigitBeforeUpperCase.Replace(name, "$1_$2"), "$1_$2").ToLowerInvariant();

    public static string Quote(string identifier) => $"\"{identifier}\"";
}
