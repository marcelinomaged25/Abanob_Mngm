// سجلّ البانوراما الخفيف: أسماء الأسفار وعدد إصحاحاتها بس، من غير داتا الخريطة.
// داتا كل سفر بتتحمّل مع مكوّن البانوراما نفسه (React.lazy) عشان صفحة القراءة
// تفتح فورًا وما تستناش الخريطة.
const PANORAMAS = [
  { book: "إنجيل متى", chapters: 28 },
  { book: "إنجيل مرقس", chapters: 16 },
  { book: "إنجيل لوقا", chapters: 24 },
  { book: "إنجيل يوحنا", chapters: 21 },
  { book: "أعمال الرسل", chapters: 28 },
  { book: "رسالة رومية", chapters: 16 },
  { book: "رسالة كورنثوس الأولى", chapters: 16 },
  { book: "رسالة كورنثوس الثانية", chapters: 13 },
  { book: "رسالة غلاطية", chapters: 6 },
  { book: "رسالة أفسس", chapters: 6 },
  { book: "رسالة فيلبي", chapters: 4 },
  { book: "رسالة كولوسي", chapters: 4 },
  { book: "رسالة تسالونيكي الأولى", chapters: 5 },
  { book: "رسالة تسالونيكي الثانية", chapters: 3 },
  { book: "رسالة تيموثاوس الأولى", chapters: 6 },
  { book: "رسالة تيموثاوس الثانية", chapters: 4 },
  { book: "رسالة تيطس", chapters: 3 },
  { book: "رسالة فليمون", chapters: 1 },
  { book: "رسالة يهوذا", chapters: 1 },
  { book: "رسالة يوحنا الثانية", chapters: 1 },
  { book: "رسالة يوحنا الثالثة", chapters: 1 },
  { book: "رسالة بطرس الثانية", chapters: 3 },
  { book: "رسالة يوحنا الأولى", chapters: 5 },
  { book: "رسالة بطرس الأولى", chapters: 5 },
  { book: "رسالة يعقوب", chapters: 5 },
  { book: "الرسالة إلى العبرانيين", chapters: 13 },
  { book: "سفر الرؤيا", chapters: 22 },
];

// عنوان اليوم بيرجع من الـ API بشكل "إنجيل متى - الإصحاح 5"
// (والأسفار أحادية الإصحاح بيرجع اسمها لوحدها).
export function panoramaForLabel(label) {
  if (!label) return null;
  const match = label.match(/^(.+?) - الإصحاح (\d+)$/);
  const bookName = match ? match[1].trim() : label.trim();
  const chapter = match ? Number(match[2]) : 1;
  const book = PANORAMAS.find((entry) => entry.book === bookName);
  if (!book) return null;
  if (!Number.isFinite(chapter) || chapter < 1 || chapter > book.chapters) return null;
  return { bookName: book.book, chapter };
}
