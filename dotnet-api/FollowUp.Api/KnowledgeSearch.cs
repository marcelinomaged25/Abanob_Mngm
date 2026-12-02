using Npgsql;
using System.Globalization;
using System.Numerics;

internal enum SearchStrategy { Hnsw, ExactVector, Memory, Streaming }

// Retrieval paths for a large library (tens of thousands of chunks). Everything here is optional and falls back
// to the exact real[] cosine search, so a database without pgvector keeps working.
internal sealed partial class KnowledgeStore
{
    internal const int MaxHnswDimensions = 2000; // pgvector's limit for HNSW on the vector type
    private const int AnnCandidates = 120;       // candidates taken from the index before the eligibility filter
    private static readonly SemaphoreSlim IndexGate = new(1, 1);
    private readonly SemaphoreSlim memoryLoad = new(1, 1);
    private MemoryIndex? memory;

    private sealed record MemoryIndex(long Revision, string Profile, int Dimensions, Guid[] Ids, float[]? Matrix);

    private static string HnswName(int dimensions) => $"knowledge_chunks_hnsw_{dimensions.ToString(CultureInfo.InvariantCulture)}";

    private static async Task<bool> HnswReadyAsync(NpgsqlConnection connection, string schema, int dimensions, CancellationToken ct)
    {
        _ = schema;
        await using var command = new NpgsqlCommand("SELECT coalesce((SELECT i.indisvalid AND i.indisready FROM pg_index i WHERE i.indexrelid=to_regclass($1)), false)", connection);
        command.Parameters.AddWithValue(HnswName(dimensions));
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    // Builds the HNSW index for each embedding size in use. Needs pgvector 0.5+ already installed by an admin;
    // never installs anything, never blocks writes (CONCURRENTLY), and any failure just leaves the exact search in place.
    internal async Task EnsureVectorIndexAsync(CancellationToken ct)
    {
        if (!await IndexGate.WaitAsync(0, ct)) return;
        try
        {
            await using var connection = await db.OpenConnectionAsync(ct);
            var schema = await VectorSchemaAsync(connection, null, ct);
            if (schema is null) return;
            var sizes = new List<int>();
            await using (var find = new NpgsqlCommand("SELECT DISTINCT cardinality(embedding) FROM knowledge_chunks WHERE embedding_vector IS NOT NULL", connection))
            await using (var reader = await find.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) sizes.Add(reader.GetInt32(0));
            foreach (var size in sizes.Where(size => size is > 0 and <= MaxHnswDimensions))
            {
                if (await HnswReadyAsync(connection, schema, size, ct)) continue;
                var ns = Quote(schema); var name = Quote(HnswName(size)); var d = size.ToString(CultureInfo.InvariantCulture);
                // A failed earlier CONCURRENTLY build leaves an invalid index behind; drop it before retrying.
                await using (var drop = new NpgsqlCommand($"DROP INDEX IF EXISTS {name}", connection)) await drop.ExecuteNonQueryAsync(ct);
                await using var create = new NpgsqlCommand($"""
                    CREATE INDEX CONCURRENTLY IF NOT EXISTS {name} ON knowledge_chunks
                    USING hnsw ((embedding_vector::{ns}.vector({d})) {ns}.vector_cosine_ops) WITH (m = 16, ef_construction = 64)
                    WHERE cardinality(embedding) = {d}
                    """, connection) { CommandTimeout = 3600 };
                await create.ExecuteNonQueryAsync(ct);
            }
        }
        catch (Exception error) when (error is NpgsqlException or InvalidOperationException or OperationCanceledException)
        { /* Optional optimization: the exact search keeps answering. */ }
        finally { IndexGate.Release(); }
    }

    private static async Task<IReadOnlyList<KnowledgeHit>> HnswSearchAsync(NpgsqlConnection connection, string schema,
        float[] embedding, string profile, int topK, CancellationToken ct)
    {
        var ns = Quote(schema); var d = embedding.Length.ToString(CultureInfo.InvariantCulture);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var setting = new NpgsqlCommand("SELECT set_config('hnsw.ef_search', $1, true)", connection, transaction))
        {
            setting.Parameters.AddWithValue(AnnCandidates.ToString(CultureInfo.InvariantCulture));
            await setting.ExecuteScalarAsync(ct);
        }
        // The index is searched first; sources are filtered afterwards so draft or disabled sources never surface.
        // Expression and WHERE clause repeat the index definition so the planner can use it.
        await using var command = new NpgsqlCommand($"""
            WITH ann AS MATERIALIZED (
                SELECT c.id,c.source_id,c.page_number,c.chunk_number,c.content,
                    1-((c.embedding_vector::{ns}.vector({d})) OPERATOR({ns}.<=>) $2::{ns}.vector({d})) AS similarity
                FROM knowledge_chunks c WHERE cardinality(c.embedding) = {d} AND c.profile=$1
                ORDER BY (c.embedding_vector::{ns}.vector({d})) OPERATOR({ns}.<=>) $2::{ns}.vector({d}) LIMIT {AnnCandidates}
            )
            SELECT a.id,a.source_id,s.title,s.category,a.page_number,a.chunk_number,a.content,a.similarity
            FROM ann a JOIN knowledge_sources s ON s.source_id=a.source_id
            WHERE s.is_active AND s.status='ready' AND length(btrim(s.permission_note))>0
            ORDER BY a.similarity DESC,a.id LIMIT $3
            """, connection, transaction);
        command.Parameters.AddWithValue(profile); command.Parameters.AddWithValue(VectorLiteral(embedding)); command.Parameters.AddWithValue(topK);
        var result = new List<KnowledgeHit>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                if (!reader.IsDBNull(7) && double.IsFinite(reader.GetDouble(7))) result.Add(ReadHit(reader, Math.Clamp(reader.GetDouble(7), -1, 1)));
        await transaction.CommitAsync(ct);
        return result;
    }

    // Exact cosine over a normalized copy of the embeddings kept in API memory, reloaded when the source revision changes.
    // Reading 30k embeddings out of Postgres on every question is what makes the plain real[] path slow.
    // Skipped (returns null) when the matrix would exceed KNOWLEDGE_MEMORY_INDEX_MAX_MB (default 192).
    private async Task<IReadOnlyList<KnowledgeHit>?> MemorySearchAsync(NpgsqlConnection connection, float[] embedding, string profile, int topK, CancellationToken ct)
    {
        var revision = await RevisionAsync(ct);
        var index = memory;
        if (index is null || index.Revision != revision || index.Profile != profile || index.Dimensions != embedding.Length)
        {
            await memoryLoad.WaitAsync(ct);
            try
            {
                index = memory;
                if (index is null || index.Revision != revision || index.Profile != profile || index.Dimensions != embedding.Length)
                    memory = index = await LoadMemoryIndexAsync(connection, profile, embedding.Length, revision, ct);
            }
            finally { memoryLoad.Release(); }
        }
        if (index.Matrix is null) return null;
        var query = Normalized(embedding);
        var dims = index.Dimensions;
        var best = new PriorityQueue<int, float>();
        for (var row = 0; row < index.Ids.Length; row++)
        {
            var score = Dot(index.Matrix.AsSpan(row * dims, dims), query);
            if (best.Count < topK) best.Enqueue(row, score);
            else if (best.TryPeek(out _, out var minimum) && score > minimum) { best.Dequeue(); best.Enqueue(row, score); }
        }
        var scores = new Dictionary<Guid, double>();
        foreach (var (row, score) in best.UnorderedItems) scores[index.Ids[row]] = Math.Clamp(score, -1f, 1f);
        if (scores.Count == 0) return [];
        await using var command = new NpgsqlCommand("""
            SELECT c.id,c.source_id,s.title,s.category,c.page_number,c.chunk_number,c.content
            FROM knowledge_chunks c JOIN knowledge_sources s ON s.source_id=c.source_id
            WHERE c.id = ANY($1) AND s.is_active AND s.status='ready' AND length(btrim(s.permission_note))>0 AND c.profile=$2
            """, connection);
        command.Parameters.AddWithValue(scores.Keys.ToArray()); command.Parameters.AddWithValue(profile);
        var hits = new List<KnowledgeHit>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) hits.Add(ReadHit(reader, scores[reader.GetGuid(0)]));
        return hits.OrderByDescending(hit => hit.Similarity).ThenBy(hit => hit.Id).ToArray();
    }

    private static async Task<MemoryIndex> LoadMemoryIndexAsync(NpgsqlConnection connection, string profile, int dims, long revision, CancellationToken ct)
    {
        const string eligible = "FROM knowledge_chunks c JOIN knowledge_sources s ON s.source_id=c.source_id WHERE s.is_active AND s.status='ready' AND length(btrim(s.permission_note))>0 AND c.profile=$1 AND cardinality(c.embedding)=$2";
        long count;
        await using (var counter = new NpgsqlCommand($"SELECT count(*) {eligible}", connection))
        {
            counter.Parameters.AddWithValue(profile); counter.Parameters.AddWithValue(dims);
            count = (long)(await counter.ExecuteScalarAsync(ct))!;
        }
        var maxMegabytes = int.TryParse(Environment.GetEnvironmentVariable("KNOWLEDGE_MEMORY_INDEX_MAX_MB"), out var configured) ? Math.Clamp(configured, 0, 4096) : 192;
        if (count * dims * 4L > maxMegabytes * 1024L * 1024L) return new MemoryIndex(revision, profile, dims, [], null);
        var ids = new Guid[count];
        var matrix = new float[count * dims];
        var loaded = 0;
        await using var command = new NpgsqlCommand($"SELECT c.id,c.embedding {eligible} ORDER BY c.id", connection);
        command.Parameters.AddWithValue(profile); command.Parameters.AddWithValue(dims);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (loaded < count && await reader.ReadAsync(ct))
        {
            var stored = reader.GetFieldValue<float[]>(1);
            if (stored.Length != dims || stored.Any(value => !float.IsFinite(value))) continue;
            var norm = Math.Sqrt(stored.Sum(value => (double)value * value));
            if (norm <= 0) continue;
            ids[loaded] = reader.GetGuid(0);
            for (var i = 0; i < dims; i++) matrix[loaded * dims + i] = (float)(stored[i] / norm);
            loaded++;
        }
        if (loaded < count) { Array.Resize(ref ids, loaded); Array.Resize(ref matrix, loaded * dims); }
        return new MemoryIndex(revision, profile, dims, ids, matrix);
    }

    private static float[] Normalized(float[] value)
    {
        var norm = (float)Math.Sqrt(value.Sum(item => (double)item * item));
        return value.Select(item => item / norm).ToArray();
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero; var i = 0;
        for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count)
            sum += new Vector<float>(a.Slice(i)) * new Vector<float>(b.Slice(i));
        var total = Vector.Sum(sum);
        for (; i < a.Length; i++) total += a[i] * b[i];
        return total;
    }
}
