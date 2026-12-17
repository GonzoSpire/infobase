using System.Text.RegularExpressions;

namespace Infobase;

/// <summary>
/// The tenancy of a store that keeps tenants: the standard column every table starts with, and
/// the setting of the transaction that holds the tenant. PostgreSQL gives the column its value
/// and lets a session see and change the rows of the tenant of its transaction alone.
/// </summary>
public sealed class InfobaseTenancy
{
    private static readonly Regex ColumnPattern = new("^[a-z][a-z0-9_]{0,62}$", RegexOptions.Compiled);

    private static readonly Regex SettingPattern = new("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$", RegexOptions.Compiled);

    // A table of the registers, of the catalogs or of the document kinds already has these columns for its own, and "version" is the name
    // under which the readers of the catalogs and of the documents answer the version of a row.
    private static readonly HashSet<string> StandardColumns =
    [
        "period", "recorder", "line_number", "movement", "id", "code", "description", "parent", "is_group", "owner", "deletion_mark", "predefined", "version",
        "number", "number_period", "date", "posted",
    ];

    /// <summary>The name of the policy of the tenant, the same on every table.</summary>
    public const string PolicyName = "tenant";

    private InfobaseTenancy(string columnName, string settingName)
    {
        ColumnName = columnName;
        SettingName = settingName;
    }

    /// <summary>Name of the column of the tenant, which every table starts with.</summary>
    public string ColumnName { get; }

    /// <summary>
    /// Name of the setting of the transaction that holds the tenant. The application sets it
    /// before it reads or writes, with <c>set_config</c> inside the transaction.
    /// </summary>
    public string SettingName { get; }

    /// <summary>The column quoted for SQL.</summary>
    internal string QuotedColumnName => Naming.Quote(ColumnName);

    /// <summary>
    /// The value PostgreSQL gives the column of a new row: the setting of the transaction as a
    /// uuid, or NULL without a setting, which no NOT NULL column takes.
    /// </summary>
    internal string Value => $"NULLIF(current_setting('{SettingName}', true), '')::uuid";

    /// <summary>Whether a row belongs to the tenant of the transaction: the policy of every table.</summary>
    internal string BelongsToTenant => $"{QuotedColumnName} = {Value}";

    /// <exception cref="InvalidOperationException">A name is not one PostgreSQL takes for it.</exception>
    internal static InfobaseTenancy Create(string? column, string? setting)
    {
        if (column is null || !ColumnPattern.IsMatch(column) || StandardColumns.Contains(column))
        {
            throw new InvalidOperationException(
                $"The column of the tenant '{column}' must be a lowercase letter, then lowercase letters, digits or underscores, "
                + "up to 63 characters, and not a column a table already has for its own, like 'owner'.");
        }

        if (setting is null || !SettingPattern.IsMatch(setting))
        {
            throw new InvalidOperationException(
                $"The setting of the tenant '{setting}' must be lowercase letters, digits and underscores in parts separated by dots, "
                + "like 'infobase.tenant_id'.");
        }

        return new InfobaseTenancy(column, setting);
    }
}
