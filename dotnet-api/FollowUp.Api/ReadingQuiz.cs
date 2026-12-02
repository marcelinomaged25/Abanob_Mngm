using System.Text.Json;
using Npgsql;
using static ApiHelpers;

internal sealed record GeneratedQuestion(string Question, string[] Options, int CorrectIndex, string VerseRef);
internal sealed record QuizQuestionRow(long Id, int BookNo, int Chapter, string Question, string[] Options, int CorrectIndex, int Points, string VerseRef, string Status);
record ReadingQuestionSave(int Book, int Chapter, string? Question, List<string>? Options, int CorrectIndex, int? Points, string? VerseRef);
record ReadingChapterRef(int Book, int Chapter, int? Count);
record ReadingVerseCheck(string? Token, int Day, int Verses);
record ReadingStatusSave(string? Status);
record ReadingPlanSave(string? StartDate, int? Book, int? Chapter);
record ReadingPlanConfig(DateOnly Start, int StartDay, DateOnly? PausedSince);
record ReadingAnswer(long Id, int Choice);
record ReadingSubmit(string? Token, int Day, List<ReadingAnswer>? Answers);

internal static class ReadingQuiz
{
    internal const int GraceDays = 2;
    internal const int MaxQuestionsServed = 15;
    internal const int DefaultGeneratedCount = 5;
    internal const int MinGeneratedCount = 3;
    internal const int MaxGeneratedCount = 15;
    internal const int MaxVerseTries = 3;
    internal const string PlanStartKey = "reading-plan-start";
    internal const string PlanStartDayKey = "reading-plan-start-day";
    internal const string PlanPausedKey = "reading-plan-paused-since";

    internal const string Instruction =
        "أنت مدرّس كتاب مقدس في كنيسة قبطية أرثوذكسية، وبتجهّز أسئلة اختيار من متعدد لأولاد وشباب من 10 لـ 18 سنة بعد ما يقروا إصحاح واحد من العهد الجديد (نص الكتاب المقدس ترجمة فاندايك). " +
        "اكتب الأسئلة بعربية بسيطة وواضحة. كل سؤال له 4 اختيارات بالظبط وإجابة صحيحة واحدة بس. " +
        "اسأل عن حاجات مذكورة صراحة في نص الإصحاح نفسه (أحداث، أشخاص، أقوال، ترتيب)، بدون أسئلة خدع ولا أسئلة عن أرقام أو أسماء مش متأكد منها، وبدون تفسير أو رأي. " +
        "الاختيارات الغلط تكون معقولة بس واضح إنها غلط من نص الإصحاح. لو مش متأكد 100% من تفصيلة في الإصحاح، ما تسألش عنها. وزّع الأسئلة على أجزاء الإصحاح وخلّي الصعوبة متدرجة من سهل لمتوسط. " +
        "لكل سؤال اكتب رقم الآية أو الآيات اللي فيها الإجابة في verseRef (مثال: \"1-3\" أو \"17\"). " +
        "أعد JSON فقط بالشكل {\"questions\":[{\"question\":\"...\",\"options\":[\"...\",\"...\",\"...\",\"...\"],\"correctIndex\":0,\"verseRef\":\"...\"}]} من غير أي نص قبله أو بعده ومن غير ماركداون. correctIndex رقم من 0 لـ 3. غيّر مكان الإجابة الصحيحة بين الأسئلة.";

    internal static string Payload(ReadingPlan.Book book, int chapter, int count) =>
        JsonSerializer.Serialize(new { book = book.Name, chapter, questionCount = count });

    internal static string? ValidateQuestion(string? question, IReadOnlyList<string>? options, int correctIndex, int points)
    {
        var text = question?.Trim() ?? "";
        if (text.Length < 5 || text.Length > 400) return "اكتب سؤال من 5 إلى 400 حرف";
        if (options is null || options.Count != 4) return "لازم 4 اختيارات";
        var cleaned = options.Select(option => option?.Trim() ?? "").ToArray();
        if (cleaned.Any(option => option.Length == 0 || option.Length > 200)) return "كل اختيار من 1 إلى 200 حرف";
        if (cleaned.Distinct(StringComparer.Ordinal).Count() != 4) return "الاختيارات لازم تكون مختلفة";
        if (correctIndex is < 0 or > 3) return "اختار الإجابة الصحيحة";
        if (points is < 1 or > 10) return "درجة السؤال من 1 إلى 10";
        return null;
    }

    internal static bool TryParseGenerated(string json, out List<GeneratedQuestion> questions)
    {
        questions = [];
        try
        {
            using var document = JsonDocument.Parse(ChatPrompts.ExtractJson(json));
            if (!document.RootElement.TryGetProperty("questions", out var list) || list.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("question", out var q) || q.ValueKind != JsonValueKind.String) continue;
                if (!item.TryGetProperty("options", out var o) || o.ValueKind != JsonValueKind.Array) continue;
                if (!item.TryGetProperty("correctIndex", out var c) || c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out var correct)) continue;
                var options = o.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString() ?? "").ToArray();
                var verse = item.TryGetProperty("verseRef", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                if (ValidateQuestion(q.GetString(), options, correct, 1) is not null) continue;
                questions.Add(new GeneratedQuestion(q.GetString()!.Trim(), options.Select(option => option.Trim()).ToArray(), correct, verse.Trim().Length > 40 ? "" : verse.Trim()));
            }
            return questions.Count > 0;
        }
        catch (JsonException) { return false; }
    }

    // The plan day a given calendar date falls on. Negative before the start date.
    internal static int DayIndex(DateOnly start, DateOnly today) => today.DayNumber - start.DayNumber;

    internal static bool CanAnswer(int day, int todayIndex) => day >= 0 && day <= todayIndex && todayIndex - day <= GraceDays;

    // The verse-count gate before the questions open: a right answer passes, a wrong one costs a try.
    internal static (bool Passed, int TriesLeft) VerseVerdict(int expected, int answer, int triesBefore) =>
        answer == expected ? (true, Math.Max(0, MaxVerseTries - triesBefore)) : (false, Math.Max(0, MaxVerseTries - triesBefore - 1));

    internal static bool ValidGeneratedCount(int count) => count is >= MinGeneratedCount and <= MaxGeneratedCount;

    internal static (int Correct, int Points, int MaxPoints)? Grade(IReadOnlyList<QuizQuestionRow> questions, IReadOnlyList<ReadingAnswer> answers)
    {
        if (questions.Count == 0 || answers.Count != questions.Count) return null;
        var byId = answers.GroupBy(answer => answer.Id).ToDictionary(group => group.Key, group => group.Last().Choice);
        if (byId.Count != questions.Count) return null;
        var correct = 0;
        var points = 0;
        foreach (var question in questions)
        {
            if (!byId.TryGetValue(question.Id, out var choice) || choice is < 0 or > 3) return null;
            if (choice == question.CorrectIndex) { correct++; points += question.Points; }
        }
        return (correct, points, questions.Sum(question => question.Points));
    }

    // The plan configuration: the start date, the plan-day index of the starting chapter
    // (0 = Matthew 1, any chapter can be the first), and the date the quiz was paused at.
    internal static async Task<ReadingPlanConfig?> PlanAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("select key, value #>> '{}' from settings where key = any($1)", connection);
        command.Parameters.AddWithValue(new[] { PlanStartKey, PlanStartDayKey, PlanPausedKey });
        string? startRaw = null, dayRaw = null, pausedRaw = null;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var key = reader.GetString(0);
                var value = reader.GetString(1);
                if (key == PlanStartKey) startRaw = value;
                else if (key == PlanStartDayKey) dayRaw = value;
                else pausedRaw = value;
            }
        }
        if (!DateOnly.TryParseExact(startRaw, "yyyy-MM-dd", out var start)) return null;
        var startDay = int.TryParse(dayRaw, out var day) && day >= 0 && day < ReadingPlan.TotalChapters ? day : 0;
        DateOnly? paused = DateOnly.TryParseExact(pausedRaw, "yyyy-MM-dd", out var pauseDate) ? pauseDate : null;
        return new ReadingPlanConfig(start, startDay, paused);
    }

    // Resuming shifts the start date forward by the paused days, so paused days never count.
    internal static DateOnly ResumeStart(DateOnly start, DateOnly pausedSince, DateOnly today) =>
        start.AddDays(Math.Max(0, today.DayNumber - pausedSince.DayNumber));

    internal static async Task<List<QuizQuestionRow>> QuestionsAsync(NpgsqlConnection connection, int book, int chapter, string? status)
    {
        await using var command = new NpgsqlCommand("select id,book_no,chapter,question,options::text,correct_index,points,verse_ref,status from reading_quiz_questions where book_no=$1 and chapter=$2 and ($3::text is null or status=$3) order by id", connection);
        command.Parameters.AddWithValue(book);
        command.Parameters.AddWithValue(chapter);
        command.Parameters.AddWithValue((object?)status ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<QuizQuestionRow>();
        while (await reader.ReadAsync())
            rows.Add(new QuizQuestionRow(reader.GetInt64(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3),
                JsonSerializer.Deserialize<string[]>(reader.GetString(4)) ?? [], reader.GetInt32(5), reader.GetInt32(6), reader.GetString(7), reader.GetString(8)));
        return rows;
    }
}

internal static class ReadingQuizEndpoints
{
    private static object AdminShape(QuizQuestionRow row) => new { id = row.Id, book = row.BookNo, chapter = row.Chapter, question = row.Question, options = row.Options, correctIndex = row.CorrectIndex, points = row.Points, verseRef = row.VerseRef, status = row.Status };

    public static void MapPublic(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/public/reading", async (string? token, int? day, NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            await using var personCommand = new NpgsqlCommand("select id,name from people where qr_token=$1 and is_active=true and role='boy'", connection);
            personCommand.Parameters.AddWithValue(token ?? "");
            long personId;
            string personName;
            await using (var reader = await personCommand.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync()) return Results.NotFound(new { error = "الاسم غير متاح. افتح الصفحة من رابطك أو من البحث بالاسم." });
                personId = reader.GetInt64(0);
                personName = reader.GetString(1);
            }
            var config = await ReadingQuiz.PlanAsync(connection);
            if (config is null) return Results.Ok(new { configured = false, person = new { name = personName } });
            var today = CairoToday();
            var todayIndex = ReadingQuiz.DayIndex(config.Start, today);
            var monthStart = new DateOnly(today.Year, today.Month, 1);
            long monthPoints, totalPoints, chaptersRead;
            await using (var stats = new NpgsqlCommand("select coalesce(sum(points) filter(where (completed_at at time zone 'Africa/Cairo')::date >= $2),0),coalesce(sum(points),0),count(*) from reading_quiz_attempts where person_id=$1", connection))
            {
                stats.Parameters.AddWithValue(personId);
                stats.Parameters.AddWithValue(monthStart);
                await using var reader = await stats.ExecuteReaderAsync();
                await reader.ReadAsync();
                monthPoints = reader.GetInt64(0);
                totalPoints = reader.GetInt64(1);
                chaptersRead = reader.GetInt64(2);
            }
            var statsShape = new { monthPoints, totalPoints, chaptersRead };
            if (config.PausedSince is { } pausedSince)
                return Results.Ok(new { configured = true, started = true, paused = true, pausedSince = pausedSince.ToString("yyyy-MM-dd"), startDate = config.Start.ToString("yyyy-MM-dd"), person = new { name = personName }, stats = statsShape });
            if (todayIndex < 0)
                return Results.Ok(new { configured = true, started = false, startDate = config.Start.ToString("yyyy-MM-dd"), person = new { name = personName }, stats = statsShape });

            var days = new List<object>();
            var attempts = new Dictionary<int, (int Correct, int Total, int Points, int Max)>();
            for (var offset = 0; offset <= ReadingQuiz.GraceDays; offset++)
            {
                var index = todayIndex - offset;
                if (index < 0 || ReadingPlan.ForDay(config.StartDay + index) is not { } plan) continue;
                var approved = await ReadingQuiz.QuestionsAsync(connection, plan.Book.No, plan.Chapter, "approved");
                await using var attemptCommand = new NpgsqlCommand("select correct_count,total_count,points from reading_quiz_attempts where person_id=$1 and book_no=$2 and chapter=$3", connection);
                attemptCommand.Parameters.AddWithValue(personId);
                attemptCommand.Parameters.AddWithValue(plan.Book.No);
                attemptCommand.Parameters.AddWithValue(plan.Chapter);
                await using var reader = await attemptCommand.ExecuteReaderAsync();
                var done = await reader.ReadAsync();
                if (done) attempts[index] = (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), approved.Take(ReadingQuiz.MaxQuestionsServed).Sum(question => question.Points));
                days.Add(new { day = index, label = ReadingPlan.Label(plan.Book, plan.Chapter), isToday = offset == 0, hasQuiz = approved.Count > 0, done });
            }
            if (days.Count == 0)
                return Results.Ok(new { configured = true, started = true, finished = true, startDate = config.Start.ToString("yyyy-MM-dd"), person = new { name = personName }, stats = statsShape });

            var selectedDay = day ?? todayIndex;
            if (ReadingPlan.ForDay(config.StartDay + selectedDay) is not { } selected)
            {
                // Past the last chapter with no specific day requested: the plan is done.
                if (day is null)
                    return Results.Ok(new { configured = true, started = true, finished = true, startDate = config.Start.ToString("yyyy-MM-dd"), person = new { name = personName }, stats = statsShape });
                return Results.BadRequest(new { error = "الإصحاح ده مش متاح دلوقتي" });
            }
            if (!ReadingQuiz.CanAnswer(selectedDay, todayIndex))
                return Results.BadRequest(new { error = "الإصحاح ده مش متاح دلوقتي" });
            var questions = await ReadingQuiz.QuestionsAsync(connection, selected.Book.No, selected.Chapter, "approved");
            attempts.TryGetValue(selectedDay, out var attempt);
            var hasAttempt = attempts.ContainsKey(selectedDay);
            int verseTries;
            bool versePassed;
            await using (var checkCommand = new NpgsqlCommand("select tries,passed from reading_verse_checks where person_id=$1 and book_no=$2 and chapter=$3", connection))
            {
                checkCommand.Parameters.AddWithValue(personId);
                checkCommand.Parameters.AddWithValue(selected.Book.No);
                checkCommand.Parameters.AddWithValue(selected.Chapter);
                await using var reader = await checkCommand.ExecuteReaderAsync();
                if (await reader.ReadAsync()) { verseTries = reader.GetInt32(0); versePassed = reader.GetBoolean(1); }
                else { verseTries = 0; versePassed = false; }
            }
            return Results.Ok(new
            {
                configured = true,
                started = true,
                finished = false,
                startDate = config.Start.ToString("yyyy-MM-dd"),
                person = new { name = personName },
                stats = statsShape,
                days,
                selected = new
                {
                    day = selectedDay,
                    bookNo = selected.Book.No,
                    book = selected.Book.Name,
                    chapter = selected.Chapter,
                    label = ReadingPlan.Label(selected.Book, selected.Chapter),
                    isToday = selectedDay == todayIndex,
                    hasQuiz = questions.Count > 0,
                    versePassed,
                    verseTriesLeft = Math.Max(0, ReadingQuiz.MaxVerseTries - verseTries),
                    attempt = hasAttempt ? new { correct = attempt.Correct, total = attempt.Total, points = attempt.Points, maxPoints = attempt.Max } : null,
                    questionCount = Math.Min(questions.Count, ReadingQuiz.MaxQuestionsServed),
                    // The questions stay server-side until the verse-count gate is passed.
                    questions = versePassed && !hasAttempt ? questions.Take(ReadingQuiz.MaxQuestionsServed).Select(question => new { id = question.Id, question = question.Question, options = question.Options, points = question.Points }).ToArray() : []
                }
            });
        });

        app.MapPost("/api/public/reading/verse-check", async (ReadingVerseCheck payload, NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            await using var personCommand = new NpgsqlCommand("select id from people where qr_token=$1 and is_active=true and role='boy'", connection);
            personCommand.Parameters.AddWithValue(payload.Token ?? "");
            if (await personCommand.ExecuteScalarAsync() is not long personId) return Results.NotFound(new { error = "الاسم غير متاح" });
            var config = await ReadingQuiz.PlanAsync(connection);
            if (config is null) return Results.BadRequest(new { error = "المسابقة لسه مبدأتش" });
            if (config.PausedSince is not null) return Results.BadRequest(new { error = "الأسئلة واقفة مؤقتاً. جرّب لما الخدم يرجّعوها." });
            var todayIndex = ReadingQuiz.DayIndex(config.Start, CairoToday());
            if (!ReadingQuiz.CanAnswer(payload.Day, todayIndex) || ReadingPlan.ForDay(config.StartDay + payload.Day) is not { } plan)
                return Results.BadRequest(new { error = "الإصحاح ده مش متاح للإجابة دلوقتي" });
            if (payload.Verses is < 1 or > 200) return Results.BadRequest(new { error = "اكتب عدد آيات الإصحاح" });
            int tries = 0;
            bool passed = false;
            await using (var read = new NpgsqlCommand("select tries,passed from reading_verse_checks where person_id=$1 and book_no=$2 and chapter=$3", connection))
            {
                read.Parameters.AddWithValue(personId);
                read.Parameters.AddWithValue(plan.Book.No);
                read.Parameters.AddWithValue(plan.Chapter);
                await using var reader = await read.ExecuteReaderAsync();
                if (await reader.ReadAsync()) { tries = reader.GetInt32(0); passed = reader.GetBoolean(1); }
            }
            if (passed) return Results.Ok(new { passed = true, locked = false, triesLeft = ReadingQuiz.MaxVerseTries - tries });
            if (tries >= ReadingQuiz.MaxVerseTries)
                return Results.Ok(new { passed = false, locked = true, triesLeft = 0, error = "خلصت محاولاتك لإصحاح النهارده. اقرأه كويس، وهتقدر تجاوب على الإصحاحات الجاية." });
            var (ok, left) = ReadingQuiz.VerseVerdict(ReadingPlan.Verses(plan.Book.No, plan.Chapter), payload.Verses, tries);
            await using var save = new NpgsqlCommand("insert into reading_verse_checks(person_id,book_no,chapter,tries,passed) values($1,$2,$3,$4,$5) on conflict (person_id,book_no,chapter) do update set tries=$4,passed=$5,updated_at=now()", connection);
            save.Parameters.AddWithValue(personId);
            save.Parameters.AddWithValue(plan.Book.No);
            save.Parameters.AddWithValue(plan.Chapter);
            save.Parameters.AddWithValue(ok ? tries : tries + 1);
            save.Parameters.AddWithValue(ok);
            await save.ExecuteNonQueryAsync();
            if (ok) return Results.Ok(new { passed = true, locked = false, triesLeft = left });
            return Results.Ok(new
            {
                passed = false,
                locked = left == 0,
                triesLeft = left,
                error = left == 0
                    ? "خلصت محاولاتك لإصحاح النهارده. اقرأه كويس، وهتقدر تجاوب على الإصحاحات الجاية."
                    : "العدد مش صح. ارجع عُدّ آيات الإصحاح في الكتاب المقدس وجرّب تاني."
            });
        });

        app.MapPost("/api/public/reading/submit", async (ReadingSubmit payload, NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            await using var personCommand = new NpgsqlCommand("select id from people where qr_token=$1 and is_active=true and role='boy'", connection);
            personCommand.Parameters.AddWithValue(payload.Token ?? "");
            if (await personCommand.ExecuteScalarAsync() is not long personId) return Results.NotFound(new { error = "الاسم غير متاح" });
            var config = await ReadingQuiz.PlanAsync(connection);
            if (config is null) return Results.BadRequest(new { error = "المسابقة لسه مبدأتش" });
            if (config.PausedSince is not null) return Results.BadRequest(new { error = "الأسئلة واقفة مؤقتاً. جرّب لما الخدم يرجّعوها." });
            var todayIndex = ReadingQuiz.DayIndex(config.Start, CairoToday());
            if (!ReadingQuiz.CanAnswer(payload.Day, todayIndex) || ReadingPlan.ForDay(config.StartDay + payload.Day) is not { } plan)
                return Results.BadRequest(new { error = "الإصحاح ده مش متاح للإجابة دلوقتي" });
            var questions = (await ReadingQuiz.QuestionsAsync(connection, plan.Book.No, plan.Chapter, "approved")).Take(ReadingQuiz.MaxQuestionsServed).ToList();
            if (questions.Count == 0) return Results.BadRequest(new { error = "مفيش أسئلة للإصحاح ده" });
            await using var verseGate = new NpgsqlCommand("select passed from reading_verse_checks where person_id=$1 and book_no=$2 and chapter=$3", connection);
            verseGate.Parameters.AddWithValue(personId);
            verseGate.Parameters.AddWithValue(plan.Book.No);
            verseGate.Parameters.AddWithValue(plan.Chapter);
            if (await verseGate.ExecuteScalarAsync() is not true)
                return Results.Json(new { error = "اكتب عدد آيات الإصحاح صح الأول، وبعدين افتح الأسئلة" }, statusCode: 403);
            var answers = payload.Answers ?? [];
            var graded = ReadingQuiz.Grade(questions, answers);
            if (graded is null) return Results.Conflict(new { error = "الأسئلة اتغيرت أو فيه سؤال من غير إجابة. حدّث الصفحة وجرّب تاني." });
            var (correct, points, maxPoints) = graded.Value;
            // One scored attempt per child per chapter: the primary key makes a repeat submit a no-op.
            await using var insert = new NpgsqlCommand("insert into reading_quiz_attempts(person_id,book_no,chapter,correct_count,total_count,points,answers) values($1,$2,$3,$4,$5,$6,$7::jsonb) on conflict do nothing", connection);
            insert.Parameters.AddWithValue(personId);
            insert.Parameters.AddWithValue(plan.Book.No);
            insert.Parameters.AddWithValue(plan.Chapter);
            insert.Parameters.AddWithValue(correct);
            insert.Parameters.AddWithValue(questions.Count);
            insert.Parameters.AddWithValue(points);
            insert.Parameters.AddWithValue(JsonSerializer.Serialize(answers));
            if (await insert.ExecuteNonQueryAsync() == 0) return Results.Conflict(new { error = "جاوبت على أسئلة الإصحاح ده قبل كده" });
            var chosen = answers.ToDictionary(answer => answer.Id, answer => answer.Choice);
            return Results.Ok(new
            {
                correct,
                total = questions.Count,
                points,
                maxPoints,
                review = questions.Select(question => new { id = question.Id, correctIndex = question.CorrectIndex, chosen = chosen[question.Id], isCorrect = chosen[question.Id] == question.CorrectIndex, verseRef = question.VerseRef, points = question.Points })
            });
        });
    }

    public static void Map(IEndpointRouteBuilder api)
    {
        var quiz = api.MapGroup("/reading-quiz");

        quiz.MapGet("/overview", async (NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            var config = await ReadingQuiz.PlanAsync(connection);
            var first = config is not null ? ReadingPlan.ForDay(config.StartDay) : null;
            await using var command = new NpgsqlCommand("select book_no,chapter,count(*) filter(where status='draft'),count(*) filter(where status='approved'),count(*) filter(where status='rejected') from reading_quiz_questions group by book_no,chapter order by book_no,chapter", connection);
            await using var reader = await command.ExecuteReaderAsync();
            var counts = new List<object>();
            while (await reader.ReadAsync())
                counts.Add(new { book = reader.GetInt32(0), chapter = reader.GetInt32(1), draft = reader.GetInt64(2), approved = reader.GetInt64(3), rejected = reader.GetInt64(4) });
            await reader.DisposeAsync();
            long attempts = 0, attemptPoints = 0;
            await using (var attemptsCommand = new NpgsqlCommand("select count(*), coalesce(sum(points),0) from reading_quiz_attempts", connection))
            await using (var attemptsReader = await attemptsCommand.ExecuteReaderAsync())
            {
                await attemptsReader.ReadAsync();
                attempts = attemptsReader.GetInt64(0);
                attemptPoints = attemptsReader.GetInt64(1);
            }
            return Results.Ok(new
            {
                startDate = config?.Start.ToString("yyyy-MM-dd"),
                startBook = first?.Book.No,
                startChapter = first?.Chapter,
                paused = config?.PausedSince is not null,
                pausedSince = config?.PausedSince?.ToString("yyyy-MM-dd"),
                attempts,
                attemptPoints,
                today = CairoToday().ToString("yyyy-MM-dd"),
                totalChapters = ReadingPlan.TotalChapters,
                books = ReadingPlan.Books.Select(book => new { no = book.No, name = book.Name, chapters = book.Chapters }),
                counts
            });
        });

        quiz.MapPut("/plan", async (ReadingPlanSave payload, NpgsqlDataSource db) =>
        {
            if (!DateOnly.TryParseExact(payload.StartDate, "yyyy-MM-dd", out var date)) return Results.BadRequest(new { error = "اختار تاريخ بداية صحيح" });
            if (payload.Book is not { } bookNo || payload.Chapter is not { } chapter || !ReadingPlan.IsValid(bookNo, chapter))
                return Results.BadRequest(new { error = "اختار سفر وإصحاح البداية" });
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await SetSetting(connection, transaction, ReadingQuiz.PlanStartKey, date.ToString("yyyy-MM-dd"));
            await SetSetting(connection, transaction, ReadingQuiz.PlanStartDayKey, ReadingPlan.DayOf(bookNo, chapter).ToString());
            // Saving a fresh plan clears any pause: the new plan starts running immediately.
            await using (var clearPause = new NpgsqlCommand("delete from settings where key=$1", connection, transaction))
            {
                clearPause.Parameters.AddWithValue(ReadingQuiz.PlanPausedKey);
                await clearPause.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
            return Results.Ok(new { startDate = date.ToString("yyyy-MM-dd"), book = bookNo, chapter });
        });

        // Pause freezes the plan: no chapter is served and paused days never count. Resume shifts
        // the start date forward by the paused days, so the plan continues where it stopped.
        quiz.MapPost("/plan/pause", async (NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            var config = await ReadingQuiz.PlanAsync(connection);
            if (config is null) return Results.BadRequest(new { error = "حدّد بداية الخطة الأول" });
            if (config.PausedSince is { } already) return Results.Ok(new { paused = true, pausedSince = already.ToString("yyyy-MM-dd") });
            var since = CairoToday();
            await using var transaction = await connection.BeginTransactionAsync();
            await SetSetting(connection, transaction, ReadingQuiz.PlanPausedKey, since.ToString("yyyy-MM-dd"));
            await transaction.CommitAsync();
            return Results.Ok(new { paused = true, pausedSince = since.ToString("yyyy-MM-dd") });
        });

        quiz.MapPost("/plan/resume", async (NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            var config = await ReadingQuiz.PlanAsync(connection);
            if (config is null) return Results.BadRequest(new { error = "حدّد بداية الخطة الأول" });
            if (config.PausedSince is not { } since) return Results.Ok(new { paused = false, startDate = config.Start.ToString("yyyy-MM-dd") });
            var shifted = ReadingQuiz.ResumeStart(config.Start, since, CairoToday());
            await using var transaction = await connection.BeginTransactionAsync();
            await SetSetting(connection, transaction, ReadingQuiz.PlanStartKey, shifted.ToString("yyyy-MM-dd"));
            await using (var clear = new NpgsqlCommand("delete from settings where key=$1", connection, transaction))
            {
                clear.Parameters.AddWithValue(ReadingQuiz.PlanPausedKey);
                await clear.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
            return Results.Ok(new { paused = false, startDate = shifted.ToString("yyyy-MM-dd") });
        });

        // Cancels the competition: the plan, every attempt (and its league points) and every verse
        // check are removed so a brand new run starts clean. The question bank stays untouched.
        quiz.MapPost("/plan/cancel", async (NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            long attemptsRemoved, pointsRemoved, checksRemoved;
            await using (var count = new NpgsqlCommand("select count(*), coalesce(sum(points),0) from reading_quiz_attempts", connection, transaction))
            await using (var reader = await count.ExecuteReaderAsync())
            {
                await reader.ReadAsync();
                attemptsRemoved = reader.GetInt64(0);
                pointsRemoved = reader.GetInt64(1);
            }
            await using (var deleteAttempts = new NpgsqlCommand("delete from reading_quiz_attempts", connection, transaction))
                await deleteAttempts.ExecuteNonQueryAsync();
            await using (var deleteChecks = new NpgsqlCommand("delete from reading_verse_checks", connection, transaction))
                checksRemoved = await deleteChecks.ExecuteNonQueryAsync();
            await using (var deleteSettings = new NpgsqlCommand("delete from settings where key = any($1)", connection, transaction))
            {
                deleteSettings.Parameters.AddWithValue(new[] { ReadingQuiz.PlanStartKey, ReadingQuiz.PlanStartDayKey, ReadingQuiz.PlanPausedKey });
                await deleteSettings.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
            return Results.Ok(new { cancelled = true, attemptsRemoved, pointsRemoved, checksRemoved });
        });

        quiz.MapGet("/questions", async (int book, int chapter, NpgsqlDataSource db) =>
        {
            if (!ReadingPlan.IsValid(book, chapter)) return Results.BadRequest(new { error = "إصحاح غير صحيح" });
            await using var connection = await db.OpenConnectionAsync();
            return Results.Ok((await ReadingQuiz.QuestionsAsync(connection, book, chapter, null)).Select(AdminShape));
        });

        quiz.MapPost("/generate", async (ReadingChapterRef payload, NpgsqlDataSource db, IAiProvider ai, ILogger<ReadingQuizLog> logger, CancellationToken ct) =>
        {
            if (ReadingPlan.Find(payload.Book) is not { } book || !ReadingPlan.IsValid(payload.Book, payload.Chapter)) return Results.BadRequest(new { error = "إصحاح غير صحيح" });
            var count = payload.Count ?? ReadingQuiz.DefaultGeneratedCount;
            if (!ReadingQuiz.ValidGeneratedCount(count)) return Results.BadRequest(new { error = $"عدد الأسئلة من {ReadingQuiz.MinGeneratedCount} لـ {ReadingQuiz.MaxGeneratedCount}" });
            List<GeneratedQuestion> generated;
            try
            {
                var json = await ai.GenerateJsonAsync(ReadingQuiz.Instruction, ReadingQuiz.Payload(book, payload.Chapter, count), ct);
                if (!ReadingQuiz.TryParseGenerated(json, out generated)) return Results.Json(new { error = "الذكاء الاصطناعي رجّع أسئلة غير صالحة. جرّب تاني." }, statusCode: 502);
            }
            catch (AiProviderException exception)
            {
                logger.LogWarning("Quiz generation failed: {Code}", exception.Code);
                return Results.Json(new { error = "تعذر توليد الأسئلة دلوقتي (مزوّد الذكاء الاصطناعي غير متاح). جرّب بعد شوية." }, statusCode: 503);
            }
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync(ct);
            // Regenerating replaces unreviewed drafts only; approved and rejected questions stay.
            await using (var clear = new NpgsqlCommand("delete from reading_quiz_questions where book_no=$1 and chapter=$2 and status='draft'", connection, transaction))
            {
                clear.Parameters.AddWithValue(payload.Book);
                clear.Parameters.AddWithValue(payload.Chapter);
                await clear.ExecuteNonQueryAsync(ct);
            }
            foreach (var item in generated.Take(count))
            {
                await using var insert = new NpgsqlCommand("insert into reading_quiz_questions(book_no,chapter,question,options,correct_index,verse_ref) values($1,$2,$3,$4::jsonb,$5,$6)", connection, transaction);
                insert.Parameters.AddWithValue(payload.Book);
                insert.Parameters.AddWithValue(payload.Chapter);
                insert.Parameters.AddWithValue(item.Question);
                insert.Parameters.AddWithValue(JsonSerializer.Serialize(item.Options));
                insert.Parameters.AddWithValue(item.CorrectIndex);
                insert.Parameters.AddWithValue(item.VerseRef);
                await insert.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Results.Ok((await ReadingQuiz.QuestionsAsync(connection, payload.Book, payload.Chapter, null)).Select(AdminShape));
        });

        quiz.MapPost("/questions", async (ReadingQuestionSave payload, NpgsqlDataSource db) =>
        {
            if (!ReadingPlan.IsValid(payload.Book, payload.Chapter)) return Results.BadRequest(new { error = "إصحاح غير صحيح" });
            var points = payload.Points ?? 1;
            var error = ReadingQuiz.ValidateQuestion(payload.Question, payload.Options, payload.CorrectIndex, points);
            if (error is not null) return Results.BadRequest(new { error });
            await using var connection = await db.OpenConnectionAsync();
            await using var insert = new NpgsqlCommand("insert into reading_quiz_questions(book_no,chapter,question,options,correct_index,points,verse_ref) values($1,$2,$3,$4::jsonb,$5,$6,$7) returning id", connection);
            insert.Parameters.AddWithValue(payload.Book);
            insert.Parameters.AddWithValue(payload.Chapter);
            insert.Parameters.AddWithValue(payload.Question!.Trim());
            insert.Parameters.AddWithValue(JsonSerializer.Serialize(payload.Options!.Select(option => option.Trim())));
            insert.Parameters.AddWithValue(payload.CorrectIndex);
            insert.Parameters.AddWithValue(points);
            insert.Parameters.AddWithValue((payload.VerseRef ?? "").Trim());
            var id = (long)(await insert.ExecuteScalarAsync())!;
            return Results.Ok(new { id });
        });

        quiz.MapPut("/questions/{id:long}", async (long id, ReadingQuestionSave payload, NpgsqlDataSource db) =>
        {
            var points = payload.Points ?? 1;
            var error = ReadingQuiz.ValidateQuestion(payload.Question, payload.Options, payload.CorrectIndex, points);
            if (error is not null) return Results.BadRequest(new { error });
            await using var connection = await db.OpenConnectionAsync();
            // An edited question goes back to draft so a servant approves the new wording.
            await using var update = new NpgsqlCommand("update reading_quiz_questions set question=$2,options=$3::jsonb,correct_index=$4,points=$5,verse_ref=$6,status='draft',updated_at=now() where id=$1", connection);
            update.Parameters.AddWithValue(id);
            update.Parameters.AddWithValue(payload.Question!.Trim());
            update.Parameters.AddWithValue(JsonSerializer.Serialize(payload.Options!.Select(option => option.Trim())));
            update.Parameters.AddWithValue(payload.CorrectIndex);
            update.Parameters.AddWithValue(points);
            update.Parameters.AddWithValue((payload.VerseRef ?? "").Trim());
            return await update.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.Ok(new { id });
        });

        quiz.MapPost("/questions/{id:long}/status", async (long id, ReadingStatusSave payload, NpgsqlDataSource db) =>
        {
            if (payload.Status is not ("draft" or "approved" or "rejected")) return Results.BadRequest(new { error = "حالة غير صحيحة" });
            await using var connection = await db.OpenConnectionAsync();
            await using var update = new NpgsqlCommand("update reading_quiz_questions set status=$2,updated_at=now() where id=$1", connection);
            update.Parameters.AddWithValue(id);
            update.Parameters.AddWithValue(payload.Status);
            return await update.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.Ok(new { id, status = payload.Status });
        });

        quiz.MapPost("/approve-chapter", async (ReadingChapterRef payload, NpgsqlDataSource db) =>
        {
            if (!ReadingPlan.IsValid(payload.Book, payload.Chapter)) return Results.BadRequest(new { error = "إصحاح غير صحيح" });
            await using var connection = await db.OpenConnectionAsync();
            await using var update = new NpgsqlCommand("update reading_quiz_questions set status='approved',updated_at=now() where book_no=$1 and chapter=$2 and status='draft'", connection);
            update.Parameters.AddWithValue(payload.Book);
            update.Parameters.AddWithValue(payload.Chapter);
            return Results.Ok(new { approved = await update.ExecuteNonQueryAsync() });
        });

        quiz.MapDelete("/questions/{id:long}", async (long id, NpgsqlDataSource db) =>
        {
            await using var connection = await db.OpenConnectionAsync();
            await using var delete = new NpgsqlCommand("delete from reading_quiz_questions where id=$1", connection);
            delete.Parameters.AddWithValue(id);
            return await delete.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.NoContent();
        });
    }
}

internal sealed class ReadingQuizLog;
