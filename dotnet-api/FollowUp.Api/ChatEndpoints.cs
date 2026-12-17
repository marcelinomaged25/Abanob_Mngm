using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json.Serialization;
using Npgsql;

internal sealed record ChatRequest(string? Question, string? ConversationId = null, bool Advanced = false, string? TurnstileToken = null);
internal sealed record ChatCitation(string Title, int Page, string Snippet);
internal sealed record ChatAnswer(string Answer, IReadOnlyList<ChatCitation> Sources, double Confidence, string ConversationId, string Summary = "", [property: JsonIgnore] string Trace = "");

internal sealed class ChatEngine(KnowledgeStore store, ChatStore chats, IKnowledgeVectorStore vectors, IAiProvider provider, ILogger<ChatEngine>? logger = null) : IDisposable
{
    internal const string Absent = "المعلومة غير موجودة في المصادر المتاحة حاليًا.";
    private const int SummaryEveryMessages = 4;
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 512 });
    private static readonly int MaxConcurrent = ReadInt("CHAT_MAX_CONCURRENT", 3, 1, 8);
    private static readonly TimeSpan QueueWait = TimeSpan.FromSeconds(ReadInt("CHAT_QUEUE_WAIT_SECONDS", 25, 0, 60));
    private readonly SemaphoreSlim concurrent = new(MaxConcurrent);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex FollowUp = new(@"^(?:طب|طيب|كمان|وكمان|بعدين|وبعدين|تاني|تانى|بس|يعني|برضه|بردو|وايه|وإيه|وماذا|وما|وليه|ليه|ولماذا|وازاي|وإزاي|وفين|وامتى|وإمتى|ومين|وهل|وهو|وهي|وده|ودي|ودول|ومعناه|ومعناها|ووظيفته|ووظيفتها|مثال|أكتر|اكتر)(?:\s|$|؟|\?)", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex PronounOnly = new(@"^(?:هو|هي|هم|ده|دا|دي|دول|كده|كدا|فين|امتى|إمتى|ليه|ازاي|إزاي|إيه|ايه)(?:\s+\S+){0,2}[\s؟?!.]*$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Greeting = new(@"^(?:السلام(?:\s+عليكم)?|سلام(?:\s+عليكم)?|أهلا(?:\s+وسهلا)?|اهلا(?:\s+وسهلا)?|هلا(?:\s+بيك)?|هاي|hello|hi|صباح(?:\s+الخير|\s+النور)|مساء(?:\s+الخير|\s+النور)|إزيك|ازيك|إزاي\s+حالك|ازاي\s+حالك|عامل\s+إيه|عامل\s+ايه|إيه\s+الأخبار|ايه\s+الاخبار|أخبارك\s+إيه|اخبارك\s+ايه|وحشتني)(?:\s+يا\s+[\p{L}\s]+)?[\s!؟.،]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Thanks = new(@"^(?:شكرا|شكرًا|متشكر(?:ة)?|ربنا\s+يخليك|ربنا\s+يباركك|تسلم|ميرسي|thanks|thank\s+you)(?:\s+يا\s+[\p{L}\s]+)?[\s!؟.،]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Identity = new(@"^(?:مين\s+انت|انت\s+مين|إنت\s+مين|اسمك\s+إيه|اسمك\s+ايه|بتعمل\s+إيه|بتعمل\s+ايه)(?:\s+يا\s+[\p{L}\s]+)?[\s!؟.،]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Farewell = new(@"^(?:باي|وداعا|وداعًا|إلى\s+اللقاء|الى\s+اللقاء|تصبح\s+على\s+خير|bye|goodbye)(?:\s+يا\s+[\p{L}\s]+)?[\s!؟.،]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Confused = new(@"^(?:مش\s+فاهم(?:ة)?(?:\s+حاجة)?|وضح(?:لي|لى)?(?:\s+شوية)?|مش\s+واضح)[\s!؟.،]*$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private readonly string modelKey = provider.ChatProfile;

    internal async Task<ChatAnswer> AskAsync(ChatRequest input, string session, CancellationToken cancellationToken)
    {
        // Wait in line for a free slot instead of failing at once; give up with chat_busy after QueueWait.
        if (!await concurrent.WaitAsync(QueueWait, cancellationToken)) throw new AiProviderException("chat_busy");
        try
        {
            var question = Normalize(input.Question!);
            var conversation = Guid.TryParse(input.ConversationId, out var requested) ? await chats.GetAsync(requested, session, cancellationToken) : null;
            var conversationId = conversation?.ConversationId ?? Guid.NewGuid().ToString();
            var history = conversation?.Messages ?? [];
            var summary = conversation?.Summary ?? "";
            var title = conversation?.Title ?? Title(question);
            var lastUser = history.LastOrDefault(message => message.Role == "user");
            var contextualQuestion = lastUser is not null && IsFollowUp(question)
                ? $"{lastUser.Text}\nسؤال متابعة: {question}"
                : question;
            var contextKey = ChatSecurity.Hash(summary + "\u0001" + string.Join("\u0001", history.TakeLast(2).Select(message => message.Text)));
            ChatAnswer answer;
            var rewriteStatus = "none";
            var smallTalk = SmallTalk(question);
            if (smallTalk is not null)
                answer = new ChatAnswer(smallTalk, [], 0, conversationId);
            else
            {
                // Short questions in an ongoing chat are usually follow-ups: ask the model for a standalone version first.
                if (history.Count > 0 && question.Length <= 80)
                    (contextualQuestion, rewriteStatus) = await RewriteAsync(summary, history, question, contextualQuestion, cancellationToken);
                var revision = await store.RevisionAsync(cancellationToken);
                var answerKey = $"answer:{revision}:{provider.EmbeddingProfile}:{modelKey}:{input.Advanced}:{contextKey}:{ChatSecurity.Hash(contextualQuestion)}";
                if (cache.TryGetValue<ChatAnswer>(answerKey, out var cached) && cached is not null)
                    answer = cached with { ConversationId = conversationId };
                else
                {
                    // Follow-ups and rewrites can lose the words that matter, so search with the rewritten question and
                    // with the child's own words plus the last question; one batched embedding call covers all of them.
                    var queries = RetrievalQueries(contextualQuestion, question, lastUser?.Text, history.Count > 0);
                    var embeddingKey = $"embedding:{provider.EmbeddingProfile}:{ChatSecurity.Hash(string.Join("\u0001", queries))}";
                    if (!cache.TryGetValue<float[][]>(embeddingKey, out var embeddings) || embeddings is null || embeddings.Length != queries.Length)
                    {
                        embeddings = await EmbedWithRetryAsync(() => provider.EmbedAsync(queries, true, cancellationToken), TimeSpan.FromSeconds(2), cancellationToken);
                        cache.Set(embeddingKey, embeddings, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(12) });
                    }
                    // The lookups are independent, so run them together instead of one after the other.
                    var keywordTask = KeywordHitsAsync(contextualQuestion, cancellationToken);
                    var searches = await Task.WhenAll(embeddings.Select((embedding, index) => vectors.SearchAsync(embedding, provider.EmbeddingProfile, index == 0 ? 24 : 12, cancellationToken)));
                    var hits = MergeHits(searches);
                    var keywordHits = await keywordTask;
                    var selected = SelectHits(contextualQuestion, hits);
                    var relevant = AddKeywordHits(selected, keywordHits);
                    var trace = $"rewrite={rewriteStatus};queries={queries.Length};vector={hits.Length};top={(hits.Length == 0 ? 0 : hits.Max(hit => hit.Similarity)):0.00};selected={selected.Length};keyword={keywordHits.Count};relevant={relevant.Length}";
                    if (relevant.Length == 0)
                        answer = new ChatAnswer(Absent, [], 0, conversationId, Trace: $"no_relevant_hits;{trace}");
                    else
                    {
                        var json = await provider.SelectEvidenceAsync(contextualQuestion, relevant, input.Advanced, ConversationContext(summary, history), cancellationToken);
                        answer = Ground(json, relevant, conversationId);
                        answer = answer with { Trace = $"{(answer.Answer == Absent ? "selector_empty" : "answered")};{trace}" };
                        if (answer.Answer != Absent) answer = await VerifiedAsync(contextualQuestion, answer, cancellationToken);
                    }
                    cache.Set(answerKey, answer, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(60) });
                }
                if (revision != await store.RevisionAsync(cancellationToken)) throw new AiProviderException("sources_changed");
            }
            if (answer.Answer == Absent && answer.Trace.Length > 0) logger?.LogInformation("Chat answered absent: {Trace}", answer.Trace);
            var id = Guid.Parse(conversationId);
            await chats.SaveTurnAsync(id, session, title, question, answer.Answer, answer.Sources, answer.Confidence, cancellationToken);
            // The summary only feeds later turns, so refresh it after replying instead of making the user wait for a third model call.
            var previousSummary = conversation?.Summary ?? "";
            _ = Task.Run(async () =>
            {
                try { await UpdateSummaryAsync(conversation, id, session, question, answer.Answer, CancellationToken.None); }
                catch (Exception) { /* best effort: the next refresh retries */ }
            });
            return answer with { Summary = previousSummary };
        }
        finally { concurrent.Release(); }
    }

    private async Task<string> UpdateSummaryAsync(ChatConversation? conversation, Guid id, string session, string question, string answer, CancellationToken cancellationToken)
    {
        var previous = conversation?.Summary ?? "";
        var messageCount = (conversation?.MessageCount ?? 0) + 2;
        if (messageCount - (conversation?.SummaryMessageCount ?? 0) < SummaryEveryMessages) return previous;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var summary = Normalize(await provider.SummarizeAsync(previous, Transcript(conversation, question, answer), timeout.Token));
            if (summary.Length is < 15 or > 1200 || summary.Contains('\0')) return previous;
            await chats.SaveSummaryAsync(id, session, summary, messageCount, cancellationToken);
            return summary;
        }
        catch (AiProviderException) { return previous; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return previous; }
        catch (NpgsqlException) { return previous; }
    }

    private async Task<ChatAnswer> VerifiedAsync(string question, ChatAnswer answer, CancellationToken cancellationToken)
    {
        try
        {
            var verdict = await provider.VerifyAsync(question, answer.Answer, answer.Sources, cancellationToken);
            return ChatPrompts.IsSupported(verdict) ? answer : new ChatAnswer(Absent, [], 0, answer.ConversationId, Trace: "verify_rejected;" + answer.Trace);
        }
        catch (AiProviderException) { return answer; }
    }

    private static int ReadInt(string name, int fallback, int min, int max) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? Math.Clamp(value, min, max) : fallback;

    // Up to three search queries: the standalone (rewritten) question, the child's own wording, and for a follow-up the
    // previous question joined to it (the older fallback). Distinct only, so a standalone question costs no extra search.
    internal static string[] RetrievalQueries(string standalone, string original, string? previousQuestion, bool hasHistory)
    {
        var queries = new List<string> { standalone };
        if (hasHistory)
        {
            queries.Add(original);
            if (!string.IsNullOrWhiteSpace(previousQuestion) && IsFollowUp(original))
                queries.Add(Normalize(previousQuestion) + " " + original);
        }
        return queries.Select(Normalize).Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).Take(3).ToArray();
    }

    // The same chunk can come back from several searches: keep it once, with its best similarity.
    internal static KnowledgeHit[] MergeHits(IEnumerable<IReadOnlyList<KnowledgeHit>> searches) =>
        searches.SelectMany(list => list).GroupBy(hit => hit.Id).Select(group => group.MaxBy(hit => hit.Similarity)!).ToArray();

    internal static bool IsFollowUp(string question) => FollowUp.IsMatch(question) || PronounOnly.IsMatch(question);

    private async Task<(string Question, string Status)> RewriteAsync(string summary, IReadOnlyList<ChatMessageDto> history, string question, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var rewritten = Normalize(ChatPrompts.ExtractQuestion(await provider.RewriteQuestionAsync(ConversationContext(summary, history), question, timeout.Token)));
            // Anything odd falls back to the older regex-based follow-up handling.
            return rewritten.Length is >= 3 and <= 300 && rewritten.IndexOfAny(['<', '>', '\0']) < 0 ? (rewritten, rewritten == question ? "same" : "changed") : (fallback, "invalid");
        }
        catch (AiProviderException) { return (fallback, "failed"); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return (fallback, "timeout"); }
    }

    // Vector search can miss exact names (saints, hymns, Coptic terms), so add up to 3 full-text matches it did not return.
    private async Task<IReadOnlyList<KnowledgeHit>> KeywordHitsAsync(string question, CancellationToken cancellationToken)
    {
        try { return await vectors.KeywordSearchAsync(QueryTerms(question), provider.EmbeddingProfile, 5, cancellationToken); }
        catch (NpgsqlException) { return []; }
    }

    internal static KnowledgeHit[] AddKeywordHits(KnowledgeHit[] relevant, IReadOnlyList<KnowledgeHit> keyword)
    {
        var extra = keyword.Where(hit => relevant.All(existing => existing.Id != hit.Id)).Take(3);
        return [.. relevant, .. extra];
    }

    // The embedding key is shared with indexing and the free tier throttles it per minute, so a question can hit a
    // brief 429/5xx/timeout. Retry those a few times (2 s, 4 s, 6 s) before showing "answer unavailable".
    internal static async Task<float[][]> EmbedWithRetryAsync(Func<Task<float[][]>> embed, TimeSpan step, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await embed(); }
            catch (AiProviderException error) when ((error.Code is "provider_rate_limit" or "provider_unavailable" or "provider_timeout") && attempt < 4)
            {
                await Task.Delay(step * attempt, cancellationToken);
            }
        }
    }

    internal static string[] QueryTerms(string question)
    {
        var stopWords = new HashSet<string>(["ما", "هي", "هو", "عن", "في", "من", "هل", "كيف", "لماذا", "متي", "اين", "كم", "معني", "وظيفة", "المستخدمة"], StringComparer.Ordinal);
        return Regex.Matches(SearchText(question), @"[\p{L}\p{N}]+")
            .Select(match => match.Value).Where(term => term.Length > 1 && !stopWords.Contains(term))
            .Select(term => term.StartsWith("ال", StringComparison.Ordinal) ? term[2..] : term).Where(term => term.Length > 1).Distinct().ToArray();
    }

    private static string? SmallTalk(string question)
    {
        if (Greeting.IsMatch(question)) return "أهلًا بيك يا حبيبي. أنا هنا أساعدك تدور في المصادر الكنسية عن الطقس، أو الكتاب المقدس، أو القديسين، أو الألحان، أو أي موضوع في الكنيسة. اسألني براحتك.";
        if (Thanks.IsMatch(question)) return "ربنا يباركك يا حبيبي. لو عندك سؤال تاني في أي موضوع كنسي أنا موجود.";
        if (Identity.IsMatch(question)) return "أنا مساعد تعليمي بسيط، بدور لك في المصادر الكنسية اللي رفعها الخدام، وأجاوبك منها بأسلوب بسيط. اسألني عن الكتاب، أو القديسين، أو الطقس، أو أي موضوع في الكنيسة.";
        if (Farewell.IsMatch(question)) return "سلام ونعمة يا حبيبي. لو احتجت أي حاجة في الكنيسة أنا هنا.";
        if (Confused.IsMatch(question)) return "ولا يهمك يا حبيبي. قولّي السؤال بطريقة تانية، أو اكتب اسم الموضوع لوحده زي «مارمرقس» أو «رتب الشمامسة»، وأنا أدور معاك في المصادر.";
        return null;
    }

    private static string ConversationContext(string summary, IReadOnlyList<ChatMessageDto> messages)
    {
        if (summary.Length == 0 && messages.Count == 0) return "";
        const string header =
            "ذاكرة المحادثة: الملخص السابق وآخر الرسائل من نفس الحوار. استخدمها لفهم إن سؤال الولد الجديد مكمّل للكلام اللي قبله، ولو السؤال قصير أو ضميره راجع لحاجة اتقالت قبل كده ففسّره على أساسها. الذاكرة للفهم فقط وليست مصدرًا للمعلومات.";
        var builder = new StringBuilder();
        if (summary.Length > 0) builder.AppendLine("الملخص السابق: " + summary);
        foreach (var message in messages.TakeLast(8))
            builder.AppendLine((message.Role == "user" ? "الولد: " : "الخادم: ") + Clip(message.Text, 600));
        var body = builder.ToString();
        const int budget = 3000;
        var room = Math.Max(0, budget - header.Length - 1);
        if (body.Length > room) body = body[^room..];
        return header + "\n" + body;
    }

    private static string Transcript(ChatConversation? conversation, string question, string answer)
    {
        var builder = new StringBuilder();
        if (conversation is { Summary.Length: > 0 }) builder.AppendLine("الملخص السابق: " + conversation.Summary);
        foreach (var message in (conversation?.Messages ?? []).TakeLast(10))
            builder.AppendLine((message.Role == "user" ? "الولد: " : "الخادم: ") + Clip(message.Text, 700));
        builder.AppendLine("الولد: " + Clip(question, 700));
        builder.AppendLine("الخادم: " + Clip(answer, 700));
        var text = builder.ToString();
        return text.Length > 7000 ? text[^7000..] : text;
    }

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..length];

    private static string Title(string question) => question.Length <= 70 ? question : question[..70].TrimEnd() + "…";

    internal static ChatAnswer Ground(string json, IReadOnlyList<KnowledgeHit> hits, string conversationId)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.Array || evidence.GetArrayLength() > 4)
                throw new AiProviderException("invalid_evidence");
            if (evidence.GetArrayLength() == 0) return new ChatAnswer(Absent, [], 0, conversationId);
            if (!root.TryGetProperty("answer", out var answerElement) || answerElement.ValueKind != JsonValueKind.String)
                throw new AiProviderException("invalid_evidence");
            var rewrite = Normalize(answerElement.GetString() ?? "");
            if (rewrite.Length == 0) return new ChatAnswer(Absent, [], 0, conversationId);
            if (rewrite.Length > 4000)
            {
                var boundary = rewrite.LastIndexOf(' ', 4000);
                rewrite = rewrite[..(boundary > 3000 ? boundary : 4000)].TrimEnd();
            }
            if (rewrite.Length < 15 || rewrite.Contains('\0')) throw new AiProviderException("invalid_evidence");
            var citations = new List<ChatCitation>();
            var similarities = new List<double>();
            foreach (var item in evidence.EnumerateArray())
            {
                if (!item.TryGetProperty("chunkId", out var id) || !Guid.TryParse(id.GetString(), out var chunkId) || !item.TryGetProperty("segment", out var segmentElement) || !segmentElement.TryGetInt32(out var segment))
                    continue;
                var hit = hits.FirstOrDefault(value => value.Id == chunkId);
                if (hit is null) continue;
                var segments = EvidenceSegments(hit.Content);
                if (segment < 0 || segment >= segments.Length) continue;
                var quote = segments[segment];
                if (quote.Length < 15) continue;
                if (citations.Any(value => value.Title == hit.Title && value.Page == hit.PageNumber && value.Snippet == quote)) continue;
                citations.Add(new ChatCitation(hit.Title, hit.PageNumber, quote));
                similarities.Add(hit.Similarity);
            }
            if (citations.Count == 0) return new ChatAnswer(Absent, [], 0, conversationId);
            return new ChatAnswer(rewrite, citations, Math.Round(Math.Clamp(similarities.Average(), 0, 0.99), 2), conversationId);
        }
        catch (JsonException) { throw new AiProviderException("invalid_evidence"); }
        catch (InvalidOperationException) { throw new AiProviderException("invalid_evidence"); }
    }

    internal static string[] EvidenceSegments(string text)
    {
        text = Normalize(text);
        var segments = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = Math.Min(start + 1000, text.Length);
            if (end < text.Length)
            {
                var boundary = text.LastIndexOf(' ', end - 1, end - start);
                if (boundary > start + 500) end = boundary;
            }
            segments.Add(text[start..end].Trim());
            if (end == text.Length) break;
            start = end - 100;
            var nextWord = text.IndexOf(' ', start);
            if (nextWord < end) start = nextWord + 1;
        }
        return segments.ToArray();
    }

    internal static KnowledgeHit[] SelectHits(string question, IReadOnlyList<KnowledgeHit> hits)
    {
        var terms = QueryTerms(question);
        var candidates = hits.Where(hit => hit.Similarity >= 0.25).ToArray();
        if (candidates.Length == 0) return [];
        var cutoff = Math.Max(0.25, candidates.Max(hit => hit.Similarity) - 0.20);
        candidates = candidates.Where(hit => hit.Similarity >= cutoff).ToArray();
        var texts = candidates.Select(hit => SearchText(hit.Content)).ToArray();
        var weights = terms.Select(term => 1.0 / (1 + texts.Count(text => text.Contains(term, StringComparison.Ordinal)))).ToArray();
        var totalWeight = weights.Sum();
        return candidates
            .Select((hit, index) => new
            {
                hit,
                score = hit.Similarity + (totalWeight == 0 ? 0
                    : 0.12 * terms.Select((term, termIndex) => texts[index].Contains(term, StringComparison.Ordinal) ? weights[termIndex] : 0).Sum() / totalWeight)
            })
            .OrderByDescending(value => value.score)
            .Take(8)
            .Select(value => value.hit)
            .ToArray();
    }

    internal static string SearchText(string text) => Regex.Replace(Normalize(text), "[\u064b-\u065f\u0670]", "").Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي');
    internal static string Normalize(string text) => Spaces.Replace(text.Normalize(NormalizationForm.FormKC), " ").Trim();
    public void Dispose() { cache.Dispose(); concurrent.Dispose(); }
}

internal static class ChatEndpoints
{
    internal static void Map(WebApplication app)
    {
        var chat = app.MapGroup("/api/chat");
        chat.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        chat.MapGet("/health", async ([FromKeyedServices(ApiHelpers.HeavyDatabaseKey)] NpgsqlDataSource database, IAiProvider provider, IKnowledgeVectorStore vectors, TurnstileVerifier turnstile, CancellationToken cancellationToken) =>
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand("select 1", connection);
            await command.ExecuteScalarAsync(cancellationToken);
            return Results.Ok(new { ok = true, providerConfigured = provider.IsConfigured, mode = "source-only", embeddingProfile = provider.EmbeddingProfile, vectorStore = vectors.StoreName, turnstileEnabled = turnstile.IsEnabled });
        });
        chat.MapPost("/session", async (HttpContext context, ChatSecurity security, CancellationToken cancellationToken) =>
        {
            if (!await security.AllowAsync("", security.Ip(context), true, cancellationToken))
                return Failure(context, "session_rate_limit", "تم الوصول إلى الحد المسموح. حاول لاحقًا.", 429);
            return Results.Ok(new { sessionToken = security.CreateSession() });
        });
        chat.MapGet("/conversations", async (HttpContext context, ChatSecurity security, ChatStore chats, ILogger<ChatEngine> logger, CancellationToken cancellationToken) =>
        {
            var session = security.ValidateSession(context.Request.Headers["X-Chat-Session"].ToString());
            if (session is null) return Failure(context, "session_required", "انتهت جلسة المحادثة. أعد المحاولة.", 401);
            try { return Results.Ok(new { conversations = await chats.ListAsync(session, cancellationToken) }); }
            catch (NpgsqlException) { logger.LogWarning("Chat conversation list failed"); return Failure(context, "storage_unavailable", "تعذر تحميل المحادثات الآن. حاول لاحقًا.", 503); }
        });
        chat.MapGet("/conversations/{id:guid}", async (Guid id, HttpContext context, ChatSecurity security, ChatStore chats, ILogger<ChatEngine> logger, CancellationToken cancellationToken) =>
        {
            var session = security.ValidateSession(context.Request.Headers["X-Chat-Session"].ToString());
            if (session is null) return Failure(context, "session_required", "انتهت جلسة المحادثة. أعد المحاولة.", 401);
            try
            {
                var conversation = await chats.GetAsync(id, session, cancellationToken);
                return conversation is null ? Failure(context, "not_found", "المحادثة غير موجودة.", 404) : Results.Ok(new { conversation });
            }
            catch (NpgsqlException) { logger.LogWarning("Chat conversation load failed"); return Failure(context, "storage_unavailable", "تعذر تحميل المحادثة الآن. حاول لاحقًا.", 503); }
        });
        chat.MapDelete("/conversations/{id:guid}", async (Guid id, HttpContext context, ChatSecurity security, ChatStore chats, ILogger<ChatEngine> logger, CancellationToken cancellationToken) =>
        {
            var session = security.ValidateSession(context.Request.Headers["X-Chat-Session"].ToString());
            if (session is null) return Failure(context, "session_required", "انتهت جلسة المحادثة. أعد المحاولة.", 401);
            try { return await chats.DeleteAsync(id, session, cancellationToken) ? Results.NoContent() : Failure(context, "not_found", "المحادثة غير موجودة.", 404); }
            catch (NpgsqlException) { logger.LogWarning("Chat conversation delete failed"); return Failure(context, "storage_unavailable", "تعذر حذف المحادثة الآن. حاول لاحقًا.", 503); }
        });
        chat.MapPost("/ask", async (ChatRequest input, HttpContext context, ChatSecurity security, TurnstileVerifier turnstile, ChatEngine engine, IAiProvider provider, RefusedQuestionStore refused, ILogger<ChatEngine> logger, CancellationToken cancellationToken) =>
        {
            var session = security.ValidateSession(context.Request.Headers["X-Chat-Session"].ToString());
            if (session is null) return Failure(context, "session_required", "انتهت جلسة المحادثة. أعد المحاولة.", 401);
            if (string.IsNullOrWhiteSpace(input.Question) || input.Question.Length is < 3 or > 1000 || input.Question.IndexOfAny(['<', '>']) >= 0 || input.Question.Any(value => char.IsControl(value) && value is not '\n' and not '\r' and not '\t'))
                return Failure(context, "invalid_question", "اكتب سؤالًا من 3 إلى 1000 حرف بدون HTML أو أكواد.", 400);
            if (input.ConversationId is { Length: > 0 } && !Guid.TryParse(input.ConversationId, out _))
                return Failure(context, "invalid_conversation", "معرف المحادثة غير صالح.", 400);
            if (!provider.IsConfigured) return Failure(context, "provider_not_configured", "خدمة الإجابات غير مهيأة حاليًا. حاول لاحقًا.", 503);
            if (turnstile.IsEnabled && !await turnstile.VerifyAsync(input.TurnstileToken, "chat_ask", context.Connection.RemoteIpAddress?.ToString(), cancellationToken))
                return Failure(context, "turnstile_failed", "تعذر التحقق الأمني. انتظر لحظة وأعد المحاولة.", 403);
            if (!await security.AllowAsync(session, security.Ip(context), false, cancellationToken))
                return Failure(context, "chat_rate_limit", "تم الوصول إلى حد الأسئلة المسموح. حاول لاحقًا.", 429);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                var answer = await engine.AskAsync(input, session, deadline.Token);
                if (answer.Answer == ChatEngine.Absent)
                {
                    // Only the cleaned question text is kept: no session, IP or conversation id.
                    var asked = input.Question;
                    _ = Task.Run(async () =>
                    {
                        try { await refused.LogAsync(asked, CancellationToken.None); }
                        catch (Exception) { /* insights are best effort and must never break the chat */ }
                    });
                }
                if (answer.Trace.Length > 0) context.Response.Headers["X-Chat-Trace"] = answer.Trace;
                return Results.Ok(answer);
            }
            catch (AiProviderException exception)
            {
                logger.LogWarning("Educational chat request failed: {Code}", exception.Code);
                var message = exception.Code == "sources_changed" ? "تغيرت المصادر أثناء الإجابة. أعد المحاولة." : exception.Code == "chat_busy" ? "في ناس كتير بتسأل دلوقتي. استنى شوية وحاول تاني." : "تعذر الحصول على إجابة موثقة الآن. أعد المحاولة بعد قليل.";
                return Failure(context, exception.Code, message, exception.Code == "sources_changed" ? 409 : exception.Code == "chat_busy" ? 429 : 503);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return Results.StatusCode(499); }
            catch (OperationCanceledException)
            {
                logger.LogWarning("Educational chat request timed out");
                return Failure(context, "provider_timeout", "استغرقت خدمة الإجابات وقتًا طويلًا. أعد المحاولة.", 503);
            }
            catch (PostgresException exception)
            {
                logger.LogWarning("Educational chat storage failed: {Code}", exception.SqlState);
                return Failure(context, "storage_unavailable", "خدمة المصادر غير متاحة الآن. حاول لاحقًا.", 503);
            }
            catch (NpgsqlException)
            {
                logger.LogWarning("Educational chat storage unavailable");
                return Failure(context, "storage_unavailable", "خدمة المصادر غير متاحة الآن. حاول لاحقًا.", 503);
            }
        });
    }

    private static IResult Failure(HttpContext context, string code, string message, int status)
    {
        if (status == 429) context.Response.Headers.RetryAfter = "60";
        return Results.Json(new { code, message }, statusCode: status);
    }
}
