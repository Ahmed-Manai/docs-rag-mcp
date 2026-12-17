using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace DocsRagMcp.Storage;

/// <summary>
/// Every embedding in the index, copied into one array so a search can compare the query with all
/// of them without reading them from SQLite again. Reading the rows is most of a search's time: on
/// 100,000 chunks, about 210 of 310 milliseconds (see samples/bench/search-bench.cs). The copy is
/// tagged with the index generation it was read at and is never changed afterwards; a newer
/// generation means a new copy.
/// </summary>
internal sealed class VectorCache
{
    private readonly float[] _values;
    private readonly int[] _offsets;

    private VectorCache(string generation, long[] ids, string[] paths, int[] offsets, int[] lengths, float[] values)
    {
        Generation = generation;
        Ids = ids;
        Paths = paths;
        _offsets = offsets;
        Lengths = lengths;
        _values = values;
    }

    public string Generation { get; }

    public long[] Ids { get; }

    public string[] Paths { get; }

    public int[] Lengths { get; }

    public int Count => Ids.Length;

    public ReadOnlySpan<float> Vector(int index) => _values.AsSpan(_offsets[index], Lengths[index]);

    /// <summary>
    /// Reads every chunk's id, file and embedding, in the order a search without the cache reads
    /// them, so both rank ties the same way. The rows are read in one transaction, so the copy is a
    /// consistent snapshot even while another connection writes.
    /// </summary>
    public static async Task<VectorCache> LoadAsync(SqliteConnection connection, string generation, CancellationToken cancellationToken)
    {
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        long rows;
        long floats;
        await using (var size = connection.CreateCommand())
        {
            size.CommandText = "SELECT COUNT(*), COALESCE(SUM(length(embedding) / 4), 0) FROM chunks";
            await using var reader = await size.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            rows = reader.GetInt64(0);
            floats = reader.GetInt64(1);
        }

        var ids = new long[rows];
        var paths = new string[rows];
        var offsets = new int[rows];
        var lengths = new int[rows];
        var values = new float[floats];

        // Each file has many chunks: keep one string per path instead of one per chunk.
        var pathNames = new Dictionary<string, string>(StringComparer.Ordinal);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, source_path, embedding FROM chunks";
        await using var rowsReader = await command.ExecuteReaderAsync(cancellationToken);

        var row = 0;
        var offset = 0;
        while (await rowsReader.ReadAsync(cancellationToken))
        {
            var path = rowsReader.GetString(1);
            if (!pathNames.TryGetValue(path, out var shared))
            {
                pathNames[path] = shared = path;
            }

            var vector = MemoryMarshal.Cast<byte, float>(rowsReader.GetFieldValue<byte[]>(2));
            ids[row] = rowsReader.GetInt64(0);
            paths[row] = shared;
            offsets[row] = offset;
            lengths[row] = vector.Length;
            vector.CopyTo(values.AsSpan(offset));
            offset += vector.Length;
            row++;
        }

        await transaction.CommitAsync(cancellationToken);
        return new VectorCache(generation, ids, paths, offsets, lengths, values);
    }
}
