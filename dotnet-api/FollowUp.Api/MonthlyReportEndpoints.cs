using System.Globalization;
using System.Text;
using Npgsql;

internal sealed record GroupMonthStats(string Group, int Boys, int ChoirSessions, int ChoirPresent, int OnTime, int Late, int MassSessions, int MassPresent, int Visits, int Calls);
internal sealed record ServantMonthStats(string Servant, int Calls, int VisitNotes, int CallNotes);

internal static class MonthlyReportEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        // Inherits the header-authenticated servant API group. Names of children never appear in the report.
        api.MapGet("/monthly-report", async (string? month, NpgsqlDataSource db, CancellationToken ct) =>
        {
            if (!TryParseMonth(month, out var start)) return Results.BadRequest(new { error = "month must look like 2026-10" });
            var end = start.AddMonths(1);
            var groups = await GroupsAsync(db, start, end, ct);
            var servants = await ServantsAsync(db, start, end, ct);
            return Results.Ok(new { month = start.ToString("yyyy-MM", CultureInfo.InvariantCulture), groups, servants, text = BuildText(start, groups, servants) });
        });
    }

    internal static bool TryParseMonth(string? value, out DateOnly start)
    {
        start = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return DateOnly.TryParseExact(value.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out start);
    }

    private static async Task<List<GroupMonthStats>> GroupsAsync(NpgsqlDataSource db, DateOnly start, DateOnly end, CancellationToken ct)
    {
        const string sql = """
            select g.number,
              (select count(*) from people p where p.group_number=g.number and p.role='boy' and p.is_active)::int,
              (select count(distinct a.attendance_date) from attendance_records a join people p on p.id=a.person_id where p.group_number=g.number and a.attendance_type='choir' and a.attendance_date>=$1 and a.attendance_date<$2)::int,
              (select count(*) from attendance_records a join people p on p.id=a.person_id where p.group_number=g.number and a.attendance_type='choir' and a.attendance_date>=$1 and a.attendance_date<$2)::int,
              (select count(*) from attendance_records a join people p on p.id=a.person_id where p.group_number=g.number and a.attendance_type='choir' and a.status='on_time' and a.attendance_date>=$1 and a.attendance_date<$2)::int,
              (select count(*) from attendance_records a join people p on p.id=a.person_id where p.group_number=g.number and a.attendance_type='choir' and a.status='late' and a.attendance_date>=$1 and a.attendance_date<$2)::int,
              (select count(distinct a.attendance_date) from attendance_records a join people p on p.id=a.person_id where p.group_number=g.number and a.attendance_type='mass' and a.attendance_date>=$1 and a.attendance_date<$2)::int,
              (select count(*) from attendance_records a join people p on p.id=a.person_id where p.group_number=g.number and a.attendance_type='mass' and a.attendance_date>=$1 and a.attendance_date<$2)::int,
              (select count(*) from visit_records v join people p on p.id=v.person_id where p.group_number=g.number and v.visit_date>=$1 and v.visit_date<$2)::int,
              (select count(*) from call_records c join people p on p.id=c.person_id where p.group_number=g.number and c.week_start>=$1 and c.week_start<$2)::int
            from groups g order by g.display_order
            """;
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(start);
        command.Parameters.AddWithValue(end);
        var list = new List<GroupMonthStats>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(new GroupMonthStats(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9)));
        return list;
    }

    private static async Task<List<ServantMonthStats>> ServantsAsync(NpgsqlDataSource db, DateOnly start, DateOnly end, CancellationToken ct)
    {
        const string sql = """
            select servant, sum(calls)::int, sum(visit_notes)::int, sum(call_notes)::int from (
              select btrim(servant) servant, count(*) calls, 0 visit_notes, 0 call_notes from call_records where week_start>=$1 and week_start<$2 and btrim(servant)<>'' group by 1
              union all
              select btrim(servant), 0, count(*) filter (where note_type='visit'), count(*) filter (where note_type='call') from followup_notes where note_date>=$1 and note_date<$2 and btrim(servant)<>'' group by 1
            ) t group by servant order by sum(calls)+sum(visit_notes) desc, servant
            """;
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(start);
        command.Parameters.AddWithValue(end);
        var list = new List<ServantMonthStats>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(new ServantMonthStats(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3)));
        return list;
    }

    private static readonly string[] Months = ["يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"];

    internal static int Percent(int part, int whole) => whole <= 0 ? 0 : (int)Math.Round(100.0 * part / whole, MidpointRounding.AwayFromZero);

    // Deterministic Arabic text from counts only. No model call, so nothing about the children leaves the server.
    internal static string BuildText(DateOnly start, IReadOnlyList<GroupMonthStats> groups, IReadOnlyList<ServantMonthStats> servants)
    {
        var text = new StringBuilder();
        text.AppendLine($"تقرير شهر {Months[start.Month - 1]} {start.Year}");
        text.AppendLine();
        if (groups.Sum(g => g.ChoirPresent + g.MassPresent + g.Visits + g.Calls) == 0 && servants.Count == 0)
        {
            text.AppendLine("لا توجد بيانات حضور أو افتقاد مسجلة في هذا الشهر.");
            return text.ToString().TrimEnd();
        }
        text.AppendLine("أولًا: الحضور والافتقاد لكل مجموعة");
        foreach (var g in groups)
        {
            text.AppendLine($"مجموعة {g.Group} ({g.Boys} ولد):");
            var choirRate = Percent(g.ChoirPresent, g.Boys * g.ChoirSessions);
            var massRate = Percent(g.MassPresent, g.Boys * g.MassSessions);
            text.AppendLine($"- حضور الخورس: {g.ChoirPresent} حضور في {g.ChoirSessions} اجتماع، بنسبة {choirRate}% (في الميعاد {g.OnTime}، متأخر {g.Late}).");
            text.AppendLine($"- حضور القداس: {g.MassPresent} حضور في {g.MassSessions} قداس، بنسبة {massRate}%.");
            text.AppendLine($"- الافتقاد: {g.Visits} زيارة و{g.Calls} اتصال.");
        }
        text.AppendLine();
        text.AppendLine("ثانيًا: الخدام");
        if (servants.Count == 0) text.AppendLine("لم يتم تسجيل اتصالات أو ملاحظات افتقاد بأسماء الخدام.");
        foreach (var s in servants)
            text.AppendLine($"- {s.Servant}: {s.Calls} اتصال، {s.VisitNotes} ملاحظة زيارة، {s.CallNotes} ملاحظة اتصال.");
        var withData = groups.Where(g => g.Boys > 0 && g.ChoirSessions > 0).ToList();
        if (withData.Count > 1)
        {
            var best = withData.OrderByDescending(g => Percent(g.ChoirPresent, g.Boys * g.ChoirSessions)).First();
            var low = withData.OrderBy(g => Percent(g.ChoirPresent, g.Boys * g.ChoirSessions)).First();
            text.AppendLine();
            text.AppendLine($"ملخص: أعلى حضور في الخورس كان في مجموعة {best.Group} ({Percent(best.ChoirPresent, best.Boys * best.ChoirSessions)}%)، وأقل حضور في مجموعة {low.Group} ({Percent(low.ChoirPresent, low.Boys * low.ChoirSessions)}%) وتحتاج متابعة أكتر.");
        }
        return text.ToString().TrimEnd();
    }
}
