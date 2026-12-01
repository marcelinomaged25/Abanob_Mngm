import { useCallback, useEffect, useState } from "react";
import { Trash2 } from "lucide-react";

export default function ChatInsightsPanel({ request }) {
  const [data, setData] = useState(null);
  const [error, setError] = useState("");

  const load = useCallback(async () => {
    setError("");
    try {
      setData(await request("/api/chat-insights"));
    } catch (failure) {
      setError(failure?.message || "تعذر تحميل أسئلة الشات");
    }
  }, [request]);

  useEffect(() => {
    load();
  }, [load]);

  const remove = async (id) => {
    try {
      await request(`/api/chat-insights/${id}`, { method: "DELETE" });
      await load();
    } catch (failure) {
      setError(failure?.message || "تعذر الحذف");
    }
  };

  return (
    <section className="panel chat-insights">
      <h2>أسئلة لم يجد الشات لها إجابة</h2>
      <p>
        الأسئلة المحفوظة هنا بدون أي بيانات عن الطفل أو الجهاز. الأرقام والإيميلات داخل النص بتتخفى تلقائيًا.
      </p>
      {error && <p role="alert">{error}</p>}
      {data && (
        <>
          {data.questions.length === 0 && <p>لا توجد أسئلة مرفوضة حتى الآن.</p>}
          <ul>
            {data.questions.map((item) => (
              <li key={item.id}>
                <strong>{item.question}</strong> ({item.times} مرة)
                {item.matchingSources.length > 0 ? (
                  <div>قد تكون الإجابة في: {item.matchingSources.join("، ")}. راجع الصفحات المفهرسة.</div>
                ) : (
                  <div>لا يوجد كتاب بعنوان قريب من السؤال. ربما ينقص مصدر.</div>
                )}
                <button type="button" className="secondary-button" onClick={() => remove(item.id)}>
                  <Trash2 size={14} /> حذف
                </button>
              </li>
            ))}
          </ul>
          {data.categoriesWithoutSources.length > 0 && (
            <p>أقسام بدون مصادر جاهزة: {data.categoriesWithoutSources.join("، ")}</p>
          )}
          {data.sourcesWithMissingPages.length > 0 && (
            <div>
              <h3>صفحات فشلت فهرستها</h3>
              <ul>
                {data.sourcesWithMissingPages.map((source) => (
                  <li key={source.title}>
                    {source.title}: صفحات {source.failedPages.join("، ")}
                  </li>
                ))}
              </ul>
            </div>
          )}
          {data.suggestedQuestions.length > 0 && (
            <div>
              <h3>أسئلة مقترحة للأولاد</h3>
              <ul>
                {data.suggestedQuestions.map((item) => (
                  <li key={item.question}>
                    {item.question} <small>({item.category})</small>
                  </li>
                ))}
              </ul>
            </div>
          )}
        </>
      )}
    </section>
  );
}
