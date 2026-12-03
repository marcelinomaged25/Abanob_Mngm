// سجلّ البانوراما: كل سفر ليه بانوراما بيتسجّل هنا كداتا، مش كود.
// عشان نضيف سفر جديد: ملف داتا جنب matthew.js + سطر import وسطر في PANORAMAS.
import matthew from "./matthew.js";

const PANORAMAS = [matthew];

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
  return { book, chapter };
}
