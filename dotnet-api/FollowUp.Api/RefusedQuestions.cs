using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

internal sealed record RefusedQuestionRow(long Id, string Question, int Times, DateTime FirstSeen, DateTime LastSeen, string[] MatchingSources);
internal sealed record SourceGap(string Title, string Category, int[] FailedPages);

// Stores only the cleaned question text, a count and dates. Never a session, IP, conversation or user identifier.
internal sealed class RefusedQuestionStore([FromKeyedServices(ApiHelpers.HeavyDatabaseKey)] NpgsqlDataSource database)
{
    internal const int MaxLength = 200;
    internal const int MaxRows = 500;
    private static readonly Regex Email = new(@"[^\s@]+@[^\s@]+\.[^\s@]+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Link = new(@"https?://\S+|www\.\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex LongNumber = new(@"\d[\d\s\-+()]{5,}\d", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    // Free text typed by a child can contain a phone number or an address. Mask the obvious ones and cut the length.
    internal static string Clean(string question)
    {
        var text = ChatEngine.Normalize(question);
        text = Email.Replace(text, "[مخفي]");
        text = Link.Replace(text, "[مخفي]");
        text = LongNumber.Replace(text, "[مخفي]");
        text = text.Replace('\0', ' ');
        return text.Length <= MaxLength ? text : text[..MaxLength].TrimEnd();
    }

    internal static string Key(string cleaned)
    {
        var folded = Regex.Replace(cleaned.ToLowerInvariant(), @"[\u064b-\u065f\u0670؟?!.،,\s]+", " ").Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folded))).ToLowerInvariant();
    }

    internal async Task LogAsync(string question, CancellationToken cancellationToken)
    {
        var cleaned = Clean(question);
        if (cleaned.Length < 3) return;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            insert into refused_questions(question_key,question_text) values($1,$2)
            on conflict(question_key) do update set times=refused_questions.times+1,last_seen=now()
            """, connection);
        command.Parameters.AddWithValue(Key(cleaned));
        command.Parameters.AddWithValue(cleaned);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await using var trim = new NpgsqlCommand("delete from refused_questions where id not in (select id from refused_questions order by last_seen desc limit $1)", connection);
        trim.Parameters.AddWithValue(MaxRows);
        await trim.ExecuteNonQueryAsync(cancellationToken);
    }

    internal async Task<(List<RefusedQuestionRow> Questions, List<SourceGap> Gaps, List<string> EmptyCategories)> InsightsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var sources = new List<(string Title, string Category, int[] Failed)>();
        await using (var command = new NpgsqlCommand("select title,category,failed_pages from knowledge_sources where is_active and status='ready'", connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                sources.Add((reader.GetString(0), reader.GetString(1), reader.GetFieldValue<int[]>(2)));
        var rows = new List<(long, string, int, DateTime, DateTime)>();
        await using (var command = new NpgsqlCommand("select id,question_text,times,first_seen,last_seen from refused_questions order by times desc,last_seen desc limit 50", connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetDateTime(3), reader.GetDateTime(4)));
        var questions = rows.Select(row => new RefusedQuestionRow(row.Item1, row.Item2, row.Item3, row.Item4, row.Item5, MatchingTitles(row.Item2, sources.Select(source => source.Title))))
            .ToList();
        var gaps = sources.Where(source => source.Failed.Length > 0).Select(source => new SourceGap(source.Title, source.Category, source.Failed)).ToList();
        var present = sources.Select(source => source.Category).ToHashSet();
        return (questions, gaps, KnowledgeEndpoints.Categories.Where(category => !present.Contains(category)).ToList());
    }

    // A source whose title shares a word with the question may hold the answer on a page that was not found, or may need more pages.
    internal static string[] MatchingTitles(string question, IEnumerable<string> titles)
    {
        var terms = ChatEngine.QueryTerms(question).Where(term => term.Length > 2).ToArray();
        if (terms.Length == 0) return [];
        return titles.Where(title => terms.Any(term => ChatEngine.SearchText(title).Contains(term, StringComparison.Ordinal))).Distinct().Take(3).ToArray();
    }

    internal async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("delete from refused_questions where id=$1", connection);
        command.Parameters.AddWithValue(id);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    internal static async Task InitializeAsync(NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            create table if not exists refused_questions(
                id bigserial primary key,
                question_key text not null unique,
                question_text text not null,
                times integer not null default 1,
                first_seen timestamptz not null default now(),
                last_seen timestamptz not null default now());
            create index if not exists refused_questions_seen_idx on refused_questions(last_seen desc);
            """, connection);
        await command.ExecuteNonQueryAsync();
    }
}

internal static class ChatInsightsEndpoints
{
    // Short, child-friendly questions per category, offered only for categories that have a ready source.
    internal static readonly Dictionary<string, string[]> Suggestions = new()
    {
        ["الكتاب المقدس"] = ["مين هو يونان النبي؟", "إيه قصة داود وجليات؟"],
        ["الطقوس"] = ["إيه معنى الإبصالتس؟", "ليه بنقف في القداس؟"],
        ["العقيدة"] = ["إيه هي أسرار الكنيسة السبعة؟", "يعني إيه الثالوث القدوس؟"],
        ["التفاسير"] = ["إيه معنى مثل الابن الضال؟", "ليه المسيح استخدم الأمثال؟"],
        ["الألحان"] = ["إيه هو لحن أوشي؟", "إمتى بنقول لحن ابؤرو؟"],
        ["اللغة القبطية"] = ["إزاي أقول سلام بالقبطي؟", "إيه هي الحروف القبطية؟"],
        ["القديسون"] = ["مين هو مارمرقس؟", "إيه قصة الأنبا أنطونيوس؟"],
        ["تاريخ الكنيسة"] = ["إمتى دخلت المسيحية مصر؟", "مين هو البابا أثناسيوس؟"],
        ["كتب أخرى"] = ["إيه اللي أقدر أتعلمه من الكتب الكنسية؟"]
    };

    public static void Map(RouteGroupBuilder api)
    {
        // Inherits the header-authenticated servant API group.
        api.MapGet("/chat-insights", async (RefusedQuestionStore store, CancellationToken ct) =>
        {
            var (questions, gaps, empty) = await store.InsightsAsync(ct);
            var suggested = Suggestions.Where(pair => !empty.Contains(pair.Key)).SelectMany(pair => pair.Value.Select(question => new { category = pair.Key, question })).ToList();
            return Results.Ok(new { questions, sourcesWithMissingPages = gaps, categoriesWithoutSources = empty, suggestedQuestions = suggested });
        });
        api.MapDelete("/chat-insights/{id:long}", async (long id, RefusedQuestionStore store, CancellationToken ct) =>
            await store.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}
