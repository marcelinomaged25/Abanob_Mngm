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

    internal static string Label(Book book, int chapter) => book.Chapters == 1 ? book.Name : $"{book.Name} - الإصحاح {chapter}";
}
