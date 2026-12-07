using Npgsql;

namespace Infobase.Registers;

/// <summary>
/// The offsets of the time zone of a store as PostgreSQL answers them on a connection, in the
/// transaction of a session when it has one.
/// </summary>
internal sealed class NpgsqlZoneOracle(InfobaseSqlBuilder sql, NpgsqlConnection connection, NpgsqlTransaction? transaction) : IZoneOracle
{
    public async Task<IReadOnlyList<int>> OffsetsAtAsync(IReadOnlyCollection<long> seconds, CancellationToken cancellationToken)
    {
        await using var command = sql.ZoneOffsets(seconds).ToCommand(connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var offsets = new Dictionary<long, int>(seconds.Count);
        while (await reader.ReadAsync(cancellationToken))
        {
            offsets[reader.GetInt64(0)] = reader.GetInt32(1);
        }

        // The rows come back in no order of the array: every instant is answered by its own.
        return seconds.Select(second => offsets[second]).ToArray();
    }

    public async Task<IReadOnlyList<ZoneChange>> ChangesAsync(long from, long to, long step, CancellationToken cancellationToken)
    {
        await using var command = sql.ZoneChanges(from, to, step).ToCommand(connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var changes = new List<ZoneChange>();
        while (await reader.ReadAsync(cancellationToken))
        {
            changes.Add(new ZoneChange(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetInt32(3)));
        }

        return changes;
    }
}
