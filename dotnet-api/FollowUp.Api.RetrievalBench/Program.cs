// Retrieval checks and measurements on a LOCAL, THROWAWAY PostgreSQL. Never point this at the site database.
//   BENCH_DATABASE_URL  Npgsql connection string of a scratch database (required)
//   BENCH_DIMS (768)    BENCH_CHUNKS (30000)
//   dotnet run --project FollowUp.Api.RetrievalBench -- seed | index | run
// "run" checks that every strategy returns only eligible chunks and agrees with exact search, then prints timings.
using System.Diagnostics;
using Npgsql;
using NpgsqlTypes;

var url = Environment.GetEnvironmentVariable("BENCH_DATABASE_URL") ?? throw new InvalidOperationException("Set BENCH_DATABASE_URL to a scratch database.");
var dims = int.Parse(Environment.GetEnvironmentVariable("BENCH_DIMS") ?? "768");
var total = int.Parse(Environment.GetEnvironmentVariable("BENCH_CHUNKS") ?? "30000");
const string profile = "bench:test:v1";
var mode = args.FirstOrDefault() ?? "run";
await using var db = NpgsqlDataSource.Create(url);
var store = new KnowledgeStore(db);
var rng = new Random(42);
var failures = 0;

if (mode == "seed") await SeedAsync();
else if (mode == "index")
{
    var timer = Stopwatch.StartNew();
    await store.EnsureVectorIndexAsync(CancellationToken.None);
    Console.WriteLine($"HNSW build: {timer.Elapsed.TotalSeconds:F1}s");
}
else await RunAsync();
return failures == 0 ? 0 : 1;

async Task SeedAsync()
{
    await Exec("CREATE EXTENSION IF NOT EXISTS vector");
    await Exec("DROP TABLE IF EXISTS knowledge_jobs, knowledge_chunks, knowledge_pages, knowledge_sources, knowledge_runtime CASCADE");
    await KnowledgeEndpoints.InitializeAsync(db);
    var sources = new[] { ("ready", true), ("ready", true), ("ready", true), ("indexing", true), ("ready", false) }
        .Select((s, i) => (Id: Guid.NewGuid(), Status: s.Item1, Active: s.Item2, Index: i)).ToArray();
    foreach (var s in sources)
        await Exec($"INSERT INTO knowledge_sources(source_id,title,category,author,file_name,permission_note,is_active,status,file_bytes,file_hash,file_type) VALUES('{s.Id}','source {s.Index}','c','a','f.txt','owned',{s.Active},'{s.Status}','\\x00','h{s.Index}','txt')");
    var vocab = Enumerable.Range(0, 8000).Select(_ => string.Concat(Enumerable.Range(0, rng.Next(3, 8)).Select(_ => "ابتثجحخدذرزسشصضطظعغفقكلمنهوي"[rng.Next(28)]))).ToArray();
    var centroids = Enumerable.Range(0, 300).Select(_ => Unit(Gauss(dims))).ToArray();
    var started = Stopwatch.StartNew();
    // 4 normal sources share the chunks; sources 3 (still indexing) and 4 (disabled) get a few near-copies of the query topics.
    await using (var import = await db.OpenConnectionAsync())
    await using (var writer = await import.BeginBinaryImportAsync("COPY knowledge_chunks(id,source_id,page_number,chunk_number,content,embedding,profile) FROM STDIN (FORMAT BINARY)"))
    {
        for (var i = 0; i < total; i++)
        {
            var source = i % 100 == 0 ? sources[3 + (i / 100) % 2] : sources[i % 3];
            var vector = Unit(Mix(centroids[i % centroids.Length], 0.7));
            var words = Enumerable.Range(0, 180).Select(_ => vocab[(int)(vocab.Length * Math.Pow(rng.NextDouble(), 2.5))]);
            var text = string.Join(' ', words); if (text.Length > 1250) text = text[..1250];
            await writer.StartRowAsync();
            await writer.WriteAsync(Guid.NewGuid(), NpgsqlDbType.Uuid); await writer.WriteAsync(source.Id, NpgsqlDbType.Uuid);
            await writer.WriteAsync(i / 50 + 1, NpgsqlDbType.Integer); await writer.WriteAsync(i % 50 + 1, NpgsqlDbType.Integer);
            await writer.WriteAsync(text, NpgsqlDbType.Text); await writer.WriteAsync(vector, NpgsqlDbType.Array | NpgsqlDbType.Real);
            await writer.WriteAsync(profile, NpgsqlDbType.Text);
        }
        await writer.CompleteAsync();
    }
    Console.WriteLine($"seeded {total} chunks x {dims} dims in {started.Elapsed.TotalSeconds:F1}s");
    started.Restart();
    await KnowledgeEndpoints.InitializeAsync(db); // second run backfills embedding_vector (what a deploy does for existing rows)
    await Exec("UPDATE knowledge_sources SET chunk_count=(SELECT count(*) FROM knowledge_chunks c WHERE c.source_id=knowledge_sources.source_id)");
    await Exec("ANALYZE knowledge_chunks");
    Console.WriteLine($"backfill pgvector column + tsvector + GIN: {started.Elapsed.TotalSeconds:F1}s");
    Console.WriteLine(await Scalar("SELECT pg_size_pretty(pg_total_relation_size('knowledge_chunks')) || ' total, heap ' || pg_size_pretty(pg_relation_size('knowledge_chunks')) || ', toast ' || pg_size_pretty(pg_total_relation_size('knowledge_chunks')-pg_relation_size('knowledge_chunks')-pg_indexes_size('knowledge_chunks')) || ', indexes ' || pg_size_pretty(pg_indexes_size('knowledge_chunks'))"));
}

async Task RunAsync()
{
    var centroidsQueries = new List<float[]>();
    // Queries: stored chunk vectors with noise, i.e. questions that sit near real topics.
    await using (var connection = await db.OpenConnectionAsync())
    await using (var command = new NpgsqlCommand($"SELECT embedding FROM knowledge_chunks WHERE profile=$1 ORDER BY random() LIMIT {Environment.GetEnvironmentVariable("BENCH_QUERIES") ?? "20"}", connection))
    {
        command.Parameters.AddWithValue(profile);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) centroidsQueries.Add(Unit(Mix(reader.GetFieldValue<float[]>(0), 0.15)));
    }
    var strategies = new SearchStrategy[] { SearchStrategy.Streaming, SearchStrategy.Memory, SearchStrategy.ExactVector, SearchStrategy.Hnsw };
    var exact = new List<IReadOnlyList<KnowledgeHit>>();
    if (Environment.GetEnvironmentVariable("BENCH_SKIP_VECTOR") != "1")
        foreach (var q in centroidsQueries) exact.Add(await store.SearchAsync(q, profile, 24, SearchStrategy.Streaming, default));
    var eligibleIds = new HashSet<Guid>();
    await using (var c = await db.OpenConnectionAsync())
    await using (var cmd = new NpgsqlCommand("SELECT c.id FROM knowledge_chunks c JOIN knowledge_sources s USING(source_id) WHERE s.is_active AND s.status='ready'", c))
    await using (var r = await cmd.ExecuteReaderAsync())
        while (await r.ReadAsync()) eligibleIds.Add(r.GetGuid(0));
    Console.WriteLine($"{total} chunks, {dims} dims, {centroidsQueries.Count} queries, topK=24");
    foreach (var strategy in Environment.GetEnvironmentVariable("BENCH_SKIP_VECTOR") == "1" ? [] : strategies)
    {
        var times = new List<double>(); double recall = 0; var top1 = 0; var leaks = 0;
        for (var i = 0; i < centroidsQueries.Count + 3; i++)
        {
            var q = centroidsQueries[i % centroidsQueries.Count];
            var timer = Stopwatch.StartNew();
            var hits = await store.SearchAsync(q, profile, 24, strategy, default);
            var ms = timer.Elapsed.TotalMilliseconds;
            if (i < 3 && strategy == SearchStrategy.Memory) { Console.WriteLine($"  Memory warm-up call (first one loads the index): {ms:F0} ms"); continue; }
            if (i < 3) continue;
            times.Add(ms);
            var reference = exact[i % centroidsQueries.Count];
            recall += hits.Select(h => h.Id).Intersect(reference.Select(h => h.Id)).Count() / (double)reference.Count;
            if (hits.Count > 0 && hits[0].Id == reference[0].Id) top1++;
            leaks += hits.Count(h => !eligibleIds.Contains(h.Id));
        }
        times.Sort();
        var n = times.Count;
        Console.WriteLine($"{strategy,-12} p50 {times[n / 2],8:F1} ms  p95 {times[(int)(n * 0.95)],8:F1} ms  recall@24 {recall / n:P1}  top1 {top1 / (double)n:P0}  ineligible hits {leaks}");
        Check(leaks == 0, $"{strategy} never returns chunks of draft or disabled sources");
        if (strategy != SearchStrategy.Hnsw) Check(recall / n > 0.999, $"{strategy} equals exact search");
        else Check(recall / n > 0.9, "HNSW recall@24 above 90%");
    }
    // Old per-question costs, for comparison with the new paths.
    var oldCoverage = await TimeSql("""
        SELECT NOT EXISTS(SELECT 1 FROM knowledge_chunks c JOIN knowledge_sources s ON s.source_id=c.source_id
            WHERE s.is_active AND s.status='ready' AND length(btrim(s.permission_note))>0 AND c.profile=$1 AND cardinality(c.embedding)=$2
            AND (c.embedding_vector IS NULL OR public.vector_dims(c.embedding_vector)<>$2))
        """, 5);
    Console.WriteLine($"old pgvector coverage check per question: {oldCoverage:F1} ms");
    var terms = new List<string[]>();
    await using (var c = await db.OpenConnectionAsync())
    await using (var cmd = new NpgsqlCommand($"SELECT content FROM knowledge_chunks ORDER BY random() LIMIT {Environment.GetEnvironmentVariable("BENCH_KEYWORD_QUERIES") ?? "6"}", c))
    await using (var r = await cmd.ExecuteReaderAsync())
        while (await r.ReadAsync()) terms.Add(r.GetString(0).Split(' ').Where(w => w.Length > 3).Take(3).ToArray());
    var oldTimes = new List<double>(); var newTimes = new List<double>(); var same = 0;
    foreach (var t in terms)
    {
        var timer = Stopwatch.StartNew();
        var old = await OldKeywordAsync(t); oldTimes.Add(timer.Elapsed.TotalMilliseconds);
        timer.Restart();
        var now = await store.KeywordSearchAsync(t, profile, 5, default); newTimes.Add(timer.Elapsed.TotalMilliseconds);
        if (now.Count > 0 && old.Count > 0 && now.Select(h => h.Id).Intersect(old).Any()) same++;
    }
    oldTimes.Sort(); newTimes.Sort();
    Console.WriteLine($"keyword search p50: old {oldTimes[oldTimes.Count / 2]:F0} ms (full scan) -> new {newTimes[newTimes.Count / 2]:F1} ms (GIN); overlapping top-5 on {same}/{terms.Count} queries");
    Check(same >= terms.Count * 0.8, "new keyword search finds mostly the same chunks as the old one");
    Console.WriteLine(await Scalar("SELECT 'indexes: ' || (SELECT string_agg(indexrelid::regclass || ' ' || pg_size_pretty(pg_relation_size(indexrelid)), ', ') FROM pg_index WHERE indrelid='knowledge_chunks'::regclass)"));
}

async Task<List<Guid>> OldKeywordAsync(string[] terms)
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("""
        WITH q AS (SELECT to_tsquery('simple', $3) AS query),
        normalized AS (
            SELECT c.id,c.content,
                to_tsvector('simple', regexp_replace(translate(regexp_replace(c.content, '[\u064b-\u065f\u0670]', '', 'g'), 'أإآى', 'اايي'), '(^|\s)ال', '\1', 'g')) AS doc
            FROM knowledge_chunks c JOIN knowledge_sources s ON s.source_id=c.source_id
            WHERE s.is_active AND s.status='ready' AND length(btrim(s.permission_note))>0 AND c.profile=$1
        )
        SELECT n.id FROM normalized n, q WHERE n.doc @@ q.query ORDER BY ts_rank_cd(n.doc, q.query) DESC, n.id LIMIT $2
        """, connection);
    command.Parameters.AddWithValue(profile); command.Parameters.AddWithValue(5);
    command.Parameters.AddWithValue(string.Join(" | ", terms.Select(t => t + ":*")));
    var ids = new List<Guid>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync()) ids.Add(reader.GetGuid(0));
    return ids;
}

async Task<double> TimeSql(string sql, int repeats)
{
    var best = new List<double>();
    for (var i = 0; i < repeats; i++)
    {
        await using var connection = await db.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(profile); command.Parameters.AddWithValue(dims);
        var timer = Stopwatch.StartNew(); await command.ExecuteScalarAsync(); best.Add(timer.Elapsed.TotalMilliseconds);
    }
    best.Sort(); return best[best.Count / 2];
}
async Task Exec(string sql) { await using var c = await db.OpenConnectionAsync(); await using var cmd = new NpgsqlCommand(sql, c) { CommandTimeout = 600 }; await cmd.ExecuteNonQueryAsync(); }
async Task<string> Scalar(string sql) { await using var c = await db.OpenConnectionAsync(); await using var cmd = new NpgsqlCommand(sql, c); return Convert.ToString(await cmd.ExecuteScalarAsync()) ?? ""; }
void Check(bool ok, string name) { if (!ok) { failures++; Console.WriteLine("FAIL: " + name); } else Console.WriteLine("ok: " + name); }
float[] Gauss(int n) => Enumerable.Range(0, n).Select(_ => (float)(Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble()))).ToArray();
float[] Mix(float[] center, double noise) { var g = Gauss(center.Length); var unit = Unit(center); return unit.Select((v, i) => v + (float)(noise * g[i] / Math.Sqrt(center.Length))).ToArray(); }
float[] Unit(float[] v) { var n = (float)Math.Sqrt(v.Sum(x => (double)x * x)); return v.Select(x => x / n).ToArray(); }
