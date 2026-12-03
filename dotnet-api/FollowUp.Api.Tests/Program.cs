using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

var id = Guid.NewGuid();
var hit = new KnowledgeHit(id, Guid.NewGuid(), "مصدر اختبار", "الطقوس", 135, 0, "الإبصالتس كلمة يونانية معناها مرتل أو منشد. يعمل بحفظ الألحان والترتيل بها.", 0.81);
var rewrite = "الإبصالتس كلمة يونانية تعني المرتل أو المنشد، ووظيفته حفظ الألحان والترتيل بها.";
var evidence = JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, segment = 0 } }, answer = rewrite });
var answer = ChatEngine.Ground(evidence, [hit], Guid.NewGuid().ToString());
Check(answer.Sources.Count == 1 && answer.Sources[0].Page == 135, "citation page preserved");
Check(answer.Answer == rewrite, "answer uses only the model rewriting");
Check(!answer.Answer.Contains($"«{answer.Sources[0].Snippet}»"), "answer does not paste the stored chunk verbatim");
Check(ChatEngine.Ground("{\"evidence\":[]}", [hit], "test").Answer == ChatEngine.Absent, "exact abstention");
Check(ChatEngine.Ground(JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, quote = "هذا تفسير لم يرد مطلقًا في المصدر." } }, answer = rewrite }), [hit], "test").Answer == ChatEngine.Absent, "fabricated quotation never reaches the answer");
Reject(JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, segment = 0 } } }), "evidence without a rewritten answer rejected");
Check(ChatEngine.Ground(JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, segment = 0 } }, answer = " " }), [hit], "test").Answer == ChatEngine.Absent, "empty rewriting yields exact abstention");
Reject(JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, segment = 0 } }, answer = "قصير" }), "too short rewritten answer rejected");
Check(ChatEngine.Ground(JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = Guid.NewGuid(), segment = 0 } }, answer = rewrite }), [hit], "test").Answer == ChatEngine.Absent, "unknown chunk degrades to abstention");
Check(ChatEngine.Ground(JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, segment = 9 } }, answer = rewrite }), [hit], "test").Answer == ChatEngine.Absent, "unknown evidence segment degrades to abstention");
var longRewrite = string.Join(" ", Enumerable.Repeat("جملة عربية طويلة تكررت للتأكد من القص.", 200));
var trimmed = ChatEngine.Ground(JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, segment = 0 } }, answer = longRewrite }), [hit], "test");
Check(trimmed.Answer.Length is > 3000 and <= 4000 && trimmed.Sources.Count == 1, "overlong rewritten answer trimmed instead of failing");
var extraText = JsonSerializer.Serialize(new { evidence = new[] { new { chunkId = id, segment = 0, quote = "نص مختلق من النموذج" } }, answer = rewrite });
Check(ChatEngine.Ground(extraText, [hit], "test").Sources[0].Snippet == hit.Content, "only original server text can be quoted");
var fourHits = Enumerable.Range(0, 4).Select(index => hit with { Id = Guid.NewGuid(), PageNumber = 100 + index }).ToArray();
var fourSegments = JsonSerializer.Serialize(new { evidence = fourHits.Select(value => new { chunkId = value.Id, segment = 0 }).ToArray(), answer = rewrite });
Check(ChatEngine.Ground(fourSegments, fourHits, "test").Sources.Count == 4, "up to four evidence segments accepted");
Reject(JsonSerializer.Serialize(new { evidence = Enumerable.Range(0, 5).Select(_ => new { chunkId = id, segment = 0 }).ToArray(), answer = rewrite }), "more than four evidence segments rejected");
var segmentText = string.Join(" ", Enumerable.Repeat("نص عربي أصلي لا يتغير.", 100));
Check(ChatEngine.EvidenceSegments(segmentText).All(segment => segment.Length <= 1000 && ChatEngine.Normalize(segmentText).Contains(segment)), "evidence segments are bounded literal substrings");
var glossary = hit with { Id = Guid.NewGuid(), Content = "رتب الشمامسة هي رتب للخدمة.", Similarity = 0.70 };
var generic = hit with { Id = Guid.NewGuid(), Content = "خدمة الشمامسة داخل الكنيسة.", Similarity = 0.74 };
Check(ChatEngine.SelectHits("ما هي رتب الشمامسة؟", [generic, glossary])[0].Id == glossary.Id, "hybrid reranking retains exact source terminology");
var noise = hit with { Id = Guid.NewGuid(), Content = "موضوع تاني خالص", Similarity = 0.30 };
var strong = hit with { Id = Guid.NewGuid(), Similarity = 0.80 };
Check(ChatEngine.SelectHits("ما هي رتب الشمامسة؟", [strong, noise]).Length == 1, "weak unrelated tail hits dropped");
var moderate = hit with { Id = Guid.NewGuid(), Similarity = 0.62 };
Check(ChatEngine.SelectHits("ما هي رتب الشمامسة؟", [strong, moderate, noise]).Length == 2, "moderately similar context kept alongside the best hit");
Check(!ChatEngine.IsFollowUp("ما هي رتب الشمامسة؟") && !ChatEngine.IsFollowUp("ما معنى الإبصالتس؟"), "standalone questions with هو/هي are not treated as follow-ups");
Check(ChatEngine.IsFollowUp("ليه؟") && ChatEngine.IsFollowUp("طب ليه؟") && ChatEngine.IsFollowUp("وكمان إيه؟") && ChatEngine.IsFollowUp("هو مين؟"), "short pronoun and connective questions are follow-ups");
Check(ChatPrompts.IsSupported("{\"supported\":true}") && !ChatPrompts.IsSupported("{\"supported\":false}") && !ChatPrompts.IsSupported("{}"), "verification verdict parsed strictly");
Reject("not json", "invalid provider JSON rejected");
Reject("{\"evidence\":{}}", "invalid evidence structure rejected");
Check(ChatPrompts.ExtractJson("```json\n{\"evidence\":[],\"answer\":\"\"}\n```") == "{\"evidence\":[],\"answer\":\"\"}", "fenced provider JSON unwrapped");
Check(AiProviderRouter.ParseOrder(null).SequenceEqual(AiProviderRouter.DefaultOrder), "default chat provider order");
Check(AiProviderRouter.ParseOrder(" Groq , openrouter,,groq ").SequenceEqual(new[] { "groq", "openrouter" }), "chat provider order parsed and deduplicated");
Check(ChatEngine.Normalize(" نص\n\t  عربي ") == "نص عربي", "whitespace normalized");
var estimateWeeks = new[]
{
    new WeeklyActivity(new DateOnly(2026, 10, 26), 10, 8, 4, 6),
    new WeeklyActivity(new DateOnly(2026, 11, 2), 12, 9, 5, 7),
    new WeeklyActivity(new DateOnly(2026, 11, 9), 20, 14, 8, 10),
    new WeeklyActivity(new DateOnly(2026, 11, 16), 22, 15, 9, 11)
};
using var estimateDoc = JsonDocument.Parse(JsonSerializer.Serialize(AnalyticsEstimate.Build(estimateWeeks)));
Check(estimateDoc.RootElement.GetProperty("basedOnWeeks").GetInt32() == 4
    && estimateDoc.RootElement.GetProperty("choir").GetInt64() == 16
    && estimateDoc.RootElement.GetProperty("mass").GetInt64() == 12
    && estimateDoc.RootElement.GetProperty("lastWeek").GetString() == "2026-11-16"
    && estimateDoc.RootElement.GetProperty("trend").GetString() == "up",
    "weekly estimate averages the last four weeks and detects rising attendance");
Check(AnalyticsEstimate.Build([]) is null, "weekly estimate is null without recorded weeks");
Check(AnalyticsEstimate.Trend([5, 5, 5]) == "unknown", "weekly trend unknown with fewer than four weeks");
Check(AnalyticsEstimate.Trend([20, 20, 5, 5]) == "down", "weekly trend detects falling attendance");
Check(AnalyticsEstimate.Trend([10, 10, 10, 10]) == "flat", "weekly trend detects stable attendance");
Check(AnalyticsEstimate.Average([2, 3, 4]) == 3, "weekly average rounds to the nearest whole record");

var rotationServants = Enumerable.Range(1, 11).Select(index => $"خادم {index}").ToArray();
var rotationGroups = Enumerable.Range(1, 11).Select(index => index.ToString()).ToArray();
var rotationStart = new DateOnly(2026, 11, 23);
var rotationAssignments = ApiHelpers.Assignments(rotationGroups, rotationServants, rotationStart, rotationStart);
Check(rotationAssignments.Count == 11 && rotationAssignments.Values.Distinct(StringComparer.Ordinal).Count() == 11,
    "eleven listed servants each receive exactly one calling group");
Check(rotationGroups.All(group => rotationAssignments[group] == rotationServants[rotationGroups.ToList().IndexOf(group)]),
    "first rotation week preserves the listed servant order");
for (var weekOffset = 1; weekOffset < 11; weekOffset++)
{
    var nextWeek = rotationStart.AddDays(weekOffset * 7);
    var nextAssignments = ApiHelpers.Assignments(rotationGroups, rotationServants, nextWeek, rotationStart);
    Check(rotationGroups.All(group => nextAssignments[group] != rotationAssignments[group]), $"every caller changes in rotation week {weekOffset + 1}");
    Check(nextAssignments.Values.Distinct(StringComparer.Ordinal).Count() == 11, $"all servants still have one group in rotation week {weekOffset + 1}");
}
var midWeekServants = Enumerable.Range(1, 11).Select(index => $"خادم {index}").ToArray();
var midWeekGroups = Enumerable.Range(1, 11).Select(index => index.ToString()).ToArray();
var midWeek = ApiHelpers.Assignments(midWeekGroups, midWeekServants, new DateOnly(2026, 11, 26), rotationStart);
Check(midWeekGroups.All(group => midWeek[group] == rotationAssignments[group]), "caller rotation advances only when the week changes");
Check(ApiHelpers.Assignments(midWeekGroups, midWeekServants, new DateOnly(2026, 11, 30), rotationStart)["1"] == midWeekServants[1], "caller changes on the first day of the next distribution week");
var repeatedAssignments = ApiHelpers.Assignments(rotationGroups, rotationServants, rotationStart.AddDays(77), rotationStart);
Check(rotationGroups.All(group => repeatedAssignments[group] == rotationAssignments[group]), "weekly caller rotation repeats only after the full eleven-week cycle");
Check(ApiHelpers.Assignments(rotationGroups, rotationServants, rotationStart.AddDays(7), rotationStart.AddDays(7)).Count == 11,
    "changing the rotation start recalculates the current week");
// Refused-question log: masks contact details, clips length, folds duplicates, matches titles.
var cleanedQuestion = RefusedQuestionStore.Clean("كلمني على 01225802881 أو a@b.com وقولي مين مارمرقس؟");
Check(!cleanedQuestion.Contains("0122") && !cleanedQuestion.Contains("a@b.com") && cleanedQuestion.Contains("مارمرقس"), "refused log masks phone and email");
Check(RefusedQuestionStore.Clean(new string('ا', 900)).Length == RefusedQuestionStore.MaxLength, "refused log clips long text");
Check(RefusedQuestionStore.Key("مين مارمرقس؟") == RefusedQuestionStore.Key("مين  مارمرقس"), "refused log folds punctuation and spacing duplicates");
Check(RefusedQuestionStore.MatchingTitles("إيه قصة الأنبا أنطونيوس؟", ["سيرة الأنبا أنطونيوس", "كتاب الألحان"]).SequenceEqual(["سيرة الأنبا أنطونيوس"]), "refused log finds sources with a matching title");
using var database = NpgsqlDataSource.Create("Host=127.0.0.1;Database=not_used;Username=not_used;Password=not_used");
var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["APP_PASSWORD"] = "unit-test-secret", ["CHAT_SESSION_SECRET"] = "" }).Build();
var security = new ChatSecurity(database, settings);
var token = security.CreateSession();
Check(security.ValidateSession(token) is not null, "valid signed session");
Check(security.ValidateSession(token[..^1] + (token[^1] == 'A' ? 'B' : 'A')) is null, "tampered session rejected");
Check(security.ValidateSession("0.fake.signature") is null, "expired malformed session rejected");
var different = new ChatSecurity(database, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["APP_PASSWORD"] = "different-secret" }).Build());
Check(different.ValidateSession(token) is null, "empty optional secret uses server secret");
var parsed = KnowledgeIngestionWorker.ParseJsonl("{\"source\":\"test\",\"page\":135,\"chunk\":0,\"text\":\"أول صفحة من الكتاب\"}\n{\"source\":\"test\",\"page\":136,\"chunk\":0,\"text\":\"ثاني صفحة من الكتاب\"}", CancellationToken.None);
Check(parsed.Pages.Select(page => page.PageNumber).SequenceEqual(new[] { 135, 136 }), "JSONL source pages preserved");
Check(parsed.FailedPages.Length == 0, "valid JSONL extracted");
var malformed = KnowledgeIngestionWorker.ParseJsonl("{\"source\":\"test\",\"page\":135,\"chunk\":0,\"text\":\"نص موجود\"}\n{\"page\":136}", CancellationToken.None);
Check(malformed.FailedPages.Contains(136), "failed JSONL page visible");
var marked = KnowledgeIngestionWorker.ParseText("===== صفحة ١٣٥ =====\nنص الصفحة الأولى\n===== صفحة ١٣٦ =====\nنص الصفحة الثانية", CancellationToken.None);
Check(marked.Pages.Select(page => page.PageNumber).SequenceEqual(new[] { 135, 136 }), "Arabic TXT page markers preserved");
foreach (var length in new[] { 1501, 1700, 2000, 2600, 6000 })
{
    var chunks = KnowledgeIngestionWorker.ChunkPage(new string('س', length), CancellationToken.None).ToArray();
    Check(chunks.All(chunk => chunk.Length is >= 800 and <= 1500), $"bounded chunks for {length} characters");
}
Check(KnowledgeIngestionWorker.ChunkPage("صفحة قصيرة حقيقية", CancellationToken.None).Single() == "صفحة قصيرة حقيقية", "short true page preserved");
Check(KnowledgeEndpoints.ValidateMetadata(new KnowledgeSourceSave("عنوان", "الطقوس", "مؤلف", "", true)) is null, "permission note is optional");
Check(KnowledgeEndpoints.ValidateMetadata(new KnowledgeSourceSave("", "الطقوس", "", "", true)) is null, "title is optional");
Check(KnowledgeEndpoints.DetectType(System.Text.Encoding.UTF8.GetBytes("{\"source\":\"a\",\"page\":1,\"chunk\":0,\"text\":\"نص\"}")) == ".jsonl", "jsonl detected without extension");
Check(KnowledgeEndpoints.DetectType(System.Text.Encoding.UTF8.GetBytes("نص عربي عادي")) == ".txt", "text detected without extension");
Check(KnowledgeEndpoints.DetectType(System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n")) == ".pdf", "pdf detected without extension");
Check(KnowledgeEndpoints.WithDefaultPermissionNote(new KnowledgeSourceSave("عنوان", "الطقوس", "مؤلف", "", true)).PermissionNote == KnowledgeEndpoints.DefaultPermissionNote, "blank permission note records site ownership");
var goodJson = "{\"evidence\":[],\"answer\":\"\"}";
var fallback = await AiProviderRouter.ChooseAsync(
    new IChatCompletion[] { new FakeChat("primary", fail: "provider_rate_limit"), new FakeChat("secondary", reply: goodJson) },
    provider => provider.SelectEvidenceAsync("ما هي رتب الشمامسة؟", [hit], false, "", CancellationToken.None),
    json => json.Contains("evidence"), (_, _) => { }, CancellationToken.None);
Check(fallback == goodJson, "chat falls back to the next provider after a rate limit");
try
{
    await AiProviderRouter.ChooseAsync(
        new IChatCompletion[] { new FakeChat("primary", fail: "provider_rate_limit"), new FakeChat("secondary", reply: "not json") },
        provider => provider.SelectEvidenceAsync("سؤال", [hit], false, "", CancellationToken.None),
        json => json.Contains("evidence"), (_, _) => { }, CancellationToken.None);
    throw new Exception("all unusable providers rejected");
}
catch (AiProviderException exception) when (exception.Code == "invalid_provider_response")
{
    Console.WriteLine("PASS last provider failure surfaces when all providers fail");
}
var verified = await AiProviderRouter.ChooseAsync(
    new IChatCompletion[] { new FakeChat("limited", fail: "provider_rate_limit"), new FakeChat("reviewer", "{\"supported\":true}") },
    provider => provider.VerifyAsync("ما معنى الإبصالتس؟", "الإبصالتس مرتل.", [], CancellationToken.None),
    json => json.Contains("supported"), (_, _) => { }, CancellationToken.None);
Check(ChatPrompts.IsSupported(verified), "verification falls back to the next provider after a rate limit");
var stubListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
stubListener.Start();
var stubPort = ((System.Net.IPEndPoint)stubListener.LocalEndpoint).Port;
var stubServer = Task.Run(async () =>
{
    using var connection = await stubListener.AcceptTcpClientAsync();
    await using var stream = connection.GetStream();
    var buffer = new byte[65536];
    var read = 0;
    while (true)
    {
        var count = await stream.ReadAsync(buffer.AsMemory(read));
        if (count == 0) break;
        read += count;
        var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
        var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (headerEnd < 0) continue;
        var headers = text[..headerEnd];
        var body = text[(headerEnd + 4)..];
        var chunked = headers.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase);
        var contentLength = headers.Split("\r\n")
            .Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            .Select(line => int.Parse(line.Split(':', 2)[1].Trim()))
            .FirstOrDefault();
        if (chunked ? body.EndsWith("0\r\n\r\n", StringComparison.Ordinal) : System.Text.Encoding.UTF8.GetByteCount(body) >= contentLength) break;
    }
    var requestText = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
    var requestHeaderEnd = requestText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
    var requestHeaders = requestText[..requestHeaderEnd];
    var requestBody = requestText[(requestHeaderEnd + 4)..];
    if (requestHeaders.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase)) requestBody = Dechunk(requestBody);
    var payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "```json\n{\"evidence\":[],\"answer\":\"\"}\n```" } } } });
    var bytes = System.Text.Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {System.Text.Encoding.UTF8.GetByteCount(payload)}\r\nConnection: close\r\n\r\n{payload}");
    await stream.WriteAsync(bytes);
    await stream.FlushAsync();
    stubListener.Stop();
    return (Headers: requestHeaders, Body: requestBody);
});
var httpFactory = new ServiceCollection().AddHttpClient().BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
var compatible = new OpenAiChatProvider(httpFactory, "openai", $"http://127.0.0.1:{stubPort}/v1", "test-key", "test-model", "test-model");
var compatibleJson = await compatible.SelectEvidenceAsync("ما هي رتب الشمامسة؟", [hit], false, "", CancellationToken.None);
Check(compatibleJson == "{\"evidence\":[],\"answer\":\"\"}", "OpenAI-compatible provider unwraps fenced JSON");
var stubRequest = await stubServer;
Check(stubRequest.Headers.Contains("POST /v1/chat/completions") && stubRequest.Headers.Contains("Bearer test-key"), "OpenAI-compatible request targets chat completions with bearer key");
using var stubBody = JsonDocument.Parse(stubRequest.Body);
Check(stubBody.RootElement.GetProperty("model").GetString() == "test-model", "OpenAI-compatible request carries the model");
using var stubPayload = JsonDocument.Parse(stubBody.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
Check(stubPayload.RootElement.GetProperty("question").GetString() == "ما هي رتب الشمامسة؟", "OpenAI-compatible request carries the question");
var adaptBodies = await RunChatStub(
    [(400, "{\"error\":{\"message\":\"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead. Unsupported value: 'temperature' does not support 0.2 with this model.\"}}"),
     (200, JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "{\"evidence\":[],\"answer\":\"\"}" } } } }))],
    async baseUrl => await new OpenAiChatProvider(httpFactory, "openai", baseUrl, "test-key", "test-model", "test-model")
        .SelectEvidenceAsync("سؤال", [hit], false, "", CancellationToken.None));
using var adaptBody = JsonDocument.Parse(adaptBodies[1]);
Check(adaptBody.RootElement.TryGetProperty("max_completion_tokens", out _) && !adaptBody.RootElement.TryGetProperty("max_tokens", out _) && !adaptBody.RootElement.TryGetProperty("temperature", out _), "provider adapts legacy parameters after a 400 rejection");
var effortBodies = await RunChatStub(
    [(200, JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "length", message = new { content = "" } } } })),
     (200, JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content = "{\"evidence\":[],\"answer\":\"\"}" } } } }))],
    async baseUrl => await new OpenAiChatProvider(httpFactory, "groq", baseUrl, "test-key", "test-model", "test-model")
        .SelectEvidenceAsync("سؤال", [hit], false, "", CancellationToken.None));
using var effortFirst = JsonDocument.Parse(effortBodies[0]);
Check(!effortFirst.RootElement.TryGetProperty("reasoning_effort", out _), "reasoning effort is not sent proactively");
using var effortBody = JsonDocument.Parse(effortBodies[1]);
Check(effortBody.RootElement.TryGetProperty("reasoning_effort", out var effort) && effort.GetString() == "low", "provider retries with low reasoning effort when the token budget is exhausted");
var routerSettings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["AI_API_KEY"] = "gemini-test-key",
    ["AI_CHAT_MODEL"] = "gemini-3.1-flash-lite",
    ["OPENROUTER_API_KEY"] = "openrouter-test-key",
    ["OPENROUTER_CHAT_MODEL"] = "provider/model:free",
    ["GROQ_API_KEY"] = "groq-test-key",
    ["OPENAI_API_KEY"] = "openai-test-key",
    ["OPENAI_CHAT_MODEL"] = "gpt-4o-mini",
    ["AI_CHAT_PROVIDERS"] = "gemini,openrouter,groq,deepseek,openai"
}).Build();
var routerFactory = new ServiceCollection().AddHttpClient().BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
var router = new AiProviderRouter(new GeminiAiProvider(routerFactory, routerSettings), routerFactory, routerSettings, NullLogger<AiProviderRouter>.Instance);
Check(router.ChatProfile == "gemini:gemini-3.1-flash-lite/gemini-3.1-flash-lite,openrouter:provider/model:free,groq:openai/gpt-oss-120b,openai:gpt-4o-mini", "chat provider chain follows configured order");
Check(router.IsConfigured, "router is configured when embeddings and one chat provider exist");
var embedListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
embedListener.Start();
var embedPort = ((System.Net.IPEndPoint)embedListener.LocalEndpoint).Port;
var embedServer = Task.Run(async () =>
{
    using var connection = await embedListener.AcceptTcpClientAsync();
    await using var stream = connection.GetStream();
    var buffer = new byte[65536];
    var read = 0;
    while (true)
    {
        var count = await stream.ReadAsync(buffer.AsMemory(read));
        if (count == 0) break;
        read += count;
        var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
        var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (headerEnd < 0) continue;
        var headers = text[..headerEnd];
        var body = text[(headerEnd + 4)..];
        if (headers.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase)
            ? body.EndsWith("0\r\n\r\n", StringComparison.Ordinal)
            : body.Length > 0) break;
    }
    var requestText = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
    var requestHeaderEnd = requestText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
    var requestHeaders = requestText[..requestHeaderEnd];
    var requestBody = requestText[(requestHeaderEnd + 4)..];
    if (requestHeaders.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase)) requestBody = Dechunk(requestBody);
    var first = Enumerable.Repeat(0f, 32).ToArray();
    first[0] = 3;
    first[1] = 4;
    var second = Enumerable.Repeat(0f, 32).ToArray();
    second[3] = 2;
    var payload = JsonSerializer.Serialize(new { data = new object[] { new { index = 1, embedding = second }, new { index = 0, embedding = first } } });
    var bytes = System.Text.Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {System.Text.Encoding.UTF8.GetByteCount(payload)}\r\nConnection: close\r\n\r\n{payload}");
    await stream.WriteAsync(bytes);
    await stream.FlushAsync();
    embedListener.Stop();
    return (Headers: requestHeaders, Body: requestBody);
});
var jinaSettings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["JINA_API_KEY"] = "jina-test-key",
    ["JINA_BASE_URL"] = $"http://127.0.0.1:{embedPort}/v1",
    ["JINA_EMBEDDING_MODEL"] = "jina-embeddings-v3",
    ["JINA_EMBEDDING_DIMENSIONS"] = "32"
}).Build();
var jinaVectors = await new JinaEmbeddingProvider(routerFactory, jinaSettings).EmbedAsync(["نص أول", "نص ثاني"], false, CancellationToken.None);
Check(jinaVectors.Length == 2 && Math.Abs(jinaVectors[0][0] - 0.6f) < 1e-6 && Math.Abs(jinaVectors[0][1] - 0.8f) < 1e-6, "Jina embeddings sorted by index and normalized");
Check(Math.Abs(jinaVectors[1][3] - 1f) < 1e-6, "second Jina embedding normalized in place");
var embedRequest = await embedServer;
Check(embedRequest.Headers.Contains("POST /v1/embeddings") && embedRequest.Headers.Contains("Bearer jina-test-key"), "Jina embeddings request targets the embeddings endpoint with bearer key");
using var embedBody = JsonDocument.Parse(embedRequest.Body);
Check(embedBody.RootElement.GetProperty("model").GetString() == "jina-embeddings-v3" && embedBody.RootElement.GetProperty("dimensions").GetInt32() == 32, "Jina embeddings request carries model and dimensions");
Check(embedBody.RootElement.GetProperty("task").GetString() == "retrieval.passage", "Jina document embeddings use the passage task");
var jinaRouterSettings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["AI_API_KEY"] = "gemini-test-key",
    ["AI_EMBEDDING_PROVIDER"] = "jina",
    ["JINA_API_KEY"] = "jina-test-key",
    ["JINA_EMBEDDING_DIMENSIONS"] = "512"
}).Build();
var jinaRouter = new AiProviderRouter(new GeminiAiProvider(routerFactory, jinaRouterSettings), routerFactory, jinaRouterSettings, NullLogger<AiProviderRouter>.Instance);
Check(jinaRouter.EmbeddingProfile.StartsWith("jina:jina-embeddings-v3:512:", StringComparison.Ordinal) && jinaRouter.Dimensions == 512 && jinaRouter.IsConfigured, "router switches embeddings to Jina while Gemini stays for chat");

// Reading plan and quiz
Check(ReadingPlan.TotalChapters == 260, "NT reading plan has 260 chapters");
Check(ReadingPlan.ForDay(0) is { } d0 && d0.Book.No == 1 && d0.Chapter == 1, "plan day 0 is Matthew 1");
Check(ReadingPlan.ForDay(27) is { } d27 && d27.Book.No == 1 && d27.Chapter == 28 && ReadingPlan.ForDay(28) is { } d28 && d28.Book.No == 2 && d28.Chapter == 1, "plan rolls from Matthew 28 to Mark 1");
Check(ReadingPlan.ForDay(259) is { } dl && dl.Book.No == 27 && dl.Chapter == 22 && ReadingPlan.ForDay(260) is null && ReadingPlan.ForDay(-1) is null, "plan ends at Revelation 22");
Check(Enumerable.Range(0, 260).All(day => ReadingPlan.ForDay(day) is { } p && ReadingPlan.DayOf(p.Book.No, p.Chapter) == day), "day and chapter round-trip");
Check(ReadingQuiz.CanAnswer(10, 10) && ReadingQuiz.CanAnswer(8, 10) && !ReadingQuiz.CanAnswer(7, 10) && !ReadingQuiz.CanAnswer(11, 10) && !ReadingQuiz.CanAnswer(-1, 3), "quiz answer window is today plus two days back");
Check(ReadingQuiz.DayIndex(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 12)) == 2, "day index counts calendar days from the start date");
Check(ReadingQuiz.ValidateQuestion("سؤال تجريبي؟", ["أ", "ب", "ج", "د"], 2, 1) is null, "valid question accepted");
Check(ReadingQuiz.ValidateQuestion("سؤال تجريبي؟", ["أ", "ب", "ج"], 0, 1) is not null && ReadingQuiz.ValidateQuestion("سؤال تجريبي؟", ["أ", "أ", "ج", "د"], 0, 1) is not null && ReadingQuiz.ValidateQuestion("سؤال تجريبي؟", ["أ", "ب", "ج", "د"], 4, 1) is not null && ReadingQuiz.ValidateQuestion("سؤال تجريبي؟", ["أ", "ب", "ج", "د"], 0, 11) is not null, "invalid questions rejected");
var quizRows = new[]
{
    new QuizQuestionRow(1, 1, 1, "س1", ["أ", "ب", "ج", "د"], 0, 1, "", "approved", false),
    new QuizQuestionRow(2, 1, 1, "س2", ["أ", "ب", "ج", "د"], 3, 3, "", "approved", false)
};
Check(ReadingQuiz.Grade(quizRows, [new(1, 0), new(2, 3)]) is (2, 4, 4), "all correct earns the sum of question points");
Check(ReadingQuiz.Grade(quizRows, [new(1, 0), new(2, 1)]) is (1, 1, 4), "points follow each question's own value");
Check(ReadingQuiz.Grade(quizRows, [new(1, 1), new(2, 1)]) is (0, 0, 4), "all wrong earns zero");
Check(ReadingQuiz.Grade(quizRows, [new(1, 0)]) is null && ReadingQuiz.Grade(quizRows, [new(1, 0), new(1, 0)]) is null && ReadingQuiz.Grade(quizRows, [new(1, 0), new(9, 0)]) is null && ReadingQuiz.Grade(quizRows, [new(1, 0), new(2, 7)]) is null, "incomplete, duplicate, unknown or out-of-range answers rejected");
var generatedJson = "```json\n{\"questions\":[{\"question\":\"مين اللي عمّد يسوع؟\",\"options\":[\"يوحنا المعمدان\",\"بطرس\",\"بولس\",\"يعقوب\"],\"correctIndex\":0,\"verseRef\":\"13-17\"},{\"question\":\"سؤال ناقص\",\"options\":[\"أ\",\"ب\"],\"correctIndex\":0}]}\n```";
Check(ReadingQuiz.TryParseGenerated(generatedJson, out var parsedQuestions) && parsedQuestions.Count == 1 && parsedQuestions[0].CorrectIndex == 0 && parsedQuestions[0].VerseRef == "13-17", "generated questions parsed and malformed ones dropped");
Check(!ReadingQuiz.TryParseGenerated("not json", out _) && !ReadingQuiz.TryParseGenerated("{\"questions\":[]}", out _), "unusable generation output rejected");
Check(ReadingPlan.VerseCounts.Length == 260 && ReadingPlan.VerseCounts.Sum(count => (int)count) == 7959, "verse counts cover all 260 NT chapters (7959 verses, Van Dyke numbering)");
Check(ReadingPlan.Verses(1, 1) == 25 && ReadingPlan.Verses(1, 23) == 39 && ReadingPlan.Verses(1, 26) == 75, "Matthew verse counts spot-checked");
Check(ReadingPlan.Verses(2, 16) == 20 && ReadingPlan.Verses(3, 1) == 80 && ReadingPlan.Verses(4, 5) == 47, "Mark, Luke and John verse counts spot-checked");
Check(ReadingPlan.Verses(5, 8) == 40 && ReadingPlan.Verses(5, 28) == 31 && ReadingPlan.Verses(27, 22) == 21, "Acts and Revelation verse counts spot-checked");
Check(ReadingPlan.Verses(15, 6) == 22 && ReadingPlan.Verses(25, 1) == 15, "1 Timothy 6 and 3 John 1 follow the eBible Van Dyke numbering (22 and 15)");
Check(Enumerable.Range(0, 260).All(day => ReadingPlan.ForDay(day) is { } p && ReadingPlan.Verses(p.Book.No, p.Chapter) == ReadingPlan.VerseCounts[day]), "verse counts align with the plan day order");
Check(ReadingQuiz.VerseVerdict(17, 17, 0) is (true, 3), "correct verse count passes the gate");
Check(ReadingQuiz.VerseVerdict(17, 16, 0) is (false, 2) && ReadingQuiz.VerseVerdict(17, 16, 1) is (false, 1) && ReadingQuiz.VerseVerdict(17, 16, 2) is (false, 0), "wrong verse counts spend the limited tries");
Check(ReadingQuiz.ValidGeneratedCount(3) && ReadingQuiz.ValidGeneratedCount(5) && ReadingQuiz.ValidGeneratedCount(15) && !ReadingQuiz.ValidGeneratedCount(2) && !ReadingQuiz.ValidGeneratedCount(16), "generation count is configurable within 3 to 15");
Check(ReadingPlan.DayOf(1, 10) == 9 && ReadingPlan.ForDay(9) is { } m10 && m10.Book.No == 1 && m10.Chapter == 10, "the plan can start from any chapter, not just Matthew 1");
Check(ReadingPlan.DayOf(27, 22) == 259 && ReadingPlan.ForDay(260) is null, "the plan ends at Revelation 22");
Check(ReadingPlan.ForDay(ReadingPlan.DayOf(1, 28) + 1) is { } mk1 && mk1.Book.No == 2 && mk1.Chapter == 1, "counting continues from the start chapter into the next book");
Check(ReadingQuiz.ResumeStart(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 10), new DateOnly(2026, 1, 13)) == new DateOnly(2026, 1, 4), "resume shifts the start forward by the paused days");
Check(ReadingQuiz.ResumeStart(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 10), new DateOnly(2026, 1, 10)) == new DateOnly(2026, 1, 1), "resume on the pause day keeps the start date");
Check(ReadingQuiz.ResumeStart(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 10), new DateOnly(2026, 1, 5)) == new DateOnly(2026, 1, 1), "resume never moves the start backwards");
Console.WriteLine("All grounding, ingestion and session unit checks passed.");

var q1 = ChatEngine.RetrievalQueries("كم عدد رسائل بولس الرسول؟", "طب هما كلهم كام", "ما هي رسائل بولس الرسول؟", true);
Check(q1.Length == 3 && q1[0] == "كم عدد رسائل بولس الرسول؟" && q1[1] == "طب هما كلهم كام" && q1[2].StartsWith("ما هي رسائل بولس"), "follow-up searches with the rewrite, own words and previous question");
var q2 = ChatEngine.RetrievalQueries("ما هي رتب الشمامسة؟", "ما هي رتب الشمامسة؟", null, false);
Check(q2.Length == 1, "first question in a chat uses a single search query");
var q3 = ChatEngine.RetrievalQueries("ما معنى الإبصالتس؟", "ما معنى الإبصالتس؟", "ما هي رتب الشمامسة؟", true);
Check(q3.Length == 1, "standalone follow-on question does not add duplicate or unrelated queries");
var mergeA = hit with { Id = Guid.NewGuid(), Similarity = 0.40 };
var mergeB = hit with { Id = Guid.NewGuid(), Similarity = 0.50 };
var merged = ChatEngine.MergeHits([[mergeA], [mergeA with { Similarity = 0.70 }, mergeB]]);
Check(merged.Length == 2 && merged.Single(value => value.Id == mergeA.Id).Similarity == 0.70, "merged searches keep each chunk once with its best similarity");
Check(ChatPrompts.EvidenceInstruction.Contains("سؤال عن عدد") && ChatPrompts.RewriteInstruction.Contains("مش 14 يعني"), "prompts cover count and confirmation questions");

var traced = new ChatAnswer("x", [], 0, "c", Trace: "selector_empty;rewrite=same");
Check(!System.Text.Json.JsonSerializer.Serialize(traced).Contains("selector_empty") && !System.Text.Json.JsonSerializer.Serialize(traced).Contains("Trace"), "debug trace never appears in the public answer JSON");

var embedCalls = 0;
var flaky = await ChatEngine.EmbedWithRetryAsync(() => ++embedCalls < 3 ? Task.FromException<float[][]>(new AiProviderException("provider_rate_limit")) : Task.FromResult(new[] { new[] { 1f } }), TimeSpan.Zero, CancellationToken.None);
Check(flaky.Length == 1 && embedCalls == 3, "query embedding retries a brief rate limit and then succeeds");
embedCalls = 0;
try { await ChatEngine.EmbedWithRetryAsync(() => { embedCalls++; return Task.FromException<float[][]>(new AiProviderException("provider_unavailable")); }, TimeSpan.Zero, CancellationToken.None); Check(false, "persistent embedding outage still fails"); }
catch (AiProviderException) { Check(embedCalls == 4, "persistent embedding outage fails after 4 attempts"); }
embedCalls = 0;
try { await ChatEngine.EmbedWithRetryAsync(() => { embedCalls++; return Task.FromException<float[][]>(new AiProviderException("provider_auth")); }, TimeSpan.Zero, CancellationToken.None); Check(false, "auth error fails"); }
catch (AiProviderException) { Check(embedCalls == 1, "non-transient embedding errors are not retried"); }

void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
}
void Reject(string json, string name)
{
    try { ChatEngine.Ground(json, [hit], "test"); }
    catch (AiProviderException) { Console.WriteLine($"PASS {name}"); return; }
    throw new Exception(name);
}
static string Dechunk(string body)
{
    var result = new System.Text.StringBuilder();
    var index = 0;
    while (index < body.Length)
    {
        var lineEnd = body.IndexOf("\r\n", index, StringComparison.Ordinal);
        if (lineEnd < 0) break;
        var size = Convert.ToInt32(body[index..lineEnd].Split(';')[0], 16);
        if (size == 0) break;
        result.Append(body.Substring(lineEnd + 2, Math.Min(size, body.Length - lineEnd - 2)));
        index = lineEnd + 2 + size + 2;
    }
    return result.ToString();
}
static async Task<List<string>> RunChatStub((int Status, string Payload)[] responses, Func<string, Task> call)
{
    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    var bodies = new List<string>();
    var server = Task.Run(async () =>
    {
        foreach (var (status, payload) in responses)
        {
            using var connection = await listener.AcceptTcpClientAsync();
            await using var stream = connection.GetStream();
            var buffer = new byte[65536];
            var read = 0;
            while (true)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(read));
                if (count == 0) break;
                read += count;
                var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
                var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd < 0) continue;
                var headers = text[..headerEnd];
                var body = text[(headerEnd + 4)..];
                var chunked = headers.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase);
                var contentLength = headers.Split("\r\n")
                    .Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    .Select(line => int.Parse(line.Split(':', 2)[1].Trim()))
                    .FirstOrDefault();
                if (chunked ? body.EndsWith("0\r\n\r\n", StringComparison.Ordinal) : System.Text.Encoding.UTF8.GetByteCount(body) >= contentLength) break;
            }
            var requestText = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
            var requestHeaderEnd = requestText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var requestBody = requestText[(requestHeaderEnd + 4)..];
            if (requestText[..requestHeaderEnd].Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase)) requestBody = Dechunk(requestBody);
            bodies.Add(requestBody);
            var bytes = System.Text.Encoding.UTF8.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Bad Request")}\r\nContent-Type: application/json\r\nContent-Length: {System.Text.Encoding.UTF8.GetByteCount(payload)}\r\nConnection: close\r\n\r\n{payload}");
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }
        listener.Stop();
    });
    await call($"http://127.0.0.1:{port}/v1");
    await server;
    return bodies;
}

sealed class FakeChat(string name, string? reply = null, string? fail = null) : IChatCompletion
{
    public string Name => name;
    public string Profile => name;
    public bool IsConfigured => true;
    public Task<string> SelectEvidenceAsync(string question, IReadOnlyList<KnowledgeHit> hits, bool advanced, string conversation, CancellationToken cancellationToken) => Run();
    public Task<string> VerifyAsync(string question, string answer, IReadOnlyList<ChatCitation> sources, CancellationToken cancellationToken) => Run();
    public Task<string> SummarizeAsync(string previousSummary, string transcript, CancellationToken cancellationToken) => Run();
    public Task<bool> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    private Task<string> Run() => fail is null ? Task.FromResult(reply ?? "") : Task.FromException<string>(new AiProviderException(fail));
}
