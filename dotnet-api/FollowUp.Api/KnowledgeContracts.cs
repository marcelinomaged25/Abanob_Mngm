[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("FollowUp.Api.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("FollowUp.Api.RetrievalBench")]

internal sealed record KnowledgeHit(Guid Id, Guid SourceId, string Title, string Category, int PageNumber, int ChunkNumber, string Content, double Similarity);

internal interface IAiProvider
{
    string EmbeddingProfile { get; }
    string ChatProfile { get; }
    int Dimensions { get; }
    bool IsConfigured { get; }
    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken cancellationToken);
    Task<string> SelectEvidenceAsync(string question, IReadOnlyList<KnowledgeHit> hits, bool advanced, string conversation, CancellationToken cancellationToken);
    Task<string> VerifyAsync(string question, string answer, IReadOnlyList<ChatCitation> sources, CancellationToken cancellationToken);
    Task<string> SummarizeAsync(string previousSummary, string transcript, CancellationToken cancellationToken);
    // Rewrites a follow-up into a standalone question. Providers that do not implement it return an empty string.
    Task<string> RewriteQuestionAsync(string conversation, string question, CancellationToken cancellationToken) => Task.FromResult("");
    // Free-form JSON generation (used by the reading quiz). Providers that do not implement it are skipped.
    Task<string> GenerateJsonAsync(string instruction, string payload, CancellationToken cancellationToken) => throw new AiProviderException("provider_unsupported");
    Task<bool> CheckAsync(CancellationToken cancellationToken);
}

internal interface IChatCompletion
{
    string Name { get; }
    string Profile { get; }
    bool IsConfigured { get; }
    Task<string> SelectEvidenceAsync(string question, IReadOnlyList<KnowledgeHit> hits, bool advanced, string conversation, CancellationToken cancellationToken);
    Task<string> VerifyAsync(string question, string answer, IReadOnlyList<ChatCitation> sources, CancellationToken cancellationToken);
    Task<string> SummarizeAsync(string previousSummary, string transcript, CancellationToken cancellationToken);
    Task<string> RewriteQuestionAsync(string conversation, string question, CancellationToken cancellationToken) => Task.FromResult("");
    // Free-form JSON generation (used by the reading quiz). Providers that do not implement it are skipped.
    Task<string> GenerateJsonAsync(string instruction, string payload, CancellationToken cancellationToken) => throw new AiProviderException("provider_unsupported");
    Task<bool> CheckAsync(CancellationToken cancellationToken);
}

internal interface IEmbeddingProvider
{
    string EmbeddingProfile { get; }
    int Dimensions { get; }
    bool EmbeddingsConfigured { get; }
    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken cancellationToken);
}

internal interface IKnowledgeVectorStore
{
    // Retrieval backend in use, reported by the chat health endpoint.
    string StoreName => "postgres";
    Task<IReadOnlyList<KnowledgeHit>> SearchAsync(float[] embedding, string profile, int topK, CancellationToken cancellationToken);
    // Keyword (full-text) search over normalized chunk text. Stores without it return nothing.
    Task<IReadOnlyList<KnowledgeHit>> KeywordSearchAsync(string[] terms, string profile, int topK, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<KnowledgeHit>>(Array.Empty<KnowledgeHit>());
}
