// The New Testament in reading order: one chapter per day, 260 chapters from Matthew 1 to Revelation 22.
internal static class ReadingPlan
{
    internal sealed record Book(int No, string Name, int Chapters);

    internal static readonly Book[] Books =
    [
        new(1, "إنجيل متى", 28), new(2, "إنجيل مرقس", 16), new(3, "إنجيل لوقا", 24), new(4, "إنجيل يوحنا", 21),
        new(5, "أعمال الرسل", 28), new(6, "رسالة رومية", 16), new(7, "رسالة كورنثوس الأولى", 16), new(8, "رسالة كورنثوس الثانية", 13),
        new(9, "رسالة غلاطية", 6), new(10, "رسالة أفسس", 6), new(11, "رسالة فيلبي", 4), new(12, "رسالة كولوسي", 4),
        new(13, "رسالة تسالونيكي الأولى", 5), new(14, "رسالة تسالونيكي الثانية", 3), new(15, "رسالة تيموثاوس الأولى", 6),
        new(16, "رسالة تيموثاوس الثانية", 4), new(17, "رسالة تيطس", 3), new(18, "رسالة فليمون", 1), new(19, "الرسالة إلى العبرانيين", 13),
        new(20, "رسالة يعقوب", 5), new(21, "رسالة بطرس الأولى", 5), new(22, "رسالة بطرس الثانية", 3), new(23, "رسالة يوحنا الأولى", 5),
        new(24, "رسالة يوحنا الثانية", 1), new(25, "رسالة يوحنا الثالثة", 1), new(26, "رسالة يهوذا", 1), new(27, "سفر الرؤيا", 22)
    ];

    internal static int TotalChapters => Books.Sum(book => book.Chapters);

    internal static Book? Find(int bookNo) => bookNo >= 1 && bookNo <= Books.Length ? Books[bookNo - 1] : null;

    internal static bool IsValid(int bookNo, int chapter) => Find(bookNo) is { } book && chapter >= 1 && chapter <= book.Chapters;

    // Day 0 is the plan start date. Returns null once the plan has run out of chapters (or before it starts).
    internal static (Book Book, int Chapter)? ForDay(int day)
    {
        if (day < 0) return null;
        foreach (var book in Books)
        {
            if (day < book.Chapters) return (book, day + 1);
            day -= book.Chapters;
        }
        return null;
    }

    internal static int DayOf(int bookNo, int chapter)
    {
        var day = 0;
        for (var index = 0; index < bookNo - 1; index++) day += Books[index].Chapters;
        return day + chapter - 1;
    }

    // Verses per chapter in plan order (all 260 chapters). Van Dyke numbering, the numbering
    // of the Arabic Bible read in church: verified chapter by chapter against four datasets
    // (two KJV databases, eBible.org's arb-vd USFM, bolls.life's SVD) and wordproject.org's
    // Arabic Van Dyke text. All 260 agree except 1 Timothy 6 and 3 John 1, where editions
    // differ on whether the closing greeting is its own verse; the counts here follow the
    // eBible.org numbering (22 and 15) per the church's decision.
    internal static readonly byte[] VerseCounts =
    [
        25, 23, 17, 25, 48, 34, 29, 34, 38, 42, 30, 50, 58, 36, 39, 28, 27, 35, 30, 34, 46, 46, 39, 51, 46, 75, 66, 20,
        45, 28, 35, 41, 43, 56, 37, 38, 50, 52, 33, 44, 37, 72, 47, 20,
        80, 52, 38, 44, 39, 49, 50, 56, 62, 42, 54, 59, 35, 35, 32, 31, 37, 43, 48, 47, 38, 71, 56, 53,
        51, 25, 36, 54, 47, 71, 53, 59, 41, 42, 57, 50, 38, 31, 27, 33, 26, 40, 42, 31, 25,
        26, 47, 26, 37, 42, 15, 60, 40, 43, 48, 30, 25, 52, 28, 41, 40, 34, 28, 41, 38, 40, 30, 35, 27, 27, 32, 44, 31,
        32, 29, 31, 25, 21, 23, 25, 39, 33, 21, 36, 21, 14, 23, 33, 27,
        31, 16, 23, 21, 13, 20, 40, 13, 27, 33, 34, 31, 13, 40, 58, 24,
        24, 17, 18, 18, 21, 18, 16, 24, 15, 18, 33, 21, 14,
        24, 21, 29, 31, 26, 18,
        23, 22, 21, 32, 33, 24,
        30, 30, 21, 23,
        29, 23, 25, 18,
        10, 20, 13, 18, 28,
        12, 17, 18,
        20, 15, 16, 16, 25, 22,
        18, 26, 17, 22,
        16, 15, 15,
        25,
        14, 18, 19, 16, 14, 20, 28, 13, 28, 39, 40, 29, 25,
        27, 26, 18, 17, 20,
        25, 25, 22, 19, 14,
        21, 22, 18,
        10, 29, 24, 21, 21,
        13,
        15,
        25,
        20, 29, 22, 11, 14, 17, 17, 13, 21, 11, 19, 17, 18, 20, 8, 21, 18, 24, 21, 15, 27, 21
    ];

    internal static int Verses(int bookNo, int chapter) => VerseCounts[DayOf(bookNo, chapter)];

    internal static string Label(Book book, int chapter) => book.Chapters == 1 ? book.Name : $"{book.Name} - الإصحاح {chapter}";
}
