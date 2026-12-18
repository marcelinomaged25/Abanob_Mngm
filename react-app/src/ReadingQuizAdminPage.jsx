import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  BookOpenCheck,
  CalendarDays,
  Check,
  CheckCircle2,
  ChevronRight,
  ClipboardList,
  LoaderCircle,
  Pause,
  Pencil,
  Play,
  Plus,
  Sparkles,
  Star,
  Trash2,
  X,
  XCircle,
} from "lucide-react";
import "./reading.css";

const LETTERS = ["أ", "ب", "ج", "د"];
const STATUS_LABEL = { draft: "مسودة", approved: "معتمد", rejected: "مرفوض" };
const num = (value) => String(Number(value || 0));
const blankQuestion = () => ({
  question: "",
  options: ["", "", "", ""],
  correctIndex: 0,
  points: 1,
  verseRef: "",
});

function QuestionForm({ initial, onSave, onCancel, saving }) {
  const [draft, setDraft] = useState(initial);
  const setOption = (index, value) =>
    setDraft((current) => ({
      ...current,
      options: current.options.map((option, i) => (i === index ? value : option)),
    }));
  return (
    <form
      className="rq-form"
      onSubmit={(event) => {
        event.preventDefault();
        onSave(draft);
      }}
    >
      <label>
        السؤال
        <textarea
          value={draft.question}
          rows={2}
          maxLength={400}
          required
          onChange={(event) => setDraft({ ...draft, question: event.target.value })}
        />
      </label>
      <div className="rq-form-options">
        {draft.options.map((option, index) => (
          <label key={index} className={draft.correctIndex === index ? "correct" : ""}>
            <span className="rq-letter">{LETTERS[index]}</span>
            <input
              value={option}
              maxLength={200}
              required
              onChange={(event) => setOption(index, event.target.value)}
              aria-label={`الاختيار ${LETTERS[index]}`}
            />
            <input
              type="radio"
              name="correct"
              checked={draft.correctIndex === index}
              onChange={() => setDraft({ ...draft, correctIndex: index })}
              aria-label={`الإجابة الصحيحة ${LETTERS[index]}`}
              title="الإجابة الصحيحة"
            />
          </label>
        ))}
      </div>
      <div className="rq-form-row">
        <label>
          درجة السؤال
          <select
            value={draft.points}
            onChange={(event) => setDraft({ ...draft, points: Number(event.target.value) })}
          >
            {Array.from({ length: 10 }, (_, i) => i + 1).map((value) => (
              <option key={value} value={value}>
                {num(value)}
              </option>
            ))}
          </select>
        </label>
        <label>
          الآية (اختياري)
          <input
            value={draft.verseRef}
            maxLength={40}
            placeholder="مثال: ١٣-١٧"
            onChange={(event) => setDraft({ ...draft, verseRef: event.target.value })}
          />
        </label>
      </div>
      <p className="rq-note">علّم دايرة الإجابة الصحيحة. بعد الحفظ السؤال بيرجع مسودة لحد ما تعتمده.</p>
      <div className="rq-form-actions">
        <button type="submit" className="reading-primary" disabled={saving}>
          {saving ? <LoaderCircle size={17} className="spin" /> : <Check size={17} />} حفظ
        </button>
        <button type="button" className="reading-ghost" onClick={onCancel}>
          إلغاء
        </button>
      </div>
    </form>
  );
}

export default function ReadingQuizAdminPage({ request, onBack, onOpenFollowup, onOpenLog }) {
  const [overview, setOverview] = useState(null);
  const [book, setBook] = useState(1);
  const [chapter, setChapter] = useState(1);
  const [questions, setQuestions] = useState([]);
  const [startDate, setStartDate] = useState("");
  const [startBook, setStartBook] = useState(1);
  const [startChapter, setStartChapter] = useState(1);
  const [busy, setBusy] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [editing, setEditing] = useState(null);
  const [genCount, setGenCount] = useState(5);
  const [autoOn, setAutoOn] = useState(true);
  const [autoCount, setAutoCount] = useState(5);
  // The plan form initializes from the server once; later reloads must not wipe edits in progress.
  const planInit = useRef(false);

  const loadOverview = useCallback(async () => {
    const body = await request("/api/reading-quiz/overview");
    setOverview(body);
    if (!planInit.current) {
      planInit.current = true;
      setStartDate(body.startDate || "");
      if (body.startBook) setStartBook(body.startBook);
      if (body.startChapter) setStartChapter(body.startChapter);
      setAutoOn(body.autoGenerate !== false);
      if (body.autoCount) setAutoCount(body.autoCount);
    }
  }, [request]);

  const loadQuestions = useCallback(async () => {
    setQuestions(await request(`/api/reading-quiz/questions?book=${book}&chapter=${chapter}`));
  }, [request, book, chapter]);

  useEffect(() => {
    loadOverview().catch((loadError) => setError(loadError.message));
  }, [loadOverview]);
  useEffect(() => {
    setEditing(null);
    loadQuestions().catch((loadError) => setError(loadError.message));
  }, [loadQuestions]);
  const countsFor = useMemo(() => {
    const map = new Map();
    (overview?.counts || []).forEach((item) => map.set(`${item.book}-${item.chapter}`, item));
    return map;
  }, [overview]);
  const bookInfo = overview?.books.find((item) => item.no === book);

  async function run(label, action, success) {
    setBusy(label);
    setError("");
    setNotice("");
    try {
      await action();
      if (success) setNotice(success);
      await Promise.all([loadOverview(), loadQuestions()]);
    } catch (actionError) {
      setError(actionError.message || "حصلت مشكلة");
    } finally {
      setBusy("");
    }
  }

  const savePlan = () =>
    run(
      "plan",
      () =>
        request("/api/reading-quiz/plan", {
          method: "PUT",
          body: JSON.stringify({ startDate, book: startBook, chapter: startChapter }),
        }),
      "تم حفظ بداية خطة القراءة",
    );
  const togglePause = () =>
    run(
      "pause",
      () => request(`/api/reading-quiz/plan/${overview?.paused ? "resume" : "pause"}`, { method: "POST" }),
      overview?.paused ? "الأسئلة رجعت شغالة" : "الأسئلة واقفة مؤقتاً",
    );
  const cancelCompetition = () => {
    const attempts = Number(overview?.attempts || 0);
    const points = Number(overview?.attemptPoints || 0);
    const lines = [
      "إلغاء المسابقة الحالية والبدء من جديد؟",
      "",
      "اللي هيحصل بالظبط:",
      "• خطة القراءة الحالية (البداية والتاريخ) هتتلغي.",
      attempts > 0
        ? `• ${num(attempts)} محاولة أسئلة هتتمسح، و${num(points)} نقطة هتتشال من دوري أبانوب.`
        : "• مفيش محاولات لسه، فمفيش نقط هتتشال من الدوري.",
      "• بوابة عد الآيات هتتراجع من الأول لكل ولد.",
      "• الأسئلة المعتمدة والمسودات بتفضل موجودة زي ما هي.",
      "",
      "بعد الإلغاء الأولاد هيشوفوا «المسابقة هتبدأ قريب» لحد ما تحفظ بداية جديدة.",
      "متأكد إنك عايز تكمل؟",
    ];
    if (!window.confirm(lines.join("\n"))) return;
    run(
      "cancel",
      () => request("/api/reading-quiz/plan/cancel", { method: "POST" }),
      "اتلغت المسابقة. حدد بداية جديدة وقت ما تكون جاهز.",
    );
  };
  const saveAuto = () =>
    run(
      "auto",
      () =>
        request("/api/reading-quiz/auto-settings", {
          method: "PUT",
          body: JSON.stringify({ enabled: autoOn, count: autoCount }),
        }),
      autoOn ? "التوليد التلقائي شغال" : "التوليد التلقائي متوقف",
    );
  const generate = () =>
    run(
      "generate",
      () =>
        request("/api/reading-quiz/generate", {
          method: "POST",
          body: JSON.stringify({ book, chapter, count: genCount }),
          timeoutMs: 120000,
        }),
      "تم توليد المسودات. راجعها واعتمد المناسب.",
    );
  const setStatus = (id, status) =>
    run(`s${id}`, () =>
      request(`/api/reading-quiz/questions/${id}/status`, {
        method: "POST",
        body: JSON.stringify({ status }),
      }),
    );
  const approveAll = () =>
    run(
      "all",
      () =>
        request("/api/reading-quiz/approve-chapter", {
          method: "POST",
          body: JSON.stringify({ book, chapter }),
        }),
      "تم اعتماد كل المسودات",
    );
  const remove = (item) => {
    if (!window.confirm("حذف السؤال ده؟")) return;
    run(`d${item.id}`, () => request(`/api/reading-quiz/questions/${item.id}`, { method: "DELETE" }));
  };
  const saveQuestion = (draft) =>
    run(
      "save",
      async () => {
        const body = JSON.stringify({ ...draft, book, chapter });
        if (editing === "new") await request("/api/reading-quiz/questions", { method: "POST", body });
        else await request(`/api/reading-quiz/questions/${editing}`, { method: "PUT", body });
        setEditing(null);
      },
      "تم حفظ السؤال كمسودة",
    );

  const drafts = questions.filter((item) => item.status === "draft").length;
  const approved = questions.filter((item) => item.status === "approved");
  const approvedPoints = approved.reduce((sum, item) => sum + item.points, 0);

  return (
    <section className="rq-admin">
      <header className="section-title-row">
        <div>
          <p className="section-kicker">إدارة الأنشطة</p>
          <h1>إدارة الأسئلة</h1>
          <p>الذكاء الاصطناعي يولّد مسودات أسئلة لكل إصحاح، وأنت تراجع وتعتمد قبل ما تظهر للأولاد.</p>
        </div>
        <div className="rq-plan-actions">
          <button type="button" className="secondary-button" onClick={onOpenFollowup}>
            <BookOpenCheck size={17} /> متابعة القراءة
          </button>
          <button type="button" className="secondary-button" onClick={onOpenLog}>
            <ClipboardList size={17} /> سجل القراءة
          </button>
          <button type="button" className="secondary-button" onClick={onBack}>
            <ChevronRight size={17} /> العودة لإدارة الأنشطة
          </button>
        </div>
      </header>

      {error && <p className="rq-alert error">{error}</p>}
      {notice && <p className="rq-alert ok">{notice}</p>}

      <div className="rq-plan">
        <span className="rq-plan-icon">
          <CalendarDays size={22} />
        </span>
        <div className="rq-plan-body">
          <strong>بداية القراءة اليومية</strong>
          <p>
            الإصحاح اللي بتختاره يظهر في التاريخ ده، وبعده إصحاح جديد كل يوم بالترتيب لحد آخر العهد
            الجديد.
            {!overview?.startDate && " لحد ما تحدد البداية، الأولاد مش هيشوفوا حاجة."}
            {overview?.paused && ` الأسئلة واقفة مؤقتاً من يوم ${overview.pausedSince}، والأيام مش بتتحسب لحد الاستئناف.`}
          </p>
          <div className="rq-plan-controls">
            <label>
              السفر
              <select
                value={startBook}
                onChange={(event) => {
                  setStartBook(Number(event.target.value));
                  setStartChapter(1);
                }}
                aria-label="سفر البداية"
              >
                {(overview?.books || []).map((item) => (
                  <option key={item.no} value={item.no}>
                    {item.name}
                  </option>
                ))}
              </select>
            </label>
            <label>
              الإصحاح
              <select
                value={startChapter}
                onChange={(event) => setStartChapter(Number(event.target.value))}
                aria-label="إصحاح البداية"
              >
                {Array.from(
                  { length: (overview?.books || []).find((item) => item.no === startBook)?.chapters || 1 },
                  (_, index) => index + 1,
                ).map((value) => (
                  <option key={value} value={value}>
                    {num(value)}
                  </option>
                ))}
              </select>
            </label>
            <label>
              التاريخ
              <input
                type="date"
                value={startDate}
                onChange={(event) => setStartDate(event.target.value)}
                aria-label="تاريخ بداية القراءة"
              />
            </label>
          </div>
        </div>
        <div className="rq-plan-actions">
          <button
            type="button"
            className="reading-primary"
            disabled={!startDate || busy === "plan"}
            onClick={savePlan}
          >
            {busy === "plan" ? <LoaderCircle size={17} className="spin" /> : <Check size={17} />} حفظ
          </button>
          <button
            type="button"
            className={`reading-ghost ${overview?.paused ? "resume" : ""}`}
            disabled={!overview?.startDate || busy === "pause"}
            onClick={togglePause}
          >
            {busy === "pause" ? (
              <LoaderCircle size={17} className="spin" />
            ) : overview?.paused ? (
              <Play size={17} />
            ) : (
              <Pause size={17} />
            )}
            {overview?.paused ? "استئناف" : "إيقاف مؤقت"}
          </button>
          <button
            type="button"
            className="reading-ghost rq-cancel"
            disabled={!overview?.startDate || busy === "cancel"}
            onClick={cancelCompetition}
          >
            {busy === "cancel" ? <LoaderCircle size={17} className="spin" /> : <Trash2 size={17} />}
            إلغاء المسابقة
          </button>
        </div>
      </div>

      <div className="rq-auto">
        <span className="rq-plan-icon">
          <Sparkles size={22} />
        </span>
        <div className="rq-auto-text">
          <strong>التوليد التلقائي للأسئلة</strong>
          <p>
            لو إصحاح اليوم مفيهوش أسئلة معتمدة، النظام بيولّدها ويعتمدها لوحده أول ما ولد يفتح اليوم،
            عشان مفيش يوم يعدي من غير أسئلة. الأسئلة التلقائية بتاخد علامة «تلقائي» وتقدر تعدّلها أو
            ترفضها في أي وقت.
          </p>
        </div>
        <div className="rq-auto-controls">
          <label className="rq-switch">
            <input
              type="checkbox"
              checked={autoOn}
              onChange={(event) => setAutoOn(event.target.checked)}
            />
            <span aria-hidden="true" />
            <b>{autoOn ? "شغال" : "متوقف"}</b>
          </label>
          <label className="rq-count">
            عدد الأسئلة
            <select
              value={autoCount}
              disabled={!autoOn}
              onChange={(event) => setAutoCount(Number(event.target.value))}
            >
              {[3, 4, 5, 6, 7, 8, 9, 10, 12, 15].map((value) => (
                <option key={value} value={value}>
                  {num(value)}
                </option>
              ))}
            </select>
          </label>
          <button
            type="button"
            className="reading-primary"
            disabled={busy === "auto"}
            onClick={saveAuto}
          >
            {busy === "auto" ? <LoaderCircle size={17} className="spin" /> : <Check size={17} />} حفظ
          </button>
        </div>
      </div>

      <div className="rq-layout">
        <aside className="rq-picker">
          <label>
            السفر
            <select
              value={book}
              onChange={(event) => {
                setBook(Number(event.target.value));
                setChapter(1);
              }}
            >
              {(overview?.books || []).map((item) => (
                <option key={item.no} value={item.no}>
                  {item.name}
                </option>
              ))}
            </select>
          </label>
          <p className="rq-legend">
            <i className="approved" /> معتمد <i className="draft" /> مسودة <i /> مفيش
          </p>
          <div className="rq-chapters">
            {Array.from({ length: bookInfo?.chapters || 0 }, (_, i) => i + 1).map((value) => {
              const info = countsFor.get(`${book}-${value}`);
              const tone = info?.approved ? "approved" : info?.draft ? "draft" : "";
              return (
                <button
                  type="button"
                  key={value}
                  className={`${tone} ${chapter === value ? "active" : ""}`}
                  onClick={() => setChapter(value)}
                  aria-label={`إصحاح ${value}`}
                >
                  {num(value)}
                </button>
              );
            })}
          </div>
        </aside>

        <div className="rq-panel">
          <div className="rq-panel-head">
            <div>
              <h2>
                {bookInfo?.name} - الإصحاح {num(chapter)}
              </h2>
              <p>
                {num(approved.length)} معتمد ({num(approvedPoints)} نقطة) · {num(drafts)} مسودة
              </p>
            </div>
            <div className="rq-panel-actions">
              <label className="rq-count">
                عدد الأسئلة
                <select value={genCount} onChange={(event) => setGenCount(Number(event.target.value))}>
                  {[3, 4, 5, 6, 7, 8, 9, 10, 12, 15].map((value) => (
                    <option key={value} value={value}>
                      {num(value)}
                    </option>
                  ))}
                </select>
              </label>
              <button
                type="button"
                className="reading-primary"
                disabled={busy === "generate"}
                onClick={generate}
              >
                {busy === "generate" ? <LoaderCircle size={17} className="spin" /> : <Sparkles size={17} />}
                {questions.length ? "ولّد مسودات جديدة" : "ولّد أسئلة بالذكاء الاصطناعي"}
              </button>
              {drafts > 0 && (
                <button
                  type="button"
                  className="reading-ghost"
                  disabled={busy === "all"}
                  onClick={approveAll}
                >
                  <CheckCircle2 size={17} /> اعتماد كل المسودات
                </button>
              )}
              <button type="button" className="reading-ghost" onClick={() => setEditing("new")}>
                <Plus size={17} /> سؤال يدوي
              </button>
            </div>
          </div>
          {busy === "generate" && <p className="rq-note">جاري التوليد، ممكن ياخد دقيقة…</p>}
          {drafts > 0 && (
            <p className="rq-note">التوليد الجديد بيستبدل المسودات بس. المعتمد والمرفوض بيفضلوا زي ما هم.</p>
          )}

          {editing === "new" && (
            <QuestionForm
              initial={blankQuestion()}
              saving={busy === "save"}
              onSave={saveQuestion}
              onCancel={() => setEditing(null)}
            />
          )}

          {!questions.length && editing !== "new" && (
            <div className="rq-empty">
              <Sparkles size={28} />
              <strong>مفيش أسئلة للإصحاح ده لسه</strong>
              <span>دوس «ولّد أسئلة» عشان تحصل على {num(genCount)} مسودات تراجعها.</span>
            </div>
          )}

          <ol className="rq-list">
            {questions.map((item, index) =>
              editing === item.id ? (
                <li key={item.id}>
                  <QuestionForm
                    initial={{
                      question: item.question,
                      options: item.options,
                      correctIndex: item.correctIndex,
                      points: item.points,
                      verseRef: item.verseRef,
                    }}
                    saving={busy === "save"}
                    onSave={saveQuestion}
                    onCancel={() => setEditing(null)}
                  />
                </li>
              ) : (
                <li key={item.id} className={`rq-item ${item.status}`}>
                  <div className="rq-item-head">
                    <span className={`rq-status ${item.status}`}>{STATUS_LABEL[item.status]}</span>
                    {item.autoGenerated && <span className="rq-status auto">تلقائي</span>}
                    <span className="rq-pts">
                      <Star size={14} /> {num(item.points)}
                    </span>
                    {item.verseRef && <span className="rq-verse">آية {item.verseRef}</span>}
                  </div>
                  <h3>
                    {num(index + 1)}. {item.question}
                  </h3>
                  <ul className="rq-options">
                    {item.options.map((option, optionIndex) => (
                      <li key={optionIndex} className={optionIndex === item.correctIndex ? "correct" : ""}>
                        <b>{LETTERS[optionIndex]}</b> {option}
                        {optionIndex === item.correctIndex && <CheckCircle2 size={16} />}
                      </li>
                    ))}
                  </ul>
                  <div className="rq-item-actions">
                    {item.status !== "approved" && (
                      <button
                        type="button"
                        className="rq-approve"
                        disabled={busy === `s${item.id}`}
                        onClick={() => setStatus(item.id, "approved")}
                      >
                        <Check size={16} /> اعتماد
                      </button>
                    )}
                    {item.status !== "rejected" && (
                      <button
                        type="button"
                        className="rq-reject"
                        disabled={busy === `s${item.id}`}
                        onClick={() => setStatus(item.id, "rejected")}
                      >
                        <X size={16} /> رفض
                      </button>
                    )}
                    {item.status === "rejected" && (
                      <button
                        type="button"
                        className="reading-ghost"
                        onClick={() => setStatus(item.id, "draft")}
                      >
                        <XCircle size={16} /> رجّعه مسودة
                      </button>
                    )}
                    <button type="button" className="reading-ghost" onClick={() => setEditing(item.id)}>
                      <Pencil size={16} /> تعديل
                    </button>
                    <button type="button" className="rq-delete" onClick={() => remove(item)} aria-label="حذف">
                      <Trash2 size={16} />
                    </button>
                  </div>
                </li>
              ),
            )}
          </ol>
        </div>
      </div>
    </section>
  );
}
