using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO.Compression;
using Npgsql;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using System.Net;
using static ApiHelpers;

LoadEnvironmentFile(FindEnvironmentFile());
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://localhost:5080");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1 * 1024 * 1024);
var connectionString = ConnectionString(Environment.GetEnvironmentVariable("DATABASE_URL") ?? builder.Configuration.GetConnectionString("Database") ?? "");
var kidsConnectionString = ConnectionString(Environment.GetEnvironmentVariable("KIDS_DATABASE_URL") ?? "");
var appPassword = Environment.GetEnvironmentVariable("APP_PASSWORD") ?? "";
var appUsername = Environment.GetEnvironmentVariable("APP_USERNAME") ?? "admin";
var frontendOrigin = Environment.GetEnvironmentVariable("FRONTEND_ORIGIN") ?? "http://localhost:5173";
if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("Set DATABASE_URL before starting the API.");
if (string.IsNullOrWhiteSpace(appPassword)) throw new InvalidOperationException("Set APP_PASSWORD before starting the API.");
var expectedUsernameHash = SHA256.HashData(Encoding.UTF8.GetBytes(appUsername));
var expectedPasswordHash = SHA256.HashData(Encoding.UTF8.GetBytes(appPassword));
var failedAuthAttempts = new ConcurrentDictionary<string, (int Count, DateTimeOffset WindowStart, DateTimeOffset LockedUntil)>(StringComparer.Ordinal);
const int maxFailedAuthAttempts = 5;
var authWindow = TimeSpan.FromMinutes(15);
var authLockout = TimeSpan.FromMinutes(15);

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

// heavy = chat, knowledge sources, embeddings (DATABASE_URL). kids = everything else; the same database unless KIDS_DATABASE_URL is set.
var heavySource = NpgsqlDataSource.Create(connectionString);
var splitDatabases = !string.IsNullOrWhiteSpace(kidsConnectionString) && kidsConnectionString != connectionString;
var dataSource = splitDatabases ? NpgsqlDataSource.Create(kidsConnectionString) : heavySource;
builder.Services.AddSingleton(dataSource);
builder.Services.AddKeyedSingleton(ApiHelpers.HeavyDatabaseKey, heavySource);
builder.Services.AddHttpClient("knowledge-ai", client => client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient("qdrant", client => client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient("turnstile", client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<TurnstileVerifier>();
builder.Services.AddSingleton<GeminiAiProvider>();
builder.Services.AddSingleton<IAiProvider, AiProviderRouter>();
builder.Services.AddSingleton<KnowledgeStore>();
// Qdrant is opt-in: without QDRANT_URL and QDRANT_API_KEY the chat keeps using the Postgres retrieval path unchanged.
var qdrantOptions = QdrantOptions.FromEnvironment();
if (qdrantOptions is null)
    builder.Services.AddSingleton<IKnowledgeVectorStore>(services => services.GetRequiredService<KnowledgeStore>());
else
{
    builder.Services.AddSingleton(qdrantOptions);
    builder.Services.AddSingleton<QdrantVectorStore>();
    builder.Services.AddSingleton<IKnowledgeVectorStore>(services => new FallbackVectorStore(
        services.GetRequiredService<QdrantVectorStore>(),
        services.GetRequiredService<KnowledgeStore>(),
        services.GetService<ILogger<FallbackVectorStore>>()));
}
builder.Services.AddSingleton<ChatSecurity>();
builder.Services.AddSingleton<ChatStore>();
builder.Services.AddSingleton<RefusedQuestionStore>();
builder.Services.AddSingleton<ChatEngine>();
builder.Services.AddHostedService<KnowledgeIngestionWorker>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in (builder.Configuration["CHAT_TRUSTED_PROXIES"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        if (IPAddress.TryParse(proxy, out var parsedProxy)) options.KnownProxies.Add(parsedProxy);
});
var allowedOrigins = new HashSet<string>(
    frontendOrigin.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(o => o.TrimEnd('/')),
    StringComparer.OrdinalIgnoreCase);
allowedOrigins.Add("https://abanob-mngm.vercel.app");
allowedOrigins.Add("https://abanob-mngm.pages.dev");
var allowLocalhostCors = builder.Environment.IsDevelopment()
    || allowedOrigins.Any(o => Uri.TryCreate(o, UriKind.Absolute, out var u)
        && (u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || u.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)));
builder.Services.AddCors(options => options.AddPolicy("frontend", policy => policy
    .SetIsOriginAllowed(origin =>
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        var normalized = origin.TrimEnd('/');
        if (allowedOrigins.Contains(normalized)) return true;
        // Allow this project's own Vercel and Cloudflare Pages preview aliases
        if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            && ((uri.Host.StartsWith("abanob-mngm-", StringComparison.OrdinalIgnoreCase)
                    && uri.Host.EndsWith(".vercel.app", StringComparison.OrdinalIgnoreCase))
                || uri.Host.EndsWith(".abanob-mngm.pages.dev", StringComparison.OrdinalIgnoreCase)))
            return true;
        // Allow Capacitor Android WebView origins
        if ((uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("capacitor", StringComparison.OrdinalIgnoreCase))
            && uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && uri.IsDefaultPort) return true;
        if (allowLocalhostCors
            && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    })
    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
    .WithHeaders("Content-Type", "Accept", "X-App-Username", "X-App-Password", "X-Chat-Session")));

var app = builder.Build();
app.Logger.LogInformation(qdrantOptions is null
    ? "Vector retrieval: Postgres (QDRANT_URL and QDRANT_API_KEY are not both set)."
    : "Vector retrieval: Qdrant collection {Collection} with Postgres fallback.", qdrantOptions?.Collection);
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    context.Response.ContentType = "application/json; charset=utf-8";
    await context.Response.WriteAsJsonAsync(new { error = "حدث خطأ غير متوقع في الخادم" });
}));
app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        var path = context.Request.Path.Value ?? "";
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/public/", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("/api/health", StringComparison.OrdinalIgnoreCase))
        {
            headers["Cache-Control"] = "no-store";
        }
        return Task.CompletedTask;
    });
    await next();
});
app.UseResponseCompression();
app.UseCors("frontend");

await using (var connection = await dataSource.OpenConnectionAsync())
await using (var command = new NpgsqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "schema.sql")), connection))
    await command.ExecuteNonQueryAsync();

await using (var connection = await dataSource.OpenConnectionAsync())
await using (var transaction = await connection.BeginTransactionAsync())
{
    await using var marker = new NpgsqlCommand("select exists(select 1 from settings where key='servant-call-credit-kyrillos-samah-to-milad-adly-v1')", connection, transaction);
    var correctionApplied = (bool)(await marker.ExecuteScalarAsync() ?? false);
    if (!correctionApplied)
    {
        await using (var backfill = new NpgsqlCommand("update call_records c set servant=a.servant from people p,call_assignments a where p.id=c.person_id and p.group_number=a.group_number and c.week_start=a.week_start and p.role='boy' and nullif(btrim(c.servant),'') is null and nullif(btrim(a.servant),'') is not null", connection, transaction))
            await backfill.ExecuteNonQueryAsync();
        const string sourceMatch = "regexp_replace(translate(servant,'إأآ','ااا'),'\\s+','','g')=regexp_replace(translate($1,'إأآ','ااا'),'\\s+','','g')";
        await using var countSource = new NpgsqlCommand($"select count(*) from call_records where {sourceMatch}", connection, transaction);
        countSource.Parameters.AddWithValue("كيرلس سامح");
        var sourceCount = Convert.ToInt64(await countSource.ExecuteScalarAsync());
        if (sourceCount == 11)
        {
            await using var transfer = new NpgsqlCommand($"update call_records set servant=$2 where {sourceMatch}", connection, transaction);
            transfer.Parameters.AddWithValue("كيرلس سامح");
            transfer.Parameters.AddWithValue("ميلاد عدلي");
            var transferred = await transfer.ExecuteNonQueryAsync();
            if (transferred == 11)
            {
                await using var saveMarker = new NpgsqlCommand("insert into settings(key,value) values('servant-call-credit-kyrillos-samah-to-milad-adly-v1','true'::jsonb) on conflict(key) do nothing", connection, transaction);
                await saveMarker.ExecuteNonQueryAsync();
            }
        }
    }
    await transaction.CommitAsync();
}

// The heavy database can be unreachable (for example its transfer quota is used up). That must not take the children,
// attendance and quiz parts of the app down, so a failure here is logged and the chat simply stays unavailable.
try
{
    await KnowledgeEndpoints.InitializeAsync(heavySource);
    await ChatSecurity.InitializeAsync(heavySource);
    await ChatStore.InitializeAsync(heavySource);
    await RefusedQuestionStore.InitializeAsync(heavySource);
    _ = app.Services.GetRequiredService<KnowledgeStore>().EnsureVectorIndexAsync(CancellationToken.None);
}
catch (Exception error) when (splitDatabases && error is NpgsqlException or TimeoutException or InvalidOperationException)
{
    app.Logger.LogError("Chat database unavailable at startup ({Type}); chat is disabled until the next restart.", error.GetType().Name);
}
ChatEndpoints.Map(app);
ReadingQuizEndpoints.MapPublic(app);
// Cheap liveness probe for an external uptime monitor: it answers from memory with
// no database work, and it is never cached, so a ten-minute ping always reaches the
// process and keeps the instance awake. Use /api/health for the database check.
app.MapGet("/health", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(new { ok = true });
});
app.MapGet("/", () => Results.Ok(new { service = "Abanob Choir Follow-up API", status = "ok" }));
app.MapGet("/api/health", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select 1", connection);
    await command.ExecuteScalarAsync();
    return Results.Ok(new { ok = true });
});

app.MapGet("/api/public/qr/{token}", async (string token, NpgsqlDataSource db) =>
{
    var attendanceStart = new DateOnly(2026, 10, 2);
    var attendanceThrough = CairoToday();
    await using var connection = await db.OpenConnectionAsync();
    await using var personCommand = new NpgsqlCommand("select id,record_key,name,group_number,photo_url,coalesce(birth_date::text,'') from people where qr_token=$1 and is_active=true and role='boy'", connection);
    personCommand.Parameters.AddWithValue(token);
    await using var personReader = await personCommand.ExecuteReaderAsync();
    if (!await personReader.ReadAsync()) return Results.NotFound(new { error = "QR code غير صالح أو الاسم غير متاح" });
    var personId = personReader.GetInt64(0);
    var person = new { recordKey = personReader.GetInt32(1), name = personReader.GetString(2), group = personReader.IsDBNull(3) ? "" : personReader.GetString(3), photoUrl = personReader.IsDBNull(4) ? "" : personReader.GetString(4), birthDate = personReader.GetString(5) };
    await personReader.CloseAsync();

    var attendance = new List<PublicAttendanceItem>();
    await using (var attendanceCommand = new NpgsqlCommand("select a.attendance_type,a.attendance_date::text,to_char(a.recorded_at at time zone 'Africa/Cairo','YYYY-MM-DD\"T\"HH24:MI:SS'),coalesce(c.comment,''),a.status from attendance_records a left join attendance_comments c on c.person_id=a.person_id and c.attendance_type=a.attendance_type and c.attendance_date=a.attendance_date where a.person_id=$1 and a.attendance_date >= $2 and a.attendance_date <= $3 order by a.attendance_date desc,a.recorded_at desc", connection))
    {
        attendanceCommand.Parameters.AddWithValue(personId);
        attendanceCommand.Parameters.AddWithValue(attendanceStart);
        attendanceCommand.Parameters.AddWithValue(attendanceThrough);
        await using var attendanceReader = await attendanceCommand.ExecuteReaderAsync();
        while (await attendanceReader.ReadAsync()) attendance.Add(new PublicAttendanceItem(attendanceReader.GetString(0), attendanceReader.GetString(1), $"{attendanceReader.GetString(2)}|{attendanceReader.GetString(3)}", attendanceReader.GetString(3), attendanceReader.IsDBNull(4) ? null : attendanceReader.GetString(4)));
    }
    var sessionTotals = new Dictionary<string, int>();
    for (var session = attendanceStart; session <= attendanceThrough; session = session.AddDays(7))
        sessionTotals[session.ToString("yyyy-MM")] = sessionTotals.GetValueOrDefault(session.ToString("yyyy-MM")) + 1;
    var fridaySessions = sessionTotals.Values.Sum();
    var choirCount = attendance.Count(item => item.Type == "choir");
    var massCount = attendance.Count(item => item.Type == "mass");
    var choirAbsent = Math.Max(0, fridaySessions - choirCount);
    var massAbsent = Math.Max(0, fridaySessions - massCount);
    var ratedPerson = new { person.recordKey, person.name, person.group, birthDate = person.birthDate, attendanceStart = attendanceStart.ToString("yyyy-MM-dd"), fridaySessions, choirCount, choirAbsent, choirRate = fridaySessions == 0 ? 0 : (int)Math.Round(choirCount * 100d / fridaySessions), massCount, massAbsent, massRate = fridaySessions == 0 ? 0 : (int)Math.Round(massCount * 100d / fridaySessions) };
    var monthlyAttendance = attendance.GroupBy(item => item.Date![..7]).ToDictionary(group => group.Key, group => new { choir = group.Count(item => item.Type == "choir"), mass = group.Count(item => item.Type == "mass") });
    var monthly = sessionTotals.OrderByDescending(item => item.Key).Select(item =>
    {
        var counts = monthlyAttendance.GetValueOrDefault(item.Key, new { choir = 0, mass = 0 });
        return new { month = item.Key, choir = counts.choir, choirAbsent = Math.Max(0, item.Value - counts.choir), mass = counts.mass, massAbsent = Math.Max(0, item.Value - counts.mass), choirRate = item.Value == 0 ? 0 : (int)Math.Round(counts.choir * 100d / item.Value), massRate = item.Value == 0 ? 0 : (int)Math.Round(counts.mass * 100d / item.Value) };
    }).ToArray();
    var requests = new List<object>();
    await using (var requestCommand = new NpgsqlCommand("select id,request_type,status,created_at::text,message from followup_requests where person_id=$1 order by created_at desc limit 10", connection))
    {
        requestCommand.Parameters.AddWithValue(personId);
        await using var requestReader = await requestCommand.ExecuteReaderAsync();
        while (await requestReader.ReadAsync()) requests.Add(new { id = requestReader.GetInt64(0), type = requestReader.GetString(1), status = requestReader.GetString(2), createdAt = requestReader.GetString(3), message = requestReader.GetString(4) });
    }
    var servants = new List<object>();
    await using (var servantCommand = new NpgsqlCommand(@"
        select p.id, p.name, coalesce(p.phone1, ''), coalesce(p.phone2, ''),
               case when extract(dow from (now() at time zone 'Africa/Cairo'))=5
                         and extract(hour from (now() at time zone 'Africa/Cairo')) >= 12
                         and extract(hour from (now() at time zone 'Africa/Cairo')) < 15 then
                   case when exists (select 1 from attendance_records a where a.person_id=p.id and a.attendance_type='choir' and a.attendance_date=(now() at time zone 'Africa/Cairo')::date) then 'present' else 'absent' end
               else 'available' end
        from people p
        where p.is_active=true and p.role='servant'
        order by p.name", connection))
    await using (var servantReader = await servantCommand.ExecuteReaderAsync())
    {
        while (await servantReader.ReadAsync())
        {
            var phone1 = servantReader.GetString(2);
            var phone2 = servantReader.GetString(3);
            servants.Add(new { id = servantReader.GetInt64(0), name = servantReader.GetString(1), phone1, phone2, choirStatus = servantReader.GetString(4) });
        }
    }
    return Results.Ok(new { person = ratedPerson, attendance, monthly, followUpRequests = requests, servants });
});

app.MapPost("/api/public/qr/{token}/followup-request", async (string token, FollowUpRequestSave payload, NpgsqlDataSource db) =>
{
    if (payload.Type is not ("call" or "visit")) return Results.BadRequest(new { error = "اختر نوع المتابعة" });
    var message = payload.Message?.Trim() ?? "";
    if (message.Length > 1000) return Results.BadRequest(new { error = "الرسالة طويلة جدًا (الحد الأقصى 1000 حرف)" });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("insert into followup_requests(person_id,request_type,message) select id,$1,$2 from people where qr_token=$3 and is_active=true and role='boy' and not exists (select 1 from followup_requests r where r.person_id=people.id and r.status in ('new','in_progress') and r.created_at > now() - interval '7 days') returning id", connection);
    command.Parameters.AddWithValue(payload.Type); command.Parameters.AddWithValue(message); command.Parameters.AddWithValue(token);
    var id = await command.ExecuteScalarAsync();
    return id is null ? Results.Conflict(new { error = "يوجد طلب متابعة قائم بالفعل خلال هذا الأسبوع" }) : Results.Ok(new { id });
});

app.MapGet("/api/public/people", async (string? query, bool? servants, NpgsqlDataSource db) =>
{
    var search = NormalizeSearchText(query);
    if (search.Length < 2) return Results.Ok(Array.Empty<object>());
    var withServants = servants == true;
    await using var connection = await db.OpenConnectionAsync();
    // The reading page also lets a servant find their own name; every other caller gets children only.
    await using var command = new NpgsqlCommand(withServants
        ? "select name,qr_token,role from people where is_active=true and role in ('boy','servant') order by name"
        : "select name,qr_token,role from people where is_active=true and role='boy' order by name", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var candidates = new List<(string Name, string Token, string Role, int Score)>();
    while (await reader.ReadAsync())
    {
        var name = reader.GetString(0);
        var score = ScoreNameSearchMatch(name, search);
        if (score > 0)
            candidates.Add((name, reader.GetString(1), reader.GetString(2), score));
    }
    var people = candidates
        .OrderByDescending(item => item.Score)
        .ThenBy(item => item.Name, StringComparer.Create(new System.Globalization.CultureInfo("ar"), ignoreCase: true))
        .Take(20)
        .Select(item => withServants
            ? (object)new { name = item.Name, token = item.Token, role = item.Role }
            : new { name = item.Name, token = item.Token })
        .ToList();
    return Results.Ok(people);
});

app.MapGet("/api/public/learning-items", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,lesson_date::text,category,title,resource_url,description,background_url,links::text from learning_items order by lesson_date desc,category,title,id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var items = new List<object>();
    while (await reader.ReadAsync()) items.Add(new { id = reader.GetInt64(0), date = reader.GetString(1), category = reader.GetString(2), title = reader.GetString(3), url = reader.GetString(4), description = reader.GetString(5), backgroundUrl = reader.GetString(6), links = LearningLinks(reader.GetString(7), reader.GetString(4)) });
    return Results.Ok(items);
});

app.MapGet("/api/public/books", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,title,resource_url,cover_url,description from library_books order by created_at desc,id desc", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var books = new List<object>();
    while (await reader.ReadAsync()) books.Add(new { id = reader.GetInt64(0), title = reader.GetString(1), url = reader.GetString(2), coverUrl = reader.GetString(3), description = reader.GetString(4) });
    return Results.Ok(books);
});

app.MapGet("/api/public/bible-videos", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,category,title,video_url,description,thumbnail_url from bible_videos order by category,sort_order,id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var videos = new List<object>();
    while (await reader.ReadAsync()) videos.Add(new { id = reader.GetInt64(0), category = reader.GetString(1), title = reader.GetString(2), url = reader.GetString(3), description = reader.GetString(4), thumbnailUrl = reader.GetString(5) });
    return Results.Ok(videos);
});

app.MapGet("/api/public/mass-schedules", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,service_date::text,to_char(service_time,'HH24:MI'),location from mass_schedules order by service_date desc,service_time,id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var schedules = new List<object>();
    while (await reader.ReadAsync()) schedules.Add(new { id = reader.GetInt64(0), date = reader.GetString(1), time = reader.GetString(2), location = reader.GetString(3) });
    return Results.Ok(schedules);
});

app.MapGet("/api/public/notifications", async (string? token, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand(@"
        select n.id,n.title,n.body,n.target_url,
               to_char(n.created_at at time zone 'Africa/Cairo','YYYY-MM-DD'),
               to_char(n.created_at at time zone 'Africa/Cairo','YYYY-MM-DD""T""HH24:MI:SS'),
               n.person_id is not null
        from parent_notifications n
        where n.servant_only=false and n.deleted_at is null and (n.person_id is null or n.person_id=(select id from people where qr_token=$1 and is_active=true and role='boy'))
        order by n.created_at desc,n.id desc limit 50", connection);
    command.Parameters.AddWithValue(token ?? "");
    await using var reader = await command.ExecuteReaderAsync();
    var notifications = new List<object>();
    while (await reader.ReadAsync()) notifications.Add(new { id = reader.GetInt64(0), title = reader.GetString(1), body = reader.GetString(2), targetUrl = reader.GetString(3), date = reader.GetString(4), createdAt = reader.GetString(5), isPersonal = reader.GetBoolean(6) });
    return Results.Ok(notifications);
});

app.MapGet("/api/public/league", async (string? month, NpgsqlDataSource db) =>
{
    var selectedMonth = DateOnly.TryParseExact($"{month}-01", "yyyy-MM-dd", out var parsedMonth)
        ? new DateOnly(parsedMonth.Year, parsedMonth.Month, 1)
        : new DateOnly(CairoToday().Year, CairoToday().Month, 1);
    var monthEnd = selectedMonth.AddMonths(1);
    var lastFriday = LastFridayOfMonth(selectedMonth);
    var rows = new List<(int RecordKey, string Name, string PhotoUrl, long Points, long Attendance, long Evaluations, long MonthPoints, long MonthAttendance, long MonthEvaluations)>();
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand(@"
        with attendance as (
            select person_id,
                   count(*) filter(where attendance_type='choir') as choir_count,
                   count(*) filter(where attendance_type='mass') as mass_count,
                   count(*) filter(where attendance_type='choir' and attendance_date >= $1 and attendance_date < $2) as month_choir,
                   count(*) filter(where attendance_type='mass' and attendance_date >= $1 and attendance_date < $2) as month_mass
            from attendance_records group by person_id
        ), quiz as (
            select person_id, sum(points) as points,
                   sum(points) filter(where (completed_at at time zone 'Africa/Cairo')::date >= $1 and (completed_at at time zone 'Africa/Cairo')::date < $2) as month_points
            from reading_quiz_attempts group by person_id
        ), evaluations as (
            select e.person_id, sum(e.points) as points,
                   sum(e.points) filter(where e.attendance_date >= $1 and e.attendance_date < $2) as month_points
            from choir_evaluations e
            join attendance_records a on a.person_id=e.person_id and a.attendance_type='choir' and a.attendance_date=e.attendance_date
            group by e.person_id
        )
        select p.record_key,p.name,p.photo_url,
               coalesce(a.choir_count,0)+coalesce(a.mass_count,0)+coalesce(e.points,0)+coalesce(q.points,0) as points,
               coalesce(a.choir_count,0)+coalesce(a.mass_count,0) as attendance,
               coalesce(e.points,0) as evaluations,
               coalesce(a.month_choir,0)+coalesce(a.month_mass,0)+coalesce(e.month_points,0)+coalesce(q.month_points,0) as month_points,
               coalesce(a.month_choir,0)+coalesce(a.month_mass,0) as month_attendance,
               coalesce(e.month_points,0) as month_evaluations
        from people p left join attendance a on a.person_id=p.id left join evaluations e on e.person_id=p.id left join quiz q on q.person_id=p.id
        where p.is_active=true and p.role='boy'", connection);
    command.Parameters.AddWithValue(selectedMonth);
    command.Parameters.AddWithValue(monthEnd);
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) rows.Add((reader.GetInt32(0), reader.GetString(1), reader.IsDBNull(2) ? "" : reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8)));
    var rankedRows = rows
        .OrderByDescending(row => row.MonthPoints)
        .ThenByDescending(row => row.MonthAttendance)
        .ThenByDescending(row => row.MonthEvaluations)
        .ThenBy(row => row.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("ar"), false))
        .ToArray();
    var monthlyLeader = rankedRows.FirstOrDefault(row => row.MonthPoints > 0);
    return Results.Ok(new
    {
        month = selectedMonth.ToString("yyyy-MM"),
        lastFriday = lastFriday.ToString("yyyy-MM-dd"),
        isFinalized = lastFriday <= CairoToday(),
        monthlyLeader = monthlyLeader.Name is null ? null : new { name = monthlyLeader.Name, points = monthlyLeader.MonthPoints },
        rows = rankedRows.Select((row, index) => new { rank = index + 1, recordKey = row.RecordKey, name = row.Name, photoUrl = row.PhotoUrl, points = row.MonthPoints })
    });
});

var api = app.MapGroup("/api");
api.AddEndpointFilter(async (context, next) =>
{
    var clientIp = context.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    var now = DateTimeOffset.UtcNow;
    if (failedAuthAttempts.TryGetValue(clientIp, out var state) && state.LockedUntil > now)
    {
        var retryAfter = Math.Max(1, (int)Math.Ceiling((state.LockedUntil - now).TotalSeconds));
        context.HttpContext.Response.Headers.RetryAfter = retryAfter.ToString();
        return Results.Json(new { error = "تم تجاوز عدد محاولات الدخول المسموح بها. حاول مرة أخرى بعد قليل." }, statusCode: StatusCodes.Status429TooManyRequests);
    }

    var suppliedUsername = context.HttpContext.Request.Headers["X-App-Username"].ToString();
    var supplied = context.HttpContext.Request.Headers["X-App-Password"].ToString();
    var suppliedUsernameHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedUsername));
    var suppliedPasswordHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
    var usernameOk = CryptographicOperations.FixedTimeEquals(suppliedUsernameHash, expectedUsernameHash);
    var passwordOk = CryptographicOperations.FixedTimeEquals(suppliedPasswordHash, expectedPasswordHash);
    if (!(usernameOk & passwordOk))
    {
        if (failedAuthAttempts.Count > 4096)
        {
            foreach (var kvp in failedAuthAttempts)
                if (kvp.Value.LockedUntil <= now && now - kvp.Value.WindowStart > authWindow)
                    failedAuthAttempts.TryRemove(kvp.Key, out _);
            if (failedAuthAttempts.Count > 4096)
            {
                foreach (var kvp in failedAuthAttempts.OrderBy(x => x.Value.WindowStart).Take(failedAuthAttempts.Count - 2048))
                    failedAuthAttempts.TryRemove(kvp.Key, out _);
            }
        }
        failedAuthAttempts.AddOrUpdate(
            clientIp,
            _ => (1, now, DateTimeOffset.MinValue),
            (_, prev) =>
            {
                if (now - prev.WindowStart > authWindow && prev.LockedUntil <= now)
                    return (1, now, DateTimeOffset.MinValue);
                var count = prev.Count + 1;
                var lockedUntil = count >= maxFailedAuthAttempts ? now.Add(authLockout) : DateTimeOffset.MinValue;
                return (count, prev.WindowStart, lockedUntil);
            });
        await Task.Delay(RandomNumberGenerator.GetInt32(250, 500));
        return Results.Unauthorized();
    }

    failedAuthAttempts.TryRemove(clientIp, out _);
    context.HttpContext.Items["role"] = "user";
    return await next(context);
});

api.MapGet("/session", () => Results.Ok(new { role = "user" }));
var servantReportsPassword = Environment.GetEnvironmentVariable("SERVANT_REPORTS_PASSWORD");
var expectedServantReportsHash = SHA256.HashData(Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(servantReportsPassword) ? "2004" : servantReportsPassword));
api.MapPost("/servant-reports/unlock", (ServantUnlockRequest payload) =>
{
    var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload.Password ?? ""));
    return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedServantReportsHash)
        ? Results.Ok(new { unlocked = true })
        : Results.Json(new { error = "كلمة المرور غير صحيحة" }, statusCode: StatusCodes.Status403Forbidden);
});
KnowledgeEndpoints.Map(api);
ChatInsightsEndpoints.Map(api);
ReadingQuizEndpoints.Map(api);
api.MapGet("/notifications", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand(@"
        select min(n.id) as first_id,
               coalesce(n.batch_key, 'single-' || n.id::text) as batch,
               n.title, n.body, n.target_url, n.target_mode,
               to_char(max(n.created_at) at time zone 'Africa/Cairo','YYYY-MM-DD""T""HH24:MI:SS'),
               count(*)::int
        from parent_notifications n
        where n.deleted_at is null and (n.servant_only = true or n.target_mode = 'manual')
        group by coalesce(n.batch_key, 'single-' || n.id::text), n.title, n.body, n.target_url, n.target_mode
        order by max(n.created_at) desc, min(n.id) desc
        limit 100", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var notifications = new List<object>();
    while (await reader.ReadAsync())
    {
        var targetMode = reader.GetString(5);
        var batch = reader.GetString(1);
        var isManual = targetMode == "manual";
        notifications.Add(new
        {
            id = isManual ? $"broadcast-{batch}" : $"servant-notice-{reader.GetInt64(0)}",
            batchKey = isManual ? batch : (string?)null,
            title = reader.GetString(2),
            body = reader.GetString(3),
            targetUrl = reader.GetString(4),
            targetMode,
            createdAt = reader.GetString(6),
            recipientCount = isManual ? reader.GetInt32(7) : 0,
            sourceLabel = targetMode == "notes" ? "ملاحظات الافتقاد" : isManual ? "تنبيه للأولاد" : "تنبيهات الخدام"
        });
    }
    return Results.Ok(notifications);
});
api.MapPost("/notifications/broadcast", async (NotificationBroadcast payload, NpgsqlDataSource db) =>
{
    var title = (payload.Title ?? "").Trim();
    var body = (payload.Body ?? "").Trim();
    if (title.Length is 0 or > 120) return Results.BadRequest(new { error = "اكتب عنوان للتنبيه من 1 إلى 120 حرف" });
    if (body.Length is 0 or > 1000) return Results.BadRequest(new { error = "اكتب نص التنبيه من 1 إلى 1000 حرف" });
    var audience = payload.Audience is "group" or "people" ? payload.Audience : "all";
    var group = (payload.Group ?? "").Trim();
    var personIds = (payload.PersonIds ?? Array.Empty<long>()).Distinct().ToArray();
    if (audience == "group" && group.Length == 0) return Results.BadRequest(new { error = "اختار الجروب" });
    if (audience == "people" && personIds.Length == 0) return Results.BadRequest(new { error = "اختار اسم واحد على الأقل" });
    await using var connection = await db.OpenConnectionAsync();
    var batchKey = Guid.NewGuid().ToString("N");
    long sent;
    if (audience == "all")
    {
        await using (var insertAll = new NpgsqlCommand("insert into parent_notifications(person_id,title,body,target_url,target_mode,servant_only,batch_key) values (null,$1,$2,'','manual',false,$3)", connection))
        {
            insertAll.Parameters.AddWithValue(title);
            insertAll.Parameters.AddWithValue(body);
            insertAll.Parameters.AddWithValue(batchKey);
            await insertAll.ExecuteNonQueryAsync();
        }
        await using var countAll = new NpgsqlCommand("select count(*) from people where is_active=true and role='boy'", connection);
        sent = (long)(await countAll.ExecuteScalarAsync() ?? 0L);
    }
    else
    {
        await using var insertSome = new NpgsqlCommand(@"
            with target as (
                select id from people where is_active=true and role='boy'
                  and (($3='group' and group_number=$4) or ($3='people' and id = any($5::bigint[])))
            ), added as (
                insert into parent_notifications(person_id,title,body,target_url,target_mode,servant_only,batch_key)
                select id,$1,$2,'','manual',false,$6 from target
                returning id
            )
            select count(*) from added", connection);
        insertSome.Parameters.AddWithValue(title);
        insertSome.Parameters.AddWithValue(body);
        insertSome.Parameters.AddWithValue(audience);
        insertSome.Parameters.AddWithValue(group);
        insertSome.Parameters.AddWithValue(personIds);
        insertSome.Parameters.AddWithValue(batchKey);
        sent = (long)(await insertSome.ExecuteScalarAsync() ?? 0L);
    }
    return Results.Ok(new { sent, audience, batchKey });
});
api.MapDelete("/notifications/{batchKey}", async (string batchKey, NpgsqlDataSource db) =>
{
    if (string.IsNullOrWhiteSpace(batchKey)) return Results.BadRequest(new { error = "مفيش تنبيه محدد" });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("update parent_notifications set deleted_at = now() where batch_key = $1 and target_mode = 'manual' and deleted_at is null", connection);
    command.Parameters.AddWithValue(batchKey);
    var deleted = await command.ExecuteNonQueryAsync();
    return deleted == 0
        ? Results.NotFound(new { error = "التنبيه مش موجود أو اتحذف قبل كده" })
        : Results.Ok(new { deleted });
});
api.MapGet("/whatsapp-template", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    var message = await GetSetting<string?>(connection, "strayWhatsAppTemplate") ?? "أهلاً {{name}}، بنطمن عليك. يا رب تكون بخير.";
    return Results.Ok(new { message });
});
api.MapPut("/whatsapp-template", async (WhatsAppTemplateSave payload, NpgsqlDataSource db) =>
{
    var message = payload.Message?.Trim();
    if (string.IsNullOrWhiteSpace(message) || message.Length > 2000) return Results.BadRequest(new { error = "اكتب رسالة من 1 إلى 2000 حرف" });
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await SetSetting(connection, transaction, "strayWhatsAppTemplate", message);
    await transaction.CommitAsync();
    return Results.Ok(new { message });
});
api.MapGet("/learning-items", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,lesson_date::text,category,title,resource_url,description,background_url,links::text from learning_items order by lesson_date desc,category,title,id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var items = new List<object>();
    while (await reader.ReadAsync()) items.Add(new { id = reader.GetInt64(0), date = reader.GetString(1), category = reader.GetString(2), title = reader.GetString(3), url = reader.GetString(4), description = reader.GetString(5), backgroundUrl = reader.GetString(6), links = LearningLinks(reader.GetString(7), reader.GetString(4)) });
    return Results.Ok(items);
});
api.MapPost("/learning-items", async (LearningItemSave payload, NpgsqlDataSource db) =>
{
    if (!ValidLearningItem(payload, out var lessonDate, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    var links = NormalizeLearningLinks(payload.Links, payload.Url);
    await using var command = new NpgsqlCommand("insert into learning_items(lesson_date,category,title,resource_url,description,background_url,links) values($1,$2,$3,$4,$5,$6,$7::jsonb) returning id", connection, transaction);
    command.Parameters.AddWithValue(lessonDate); command.Parameters.AddWithValue(payload.Category.Trim()); command.Parameters.AddWithValue(payload.Title.Trim()); command.Parameters.AddWithValue(links[0].Url); command.Parameters.AddWithValue(payload.Description?.Trim() ?? ""); command.Parameters.AddWithValue(payload.BackgroundUrl?.Trim() ?? ""); command.Parameters.AddWithValue(JsonSerializer.Serialize(links));
    var id = (long)(await command.ExecuteScalarAsync())!;
    await using (var notice = new NpgsqlCommand("insert into parent_notifications(title,body,target_url) values($1,$2,$3)", connection, transaction))
    {
        notice.Parameters.AddWithValue("مادة جديدة في المناهج");
        notice.Parameters.AddWithValue($"أُضيفت مادة {payload.Title.Trim()} ضمن {payload.Category.Trim()} للقاء يوم {lessonDate:yyyy-MM-dd}.");
        notice.Parameters.AddWithValue($"/learning?date={lessonDate:yyyy-MM-dd}");
        await notice.ExecuteNonQueryAsync();
    }
    await transaction.CommitAsync();
    return Results.Created($"/api/learning-items/{id}", new { id });
});
api.MapPut("/learning-items/{id:long}", async (long id, LearningItemSave payload, NpgsqlDataSource db) =>
{
    if (!ValidLearningItem(payload, out var lessonDate, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    var links = NormalizeLearningLinks(payload.Links, payload.Url);
    await using var command = new NpgsqlCommand("update learning_items set lesson_date=$1,category=$2,title=$3,resource_url=$4,description=$5,background_url=$6,links=$7::jsonb,updated_at=now() where id=$8", connection);
    command.Parameters.AddWithValue(lessonDate); command.Parameters.AddWithValue(payload.Category.Trim()); command.Parameters.AddWithValue(payload.Title.Trim()); command.Parameters.AddWithValue(links[0].Url); command.Parameters.AddWithValue(payload.Description?.Trim() ?? ""); command.Parameters.AddWithValue(payload.BackgroundUrl?.Trim() ?? ""); command.Parameters.AddWithValue(JsonSerializer.Serialize(links)); command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.Ok(new { id });
});
api.MapDelete("/learning-items/{id:long}", async (long id, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("delete from learning_items where id=$1", connection);
    command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.NoContent();
});
api.MapGet("/books", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,title,resource_url,cover_url,description from library_books order by created_at desc,id desc", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var books = new List<object>();
    while (await reader.ReadAsync()) books.Add(new { id = reader.GetInt64(0), title = reader.GetString(1), url = reader.GetString(2), coverUrl = reader.GetString(3), description = reader.GetString(4) });
    return Results.Ok(books);
});
api.MapPost("/books", async (BookSave payload, NpgsqlDataSource db) =>
{
    if (!ValidBook(payload, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("insert into library_books(title,resource_url,cover_url,description) values($1,$2,$3,$4) returning id", connection);
    command.Parameters.AddWithValue(payload.Title.Trim()); command.Parameters.AddWithValue(payload.Url.Trim()); command.Parameters.AddWithValue(payload.CoverUrl?.Trim() ?? ""); command.Parameters.AddWithValue(payload.Description?.Trim() ?? "");
    var id = (long)(await command.ExecuteScalarAsync())!;
    await using (var notice = new NpgsqlCommand("insert into parent_notifications(title,body,target_url) values($1,$2,$3)", connection))
    {
        notice.Parameters.AddWithValue("كتاب جديد"); notice.Parameters.AddWithValue($"تمت إضافة كتاب جديد: {payload.Title.Trim()}."); notice.Parameters.AddWithValue("/books"); await notice.ExecuteNonQueryAsync();
    }
    return Results.Created($"/api/books/{id}", new { id });
});
api.MapPut("/books/{id:long}", async (long id, BookSave payload, NpgsqlDataSource db) =>
{
    if (!ValidBook(payload, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("update library_books set title=$1,resource_url=$2,cover_url=$3,description=$4,updated_at=now() where id=$5", connection);
    command.Parameters.AddWithValue(payload.Title.Trim()); command.Parameters.AddWithValue(payload.Url.Trim()); command.Parameters.AddWithValue(payload.CoverUrl?.Trim() ?? ""); command.Parameters.AddWithValue(payload.Description?.Trim() ?? ""); command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.Ok(new { id });
});
api.MapDelete("/books/{id:long}", async (long id, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("delete from library_books where id=$1", connection);
    command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.NoContent();
});
api.MapGet("/bible-videos", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,category,title,video_url,description,thumbnail_url from bible_videos order by category,sort_order,id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var videos = new List<object>();
    while (await reader.ReadAsync()) videos.Add(new { id = reader.GetInt64(0), category = reader.GetString(1), title = reader.GetString(2), url = reader.GetString(3), description = reader.GetString(4), thumbnailUrl = reader.GetString(5) });
    return Results.Ok(videos);
});
api.MapPost("/bible-videos", async (BibleVideoSave payload, NpgsqlDataSource db) =>
{
    if (!ValidBibleVideo(payload, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("insert into bible_videos(category,title,video_url,description,thumbnail_url,sort_order) values($1,$2,$3,$4,$5,(select coalesce(max(sort_order),-1)+1 from bible_videos where category=$1)) returning id", connection);
    command.Parameters.AddWithValue(payload.Category.Trim()); command.Parameters.AddWithValue(payload.Title.Trim()); command.Parameters.AddWithValue(payload.Url.Trim()); command.Parameters.AddWithValue(payload.Description?.Trim() ?? ""); command.Parameters.AddWithValue(payload.ThumbnailUrl?.Trim() ?? "");
    var id = (long)(await command.ExecuteScalarAsync())!;
    await using (var notice = new NpgsqlCommand("insert into parent_notifications(title,body,target_url) values($1,$2,$3)", connection))
    {
        notice.Parameters.AddWithValue("فيديو جديد في الكتاب المقدس"); notice.Parameters.AddWithValue($"تمت إضافة فيديو جديد: {payload.Title.Trim()} ضمن {payload.Category.Trim()}."); notice.Parameters.AddWithValue("/bible"); await notice.ExecuteNonQueryAsync();
    }
    return Results.Created($"/api/bible-videos/{id}", new { id });
});
api.MapPut("/bible-videos/{id:long}", async (long id, BibleVideoSave payload, NpgsqlDataSource db) =>
{
    if (!ValidBibleVideo(payload, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("update bible_videos set category=$1,title=$2,video_url=$3,description=$4,thumbnail_url=$5,updated_at=now() where id=$6", connection);
    command.Parameters.AddWithValue(payload.Category.Trim()); command.Parameters.AddWithValue(payload.Title.Trim()); command.Parameters.AddWithValue(payload.Url.Trim()); command.Parameters.AddWithValue(payload.Description?.Trim() ?? ""); command.Parameters.AddWithValue(payload.ThumbnailUrl?.Trim() ?? ""); command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.Ok(new { id });
});
api.MapDelete("/bible-videos/{id:long}", async (long id, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("delete from bible_videos where id=$1", connection);
    command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.NoContent();
});
api.MapPost("/bible-videos/{id:long}/move", async (long id, MoveContentRequest payload, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using var command = new NpgsqlCommand(@"with current_item as (select category,sort_order from bible_videos where id=$1), neighbor as (select id,sort_order from bible_videos where category=(select category from current_item) and sort_order=(select sort_order from current_item)+$2 limit 1) update bible_videos set sort_order=case when id=$1 then (select sort_order from neighbor) when id=(select id from neighbor) then (select sort_order from current_item) else sort_order end,updated_at=now() where id=$1 or id=(select id from neighbor)", connection, transaction);
    command.Parameters.AddWithValue(id); command.Parameters.AddWithValue(payload.Direction == "up" ? -1 : 1);
    await command.ExecuteNonQueryAsync(); await transaction.CommitAsync(); return Results.Ok();
});
api.MapGet("/mass-schedules", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,service_date::text,to_char(service_time,'HH24:MI'),location from mass_schedules order by service_date desc,service_time,id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var schedules = new List<object>();
    while (await reader.ReadAsync()) schedules.Add(new { id = reader.GetInt64(0), date = reader.GetString(1), time = reader.GetString(2), location = reader.GetString(3) });
    return Results.Ok(schedules);
});
api.MapPost("/mass-schedules", async (MassScheduleSave payload, NpgsqlDataSource db) =>
{
    if (!ValidMassSchedule(payload, out var serviceDate, out var serviceTime, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using var command = new NpgsqlCommand("insert into mass_schedules(service_date,service_time,location) values($1,$2,$3) returning id", connection, transaction);
    command.Parameters.AddWithValue(serviceDate); command.Parameters.AddWithValue(serviceTime); command.Parameters.AddWithValue(payload.Location.Trim());
    var id = (long)(await command.ExecuteScalarAsync())!;
    await using (var notice = new NpgsqlCommand("insert into parent_notifications(title,body,target_url) values($1,$2,$3)", connection, transaction))
    {
        notice.Parameters.AddWithValue("موعد قداس جديد");
        notice.Parameters.AddWithValue($"أُضيف قداس يوم {serviceDate:yyyy-MM-dd} الساعة {serviceTime:HH\\:mm} في {payload.Location.Trim()}.");
        notice.Parameters.AddWithValue($"/mass-schedule?month={serviceDate:yyyy-MM}");
        await notice.ExecuteNonQueryAsync();
    }
    await transaction.CommitAsync();
    return Results.Created($"/api/mass-schedules/{id}", new { id });
});
api.MapPut("/mass-schedules/{id:long}", async (long id, MassScheduleSave payload, NpgsqlDataSource db) =>
{
    if (!ValidMassSchedule(payload, out var serviceDate, out var serviceTime, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("update mass_schedules set service_date=$1,service_time=$2,location=$3,updated_at=now() where id=$4", connection);
    command.Parameters.AddWithValue(serviceDate); command.Parameters.AddWithValue(serviceTime); command.Parameters.AddWithValue(payload.Location.Trim()); command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.Ok(new { id });
});
api.MapDelete("/mass-schedules/{id:long}", async (long id, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("delete from mass_schedules where id=$1", connection);
    command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.NoContent();
});
api.MapGet("/qr/{token}", async (string token, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select id,record_key,name,phone1,role from people where qr_token=$1 and is_active=true", connection);
    command.Parameters.AddWithValue(token);
    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync()) return Results.NotFound(new { error = "QR code غير صالح" });
    return Results.Ok(new { id = reader.GetInt64(0), recordKey = reader.GetInt32(1), name = reader.GetString(2), phone1 = reader.GetString(3), role = reader.GetString(4) });
});
api.MapGet("/export/members.xlsx", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select name,phone1,phone2,birth_date::text,address from people where is_active=true and role='boy' order by record_key", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var rows = new List<string[]>();
    while (await reader.ReadAsync())
        rows.Add(Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? "" : reader.GetString(index)).ToArray());
    return Results.File(MembersWorkbook(rows), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"choir-members-{CairoToday():yyyy-MM-dd}.xlsx");
});

api.MapGet("/export/visits", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select v.visit_date::text,p.record_key,p.name,p.phone1,p.address from visit_records v join people p on p.id=v.person_id order by v.visit_date desc,p.record_key", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var csv = new StringBuilder("التاريخ,رقم السجل,الاسم,الهاتف,العنوان\n");
    while (await reader.ReadAsync()) csv.Append(string.Join(',', CsvCell(reader.GetString(0)), reader.GetInt32(1), CsvCell(reader.GetString(2)), CsvCell(reader.GetString(3)), CsvCell(reader.GetString(4)))).Append('\n');
    return Results.Text(csv.ToString(), "text/csv; charset=utf-8");
});

api.MapGet("/export/full-reports", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
    {
        async Task AddCsv(string fileName, string header, string sql)
        {
            var entry = archive.CreateEntry(fileName, CompressionLevel.Fastest);
            await using var stream = entry.Open();
            await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            await writer.WriteLineAsync(header);
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var values = Enumerable.Range(0, reader.FieldCount)
                    .Select(index => CsvCell(reader.IsDBNull(index) ? "" : reader.GetValue(index).ToString() ?? ""));
                await writer.WriteLineAsync(string.Join(',', values));
            }
        }

        await AddCsv("01-ملخص-الخدمة.csv", "البند,القيمة", @"
            select 'الأولاد النشطون',count(*)::text from people where is_active=true and role='boy'
            union all select 'الخدام النشطون',count(*)::text from people where is_active=true and role='servant'
            union all select 'حضور الخورس',count(*)::text from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' and a.attendance_type='choir'
            union all select 'حضور القداس',count(*)::text from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' and a.attendance_type='mass'
            union all select 'الزيارات',count(*)::text from visit_records v join people p on p.id=v.person_id where p.is_active=true and p.role='boy'
            union all select 'الاتصالات',count(*)::text from call_records c join people p on p.id=c.person_id where p.is_active=true and p.role='boy'");
        await AddCsv("02-الأولاد.csv", "رقم السجل,الاسم,المجموعة,الهاتف 1,الهاتف 2,العنوان,حضور الخورس,حضور القداس,الزيارات,الاتصالات", @"
            with att as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
                 vis as (select person_id,count(distinct visit_date) n from visit_records group by person_id),
                 cl as (select person_id,count(*) n from call_records group by person_id)
            select p.record_key,p.name,coalesce(p.group_number,''),p.phone1,p.phone2,p.address,
                   coalesce(att.choir,0),coalesce(att.mass,0),coalesce(vis.n,0),coalesce(cl.n,0)
            from people p left join att on att.person_id=p.id left join vis on vis.person_id=p.id left join cl on cl.person_id=p.id
            where p.is_active=true and p.role='boy' order by p.record_key");
        await AddCsv("03-الخدام.csv", "الاسم,الهاتف 1,الهاتف 2,حضور الخورس,حضور القداس,الأولاد الذين تم الاتصال بهم", @"
            with att as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
                 sc as (select regexp_replace(translate(servant,'إأآ','ااا'),'\s+','','g') k,count(distinct person_id) boys from call_records group by 1)
            select p.name,p.phone1,p.phone2,coalesce(att.choir,0),coalesce(att.mass,0),coalesce(sc.boys,0)
            from people p left join att on att.person_id=p.id left join sc on sc.k=regexp_replace(translate(p.name,'إأآ','ااا'),'\s+','','g')
            where p.is_active=true and p.role='servant' order by p.name");
        await AddCsv("04-الحضور.csv", "التاريخ,النوع,رقم السجل,الاسم,المجموعة", @"
            select a.attendance_date::text,case when a.attendance_type='choir' then 'خورس' else 'قداس' end,p.record_key,p.name,coalesce(p.group_number,'')
            from attendance_records a join people p on p.id=a.person_id where p.is_active=true order by a.attendance_date desc,p.record_key");
        await AddCsv("05-الزيارات.csv", "تاريخ الزيارة,رقم السجل,الاسم,المجموعة,الهاتف,العنوان", @"
            select v.visit_date::text,p.record_key,p.name,coalesce(p.group_number,''),p.phone1,p.address
            from visit_records v join people p on p.id=v.person_id where p.is_active=true order by v.visit_date desc,p.record_key");
        await AddCsv("06-الاتصالات.csv", "أسبوع الاتصال,تاريخ التسجيل,رقم السجل,الاسم,المجموعة,الخادم", @"
            select c.week_start::text,(c.recorded_at at time zone 'Africa/Cairo')::date::text,p.record_key,p.name,coalesce(p.group_number,''),c.servant
            from call_records c join people p on p.id=c.person_id where p.is_active=true order by c.week_start desc,p.record_key");
        await AddCsv("07-التقييمات.csv", "تاريخ التقييم,رقم السجل,الاسم,المجموعة,الدرجات", @"
            select e.attendance_date::text,p.record_key,p.name,coalesce(p.group_number,''),e.points
            from choir_evaluations e join people p on p.id=e.person_id where p.is_active=true order by e.attendance_date desc,p.record_key");
    }
    return Results.File(memory.ToArray(), "application/zip", $"choir-full-reports-{CairoToday():yyyy-MM-dd}.zip");
});

api.MapGet("/export/full-reports.xlsx", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    var rows = new List<(string[] Values, int Style)>();
    async Task AddSection(string title, string[] headers, string sql, Func<string[], int>? rowStyle = null)
    {
        rows.Add((new[] { title }, 2));
        rows.Add((headers, 1));
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var values = Enumerable.Range(0, reader.FieldCount)
                .Select(index => reader.IsDBNull(index) ? "" : reader.GetValue(index).ToString() ?? "")
                .ToArray();
            rows.Add((values, rowStyle?.Invoke(values) ?? 0));
        }
        rows.Add((Array.Empty<string>(), 0));
    }

    await AddSection("ملخص الخدمة", new[] { "البند", "القيمة" }, @"
        select 'الأولاد النشطون',count(*)::text from people where is_active=true and role='boy'
        union all select 'الخدام النشطون',count(*)::text from people where is_active=true and role='servant'
        union all select 'حضور الخورس',count(*)::text from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' and a.attendance_type='choir'
        union all select 'حضور القداس',count(*)::text from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' and a.attendance_type='mass'
        union all select 'الزيارات',count(*)::text from visit_records v join people p on p.id=v.person_id where p.is_active=true and p.role='boy'
        union all select 'الاتصالات',count(*)::text from call_records c join people p on p.id=c.person_id where p.is_active=true and p.role='boy'");
    await AddSection("الأولاد", new[] { "رقم السجل", "الاسم", "الهاتف 1", "الهاتف 2", "العنوان", "حضور الخورس", "حضور القداس", "الزيارات", "الاتصالات" }, @"
        with att as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
        vis as (select person_id,count(distinct visit_date) n from visit_records group by person_id),
        cl as (select person_id,count(*) n from call_records group by person_id)
        select p.record_key,p.name,p.phone1,p.phone2,p.address,
               coalesce(att.choir,0),coalesce(att.mass,0),coalesce(vis.n,0),coalesce(cl.n,0)
        from people p left join att on att.person_id=p.id left join vis on vis.person_id=p.id left join cl on cl.person_id=p.id
        where p.is_active=true and p.role='boy' order by p.record_key");
    await AddSection("تحليلات الخدام", new[] { "اسم الخادم", "الهاتف الأول", "الهاتف الثاني", "حضور الخورس", "حضور القداس", "عدد الاتصالات", "الأولاد الذين تم الاتصال بهم" }, @"
        with att as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
             sc as (select regexp_replace(translate(servant,'إأآ','ااا'),'\s+','','g') k,count(*) calls,count(distinct person_id) boys from call_records group by 1)
        select p.name,p.phone1,p.phone2,coalesce(att.choir,0),coalesce(att.mass,0),coalesce(sc.calls,0),coalesce(sc.boys,0)
        from people p left join att on att.person_id=p.id left join sc on sc.k=regexp_replace(translate(p.name,'إأآ','ااا'),'\s+','','g')
        where p.is_active=true and p.role='servant' order by p.name");
    await AddSection("الحضور", new[] { "التاريخ", "النوع", "رقم السجل", "الاسم" }, @"
        select a.attendance_date::text,case when a.attendance_type='choir' then 'خورس' else 'قداس' end,p.record_key,p.name
        from attendance_records a join people p on p.id=a.person_id where p.is_active=true order by a.attendance_date desc,p.record_key");
    await AddSection("الزيارات", new[] { "تاريخ الزيارة", "رقم السجل", "الاسم", "الهاتف", "العنوان" }, @"
        select v.visit_date::text,p.record_key,p.name,p.phone1,p.address
        from visit_records v join people p on p.id=v.person_id where p.is_active=true order by v.visit_date desc,p.record_key");
    await AddSection("الاتصالات", new[] { "أسبوع الاتصال", "تاريخ التسجيل", "رقم السجل", "الاسم", "الخادم" }, @"
        select c.week_start::text,(c.recorded_at at time zone 'Africa/Cairo')::date::text,p.record_key,p.name,c.servant
        from call_records c join people p on p.id=c.person_id where p.is_active=true order by c.week_start desc,p.record_key");
    await AddSection("التقييمات", new[] { "تاريخ التقييم", "رقم السجل", "الاسم", "الدرجات" }, @"
        select e.attendance_date::text,p.record_key,p.name,e.points
        from choir_evaluations e join people p on p.id=e.person_id where p.is_active=true order by e.attendance_date desc,p.record_key");
    await AddSection("الاتجاه الشهري", new[] { "الشهر", "حضور الخورس", "حضور القداس", "الزيارات", "الاتصالات" }, @"
        select to_char(month_start,'YYYY-MM'),sum(choir),sum(mass),sum(visits),sum(calls) from (
          select date_trunc('month',a.attendance_date)::date month_start,count(*) filter(where a.attendance_type='choir') choir,count(*) filter(where a.attendance_type='mass') mass,0 visits,0 calls
          from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' group by 1
          union all select date_trunc('month',v.visit_date)::date,0,0,count(*),0 from visit_records v join people p on p.id=v.person_id where p.is_active=true and p.role='boy' group by 1
          union all select date_trunc('month',c.week_start)::date,0,0,0,count(*) from call_records c group by 1
        ) activity group by month_start order by month_start");
    await AddSection("لوحة النشاط اليومي", new[] { "التاريخ", "حضور الخورس", "حضور القداس", "الزيارات", "الاتصالات", "إجمالي النشاط" }, @"
        select event_date::text,
          count(*) filter(where kind='choir'),count(*) filter(where kind='mass'),count(*) filter(where kind='visit'),count(*) filter(where kind='call'),count(*)
        from (
          select attendance_date event_date,attendance_type kind from attendance_records
          union all select visit_date,'visit' from visit_records
          union all select (recorded_at at time zone 'Africa/Cairo')::date,'call' from call_records
        ) events group by event_date order by event_date desc", values =>
            values.Length > 0 && DateOnly.TryParse(values[0], out var date) ? (date.DayOfYear % 2 == 0 ? 3 : 4) : 0);

    static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? "";
    static string Cell(string value, int style)
    {
        if (double.TryParse(value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var number))
            return $"<c s=\"{style}\"><v>{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}</v></c>";
        return $"<c s=\"{style}\" t=\"inlineStr\"><is><t>{Xml(value)}</t></is></c>";
    }
    var sheetRows = rows.Select((row, rowIndex) =>
        $"<row r=\"{rowIndex + 1}\">{string.Concat(row.Values.Select(value => Cell(value, row.Style)))}</row>");
    var sheet = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\" rightToLeft=\"1\" showGridLines=\"0\"/></sheetViews><sheetFormatPr defaultRowHeight=\"22\"/><cols><col min=\"1\" max=\"12\" width=\"24\" customWidth=\"1\"/></cols><sheetData>{string.Concat(sheetRows)}</sheetData></worksheet>";
    var styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"3\"><font><sz val=\"11\"/><color rgb=\"FF102B4A\"/><name val=\"Arial\"/></font><font><b/><color rgb=\"FF102B4A\"/><sz val=\"11\"/><name val=\"Arial\"/></font><font><b/><color rgb=\"FFFFFFFF\"/><sz val=\"14\"/><name val=\"Arial\"/></font></fonts><fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEFE5C8\"/><bgColor indexed=\"64\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF123B68\"/><bgColor indexed=\"64\"/></patternFill></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"1\" borderId=\"0\" applyFont=\"1\" applyFill=\"1\"/><xf numFmtId=\"0\" fontId=\"2\" fillId=\"2\" borderId=\"0\" applyFont=\"1\" applyFill=\"1\"/></cellXfs></styleSheet>";
    styles = styles.Replace("<fills count=\"3\">", "<fills count=\"5\">")
        .Replace("</fills>", "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFF5F9FF\"/><bgColor indexed=\"64\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFFFBF0\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>")
        .Replace("<cellXfs count=\"3\">", "<cellXfs count=\"5\">")
        .Replace("</cellXfs>", "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"3\" borderId=\"0\" applyFill=\"1\"/><xf numFmtId=\"0\" fontId=\"0\" fillId=\"4\" borderId=\"0\" applyFill=\"1\"/></cellXfs>");
    var files = new Dictionary<string, string>
    {
        ["[Content_Types].xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>",
        ["_rels/.rels"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>",
        ["xl/workbook.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"تقارير الخورس\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
        ["xl/_rels/workbook.xml.rels"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>",
        ["xl/worksheets/sheet1.xml"] = sheet,
        ["xl/styles.xml"] = styles,
    };
    await using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        foreach (var file in files)
        {
            var entry = archive.CreateEntry(file.Key, CompressionLevel.Fastest);
            await using var stream = entry.Open();
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(file.Value);
        }
    return Results.File(memory.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"choir-reports-{CairoToday():yyyy-MM-dd}.xlsx");
});

api.MapGet("/analytics", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    async Task<long> Scalar(string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
    string startedAt;
    await using (var startCommand = new NpgsqlCommand("select coalesce(min(event_date),current_date)::text from (select min(attendance_date) event_date from attendance_records union all select min(visit_date) from visit_records union all select min(week_start) from call_records) dates", connection))
        startedAt = (string)(await startCommand.ExecuteScalarAsync())!;
    var boys = await Scalar("select count(*) from people where is_active=true and role='boy'");
    var servants = await Scalar("select count(*) from people where is_active=true and role='servant'");
    var choirAttendance = await Scalar("select count(*) from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' and a.attendance_type='choir'");
    var massAttendance = await Scalar("select count(*) from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' and a.attendance_type='mass'");
    var visits = await Scalar("select count(*) from visit_records v join people p on p.id=v.person_id where p.is_active=true and p.role='boy'");
    var calls = await Scalar("select count(*) from call_records");
    var sessionCount = await Scalar("select count(distinct attendance_date) from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy'");
    var expectedAttendance = Math.Max(1, boys * sessionCount);

    var monthly = new List<object>();
    await using (var command = new NpgsqlCommand(@"
        select month_start,to_char(month_start,'YYYY-MM'),sum(choir),sum(mass),sum(visits),sum(calls) from (
          select date_trunc('month',a.attendance_date)::date month_start,count(*) filter(where a.attendance_type='choir') choir,count(*) filter(where a.attendance_type='mass') mass,0 visits,0 calls from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy' group by 1
          union all select date_trunc('month',v.visit_date)::date,0,0,count(*),0 from visit_records v join people p on p.id=v.person_id where p.is_active=true and p.role='boy' group by 1
          union all select date_trunc('month',c.week_start)::date,0,0,0,count(*) from call_records c group by 1
        ) activity group by month_start order by month_start", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) monthly.Add(new { month = reader.GetString(1), choir = reader.GetInt64(2), mass = reader.GetInt64(3), visits = reader.GetInt64(4), calls = reader.GetInt64(5) });

    var groups = new List<object>();
    await using (var command = new NpgsqlCommand(@"
        with sessions as (select greatest(1,count(distinct attendance_date)) value from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy'),
        attendance as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
        visits as (select person_id,count(*) followup from visit_records group by person_id),
        calls as (select person_id,count(*) followup from call_records group by person_id),
        rows as (select coalesce(p.group_number,'غير محدد') group_name,count(*) boys,coalesce(sum(a.choir),0) choir,coalesce(sum(a.mass),0) mass,coalesce(sum(v.followup),0)+coalesce(sum(c.followup),0) followup
          from people p left join attendance a on a.person_id=p.id left join visits v on v.person_id=p.id left join calls c on c.person_id=p.id
          where p.is_active=true and p.role='boy' group by 1)
        select group_name,boys,round(choir*100.0/nullif(boys*(select value from sessions),0)),round(mass*100.0/nullif(boys*(select value from sessions),0)),round(followup*100.0/nullif(boys*2,0)) from rows order by group_name", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) groups.Add(new { group = reader.GetString(0), boys = reader.GetInt64(1), choirRate = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2), massRate = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3), followUpRate = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4) });

    var servantRows = new List<object>();
    await using (var command = new NpgsqlCommand(@"
        with attendance as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
        calls as (select regexp_replace(translate(servant,'إأآ','ااا'),'\\s+','','g') servant_key,count(*) total from call_records where nullif(btrim(servant),'') is not null group by 1)
        select p.name,coalesce(c.total,0),coalesce(a.choir,0),coalesce(a.mass,0)
        from people p left join attendance a on a.person_id=p.id left join calls c on c.servant_key=regexp_replace(translate(p.name,'إأآ','ااا'),'\\s+','','g')
        where p.is_active=true and p.role='servant' order by coalesce(c.total,0) desc,p.name", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) servantRows.Add(new { name = reader.GetString(0), calls = reader.GetInt64(1), choir = reader.GetInt64(2), mass = reader.GetInt64(3) });

    var needsAttention = new List<object>();
    await using (var command = new NpgsqlCommand(@"
        with sessions as (select greatest(1,count(distinct attendance_date)) value from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='boy'),
        attendance as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
        visits as (select person_id,count(*) visits from visit_records group by person_id),
        calls as (select person_id,count(*) calls from call_records group by person_id)
        select p.record_key,p.name,coalesce(p.group_number,''),p.photo_url,round(coalesce(a.choir,0)*100.0/(select value from sessions)),round(coalesce(a.mass,0)*100.0/(select value from sessions)),round((case when coalesce(v.visits,0)>0 then 1 else 0 end + case when coalesce(c.calls,0)>0 then 1 else 0 end)*50.0)
        from people p left join attendance a on a.person_id=p.id left join visits v on v.person_id=p.id left join calls c on c.person_id=p.id
        where p.is_active=true and p.role='boy' order by (coalesce(a.choir,0)+coalesce(a.mass,0)+coalesce(v.visits,0)+coalesce(c.calls,0)),p.name limit 12", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) needsAttention.Add(new { recordKey = reader.GetInt32(0), name = reader.GetString(1), group = reader.GetString(2), photoUrl = reader.IsDBNull(3) ? "" : reader.GetString(3), choirRate = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4), massRate = reader.IsDBNull(5) ? 0 : reader.GetDecimal(5), followUpRate = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6) });

    var weekly = new List<WeeklyActivity>();
    await using (var command = new NpgsqlCommand(@"
        with events as (
          select date_trunc('week',a.attendance_date)::date week_start,
                 count(distinct a.person_id) filter(where a.attendance_type='choir') choir,
                 count(distinct a.person_id) filter(where a.attendance_type='mass') mass,
                 0::bigint visits, 0::bigint calls
          from attendance_records a join people p on p.id=a.person_id
          where p.is_active=true and p.role='boy' group by 1
          union all
          select date_trunc('week',v.visit_date)::date,0,0,count(distinct v.person_id),0
          from visit_records v join people p on p.id=v.person_id
          where p.is_active=true and p.role='boy' group by 1
          union all
          select date_trunc('week',c.week_start)::date,0,0,0,count(distinct c.person_id)
          from call_records c join people p on p.id=c.person_id
          where p.is_active=true and p.role='boy' group by 1
        )
        select week_start,sum(choir)::bigint,sum(mass)::bigint,sum(visits)::bigint,sum(calls)::bigint
        from events group by 1 order by 1", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync())
            weekly.Add(new WeeklyActivity(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));

    return Results.Ok(new { summary = new { startedAt, boys, servants, choirAttendance, massAttendance, visits, calls, choirRate = Math.Round(choirAttendance * 100d / expectedAttendance), massRate = Math.Round(massAttendance * 100d / expectedAttendance) }, monthly, groups, servants = servantRows, needsAttention, estimate = AnalyticsEstimate.Build(weekly) });
});

api.MapGet("/state", async (string? mode, string? date, string? week, NpgsqlDataSource db, HttpContext context) =>
{
    var requestedWeek = context.Request.Query.ContainsKey("week") ? week : null;
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(await BuildState(db, mode == "visit" ? "visit" : "call", date, requestedWeek));
});

api.MapGet("/dashboard", async (string? date, string? month, NpgsqlDataSource db) =>
{
    var dashboardDate = ParseDate(date, CairoToday());
    var trendMonth = DateOnly.TryParse($"{month}-01", out var parsedMonth) ? parsedMonth : new DateOnly(dashboardDate.Year, dashboardDate.Month, 1);
    await using var connection = await db.OpenConnectionAsync();
    await using var statsCommand = new NpgsqlCommand("select count(*) filter(where is_active), count(*) filter(where is_active and role='servant'), (select count(*) from visit_records v join people p on p.id=v.person_id where p.is_active), (select count(*) from call_records c join people p on p.id=c.person_id where p.is_active), (select count(*) from attendance_records a join people p on p.id=a.person_id where p.is_active and a.attendance_type='choir'), (select count(*) from attendance_records a join people p on p.id=a.person_id where p.is_active and a.attendance_type='mass') from people", connection);
    await using var stats = await statsCommand.ExecuteReaderAsync();
    await stats.ReadAsync();
    var summary = new { people = stats.GetInt64(0), servants = stats.GetInt64(1), visits = stats.GetInt64(2), calls = stats.GetInt64(3), choirAttendance = stats.GetInt64(4), massAttendance = stats.GetInt64(5) };
    await stats.CloseAsync();
    await using var dailyCommand = new NpgsqlCommand("select count(distinct p.id) filter(where p.is_active and p.role='boy'), count(distinct p.id) filter(where p.is_active and p.role='boy' and a.attendance_type='choir'), count(distinct p.id) filter(where p.is_active and p.role='boy' and a.attendance_type='mass') from people p left join attendance_records a on a.person_id=p.id and a.attendance_date=$1", connection);
    dailyCommand.Parameters.AddWithValue(dashboardDate);
    await using var dailyReader = await dailyCommand.ExecuteReaderAsync();
    await dailyReader.ReadAsync();
    var dailySummary = new { total = dailyReader.GetInt64(0), choirPresent = dailyReader.GetInt64(1), massPresent = dailyReader.GetInt64(2) };
    await dailyReader.CloseAsync();
    await using var peopleCommand = new NpgsqlCommand(@"
        with att as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass,max(attendance_date) filter(where attendance_type='choir') last_choir,max(attendance_date) filter(where attendance_type='mass') last_mass from attendance_records group by person_id),
        vis as (select person_id,count(distinct visit_date) n,max(visit_date) last_visit from visit_records group by person_id),
        cp as (select person_id,count(*) n from call_records group by person_id),
        cs as (select regexp_replace(translate(servant,'إأآ','ااا'),'\s+','','g') k,count(*) n from call_records group by 1),
        att4 as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records where attendance_date>=$1 group by person_id),
        vis4 as (select person_id,count(distinct visit_date) n from visit_records where visit_date>=$1 group by person_id),
        cp4 as (select person_id,count(*) n from call_records where week_start>=$1 group by person_id),
        cs4 as (select regexp_replace(translate(servant,'إأآ','ااا'),'\s+','','g') k,count(*) n from call_records where week_start>=$1 group by 1)
        select p.id,p.record_key,p.name,p.group_number,p.role,p.phone1,p.phone2,p.photo_url,coalesce(att.choir,0),coalesce(att.mass,0),case when p.role<>'servant' then coalesce(vis.n,0) else 0 end,case when p.role='servant' then coalesce(cs.n,0) else coalesce(cp.n,0) end,vis.last_visit::text,att.last_choir::text,att.last_mass::text,coalesce(att4.choir,0),coalesce(att4.mass,0),case when p.role<>'servant' then coalesce(vis4.n,0) else 0 end,case when p.role='servant' then coalesce(cs4.n,0) else coalesce(cp4.n,0) end,p.birth_date::text,p.out_of_area
        from people p left join att on att.person_id=p.id left join vis on vis.person_id=p.id left join cp on p.role<>'servant' and cp.person_id=p.id left join cs on p.role='servant' and cs.k=regexp_replace(translate(p.name,'إأآ','ااا'),'\s+','','g')
          left join att4 on att4.person_id=p.id left join vis4 on vis4.person_id=p.id left join cp4 on p.role<>'servant' and cp4.person_id=p.id left join cs4 on p.role='servant' and cs4.k=regexp_replace(translate(p.name,'إأآ','ااا'),'\s+','','g')
        where p.is_active=true order by coalesce(att.choir,0)+coalesce(att.mass,0),case when p.role='servant' then coalesce(cs.n,0) else coalesce(cp.n,0) end,p.name", connection);
    peopleCommand.Parameters.AddWithValue(ApiHelpers.FollowUpWindowStart());
    await using var peopleReader = await peopleCommand.ExecuteReaderAsync();
    var people = new List<object>();
    while (await peopleReader.ReadAsync()) people.Add(new { id = peopleReader.GetInt64(0), recordKey = peopleReader.GetInt32(1), name = peopleReader.GetString(2), group = peopleReader.IsDBNull(3) ? "" : peopleReader.GetString(3), role = peopleReader.GetString(4), phone1 = peopleReader.GetString(5), phone2 = peopleReader.GetString(6), photoUrl = peopleReader.IsDBNull(7) ? "" : peopleReader.GetString(7), choirCount = peopleReader.GetInt64(8), massCount = peopleReader.GetInt64(9), visitCount = peopleReader.GetInt64(10), callCount = peopleReader.GetInt64(11), lastVisit = peopleReader.IsDBNull(12) ? "" : peopleReader.GetString(12), lastChoir = peopleReader.IsDBNull(13) ? "" : peopleReader.GetString(13), lastMass = peopleReader.IsDBNull(14) ? "" : peopleReader.GetString(14), choirCount4w = peopleReader.GetInt64(15), massCount4w = peopleReader.GetInt64(16), visitCount4w = peopleReader.GetInt64(17), callCount4w = peopleReader.GetInt64(18), birthDate = peopleReader.IsDBNull(19) ? "" : peopleReader.GetString(19), outOfArea = peopleReader.GetBoolean(20) });
    await peopleReader.CloseAsync();
    await using var calendarCommand = new NpgsqlCommand("select event_date::text, count(*) filter(where kind='choir'), count(*) filter(where kind='mass'), count(*) filter(where kind='visit'), count(*) filter(where kind='call') from (select attendance_date event_date, attendance_type kind from attendance_records union all select visit_date, 'visit' from visit_records union all select (recorded_at at time zone 'Africa/Cairo')::date, 'call' from call_records) events group by event_date order by event_date desc", connection);
    await using var calendarReader = await calendarCommand.ExecuteReaderAsync();
    var calendar = new List<object>();
    while (await calendarReader.ReadAsync()) calendar.Add(new { date = calendarReader.GetString(0), choir = calendarReader.GetInt64(1), mass = calendarReader.GetInt64(2), visits = calendarReader.GetInt64(3), calls = calendarReader.GetInt64(4) });
    await calendarReader.CloseAsync();
    await using var dailyPeopleCommand = new NpgsqlCommand("select p.id,p.name,p.group_number,p.role,coalesce(bool_or(a.attendance_type='choir'),false),coalesce(bool_or(a.attendance_type='mass'),false),p.out_of_area from people p left join attendance_records a on a.person_id=p.id and a.attendance_date=$1 where p.is_active=true group by p.id order by p.name", connection);
    dailyPeopleCommand.Parameters.AddWithValue(dashboardDate);
    await using var dailyPeopleReader = await dailyPeopleCommand.ExecuteReaderAsync();
    var dailyPeople = new List<object>();
    while (await dailyPeopleReader.ReadAsync()) dailyPeople.Add(new { id = dailyPeopleReader.GetInt64(0), name = dailyPeopleReader.GetString(1), group = dailyPeopleReader.IsDBNull(2) ? "" : dailyPeopleReader.GetString(2), role = dailyPeopleReader.GetString(3), choirPresent = dailyPeopleReader.GetBoolean(4), massPresent = dailyPeopleReader.GetBoolean(5), outOfArea = dailyPeopleReader.GetBoolean(6) });
    await dailyPeopleReader.CloseAsync();
    await using var trendCommand = new NpgsqlCommand("select d::date::text, count(distinct a.person_id) filter(where p.id is not null and a.attendance_type='choir'), count(distinct a.person_id) filter(where p.id is not null and a.attendance_type='mass') from generate_series(date_trunc('month',$1::date)::date, (date_trunc('month',$1::date) + interval '1 month - 1 day')::date, interval '1 day') d left join attendance_records a on a.attendance_date=d::date left join people p on p.id=a.person_id and p.is_active=true and p.role='boy' where extract(dow from d)=5 group by d order by d", connection);
    trendCommand.Parameters.AddWithValue(trendMonth);
    await using var trendReader = await trendCommand.ExecuteReaderAsync();
    var weeklyTrend = new List<object>();
    while (await trendReader.ReadAsync()) weeklyTrend.Add(new { date = trendReader.GetString(0), choir = trendReader.GetInt64(1), mass = trendReader.GetInt64(2) });
    return Results.Ok(new { selectedDate = dashboardDate.ToString("yyyy-MM-dd"), trendMonth = trendMonth.ToString("yyyy-MM"), summary, dailySummary, people, dailyPeople, calendar, weeklyTrend });
});

api.MapGet("/servant-stats", async (int? year, NpgsqlDataSource db) =>
{
    var selectedYear = year ?? CairoToday().Year;
    await using var connection = await db.OpenConnectionAsync();
    var today = CairoToday();
    var rotation = ParseDate(await GetSetting<string?>(connection, "rotationStart"), today);
    var configuredActivityStart = await GetSetting<string?>(connection, "servantActivityStart");
    var activityStart = ParseDate(configuredActivityStart, WeekStart(today, rotation));
    if (configuredActivityStart is null || activityStart > today)
    {
        activityStart = WeekStart(today, rotation);
        await using var startCommand = new NpgsqlCommand("insert into settings(key,value) values('servantActivityStart',$1::jsonb) on conflict(key) do update set value=excluded.value,updated_at=now()", connection);
        startCommand.Parameters.AddWithValue(JsonSerializer.Serialize(activityStart.ToString("yyyy-MM-dd")));
        await startCommand.ExecuteNonQueryAsync();
    }
    var stats = new List<object>();
    await using (var command = new NpgsqlCommand(@"
        with sv as (select id,name,regexp_replace(translate(name,'إأآ','ااا'),'\s+','','g') k from people where is_active=true and role='servant'),
        att as (select person_id,count(distinct attendance_date) filter(where attendance_type='choir') choir,count(distinct attendance_date) filter(where attendance_type='mass') mass from attendance_records group by person_id),
        callkey as (select regexp_replace(translate(servant,'إأآ','ااا'),'\s+','','g') k,person_id,week_start from call_records),
        assigned as (select regexp_replace(translate(servant,'إأآ','ااا'),'\s+','','g') k,group_number,week_start from call_assignments),
        rel as (
            select sv.id servant_id,c.person_id,c.week_start from sv join callkey c on c.k=sv.k
            union
            select sv.id,c.person_id,c.week_start from sv join assigned ca on ca.k=sv.k join people cp on cp.group_number=ca.group_number join call_records c on c.person_id=cp.id and c.week_start=ca.week_start
        ),
        agg as (select servant_id,count(*) calls,count(distinct week_start) call_weeks,count(*) filter(where week_start >= $1) recent from rel group by servant_id)
        select sv.id,sv.name,coalesce(att.choir,0),coalesce(att.mass,0),coalesce(agg.calls,0),coalesce(agg.call_weeks,0)
        from sv left join att on att.person_id=sv.id left join agg on agg.servant_id=sv.id
        order by coalesce(agg.recent,0) desc,sv.name", connection))
    {
        command.Parameters.AddWithValue(activityStart);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) stats.Add(new { id = reader.GetInt64(0), name = reader.GetString(1), choir = reader.GetInt64(2), mass = reader.GetInt64(3), calls = reader.GetInt64(4), callWeeks = reader.GetInt64(5) });
    }
    var monthly = new List<object>();
    await using (var command = new NpgsqlCommand(@"select to_char(month_start,'YYYY-MM'),sum(choir),sum(mass),sum(calls) from (
        select date_trunc('month',attendance_date)::date month_start,count(*) filter(where attendance_type='choir') choir,count(*) filter(where attendance_type='mass') mass,0 calls from attendance_records a join people p on p.id=a.person_id where p.is_active=true and p.role='servant' and extract(year from attendance_date)=$1 group by 1
        union all select date_trunc('month',week_start)::date,0,0,count(*) from call_records c join people p on p.is_active=true and p.role='servant' and regexp_replace(translate(c.servant,'إأآ','ااا'),'\s+','','g') = regexp_replace(translate(p.name,'إأآ','ااا'),'\s+','','g') where week_start >= $2 and extract(year from week_start)=$1 group by 1
    ) data group by month_start order by month_start", connection))
    {
        command.Parameters.AddWithValue(selectedYear); command.Parameters.AddWithValue(activityStart);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) monthly.Add(new { month = reader.GetString(0), choir = reader.GetInt64(1), mass = reader.GetInt64(2), calls = reader.GetInt64(3) });
    }
    return Results.Ok(new { year = selectedYear, activityStart = activityStart.ToString("yyyy-MM-dd"), stats, monthly });
});

api.MapGet("/visit-reports", async (int? year, string? month, NpgsqlDataSource db) =>
{
    var today = CairoToday();
    var selectedYear = year is >= 2000 and <= 2100 ? year.Value : today.Year;
    var monthNumber = DateOnly.TryParse($"{month}-01", out var requestedMonth) && requestedMonth.Year == selectedYear ? requestedMonth.Month : (selectedYear == today.Year ? today.Month : 1);
    var monthStart = new DateOnly(selectedYear, monthNumber, 1);
    var monthEnd = monthStart.AddMonths(1);
    var yearStart = new DateOnly(selectedYear, 1, 1);
    var yearEnd = new DateOnly(selectedYear + 1, 1, 1);
    var monthStartSql = monthStart.ToString("yyyy-MM-dd");
    var monthEndSql = monthEnd.ToString("yyyy-MM-dd");
    var yearStartSql = yearStart.ToString("yyyy-MM-dd");
    var yearEndSql = yearEnd.ToString("yyyy-MM-dd");
    await using var connection = await db.OpenConnectionAsync();
    async Task<long> Scalar(string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
    var totalPeople = await Scalar("select count(*) from people where is_active=true and role='boy'");
    var dailyTotal = await Scalar($"select count(distinct person_id) from visit_records where visit_date = DATE '{today:yyyy-MM-dd}'");
    var monthlyTotal = await Scalar($"select count(distinct person_id) from visit_records where visit_date >= DATE '{monthStartSql}' and visit_date < DATE '{monthEndSql}'");
    var yearlyTotal = await Scalar($"select count(distinct person_id) from visit_records where visit_date >= DATE '{yearStartSql}' and visit_date < DATE '{yearEndSql}'");
    var daily = new List<object>();
    await using (var command = new NpgsqlCommand($"select visit_date::text,count(distinct person_id) from visit_records where visit_date >= DATE '{monthStartSql}' and visit_date < DATE '{monthEndSql}' group by visit_date order by visit_date desc", connection))
    {
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) daily.Add(new { date = reader.GetString(0), count = reader.GetInt64(1) });
    }
    var visitDetails = new Dictionary<string, List<object>>();
    await using (var command = new NpgsqlCommand($"select v.visit_date::text,p.record_key,p.name from visit_records v join people p on p.id=v.person_id where v.visit_date >= DATE '{monthStartSql}' and v.visit_date < DATE '{monthEndSql}' order by v.visit_date,p.name", connection))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
        {
            var date = reader.GetString(0);
            if (!visitDetails.TryGetValue(date, out var people)) visitDetails[date] = people = new List<object>();
            people.Add(new { recordKey = reader.GetInt32(1), name = reader.GetString(2) });
        }
    }
    var visitMonthlyDetails = new Dictionary<string, List<object>>();
    await using (var command = new NpgsqlCommand("select to_char(date_trunc('month',v.visit_date),'YYYY-MM'),p.record_key,p.name from visit_records v join people p on p.id=v.person_id where extract(year from v.visit_date)=$1 group by date_trunc('month',v.visit_date),p.record_key,p.name order by date_trunc('month',v.visit_date),p.name", connection))
    {
        command.Parameters.AddWithValue(selectedYear);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var monthKey = reader.GetString(0);
            if (!visitMonthlyDetails.TryGetValue(monthKey, out var people)) visitMonthlyDetails[monthKey] = people = new List<object>();
            people.Add(new { recordKey = reader.GetInt32(1), name = reader.GetString(2) });
        }
    }
    var visitYearlyDetails = new Dictionary<string, List<object>>();
    await using (var command = new NpgsqlCommand("select extract(year from v.visit_date)::int,p.record_key,p.name from visit_records v join people p on p.id=v.person_id group by extract(year from v.visit_date),p.record_key,p.name order by extract(year from v.visit_date),p.name", connection))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
        {
            var yearKey = reader.GetInt32(0).ToString();
            if (!visitYearlyDetails.TryGetValue(yearKey, out var people)) visitYearlyDetails[yearKey] = people = new List<object>();
            people.Add(new { recordKey = reader.GetInt32(1), name = reader.GetString(2) });
        }
    }
    var monthly = new List<object>();
    await using (var command = new NpgsqlCommand("select to_char(date_trunc('month',visit_date),'YYYY-MM'),count(distinct person_id) from visit_records where extract(year from visit_date)=$1 group by date_trunc('month',visit_date) order by date_trunc('month',visit_date)", connection))
    {
        command.Parameters.AddWithValue(selectedYear);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) monthly.Add(new { month = reader.GetString(0), count = reader.GetInt64(1) });
    }
    var yearly = new List<object>();
    await using (var command = new NpgsqlCommand("select extract(year from visit_date)::int,count(distinct person_id) from visit_records group by extract(year from visit_date) order by extract(year from visit_date) desc", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) yearly.Add(new { year = reader.GetInt32(0), count = reader.GetInt64(1) });
    var callDaily = new List<object>();
    await using (var command = new NpgsqlCommand($"select (recorded_at at time zone 'Africa/Cairo')::date::text,count(distinct person_id) from call_records where (recorded_at at time zone 'Africa/Cairo')::date >= DATE '{monthStartSql}' and (recorded_at at time zone 'Africa/Cairo')::date < DATE '{monthEndSql}' group by (recorded_at at time zone 'Africa/Cairo')::date order by (recorded_at at time zone 'Africa/Cairo')::date desc", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) callDaily.Add(new { date = reader.GetString(0), count = reader.GetInt64(1) });
    var callDetails = new Dictionary<string, List<object>>();
    await using (var command = new NpgsqlCommand($"select (c.recorded_at at time zone 'Africa/Cairo')::date::text,p.record_key,p.name,c.servant from call_records c join people p on p.id=c.person_id where (c.recorded_at at time zone 'Africa/Cairo')::date >= DATE '{monthStartSql}' and (c.recorded_at at time zone 'Africa/Cairo')::date < DATE '{monthEndSql}' order by (c.recorded_at at time zone 'Africa/Cairo')::date,p.name", connection))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
        {
            var date = reader.GetString(0);
            if (!callDetails.TryGetValue(date, out var people)) callDetails[date] = people = new List<object>();
            people.Add(new { recordKey = reader.GetInt32(1), name = reader.GetString(2), servant = reader.GetString(3) });
        }
    }
    var callMonthlyDetails = new Dictionary<string, List<object>>();
    await using (var command = new NpgsqlCommand("select to_char(date_trunc('month',c.week_start),'YYYY-MM'),p.record_key,p.name,max(c.servant) from call_records c join people p on p.id=c.person_id where extract(year from c.week_start)=$1 group by date_trunc('month',c.week_start),p.record_key,p.name order by date_trunc('month',c.week_start),p.name", connection))
    {
        command.Parameters.AddWithValue(selectedYear);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var monthKey = reader.GetString(0);
            if (!callMonthlyDetails.TryGetValue(monthKey, out var people)) callMonthlyDetails[monthKey] = people = new List<object>();
            people.Add(new { recordKey = reader.GetInt32(1), name = reader.GetString(2), servant = reader.IsDBNull(3) ? "" : reader.GetString(3) });
        }
    }
    var callYearlyDetails = new Dictionary<string, List<object>>();
    await using (var command = new NpgsqlCommand("select extract(year from c.week_start)::int,p.record_key,p.name,max(c.servant) from call_records c join people p on p.id=c.person_id group by extract(year from c.week_start),p.record_key,p.name order by extract(year from c.week_start),p.name", connection))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
        {
            var yearKey = reader.GetInt32(0).ToString();
            if (!callYearlyDetails.TryGetValue(yearKey, out var people)) callYearlyDetails[yearKey] = people = new List<object>();
            people.Add(new { recordKey = reader.GetInt32(1), name = reader.GetString(2), servant = reader.IsDBNull(3) ? "" : reader.GetString(3) });
        }
    }
    var callMonthly = new List<object>();
    await using (var command = new NpgsqlCommand("select to_char(date_trunc('month',week_start),'YYYY-MM'),count(distinct person_id) from call_records where extract(year from week_start)=$1 group by date_trunc('month',week_start) order by date_trunc('month',week_start)", connection))
    {
        command.Parameters.AddWithValue(selectedYear);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) callMonthly.Add(new { month = reader.GetString(0), count = reader.GetInt64(1) });
    }
    var callYearly = new List<object>();
    await using (var command = new NpgsqlCommand("select extract(year from week_start)::int,count(distinct person_id) from call_records group by extract(year from week_start) order by extract(year from week_start) desc", connection))
    await using (var reader = await command.ExecuteReaderAsync())
        while (await reader.ReadAsync()) callYearly.Add(new { year = reader.GetInt32(0), count = reader.GetInt64(1) });
    var monthlyCalls = await Scalar($"select count(distinct person_id) from call_records where week_start >= DATE '{monthStartSql}' and week_start < DATE '{monthEndSql}'");
    var yearlyCalls = await Scalar($"select count(distinct person_id) from call_records where week_start >= DATE '{yearStartSql}' and week_start < DATE '{yearEndSql}'");
    var servantStats = new List<object>();
    await using (var servantCommand = new NpgsqlCommand($"select coalesce(nullif(servant,''),'غير محدد'),count(distinct person_id),count(distinct week_start) from call_records where week_start >= DATE '{yearStartSql}' and week_start < DATE '{yearEndSql}' group by 1 order by count(distinct person_id) desc", connection))
    {
        await using var servantReader = await servantCommand.ExecuteReaderAsync();
        while (await servantReader.ReadAsync()) servantStats.Add(new { servant = servantReader.GetString(0), people = servantReader.GetInt64(1), calls = servantReader.GetInt64(2) });
    }
    return Results.Ok(new { year = selectedYear, month = monthStart.ToString("yyyy-MM"), totalPeople, daily, visitDetails, visitMonthlyDetails, visitYearlyDetails, monthly, yearly, callDaily, callDetails, callMonthlyDetails, callYearlyDetails, callMonthly, callYearly, servantStats, totals = new { daily = dailyTotal, monthly = monthlyTotal, yearly = yearlyTotal, monthlyCalls, yearlyCalls } });
});

api.MapGet("/servant-report/{personId:long}", async (long personId, NpgsqlDataSource db) =>
{
    var attendanceThrough = CairoToday();
    // Servants' attendance is only tracked for the last 9 gatherings, unlike the boys' 11.
    // Anchor the window on the last Friday so the numerator and the denominator always cover the same weeks.
    var lastFriday = attendanceThrough;
    while (lastFriday.DayOfWeek != DayOfWeek.Friday) lastFriday = lastFriday.AddDays(-1);
    var sessionDates = Enumerable.Range(0, 9).Select(offset => lastFriday.AddDays(-7 * (8 - offset))).ToList();
    await using var connection = await db.OpenConnectionAsync();
    // A Friday whose attendance has not been taken yet is not a session the servant missed.
    await using (var checkCommand = new NpgsqlCommand("select exists(select 1 from attendance_records where attendance_date=$1)", connection))
    {
        checkCommand.Parameters.AddWithValue(sessionDates[^1]);
        var taken = (bool)(await checkCommand.ExecuteScalarAsync() ?? false);
        if (!taken) sessionDates = Enumerable.Range(0, 9).Select(offset => lastFriday.AddDays(-7 * (9 - offset))).ToList();
    }
    var attendanceStart = sessionDates[0];
    var attendanceEnd = sessionDates[^1];
    await using var personCommand = new NpgsqlCommand("select id,record_key,name,phone1,phone2,coalesce(group_number,''),coalesce(photo_url,''),role from people where id=$1 and is_active=true", connection);
    personCommand.Parameters.AddWithValue(personId);
    await using var personReader = await personCommand.ExecuteReaderAsync();
    if (!await personReader.ReadAsync()) return Results.NotFound(new { error = "الخادم غير موجود" });
    var person = new { id = personReader.GetInt64(0), recordKey = personReader.GetInt32(1), name = personReader.GetString(2), phone1 = personReader.GetString(3), phone2 = personReader.GetString(4), group = personReader.GetString(5), photoUrl = personReader.GetString(6), role = personReader.GetString(7) };
    await personReader.CloseAsync();

    var presentChoir = new HashSet<DateOnly>();
    var presentMass = new HashSet<DateOnly>();
    await using (var command = new NpgsqlCommand("select attendance_date::text,bool_or(attendance_type='choir'),bool_or(attendance_type='mass') from attendance_records where person_id=$1 and attendance_date >= $2 and attendance_date <= $3 group by attendance_date", connection))
    {
        command.Parameters.AddWithValue(personId);
        command.Parameters.AddWithValue(attendanceStart);
        command.Parameters.AddWithValue(attendanceEnd);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var attendedOn = DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (reader.GetBoolean(1)) presentChoir.Add(attendedOn);
            if (reader.GetBoolean(2)) presentMass.Add(attendedOn);
        }
    }
    // Every gathering in the window is listed, so a missed Friday shows up as an absence instead of disappearing.
    var attendance = sessionDates
        .OrderByDescending(date => date)
        .Select(date => new { date = date.ToString("yyyy-MM-dd"), choir = presentChoir.Contains(date), mass = presentMass.Contains(date) })
        .ToList();
    var choirCount = attendance.Count(row => row.choir);
    var massCount = attendance.Count(row => row.mass);

    // The same name key the rest of the API uses: call rows carry the servant name, not an id.
    static string Key(string column) => $"regexp_replace(translate({column},'إأآ','ااا'),'\\s+','','g')";

    var callRows = new List<(string Date, long Id, int RecordKey, string Name, string Group)>();
    await using (var command = new NpgsqlCommand($"select (c.recorded_at at time zone 'Africa/Cairo')::date::text,p.id,p.record_key,p.name,coalesce(p.group_number,'') from call_records c join people p on p.id=c.person_id where {Key("c.servant")}={Key("$1")} order by 1 desc,p.record_key", connection))
    {
        command.Parameters.AddWithValue(person.name);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) callRows.Add((reader.GetString(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4)));
    }
    var callDays = callRows
        .GroupBy(row => row.Date)
        .Select(group => (object)new { date = group.Key, boys = group.Select(row => new { id = row.Id, recordKey = row.RecordKey, name = row.Name, group = row.Group }).ToArray() })
        .ToList();

    var weeks = new List<object>();
    await using (var command = new NpgsqlCommand($@"
        with k as (select {Key("$1")} key),
        w as (
            select week_start from call_assignments where {Key("servant")}=(select key from k)
            union select week_start from call_records where {Key("servant")}=(select key from k)
        )
        select w.week_start::text,
               coalesce(a.group_number,'') grp,
               coalesce((select count(*) from people bp where bp.is_active=true and bp.role='boy' and bp.group_number=a.group_number),0) total,
               (select count(distinct c.person_id) from call_records c where c.week_start=w.week_start and {Key("c.servant")}=(select key from k)) followed
        from w left join lateral (select group_number from call_assignments ca where ca.week_start=w.week_start and {Key("ca.servant")}=(select key from k) limit 1) a on true
        order by w.week_start desc", connection))
    {
        command.Parameters.AddWithValue(person.name);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var group = reader.GetString(1);
            var total = reader.GetInt64(2);
            var followed = reader.GetInt64(3);
            var weekStart = reader.GetString(0);
            var weekEnd = DateOnly.ParseExact(weekStart, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(6).ToString("yyyy-MM-dd");
            weeks.Add(new { weekStart, weekEnd, group, total, followed, hasAssignment = !string.IsNullOrWhiteSpace(group) });
        }
    }

    var summary = new { choir = choirCount, mass = massCount, sessions = attendance.Count, calls = callRows.Count, weeks = weeks.Count };
    return Results.Ok(new { person, attendance, sessions = attendance, attendanceSummary = summary, weeks, callDays });
});

api.MapGet("/history/{personId:long}", async (long personId, NpgsqlDataSource db) =>
{
    var attendanceStart = new DateOnly(2026, 10, 2);
    var attendanceThrough = CairoToday();
    await using var connection = await db.OpenConnectionAsync();
    await using var personCommand = new NpgsqlCommand("select id, record_key, name, note, phone1, group_number, address, photo_url, phone2, role, coalesce(birth_date::text, ''), out_of_area from people where id=$1", connection);
    personCommand.Parameters.AddWithValue(personId);
    await using var reader = await personCommand.ExecuteReaderAsync();
    if (!await reader.ReadAsync()) return Results.NotFound(new { error = "الاسم غير موجود" });
    var person = new { id = reader.GetInt64(0), recordKey = reader.GetInt32(1), name = reader.GetString(2), note = reader.IsDBNull(3) ? "" : reader.GetString(3), phone1 = reader.GetString(4), group = reader.IsDBNull(5) ? "" : reader.GetString(5), address = reader.GetString(6), photoUrl = reader.IsDBNull(7) ? "" : reader.GetString(7), phone2 = reader.GetString(8), role = reader.GetString(9), birthDate = reader.GetString(10), outOfArea = reader.GetBoolean(11) };
    await reader.CloseAsync();
    await using var eventsCommand = new NpgsqlCommand("select event_date::text, bool_or(kind='visit'), bool_or(kind='call'), bool_or(kind='choir'), bool_or(kind='mass'), max(servant) filter(where kind='call'), string_agg(nullif(comment,''), ' / ' order by comment) filter(where comment is not null) from (select visit_date event_date, 'visit' kind, '' servant, null::text comment from visit_records where person_id=$1 union all select (recorded_at at time zone 'Africa/Cairo')::date, 'call', servant, null::text from call_records where person_id=$1 union all select a.attendance_date, a.attendance_type, '', c.comment from attendance_records a left join attendance_comments c on c.person_id=a.person_id and c.attendance_type=a.attendance_type and c.attendance_date=a.attendance_date where a.person_id=$1 and a.attendance_date >= $2 and a.attendance_date <= $3) events group by event_date order by event_date", connection);
    eventsCommand.Parameters.AddWithValue(personId);
    eventsCommand.Parameters.AddWithValue(attendanceStart);
    eventsCommand.Parameters.AddWithValue(attendanceThrough);
    await using var eventsReader = await eventsCommand.ExecuteReaderAsync();
    var events = new List<object>();
    while (await eventsReader.ReadAsync()) events.Add(new { date = eventsReader.GetString(0), visited = eventsReader.GetBoolean(1), called = eventsReader.GetBoolean(2), choir = eventsReader.GetBoolean(3), mass = eventsReader.GetBoolean(4), caller = eventsReader.IsDBNull(5) ? "" : eventsReader.GetString(5), comment = eventsReader.IsDBNull(6) ? "" : eventsReader.GetString(6) });
    await eventsReader.CloseAsync();
    var expectedFridays = 0;
    for (var session = attendanceStart; session <= attendanceThrough; session = session.AddDays(7)) expectedFridays++;
    await using var attendanceSummaryCommand = new NpgsqlCommand("select count(distinct attendance_date) filter(where attendance_type='choir'),count(distinct attendance_date) filter(where attendance_type='mass') from attendance_records where person_id=$1 and attendance_date >= $2 and attendance_date <= $3", connection);
    attendanceSummaryCommand.Parameters.AddWithValue(personId);
    attendanceSummaryCommand.Parameters.AddWithValue(attendanceStart);
    attendanceSummaryCommand.Parameters.AddWithValue(attendanceThrough);
    await using var attendanceSummaryReader = await attendanceSummaryCommand.ExecuteReaderAsync();
    await attendanceSummaryReader.ReadAsync();
    var choir = attendanceSummaryReader.GetInt64(0);
    var mass = attendanceSummaryReader.GetInt64(1);
    var attendanceSummary = new { start = attendanceStart.ToString("yyyy-MM-dd"), expectedFridays, choirPresent = choir, choirAbsent = Math.Max(0, expectedFridays - choir), choirRate = expectedFridays == 0 ? 0 : (int)Math.Round(choir * 100d / expectedFridays), massPresent = mass, massAbsent = Math.Max(0, expectedFridays - mass), massRate = expectedFridays == 0 ? 0 : (int)Math.Round(mass * 100d / expectedFridays) };
    return Results.Ok(new { person, events, attendanceSummary });
});

api.MapPost("/history/{personId:long}/entry", async (long personId, HistoryEntrySave payload, NpgsqlDataSource db) =>
{
    var kind = payload.Kind is "choir" or "mass" or "visit" or "call" ? payload.Kind : "";
    if (kind.Length == 0) return Results.BadRequest(new { error = "نوع غير معروف" });
    var entryDate = ParseDate(payload.Date, CairoToday());
    await using var connection = await db.OpenConnectionAsync();
    if (kind is "choir" or "mass")
    {
        await using var command = new NpgsqlCommand(payload.Value
            ? "insert into attendance_records(person_id,attendance_type,attendance_date) select id,$2,$3 from people where id=$1 and is_active=true on conflict do nothing"
            : "delete from attendance_records where person_id=$1 and attendance_type=$2 and attendance_date=$3", connection);
        command.Parameters.AddWithValue(personId);
        command.Parameters.AddWithValue(kind);
        command.Parameters.AddWithValue(entryDate);
        await command.ExecuteNonQueryAsync();
    }
    else if (kind == "visit")
    {
        await using var command = new NpgsqlCommand(payload.Value
            ? "insert into visit_records(person_id,visit_date) select id,$2 from people where id=$1 and is_active=true on conflict do nothing"
            : "delete from visit_records where person_id=$1 and visit_date=$2", connection);
        command.Parameters.AddWithValue(personId);
        command.Parameters.AddWithValue(entryDate);
        await command.ExecuteNonQueryAsync();
    }
    else
    {
        var rotationStart = ParseDate(await GetSetting<string?>(connection, "rotationStart"), CairoToday());
        var weekStart = WeekStart(entryDate, rotationStart);
        await using var command = new NpgsqlCommand(payload.Value
            ? "insert into call_records(person_id,week_start,servant,recorded_at) select p.id,$2,coalesce(a.servant,''),($3::date + time '12:00') at time zone 'Africa/Cairo' from people p left join call_assignments a on a.week_start=$2 and a.group_number=p.group_number where p.id=$1 and p.is_active=true on conflict (person_id,week_start) do nothing"
            : "delete from call_records where person_id=$1 and week_start=$2", connection);
        command.Parameters.AddWithValue(personId);
        command.Parameters.AddWithValue(weekStart);
        if (payload.Value) command.Parameters.AddWithValue(entryDate);
        await command.ExecuteNonQueryAsync();
    }
    return Results.Ok(new { date = entryDate.ToString("yyyy-MM-dd"), kind, value = payload.Value });
});

api.MapGet("/attendance", async (string? type, string? date, NpgsqlDataSource db) =>
{
    var attendanceType = type is "choir" or "mass" ? type : "choir";
    var attendanceDate = ParseDate(date, CairoToday());
    await using var connection = await db.OpenConnectionAsync();
    var attended = new HashSet<long>();
    var statuses = new Dictionary<long, string>();
    await using var command = new NpgsqlCommand("select p.record_key,a.status from attendance_records a join people p on p.id=a.person_id where a.attendance_type=$1 and a.attendance_date=$2", connection);
    command.Parameters.AddWithValue(attendanceType); command.Parameters.AddWithValue(attendanceDate);
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        var recordKey = reader.GetInt64(0);
        attended.Add(recordKey);
        if (!reader.IsDBNull(1)) statuses[recordKey] = reader.GetString(1);
    }
    return Results.Ok(new { type = attendanceType, date = attendanceDate.ToString("yyyy-MM-dd"), attended, statuses });
});

api.MapPost("/attendance", async (AttendanceSave payload, NpgsqlDataSource db) =>
{
    var attendanceType = payload.Type is "choir" or "mass" ? payload.Type : "";
    if (attendanceType.Length == 0) return Results.BadRequest(new { error = "اختر نوع الحضور" });
    var attendanceDate = ParseDate(payload.Date, CairoToday());
    var checksDict = payload.Checks ?? new Dictionary<string, bool>();
    var statusesDict = payload.Statuses ?? new Dictionary<string, string>();
    if (checksDict.Keys.Any(k => !int.TryParse(k, out _)) || statusesDict.Keys.Any(k => !int.TryParse(k, out _)))
        return Results.BadRequest(new { error = "معرفات الحضور غير صالحة" });
    var checksJson = JsonSerializer.Serialize(checksDict);
    var statusesJson = JsonSerializer.Serialize(statusesDict);
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using (var insert = new NpgsqlCommand("insert into attendance_records(person_id,attendance_type,attendance_date) select p.id,$1,$2 from jsonb_each_text($3::jsonb) checks join people p on p.record_key=checks.key::integer where checks.value='true' and p.is_active=true on conflict do nothing", connection, transaction))
    { insert.Parameters.AddWithValue(attendanceType); insert.Parameters.AddWithValue(attendanceDate); insert.Parameters.AddWithValue(checksJson); await insert.ExecuteNonQueryAsync(); }
    await using (var delete = new NpgsqlCommand("delete from attendance_records a using people p, jsonb_each_text($3::jsonb) checks where a.person_id=p.id and p.record_key=checks.key::integer and checks.value='false' and a.attendance_type=$1 and a.attendance_date=$2", connection, transaction))
    { delete.Parameters.AddWithValue(attendanceType); delete.Parameters.AddWithValue(attendanceDate); delete.Parameters.AddWithValue(checksJson); await delete.ExecuteNonQueryAsync(); }
    await using (var statusUpdate = new NpgsqlCommand("update attendance_records a set status=s.value from people p, jsonb_each_text($3::jsonb) s where a.person_id=p.id and p.record_key=s.key::integer and a.attendance_type=$1 and a.attendance_date=$2 and s.value in ('on_time','late')", connection, transaction))
    { statusUpdate.Parameters.AddWithValue(attendanceType); statusUpdate.Parameters.AddWithValue(attendanceDate); statusUpdate.Parameters.AddWithValue(statusesJson); await statusUpdate.ExecuteNonQueryAsync(); }
    await transaction.CommitAsync();
    return Results.Ok(new { type = attendanceType, date = attendanceDate.ToString("yyyy-MM-dd") });
});

api.MapGet("/evaluations", async (string? date, NpgsqlDataSource db) =>
{
    var evaluationDate = ParseDate(date, CairoToday());
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand(@"
        select p.record_key,p.name,e.points
        from attendance_records a
        join people p on p.id=a.person_id
        left join choir_evaluations e on e.person_id=a.person_id and e.attendance_date=a.attendance_date
        where a.attendance_type='choir' and a.attendance_date=$1 and p.is_active=true and p.role='boy'
        order by p.name", connection);
    command.Parameters.AddWithValue(evaluationDate);
    await using var reader = await command.ExecuteReaderAsync();
    var people = new List<object>();
    while (await reader.ReadAsync()) people.Add(new { recordKey = reader.GetInt32(0), name = reader.GetString(1), points = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2) });
    return Results.Ok(new { date = evaluationDate.ToString("yyyy-MM-dd"), people });
});

api.MapPost("/evaluations", async (EvaluationSave payload, NpgsqlDataSource db) =>
{
    var evaluationDate = ParseDate(payload.Date, CairoToday());
    var scores = payload.Scores ?? new Dictionary<string, int>();
    if (scores.Keys.Any(k => !int.TryParse(k, out _))) return Results.BadRequest(new { error = "معرفات التقييم غير صالحة" });
    if (scores.Values.Any(score => score is < 0 or > 10)) return Results.BadRequest(new { error = "التقييم يجب أن يكون من صفر إلى 10" });
    var scoresJson = JsonSerializer.Serialize(scores);
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand(@"
        with changed as (
          insert into choir_evaluations(person_id,attendance_date,points)
        select p.id,$1,e.value::integer
        from jsonb_each_text($2::jsonb) e
        join people p on p.record_key=e.key::integer and p.is_active=true and p.role='boy'
        join attendance_records a on a.person_id=p.id and a.attendance_type='choir' and a.attendance_date=$1
        where e.value::integer between 0 and 10
          on conflict(person_id,attendance_date) do update set points=excluded.points,updated_at=now()
          where choir_evaluations.points is distinct from excluded.points
          returning person_id,points
        )
        insert into parent_notifications(person_id,title,body,target_url,event_key)
        select p.id,'تمت إضافة تقييم جديد',p.name || ' حصل على ' || changed.points::text || ' من 10 نقاط في تقييم الخورس.', '/qr/' || p.qr_token || '#grades', 'evaluation:' || p.id::text || ':' || $1::text
        from changed join people p on p.id=changed.person_id
        on conflict(event_key) where event_key is not null do update
        set title=excluded.title,body=excluded.body,target_url=excluded.target_url,created_at=now()", connection);
    command.Parameters.AddWithValue(evaluationDate);
    command.Parameters.AddWithValue(scoresJson);
    var saved = await command.ExecuteNonQueryAsync();
    return Results.Ok(new { date = evaluationDate.ToString("yyyy-MM-dd"), saved });
});

api.MapPost("/attendance-comment", async (AttendanceCommentSave payload, NpgsqlDataSource db) =>
{
    if (payload.Type is not ("choir" or "mass") || string.IsNullOrWhiteSpace(payload.Comment)) return Results.BadRequest(new { error = "اكتب تعليقًا صحيحًا" });
    var trimmedComment = payload.Comment.Trim();
    if (trimmedComment.Length > 500) return Results.BadRequest(new { error = "التعليق طويل جدًا (الحد الأقصى 500 حرف)" });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("insert into attendance_comments(person_id,attendance_type,attendance_date,comment) select id,$1,$2,$3 from people where record_key=$4 and is_active=true on conflict(person_id,attendance_type,attendance_date) do update set comment=excluded.comment,recorded_at=now()", connection);
    command.Parameters.AddWithValue(payload.Type); command.Parameters.AddWithValue(ParseDate(payload.Date, CairoToday())); command.Parameters.AddWithValue(trimmedComment); command.Parameters.AddWithValue(payload.RecordKey);
    await command.ExecuteNonQueryAsync();
    return Results.Ok();
});
api.MapDelete("/attendance-comment", async (string type, string date, int recordKey, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("delete from attendance_comments c using people p where c.person_id=p.id and c.attendance_type=$1 and c.attendance_date=$2 and p.record_key=$3", connection);
    command.Parameters.AddWithValue(type); command.Parameters.AddWithValue(ParseDate(date, CairoToday())); command.Parameters.AddWithValue(recordKey);
    await command.ExecuteNonQueryAsync();
    return Results.NoContent();
});
api.MapGet("/followup-notes", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select n.id,n.note_date::text,n.note_type,n.servant,n.note,p.id,p.name,p.group_number from followup_notes n join people p on p.id=n.person_id where p.is_active=true order by n.note_date desc,n.id desc limit 500", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var notes = new List<object>();
    while (await reader.ReadAsync()) notes.Add(new { id = reader.GetInt64(0), date = reader.GetString(1), type = reader.GetString(2), servant = reader.GetString(3), note = reader.GetString(4), personId = reader.GetInt64(5), name = reader.GetString(6), group = reader.IsDBNull(7) ? "" : reader.GetString(7) });
    return Results.Ok(notes);
});
api.MapPost("/followup-notes", async (FollowUpNoteSave payload, NpgsqlDataSource db) =>
{
    if (string.IsNullOrWhiteSpace(payload.Note) || payload.Type is not ("visit" or "call")) return Results.BadRequest(new { error = "اكتب الملاحظة واختر نوع الافتقاد" });
    var trimmedNote = payload.Note.Trim();
    var trimmedServant = payload.Servant?.Trim() ?? "";
    if (trimmedNote.Length > 2000 || trimmedServant.Length > 150) return Results.BadRequest(new { error = "النص يتجاوز الحد الأقصى المسموح به" });
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using var command = new NpgsqlCommand("with inserted as (insert into followup_notes(person_id,servant,note_type,note_date,note) select id,$1,$2,$3,$4 from people where id=$5 and is_active=true returning id,person_id) select inserted.id,inserted.person_id,p.name from inserted join people p on p.id=inserted.person_id", connection, transaction);
    command.Parameters.AddWithValue(payload.Servant?.Trim() ?? ""); command.Parameters.AddWithValue(payload.Type); command.Parameters.AddWithValue(ParseDate(payload.Date, CairoToday())); command.Parameters.AddWithValue(payload.Note.Trim()); command.Parameters.AddWithValue(payload.PersonId);
    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync()) return Results.NotFound(new { error = "الولد غير موجود" });
    var id = reader.GetInt64(0); var personName = reader.GetString(2); await reader.CloseAsync();
    var noteTypeLabel = payload.Type == "visit" ? "زيارة" : "اتصال";
    var servantName = string.IsNullOrWhiteSpace(payload.Servant) ? "الخادم" : payload.Servant.Trim();
    var noteSummary = payload.Note.Trim();
    if (noteSummary.Length > 120) noteSummary = noteSummary[..120] + "…";
    await using (var notice = new NpgsqlCommand("insert into parent_notifications(person_id,title,body,target_url,servant_only,target_mode) values(null,$1,$2,$3,true,'notes')", connection, transaction))
    {
        notice.Parameters.AddWithValue("ملاحظة افتقاد جديدة");
        notice.Parameters.AddWithValue($"أضاف {servantName} ملاحظة {noteTypeLabel} لـ {personName}: {noteSummary}");
        notice.Parameters.AddWithValue("/admin");
        await notice.ExecuteNonQueryAsync();
    }
    await transaction.CommitAsync();
    return Results.Ok(new { id });
});
api.MapDelete("/followup-notes/{id:long}", async (long id, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("delete from followup_notes where id=$1", connection); command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.NoContent();
});
api.MapGet("/followup-requests", async (NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("select r.id,r.request_type,r.status,r.message,to_char(r.created_at at time zone 'Africa/Cairo','YYYY-MM-DD\"T\"HH24:MI:SS'),p.id,p.name,p.group_number from followup_requests r join people p on p.id=r.person_id where p.is_active=true order by r.created_at desc limit 500", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var requests = new List<object>();
    while (await reader.ReadAsync()) requests.Add(new { id = reader.GetInt64(0), type = reader.GetString(1), status = reader.GetString(2), message = reader.GetString(3), createdAt = reader.GetString(4), personId = reader.GetInt64(5), name = reader.GetString(6), group = reader.IsDBNull(7) ? "" : reader.GetString(7) });
    return Results.Ok(requests);
});
api.MapPatch("/followup-requests/{id:long}", async (long id, FollowUpRequestStatus payload, NpgsqlDataSource db) =>
{
    if (payload.Status is not ("new" or "in_progress" or "done")) return Results.BadRequest(new { error = "حالة الطلب غير صحيحة" });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("update followup_requests set status=$1,updated_at=now() where id=$2", connection); command.Parameters.AddWithValue(payload.Status); command.Parameters.AddWithValue(id);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound() : Results.Ok(new { id, status = payload.Status });
});

api.MapPost("/people", async (PersonInput payload, NpgsqlDataSource db) =>
{
    if (!ValidPerson(payload, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    var normalizedRole = NormalizeRole(payload.Role);
    var assignedGroup = normalizedRole != "boy" ? null : string.IsNullOrWhiteSpace(payload.Group) ? await SelectLeastFilledGroupAsync(connection) : payload.Group.Trim();
    await using var command = new NpgsqlCommand("insert into people(record_key,name,note,phone1,phone2,group_number,address,role,photo_url,qr_token,birth_date,out_of_area) values((select coalesce(max(record_key),0)+1 from people),$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11) returning id", connection);
    command.Parameters.AddWithValue(payload.Name.Trim()); command.Parameters.AddWithValue(payload.Note?.Trim() ?? ""); command.Parameters.AddWithValue(NormalizeEgyptianPhone(payload.Phone1)); command.Parameters.AddWithValue(NormalizeEgyptianPhone(payload.Phone2)); command.Parameters.AddWithValue(string.IsNullOrWhiteSpace(assignedGroup) ? (object)DBNull.Value : assignedGroup.Trim()); command.Parameters.AddWithValue(payload.Address?.Trim() ?? ""); command.Parameters.AddWithValue(normalizedRole); command.Parameters.AddWithValue(payload.PhotoUrl?.Trim() ?? ""); command.Parameters.AddWithValue(Convert.ToHexString(RandomNumberGenerator.GetBytes(18)).ToLowerInvariant());
    command.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Date, string.IsNullOrWhiteSpace(payload.BirthDate) ? (object)DBNull.Value : DateOnly.ParseExact(payload.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    command.Parameters.AddWithValue(payload.OutOfArea == true);
    var id = (long)(await command.ExecuteScalarAsync())!;
    return Results.Created($"/api/people/{id}", new { id });
});

api.MapPut("/people/{personId:long}", async (long personId, PersonInput payload, NpgsqlDataSource db) =>
{
    if (!ValidPerson(payload, out var error)) return Results.BadRequest(new { error });
    await using var connection = await db.OpenConnectionAsync();
    var normalizedRole = NormalizeRole(payload.Role);
    var currentPerson = await GetPersonAsync(connection, personId);
    var targetGroup = normalizedRole == "servant" ? null : string.IsNullOrWhiteSpace(payload.Group) ? currentPerson?.Group : payload.Group.Trim();
    if (normalizedRole == "boy" && string.IsNullOrWhiteSpace(targetGroup)) targetGroup = await SelectLeastFilledGroupAsync(connection, personId);
    await using var command = new NpgsqlCommand("update people set name=$1,note=$2,phone1=$3,phone2=$4,group_number=$5,address=$6,role=$7,photo_url=$8,birth_date=$10,out_of_area=$11,updated_at=now() where id=$9 and is_active=true", connection);
    command.Parameters.AddWithValue(payload.Name.Trim()); command.Parameters.AddWithValue(payload.Note?.Trim() ?? ""); command.Parameters.AddWithValue(NormalizeEgyptianPhone(payload.Phone1)); command.Parameters.AddWithValue(NormalizeEgyptianPhone(payload.Phone2)); command.Parameters.AddWithValue(string.IsNullOrWhiteSpace(targetGroup) ? (object)DBNull.Value : targetGroup.Trim()); command.Parameters.AddWithValue(payload.Address?.Trim() ?? ""); command.Parameters.AddWithValue(normalizedRole); command.Parameters.AddWithValue(payload.PhotoUrl?.Trim() ?? ""); command.Parameters.AddWithValue(personId);
    command.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Date, string.IsNullOrWhiteSpace(payload.BirthDate) ? (object)DBNull.Value : DateOnly.ParseExact(payload.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    command.Parameters.AddWithValue(payload.OutOfArea == true);
    if (await command.ExecuteNonQueryAsync() == 0) return Results.NotFound(new { error = "الاسم غير موجود" });
    return Results.NoContent();
});

api.MapPatch("/people/{personId:long}/photo", async (long personId, PhotoInput payload, NpgsqlDataSource db) =>
{
    var trimmedPhoto = payload.PhotoUrl?.Trim() ?? "";
    if (string.IsNullOrWhiteSpace(trimmedPhoto) || trimmedPhoto.Length > 2000 || !Uri.TryCreate(trimmedPhoto, UriKind.Absolute, out var photoUri) || photoUri.Scheme != Uri.UriSchemeHttps)
        return Results.BadRequest(new { error = "رابط الصورة غير صحيح" });
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("update people set photo_url=$1,updated_at=now() where id=$2 and is_active=true", connection);
    command.Parameters.AddWithValue(payload.PhotoUrl.Trim());
    command.Parameters.AddWithValue(personId);
    return await command.ExecuteNonQueryAsync() == 0 ? Results.NotFound(new { error = "الاسم غير موجود" }) : Results.Ok(new { photoUrl = payload.PhotoUrl.Trim() });
});

api.MapDelete("/people/{personId:long}", async (long personId, NpgsqlDataSource db) =>
{
    await using var connection = await db.OpenConnectionAsync();
    await using var command = new NpgsqlCommand("update people set is_active=false,updated_at=now() where id=$1 and is_active=true", connection);
    command.Parameters.AddWithValue(personId);
    if (await command.ExecuteNonQueryAsync() == 0) return Results.NotFound(new { error = "الاسم غير موجود" });
    return Results.NoContent();
});

api.MapPost("/visits", async (VisitSave payload, NpgsqlDataSource db) =>
{
    var visitChecks = payload.Checks ?? new Dictionary<string, bool>();
    if (visitChecks.Keys.Any(k => !int.TryParse(k, out _))) return Results.BadRequest(new { error = "معرفات الزيارات غير صالحة" });
    var date = ParseDate(payload.Date, CairoToday());
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using (var delete = new NpgsqlCommand("delete from visit_records where visit_date=$1 and person_id in (select id from people where is_active=true and role='boy')", connection, transaction))
    {
        delete.Parameters.AddWithValue(date);
        await delete.ExecuteNonQueryAsync();
    }
    await using (var insert = new NpgsqlCommand("insert into visit_records(person_id,visit_date) select p.id,$1 from jsonb_each_text($2::jsonb) checks join people p on p.record_key=checks.key::integer where checks.value='true' and p.is_active=true and p.role='boy' on conflict do nothing", connection, transaction))
    {
        insert.Parameters.AddWithValue(date);
        insert.Parameters.AddWithValue(JsonSerializer.Serialize(payload.Checks ?? new Dictionary<string, bool>()));
        await insert.ExecuteNonQueryAsync();
    }
    await transaction.CommitAsync();
    return Results.Ok(await BuildState(db, "visit", date.ToString("yyyy-MM-dd"), null));
});

api.MapPost("/calls", async (CallSave payload, NpgsqlDataSource db) =>
{
    var today = CairoToday();
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    var availableServants = new HashSet<string>(StringComparer.Ordinal);
    await using (var servantCommand = new NpgsqlCommand("select name from people where is_active=true and role='servant'", connection, transaction))
    await using (var servantReader = await servantCommand.ExecuteReaderAsync())
        while (await servantReader.ReadAsync()) availableServants.Add(CanonicalServantName(servantReader.GetString(0)));
    var servants = (payload.Servants ?? []).Select(CanonicalServantName).Where(name => name.Length > 0 && availableServants.Contains(name)).Distinct(StringComparer.Ordinal).ToArray();
    if (servants.Length == 0) return Results.BadRequest(new { error = "اختار خادمًا مسجلًا في إدارة الخورس أولًا" });
    var savedRotationStart = await GetSetting<string?>(connection, "rotationStart");
    var rotationStart = ParseDate(payload.RotationStart, ParseDate(savedRotationStart, today));
    var week = today < rotationStart ? rotationStart : WeekStart(today, rotationStart);

    await EnsureGroupSeriesAsync(connection, transaction, Math.Max(1, servants.Length));
    var groups = await LoadGroupNumbersAsync(connection, transaction);
    var existingAssignments = await LoadWeekAssignmentsAsync(connection, transaction, week);
    // Saving the rotation start is an explicit request to recalculate this week's
    // rotation. Previously persisted assignments otherwise masked the new offset.
    if (payload.Redistribute && existingAssignments.Count > 0)
    {
        foreach (var groupNumber in existingAssignments.Keys.ToArray())
            await DeleteWeekAssignmentAsync(connection, transaction, week, groupNumber);
        existingAssignments.Clear();
    }
    if (existingAssignments.Count == 0)
    {
        var assignment = Assignments(groups, servants, week, rotationStart);
        foreach (var item in assignment)
        {
            await UpsertAssignmentAsync(connection, transaction, week, item.Key, item.Value);
        }
    }
    else
    {
        var duplicateGroups = existingAssignments
            .GroupBy(item => CanonicalServantName(item.Value), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .SelectMany(group =>
            {
                var ordered = group.OrderBy(item => item.Value == group.Key ? 0 : 1)
                    .ThenBy(item => groups.IndexOf(item.Key))
                    .ToArray();
                return ordered.Skip(1);
            })
            .ToArray();
        var activeGroups = existingAssignments
            .Where(item => !duplicateGroups.Any(duplicate => duplicate.Key == item.Key))
            .Select(item => item.Key)
            .ToList();
        foreach (var duplicateGroup in duplicateGroups)
        {
            if (activeGroups.Count > 0)
                await RedistributeGroupMembersAsync(connection, transaction, duplicateGroup.Key, activeGroups, week);
            await DeleteWeekAssignmentAsync(connection, transaction, week, duplicateGroup.Key);
            existingAssignments.Remove(duplicateGroup.Key);
        }

        var removedGroups = existingAssignments.Where(item => !servants.Contains(CanonicalServantName(item.Value), StringComparer.Ordinal)).ToArray();
        var destinationGroups = existingAssignments
            .Where(item => servants.Contains(CanonicalServantName(item.Value), StringComparer.Ordinal))
            .Select(item => item.Key)
            .ToList();

        if (removedGroups.Length > 0 && destinationGroups.Count > 0)
        {
            var destinationServants = destinationGroups.ToDictionary(group => group, group => existingAssignments[group], StringComparer.Ordinal);
            foreach (var removedGroup in removedGroups)
            {
                await RedistributeAllGroupMembersAsync(connection, transaction, removedGroup.Key, destinationGroups);
                await DeleteWeekAssignmentAsync(connection, transaction, week, removedGroup.Key);
                existingAssignments.Remove(removedGroup.Key);
            }
        }

        var assignedServants = new HashSet<string>(existingAssignments.Values.Select(CanonicalServantName), StringComparer.Ordinal);
        var emptyGroups = groups.Where(group => !existingAssignments.ContainsKey(group)).ToList();
        foreach (var servant in servants.Where(name => !assignedServants.Contains(name)))
        {
            if (emptyGroups.Count == 0) break;
            var groupNumber = emptyGroups[0];
            emptyGroups.RemoveAt(0);
            await UpsertAssignmentAsync(connection, transaction, week, groupNumber, servant);
            existingAssignments[groupNumber] = servant;
        }
    }

    // Only an explicit distribution save may move uncalled boys. A normal
    // group/save action must never rebalance unrelated groups.
    if (payload.Redistribute)
        await BalanceUncalledMembersAsync(connection, transaction, week, existingAssignments.Keys.ToArray());
    // Persist every displayed weekly assignment before writing call records.
    // Auto-assigned groups must still carry their servant into call_records.
    var displayedAssignments = Assignments(groups, servants, week, rotationStart);
    foreach (var item in displayedAssignments)
    {
        if (!existingAssignments.ContainsKey(item.Key))
        {
            await UpsertAssignmentAsync(connection, transaction, week, item.Key, item.Value);
            existingAssignments[item.Key] = item.Value;
        }
    }

    await SetSetting(connection, transaction, "rotationStart", rotationStart.ToString("yyyy-MM-dd"));
    await SetSetting(connection, transaction, "callSelectedServants", servants);

    var checks = payload.Checks ?? new Dictionary<string, bool>();
    if (checks.Keys.Any(k => !int.TryParse(k, out _))) return Results.BadRequest(new { error = "معرفات الاتصالات غير صالحة" });
    await using (var deleteCalls = new NpgsqlCommand("delete from call_records where week_start=$1 and person_id in (select p.id from people p join jsonb_each_text($2::jsonb) checks on checks.key::integer=p.record_key where p.is_active=true and p.role='boy' and checks.value='false')", connection, transaction))
    {
        deleteCalls.Parameters.AddWithValue(week);
        deleteCalls.Parameters.AddWithValue(JsonSerializer.Serialize(checks));
        await deleteCalls.ExecuteNonQueryAsync();
    }
    await using (var saveCalls = new NpgsqlCommand("insert into call_records(person_id,week_start,servant) select p.id,$1,coalesce(a.servant,'') from people p join jsonb_each_text($2::jsonb) checks on checks.key::integer=p.record_key left join call_assignments a on a.week_start=$1 and a.group_number=p.group_number where checks.value='true' and p.is_active=true and p.role='boy' on conflict (person_id,week_start) do nothing", connection, transaction))
    {
        saveCalls.Parameters.AddWithValue(week);
        saveCalls.Parameters.AddWithValue(JsonSerializer.Serialize(checks));
        await saveCalls.ExecuteNonQueryAsync();
    }
    // Ordinary saves rebalance only when a listed servant has nobody to call.
    var assignedGroups = existingAssignments.Keys.ToArray();
    await using (var emptyCommand = new NpgsqlCommand(
        @"select count(*) from groups g
          where g.number=any($1)
            and not exists (
              select 1 from people p
              where p.group_number=g.number and p.is_active=true and p.role='boy'
            )", connection, transaction))
    {
        emptyCommand.Parameters.AddWithValue(assignedGroups);
        if ((long)(await emptyCommand.ExecuteScalarAsync() ?? 0L) > 0)
            await BalanceUncalledMembersAsync(connection, transaction, week, assignedGroups);
    }
    await transaction.CommitAsync();
    return Results.Ok(await BuildState(db, "call", null, null));
});

app.Run();

record Person(long Id, int RecordKey, string Name, string Note, string Phone1, string Phone2, string Group, string Address, string Role, string PhotoUrl, string QrToken, string? BirthDate, bool OutOfArea);
record Group(string Number, int Members, int[] RecordKeys);
record VisitSave(string Date, Dictionary<string, bool>? Checks);
record CallSave(string? RotationStart, string[]? Servants, Dictionary<string, bool>? Checks, bool Redistribute = false);
record PersonInput(string Name, string? Group, string? Phone1, string? Phone2, string? Address, string? Note, string? Role, string? PhotoUrl, string? BirthDate, bool? OutOfArea = null);
record PhotoInput(string PhotoUrl);
record AttendanceSave(string Type, string Date, Dictionary<string, bool>? Checks, Dictionary<string, string>? Statuses);
record HistoryEntrySave(string Date, string Kind, bool Value);
record EvaluationSave(string Date, Dictionary<string, int>? Scores);
record AttendanceCommentSave(string Type, string Date, int RecordKey, string Comment);
record FollowUpNoteSave(long PersonId, string? Servant, string Type, string Date, string Note);
record FollowUpRequestSave(string Type, string? Message);
record WhatsAppTemplateSave(string? Message);
record NotificationBroadcast(string? Title, string? Body, string? Audience, string? Group, long[]? PersonIds);
record LearningItemSave(string Date, string Category, string Title, string Url, string? Description, string? BackgroundUrl, List<LearningResourceLink>? Links);
record LearningResourceLink(string Label, string Url);
record BookSave(string Title, string Url, string? CoverUrl, string? Description);
record BibleVideoSave(string Category, string Title, string Url, string? Description, string? ThumbnailUrl);
record MoveContentRequest(string Direction);
record MassScheduleSave(string Date, string Time, string Location);
record FollowUpRequestStatus(string Status);
record PublicAttendanceItem(string Type, string Date, string RecordedAt, string Comment, string? Status);
record ServantUnlockRequest(string? Password);
