import { useCallback, useEffect, useState } from "react";
import { Copy, LoaderCircle } from "lucide-react";

const currentMonth = () => {
  const parts = new Intl.DateTimeFormat("en-CA", {
    timeZone: "Africa/Cairo",
    year: "numeric",
    month: "2-digit",
  }).formatToParts(new Date());
  return `${parts.find((p) => p.type === "year").value}-${parts.find((p) => p.type === "month").value}`;
};

export default function MonthlyReportPage({ request }) {
  const [month, setMonth] = useState(currentMonth());
  const [report, setReport] = useState(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");
  const [copied, setCopied] = useState(false);

  const load = useCallback(async () => {
    if (!/^\d{4}-\d{2}$/.test(month)) return;
    setLoading(true);
    setError("");
    setCopied(false);
    try {
      setReport(await request(`/api/monthly-report?month=${month}`));
    } catch (failure) {
      setReport(null);
      setError(failure?.message || "تعذر تحميل التقرير");
    } finally {
      setLoading(false);
    }
  }, [month, request]);

  useEffect(() => {
    load();
  }, [load]);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(report.text);
      setCopied(true);
    } catch {
      setError("تعذر النسخ. حدد النص وانسخه يدويًا.");
    }
  };

  return (
    <section className="panel monthly-report">
      <h2>التقرير الشهري</h2>
      <p>
        ملخص الحضور والافتقاد لكل مجموعة ولكل خادم. التقرير مبني على الأرقام المسجلة فقط ولا يحتوي على أسماء
        الأولاد.
      </p>
      <label>
        الشهر <input type="month" value={month} onChange={(event) => setMonth(event.target.value)} />
      </label>
      {loading && (
        <p role="status">
          <LoaderCircle size={16} className="spin" /> جارٍ تجهيز التقرير…
        </p>
      )}
      {error && <p role="alert">{error}</p>}
      {report && !loading && (
        <>
          <pre
            className="monthly-report-text"
            style={{ whiteSpace: "pre-wrap", fontFamily: "inherit", lineHeight: 1.8 }}
          >
            {report.text}
          </pre>
          <button type="button" className="secondary-button" onClick={copy}>
            <Copy size={16} /> {copied ? "تم النسخ" : "نسخ التقرير"}
          </button>
        </>
      )}
    </section>
  );
}
