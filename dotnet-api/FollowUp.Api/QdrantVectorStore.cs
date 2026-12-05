using System.Globalization;
using System.Text;
using System.Text.Json;

// Optional Qdrant retrieval for the chat. It is registered only when QDRANT_URL and QDRANT_API_KEY are both set, and
// every failure falls back to the Postgres path, so a deployment without those variables behaves exactly as before.
internal sealed class QdrantOptions
{
    internal required string Url { get; init; }
    internal required string ApiKey { get; init; }
    internal string Collection { get; init; } = "knowledge_chunks";
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    internal static QdrantOptions? FromEnvironment()
    {
        var url = (Environment.GetEnvironmentVariable("QDRANT_URL") ?? "").Trim().TrimEnd('/');
        var key = (Environment.GetEnvironmentVariable("QDRANT_API_KEY") ?? "").Trim();
        if (url.Length == 0 || key.Length == 0) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            Console.Error.WriteLine("QDRANT_URL is not an absolute http(s) URL; Qdrant retrieval stays off.");
            return null;
        }
        var collection = (Environment.GetEnvironmentVariable("QDRANT_COLLECTION") ?? "").Trim();
        if (collection.Length == 0) collection = "knowledge_chunks";
        if (!collection.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-'))
        {
            Console.Error.WriteLine("QDRANT_COLLECTION may only contain letters, digits, '_' and '-'; Qdrant retrieval stays off.");
            return null;
        }
        var seconds = int.TryParse(Environment.GetEnvironmentVariable("QDRANT_TIMEOUT_SECONDS"), out var configured) ? Math.Clamp(configured, 1, 30) : 5;
        return new QdrantOptions { Url = url, ApiKey = key, Collection = collection, Timeout = TimeSpan.FromSeconds(seconds) };
    }
}

internal sealed class QdrantUnavailableException(string message) : Exception(message);

// Searches the Qdrant collection that scripts/qdrant-ingest.mjs fills from knowledge_chunks.
// Which sources may be shown is still decided by Postgres: the eligible source ids are read once per knowledge revision
// and passed as a filter, so a draft or disabled source can never surface through Qdrant.
internal sealed class QdrantVectorStore(
    KnowledgeStore store,
    IHttpClientFactory factory,
    QdrantOptions options,
    ILogger<QdrantVectorStore>? logger = null) : IKnowledgeVectorStore
{
    private static readonly TimeSpan ReadyTtl = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim eligibleGate = new(1, 1);
    private readonly SemaphoreSlim readyGate = new(1, 1);
    private long eligibleRevision = -1;
    private string[] eligible = [];
    private DateTime readyCheckedAt = DateTime.MinValue;
    private bool ready;

    public string StoreName => "qdrant";

    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(float[] embedding, string profile, int topK, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(embedding);
        if (string.IsNullOrWhiteSpace(profile)) throw new ArgumentException("An embedding profile is required.", nameof(profile));
        topK = Math.Clamp(topK, 1, 100);
        await EnsureReadyAsync(cancellationToken);
        var sources = await EligibleSourcesAsync(cancellationToken);
        if (sources.Length == 0) return [];
        var body = JsonSerializer.Serialize(new
        {
            query = embedding,
            filter = new
            {
                must = new object[]
                {
                    new { key = "profile", match = new { value = profile } },
                    new { key = "source_id", match = new { any = sources } }
                }
            },
            limit = topK,
            with_payload = true,
            with_vector = false
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint($"collections/{Uri.EscapeDataString(options.Collection)}/points/query"))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        using var response = await SendAsync(request, cancellationToken);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ReadHits(document.RootElement, topK);
    }

    // Keyword (Arabic tsvector) search stays in Postgres; it is not duplicated into Qdrant.
    public Task<IReadOnlyList<KnowledgeHit>> KeywordSearchAsync(string[] terms, string profile, int topK, CancellationToken cancellationToken) =>
        store.KeywordSearchAsync(terms, profile, topK, cancellationToken);

    // Qdrant is only trusted while it holds every chunk Postgres has. New sources indexed after the one-time copy would
    // otherwise be invisible to the chat, which is worse than a slower answer, so a short collection falls back until
    // scripts/qdrant-ingest.mjs runs again.
    private async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (ready && DateTime.UtcNow - readyCheckedAt < ReadyTtl) return;
        await readyGate.WaitAsync(cancellationToken);
        try
        {
            if (ready && DateTime.UtcNow - readyCheckedAt < ReadyTtl) return;
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint($"collections/{Uri.EscapeDataString(options.Collection)}/points/count"))
            {
                Content = new StringContent("{\"exact\":true}", Encoding.UTF8, "application/json")
            };
            using var response = await SendAsync(request, cancellationToken);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var points = document.RootElement.TryGetProperty("result", out var result)
                && result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("count", out var count)
                && count.ValueKind == JsonValueKind.Number
                && count.TryGetInt64(out var parsed) ? parsed : 0;
            var expected = points > 0 ? await store.TotalChunkCountAsync(cancellationToken) : 0;
            var wasReady = ready;
            ready = points > 0 && points >= expected;
            readyCheckedAt = DateTime.UtcNow;
            if (wasReady != ready)
                logger?.Log(ready ? LogLevel.Information : LogLevel.Warning,
                    ready
                        ? "Qdrant collection {Collection} is serving {Points} points."
                        : "Qdrant is behind Postgres ({Points} of {Expected} chunks); using the Postgres retrieval path until scripts/qdrant-ingest.mjs runs again.",
                    options.Collection, points, expected);
            if (!ready) throw new QdrantUnavailableException($"Qdrant holds {points} of {expected} chunks.");
        }
        finally { readyGate.Release(); }
    }

    private async Task<string[]> EligibleSourcesAsync(CancellationToken cancellationToken)
    {
        var revision = await store.RevisionAsync(cancellationToken);
        if (revision == eligibleRevision && eligible.Length > 0) return eligible;
        await eligibleGate.WaitAsync(cancellationToken);
        try
        {
            if (revision != eligibleRevision || eligible.Length == 0)
            {
                eligible = await store.EligibleSourceIdsAsync(cancellationToken);
                eligibleRevision = revision;
            }
            return eligible;
        }
        finally { eligibleGate.Release(); }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.TryAddWithoutValidation("api-key", options.ApiKey);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);
        HttpResponseMessage response;
        try { response = await factory.CreateClient("qdrant").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ready = false;
            throw new QdrantUnavailableException($"Qdrant did not answer within {options.Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s.");
        }
        catch (HttpRequestException error)
        {
            ready = false;
            throw new QdrantUnavailableException("Qdrant request failed: " + error.Message);
        }
        if (response.IsSuccessStatusCode) return response;
        var status = (int)response.StatusCode;
        var text = await response.Content.ReadAsStringAsync(CancellationToken.None);
        response.Dispose();
        ready = false;
        throw new QdrantUnavailableException($"Qdrant returned {status}: {Truncate(text, 200)}");
    }

    private static IReadOnlyList<KnowledgeHit> ReadHits(JsonElement root, int topK)
    {
        if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            throw new QdrantUnavailableException("Qdrant returned no result object.");
        if (!result.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array) return [];
        var hits = new List<KnowledgeHit>(topK);
        foreach (var point in points.EnumerateArray())
        {
            if (point.ValueKind != JsonValueKind.Object) continue;
            if (!point.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var chunkId)) continue;
            if (!point.TryGetProperty("score", out var score) || score.ValueKind != JsonValueKind.Number || !score.TryGetDouble(out var similarity) || !double.IsFinite(similarity)) continue;
            if (!point.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) continue;
            if (!TryGuid(payload, "source_id", out var sourceId)) continue;
            var content = Text(payload, "content");
            if (string.IsNullOrWhiteSpace(content)) continue;
            hits.Add(new KnowledgeHit(chunkId, sourceId, Text(payload, "title"), Text(payload, "category"),
                Number(payload, "page_number"), Number(payload, "chunk_number"), content, Math.Clamp(similarity, -1, 1)));
        }
        return hits.OrderByDescending(hit => hit.Similarity).ThenBy(hit => hit.Id).ToArray();
    }

    private static bool TryGuid(JsonElement payload, string name, out Guid value)
    {
        value = Guid.Empty;
        return payload.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String && Guid.TryParse(element.GetString(), out value);
    }

    private static string Text(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : "";

    private static int Number(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) ? value : 0;

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    private Uri Endpoint(string path) => new($"{options.Url}/{path}", UriKind.Absolute);
}

// Tries Qdrant first and answers from Postgres whenever Qdrant is unavailable, slow, or has nothing loaded yet, so the
// chat keeps working on the day the cluster is suspended, deleted, or still empty.
internal sealed class FallbackVectorStore(
    IKnowledgeVectorStore primary,
    KnowledgeStore fallback,
    ILogger<FallbackVectorStore>? logger = null) : IKnowledgeVectorStore
{
    public string StoreName => primary.StoreName;

    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(float[] embedding, string profile, int topK, CancellationToken cancellationToken)
    {
        try { return await primary.SearchAsync(embedding, profile, topK, cancellationToken); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is QdrantUnavailableException or HttpRequestException or JsonException or Npgsql.NpgsqlException or InvalidDataException or TimeoutException)
        {
            logger?.LogWarning("Qdrant retrieval unavailable ({Type}); using the Postgres path.", error.GetType().Name);
            return await fallback.SearchAsync(embedding, profile, topK, cancellationToken);
        }
    }

    public Task<IReadOnlyList<KnowledgeHit>> KeywordSearchAsync(string[] terms, string profile, int topK, CancellationToken cancellationToken) =>
        fallback.KeywordSearchAsync(terms, profile, topK, cancellationToken);
}
