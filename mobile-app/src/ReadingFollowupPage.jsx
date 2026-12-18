import { useCallback, useEffect, useMemo, useState } from "react";
import { BookOpenCheck, CheckCircle2, ChevronRight, LoaderCircle, RefreshCw, Search, XCircle } from "lucide-react";
import { filterAndRankPeople } from "./searchUtils.js";
import "./reading.css";

const num = (value) => String(Number(value || 0));

function Stat({ label, value, tone }) {
  return (
    <span className={`rf-stat ${tone || ""}`}>
      <strong>{num(value)}</strong>
      <small>{label}</small>
    </span>
  );
}

// متابعة القراءة: مين من الأولاد قرأ إصحاح النهارده ومين لأ، ومعاه قراية آخر أسبوع.
export default function ReadingFollowupPage({ request, onBack }) {
  const [data, setData] = useState(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [query, setQuery] = useState("");
  const [onlyMissing, setOnlyMissing] = useState(false);

  const load = useCallback(async () => {
    setBusy(true);
    setError("");
    try {
      setData(await request("/api/reading-quiz/followup"));
    } catch (loadError) {
      setError(loadError.message || "تعذر تحميل متابعة القراءة");
    } finally {
      setBusy(false);
    }
  }, [request]);

  useEffect(() => {
    load();
  }, [load]);

  const kids = data?.kids || [];
  const rows = useMemo(() => {
    const scoped = onlyMissing ? kids.filter((kid) => !kid.readToday) : kids;
    return filterAndRankPeople(scoped, query);
  }, [kids, onlyMissing, query]);

  return (
    <section className="rf-page">
      <header className="section-title-row">
        <div>
          <p className="section-kicker">متابعة الأولاد</p>
          <h1>متابعة القراءة</h1>
          <p>مين قرأ إصحاح النهارده ومين لأ، وقريت كام إصحاح في آخر أسبوع.</p>
        </div>
        <div className="rq-plan-actions">
          <button type="button" className="secondary-button" onClick={load} disabled={busy}>
            {busy ? <LoaderCircle size={17} className="spin" /> : <RefreshCw size={17} />} تحديث
          </button>
          <button type="button" className="secondary-button" onClick={onBack}>
            <ChevronRight size={17} /> العودة لإدارة الأسئلة
          </button>
        </div>
      </header>

      {error && <p className="rq-alert error">{error}</p>}

      {data && (
        <div className="rf-plan">
          <span className="rq-plan-icon">
            <BookOpenCheck size={22} />
          </span>
          <div>
            <strong>إصحاح النهارده</strong>
            <p>
              {data.started && data.todayLabel
                ? data.todayLabel
                : "الخطة لسه ما بدأتش أو خلصت. حدّد بداية جديدة من إدارة الأسئلة."}
              {data.paused && " الأسئلة واقفة مؤقتاً دلوقتي."}
            </p>
          </div>
        </div>
      )}

      {data && (
        <div className="rf-summary">
          <Stat label="أولاد في الخورس" value={data.summary.kids} />
          <Stat label="قرأوا النهارده" value={data.summary.readToday} tone="ok" />
          <Stat label="لسه ما قرأوش" value={data.summary.notReadToday} tone="miss" />
          <Stat label="إصحاحات آخر أسبوع" value={data.summary.weekChapters} />
        </div>
      )}

      <div className="rf-controls">
        <label className="rf-search">
          <Search size={17} />
          <input
            type="search"
            value={query}
            onChange={(event) => setQuery(event.target.value)}
            placeholder="ابحث باسم الولد"
            aria-label="ابحث باسم الولد"
          />
        </label>
        <label className="rf-toggle">
          <input
            type="checkbox"
            checked={onlyMissing}
            onChange={(event) => setOnlyMissing(event.target.checked)}
          />
          اللي ما قراش بس
        </label>
        <span className="rf-count">
          {num(rows.length)} من {num(kids.length)}
        </span>
      </div>

      {!data && busy && <p className="reading-hint">جاري التحميل…</p>}

      {data && (
        <div className="rf-table-wrap">
          <table className="rf-table">
            <thead>
              <tr>
                <th>الولد</th>
                <th>النهارده</th>
                <th>آخر أسبوع</th>
                <th>نقط الأسبوع</th>
                <th>آخر قراءة</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((kid) => (
                <tr key={kid.id} className={kid.readToday ? "read" : "not-read"}>
                  <td>
                    <strong>{kid.name}</strong>
                    {kid.group ? <small>جروب {kid.group}</small> : null}
                  </td>
                  <td>
                    {kid.readToday ? (
                      <span className="rf-flag ok">
                        <CheckCircle2 size={16} /> قرأ
                      </span>
                    ) : (
                      <span className="rf-flag miss">
                        <XCircle size={16} /> ما قراش
                      </span>
                    )}
                  </td>
                  <td>{kid.weekChapters ? `${num(kid.weekChapters)} إصحاح` : "—"}</td>
                  <td>{num(kid.weekPoints)}</td>
                  <td>{kid.lastRead || "—"}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {!rows.length && <p className="rf-empty">مفيش ولد بالشكل ده.</p>}
        </div>
      )}
    </section>
  );
}
