import { useCallback, useEffect, useState } from "react";
import { ChevronRight, LoaderCircle, RefreshCw } from "lucide-react";
import "./reading.css";

const num = (value) => String(Number(value || 0));

// سجل القراءة: مين قرأ في المدة اللي تختارها، وكم إصحاح حل، وكم إجابة صح من كام، والدرجات.
export default function ReadingLogPage({ request, onBack }) {
  const [data, setData] = useState(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [days, setDays] = useState(30);

  const load = useCallback(async () => {
    setBusy(true);
    setError("");
    try {
      setData(await request(`/api/reading-quiz/history?days=${days}`));
    } catch (loadError) {
      setError(loadError.message || "تعذر تحميل سجل القراءة");
    } finally {
      setBusy(false);
    }
  }, [request, days]);

  useEffect(() => {
    load();
  }, [load]);

  const people = data?.people || [];
  const servants = data?.servants || [];
  const attempts = data?.attempts || [];

  return (
    <section className="rf-page">
      <header className="section-title-row">
        <div>
          <p className="section-kicker">متابعة الأولاد</p>
          <h1>سجل القراءة</h1>
          <p>
            مين قرأ، وكم إصحاح حل، وكم إجابة صح من كام، والدرجات. الخدام عندهم سجل لوحده برصيدهم
            الخاص، ونقطهم ما بتدخلش جدول الترتيب.
          </p>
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

      <div className="rq-history">
        <div className="rq-history-head">
          <label className="rq-count">
            آخر
            <select
              value={days}
              aria-label="مدة السجل"
              onChange={(event) => setDays(Number(event.target.value))}
            >
              {[7, 14, 30, 90].map((value) => (
                <option key={value} value={value}>
                  {num(value)} يوم
                </option>
              ))}
            </select>
          </label>
        </div>

        {!data ? (
          <p className="rq-note">{busy ? "جاري تحميل السجل…" : "مفيش بيانات لسه."}</p>
        ) : !people.length && !servants.length ? (
          <p className="rq-note">مفيش قراءة في المدة دي لسه.</p>
        ) : (
          <>
            <h3 className="rq-history-title">الأولاد</h3>
            {people.length ? (
              <div className="rq-history-table">
                <table>
                  <thead>
                    <tr>
                      <th>الاسم</th>
                      <th>إصحاحات</th>
                      <th>إجابات صح</th>
                      <th>من كام</th>
                      <th>النقط</th>
                      <th>آخر قراءة</th>
                    </tr>
                  </thead>
                  <tbody>
                    {people.map((person) => (
                      <tr key={`kid-${person.id}`}>
                        <td>
                          <strong>{person.name}</strong>
                          {person.group ? <small>جروب {person.group}</small> : null}
                        </td>
                        <td>{num(person.chapters)}</td>
                        <td>{num(person.correct)}</td>
                        <td>{num(person.total)}</td>
                        <td>
                          <b>{num(person.points)}</b>
                        </td>
                        <td>{person.lastAt || "—"}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            ) : (
              <p className="rq-note">مفيش قراءة من الأولاد في المدة دي.</p>
            )}

            <h3 className="rq-history-title">الخدام</h3>
            {servants.length ? (
              <div className="rq-history-table">
                <table>
                  <thead>
                    <tr>
                      <th>الاسم</th>
                      <th>إصحاحات</th>
                      <th>الرصيد</th>
                      <th>إجابات صح</th>
                      <th>من كام</th>
                      <th>آخر قراءة</th>
                    </tr>
                  </thead>
                  <tbody>
                    {servants.map((person) => (
                      <tr key={`servant-${person.id}`}>
                        <td>
                          <strong>{person.name}</strong>
                          <small>خادم</small>
                        </td>
                        <td>{num(person.chapters)}</td>
                        <td>
                          <b>{num(person.points)}</b> من {num(person.maxPoints)}
                        </td>
                        <td>{num(person.correct)}</td>
                        <td>{num(person.total)}</td>
                        <td>{person.lastAt || "—"}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            ) : (
              <p className="rq-note">مفيش خادم قرأ في المدة دي.</p>
            )}

            {attempts.length > 0 && (
              <>
                <h3 className="rq-history-title">آخر المحاولات</h3>
                <ul className="rq-history-feed">
                  {attempts.slice(0, 40).map((item, index) => (
                    <li key={`${item.name}-${item.book}-${item.chapter}-${index}`}>
                      <span className="rq-history-name">
                        {item.name}
                        {item.role === "servant" ? <em>خادم</em> : null}
                      </span>
                      <span className="rq-history-chapter">{item.label}</span>
                      <span className="rq-history-score">
                        {num(item.correct)} من {num(item.total)} · {num(item.points)} نقطة
                      </span>
                      <span className="rq-history-at">{item.at}</span>
                    </li>
                  ))}
                </ul>
              </>
            )}
          </>
        )}
      </div>
    </section>
  );
}
