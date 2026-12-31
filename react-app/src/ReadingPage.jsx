import { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  BookOpen,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  LoaderCircle,
  Pause,
  Search,
  Sparkles,
  Star,
  Trophy,
  XCircle,
} from "lucide-react";
import { panoramaForLabel } from "./panorama";

// البانوراما (الخريطة + داتا السفر) بتتحمّل لوحدها بعد ما الصفحة تفتح،
// عشان الصفحة تظهر فورًا والخريطة تنزل بهدوء مكانها.
const PanoramaCard = lazy(() => import("./PanoramaCard.jsx"));

// تأجيل البانوراما: المكوّن (وتنزيل ملفه وحساباته) ميبدأش غير لما مكان الكارت
// يقرب من الشاشة + المتصفح يكون فاضي. قبل كده مكان ثابت بحجم الخريطة.
function DeferredPanorama({ children }) {
  const holderRef = useRef(null);
  const [show, setShow] = useState(false);
  useEffect(() => {
    if (show) return undefined;
    const el = holderRef.current;
    if (!el) return undefined;
    let idleId = 0;
    let timerId = 0;
    const reveal = () => {
      if ("requestIdleCallback" in window) {
        idleId = window.requestIdleCallback(() => setShow(true), { timeout: 2000 });
      } else {
        timerId = window.setTimeout(() => setShow(true), 400);
      }
    };
    const cancel = () => {
      if (idleId && "cancelIdleCallback" in window) window.cancelIdleCallback(idleId);
      if (timerId) window.clearTimeout(timerId);
    };
    if ("IntersectionObserver" in window) {
      const observer = new IntersectionObserver(
        (entries) => {
          if (entries.some((entry) => entry.isIntersecting)) {
            observer.disconnect();
            reveal();
          }
        },
        { rootMargin: "150px 0px" },
      );
      observer.observe(el);
      return () => {
        observer.disconnect();
        cancel();
      };
    }
    reveal();
    return cancel;
  }, [show]);
  if (show) return children;
  return (
    <section ref={holderRef} className="reading-card panorama-card map-lazy" aria-label="الخريطة هتجهز لما توصل لها">
      <div className="map-lazy-box" />
      <p className="map-lazy-text">خريطة السفر هتظهر هنا لما تنزل لها…</p>
    </section>
  );
}
import "./reading.css";

// اسم القارئ مش بيتحفظ في المتصفح: قراءة اليوم بتفتح دايمًا على اختيار الاسم.
// الحالة الوحيدة اللي بتفتح على اسم جاهز هي لينك فيه ?token= (زي لينك تقرير الـQR).
const LEGACY_TOKEN_KEY = "reading-child-token";
const OPTION_LETTERS = ["أ", "ب", "ج", "د"];
const num = (value) => String(Number(value || 0));

function urlToken() {
  return new URLSearchParams(window.location.search).get("token") || "";
}

// بنمسح أي اسم اتخزن من زيارة قديمة، عشان محدش يفتح على اسم حد تاني.
function forgetStoredToken() {
  try {
    localStorage.removeItem(LEGACY_TOKEN_KEY);
    sessionStorage.removeItem(LEGACY_TOKEN_KEY);
  } catch {
    /* التخزين مقفول في المتصفح */
  }
}

function dropUrlToken() {
  const url = new URL(window.location.href);
  if (!url.searchParams.has("token")) return;
  url.searchParams.delete("token");
  window.history.replaceState(null, "", `${url.pathname}${url.search}${url.hash}`);
}

// كتاب مقدس مفتوح مع ورقتين بتتقلب بهدوء من الشمال لليمين (اتجاه العربي)
// وشريط أحمر علامة للقراءة، وكل الحركة GPU-only (transform/opacity) من غير mask أو blur
// عشان يفضل ناعم 60fps على الموبايل والكمبيوتر، ويقف تلقائيًا وقت الكتابة في البحث أو تقليل الحركة.
function BiblePageLines({ short = false }) {
  return (
    <span className="bible-flip-lines" aria-hidden="true">
      <i className="l-1" />
      <i className="l-2" />
      <i className="l-3" />
      <i className="l-4" />
      {!short && <i className="l-5" />}
      {!short && <i className="l-6" />}
    </span>
  );
}

function BibleFlip({ onOpen, paused = false }) {
  return (
    <button
      type="button"
      className={`bible-flip${paused ? " bible-flip--paused" : ""}`}
      onClick={onOpen}
      aria-label="افتح قراءة إنجيل النهارده"
    >
      <span className="bible-flip-stage" aria-hidden="true">
        <span className="bible-flip-glow" />
        <span className="bible-flip-motes">
          <i className="m-1" />
          <i className="m-2" />
          <i className="m-3" />
        </span>
        <span className="bible-flip-shadow" />
        <span className="bible-flip-tilt">
          <span className="bible-flip-cover">
            <span className="bible-flip-cover-trim" />
          </span>
          <span className="bible-flip-stack" />
          <span className="bible-flip-book">
            <span className="bible-flip-page bible-flip-page-left">
              <span className="bible-flip-ornament">✦</span>
              <BiblePageLines />
            </span>
            <span className="bible-flip-page bible-flip-page-right">
              <svg className="bible-flip-cross" viewBox="0 0 24 24" fill="none">
                <path
                  d="M12 3v18M6.5 9.5h11M10.2 3.4h3.6M10.2 20.6h3.6M6.9 7.8v3.4M17.1 7.8v3.4"
                  stroke="currentColor"
                  strokeWidth="1.7"
                  strokeLinecap="round"
                />
              </svg>
              <span className="bible-flip-verse">سِرَاجٌ لِرِجْلِي كَلَامُكَ</span>
              <BiblePageLines short />
            </span>
            <span className="bible-flip-leaf bible-flip-leaf-a">
              <span className="bible-flip-face bible-flip-face-front">
                <span className="bible-flip-ornament">✦</span>
                <BiblePageLines />
              </span>
              <span className="bible-flip-face bible-flip-face-back">
                <BiblePageLines />
              </span>
            </span>
            <span className="bible-flip-leaf bible-flip-leaf-b">
              <span className="bible-flip-face bible-flip-face-front">
                <BiblePageLines />
              </span>
              <span className="bible-flip-face bible-flip-face-back">
                <span className="bible-flip-ornament">✦</span>
                <BiblePageLines />
              </span>
            </span>
            <span className="bible-flip-spine" />
          </span>
          <span className="bible-flip-ribbon" />
        </span>
      </span>
      <span className="bible-flip-caption">
        <strong>اقرأ إصحاح النهارده</strong>
        <small>اكتب اسمك فوق ونفتحه لك</small>
      </span>
    </button>
  );
}

function ChildPicker({ apiUrl, onPick, searchRef, onSearchingChange }) {
  const [query, setQuery] = useState("");
  const [results, setResults] = useState([]);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    const active = query.trim().length > 0;
    onSearchingChange?.(active);
  }, [query, onSearchingChange]);
  useEffect(() => {
    const search = query.trim();
    if (search.length < 2) {
      setResults([]);
      return undefined;
    }
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      setBusy(true);
      try {
        const response = await fetch(`${apiUrl}/api/public/people?query=${encodeURIComponent(search)}&servants=true`, {
          signal: controller.signal,
        });
        setResults(response.ok ? await response.json() : []);
      } catch {
        /* aborted or offline */
      } finally {
        setBusy(false);
      }
    }, 250);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [apiUrl, query]);
  return (
    <section className="reading-card reading-picker">
      <span className="reading-badge">
        <BookOpen size={26} />
      </span>
      <h1>قراءة الإنجيل اليومية</h1>
      <p>اكتب اسمك عشان نفتحلك إصحاح النهارده.</p>
      <label className="reading-search">
        <Search size={19} />
        <input
          ref={searchRef}
          type="search"
          value={query}
          onChange={(event) => setQuery(event.target.value)}
          placeholder="ابحث باسمك"
          aria-label="ابحث باسمك"
          autoComplete="off"
        />
      </label>
      {busy && <p className="reading-hint">جاري البحث…</p>}
      {!busy && query.trim().length >= 2 && !results.length && (
        <p className="reading-hint">مفيش اسم بالشكل ده</p>
      )}
      <div className="reading-picker-results">
        {results.map((person) => (
          <button type="button" key={person.token} onClick={() => onPick(person.token)}>
            <span>{person.name}</span>
            {person.role === "servant" && <em className="reading-picker-tag">خادم</em>}
            <ChevronLeft size={18} />
          </button>
        ))}
      </div>
    </section>
  );
}

function ScoreRing({ correct, total }) {
  const ratio = total ? correct / total : 0;
  const radius = 52;
  const circumference = 2 * Math.PI * radius;
  return (
    <div className="reading-ring" role="img" aria-label={`${correct} من ${total}`}>
      <svg viewBox="0 0 120 120">
        <circle className="reading-ring-track" cx="60" cy="60" r={radius} />
        <circle
          className="reading-ring-value"
          cx="60"
          cy="60"
          r={radius}
          strokeDasharray={circumference}
          strokeDashoffset={circumference * (1 - ratio)}
        />
      </svg>
      <div>
        <strong>{num(correct)}</strong>
        <span>من {num(total)}</span>
      </div>
    </div>
  );
}

function ResultView({ result, questions, answers, onBack, servant }) {
  const byId = Object.fromEntries((result.review || []).map((item) => [item.id, item]));
  const praise =
    result.correct === result.total
      ? "ممتاز! كل إجاباتك صح 🎉"
      : result.correct >= result.total / 2
        ? "برافو، كمل كده!"
        : "محاولة حلوة، بكرة تبقى أحسن";
  return (
    <div className="reading-result">
      <div className="reading-result-hero">
        <ScoreRing correct={result.correct} total={result.total} />
        <div>
          <h2>{praise}</h2>
          <p className="reading-points-earned">
            <Star size={18} /> كسبت <strong>{num(result.points)}</strong> من {num(result.maxPoints)} نقطة
          </p>
          <p className="reading-hint">
            {servant
              ? `مجموعك بقى ${num(result.totalPoints)} من ${num(result.totalMaxPoints)} نقطة`
              : "النقط اتضافت لترتيبك في دوري أبانوب"}
          </p>
        </div>
      </div>
      <ol className="reading-review">
        {questions.map((question, index) => {
          const item = byId[question.id];
          if (!item) return null;
          return (
            <li key={question.id} className={item.isCorrect ? "right" : "wrong"}>
              <div className="reading-review-head">
                {item.isCorrect ? <CheckCircle2 size={21} /> : <XCircle size={21} />}
                <strong>
                  {num(index + 1)}. {question.question}
                </strong>
              </div>
              {!item.isCorrect && (
                <p className="reading-review-line">
                  <span>إجابتك:</span> {question.options[answers[question.id]]}
                </p>
              )}
              <p className="reading-review-line">
                <span>الإجابة الصح:</span> {question.options[item.correctIndex]}
                {item.verseRef ? <em> (آية {item.verseRef})</em> : null}
              </p>
            </li>
          );
        })}
      </ol>
      <button type="button" className="reading-primary" onClick={onBack}>
        رجوع لإصحاحات الأسبوع
      </button>
    </div>
  );
}

function VerseGate({ label, triesLeft, checking, error, locked, onCheck }) {
  const [value, setValue] = useState("");
  if (locked)
    return (
      <div className="reading-done muted">
        <XCircle size={32} />
        <strong>خلصت محاولاتك لإصحاح النهارده</strong>
        <p>اقرأ {label} كويس، وهتقدر تجاوب على الإصحاحات الجاية.</p>
      </div>
    );
  return (
    <div className="reading-verse">
      <h2>قبل الأسئلة: عُدّ الآيات</h2>
      <p className="reading-verse-lead">
        كم عدد آيات <strong>{label}</strong>؟ افتح الكتاب المقدس وعُدّ آيات الإصحاح اللي قريته، واكتب
        العدد هنا.
      </p>
      <form
        className="reading-verse-form"
        onSubmit={(event) => {
          event.preventDefault();
          const verses = parseInt(value, 10);
          if (Number.isFinite(verses)) onCheck(verses);
        }}
      >
        <input
          dir="ltr"
          type="number"
          inputMode="numeric"
          min="1"
          max="200"
          placeholder="عدد الآيات"
          value={value}
          onChange={(event) => setValue(event.target.value)}
          disabled={checking}
          aria-label="عدد آيات الإصحاح"
        />
        <button type="submit" className="reading-primary" disabled={checking || value.trim() === ""}>
          {checking ? <LoaderCircle size={18} className="spin" /> : <CheckCircle2 size={18} />} تأكيد
        </button>
      </form>
      {error && <p className="reading-error">{error}</p>}
      <p className="reading-hint">
        {triesLeft <= 1
          ? "فاضل ليك محاولة واحدة. لو كتبت عدد غلط مش هتقدر تدخل أسئلة الإصحاح ده."
          : `فاضل ليك ${num(triesLeft)} محاولات للإصحاح ده.`}
      </p>
    </div>
  );
}

function Quiz({ questions, onSubmit, submitting, error }) {
  const [index, setIndex] = useState(0);
  const [answers, setAnswers] = useState({});
  const question = questions[index];
  const last = index === questions.length - 1;
  const chosen = answers[question.id];
  return (
    <div className="reading-quiz">
      <div className="reading-progress" aria-label={`سؤال ${index + 1} من ${questions.length}`}>
        <div className="reading-progress-bar">
          <span
            style={{ width: `${((index + (chosen === undefined ? 0 : 1)) / questions.length) * 100}%` }}
          />
        </div>
        <small>
          سؤال {num(index + 1)} من {num(questions.length)}
        </small>
      </div>
      <div className="reading-question">
        <span className="reading-question-points">
          <Star size={14} /> {num(question.points)} {question.points === 1 ? "نقطة" : "نقط"}
        </span>
        <h2>{question.question}</h2>
        <div className="reading-options" role="radiogroup" aria-label="الاختيارات">
          {question.options.map((option, optionIndex) => (
            <button
              type="button"
              role="radio"
              aria-checked={chosen === optionIndex}
              key={optionIndex}
              className={chosen === optionIndex ? "selected" : ""}
              onClick={() => setAnswers((current) => ({ ...current, [question.id]: optionIndex }))}
            >
              <b>{OPTION_LETTERS[optionIndex]}</b>
              <span>{option}</span>
            </button>
          ))}
        </div>
      </div>
      {error && <p className="reading-error">{error}</p>}
      <div className="reading-actions">
        <button
          type="button"
          className="reading-ghost"
          disabled={index === 0}
          onClick={() => setIndex(index - 1)}
        >
          <ChevronRight size={18} /> السابق
        </button>
        {last ? (
          <button
            type="button"
            className="reading-primary"
            disabled={submitting || questions.some((item) => answers[item.id] === undefined)}
            onClick={() => onSubmit(answers)}
          >
            {submitting ? <LoaderCircle size={18} className="spin" /> : <CheckCircle2 size={18} />} إرسال
            الإجابات
          </button>
        ) : (
          <button
            type="button"
            className="reading-primary"
            disabled={chosen === undefined}
            onClick={() => setIndex(index + 1)}
          >
            التالي <ChevronLeft size={18} />
          </button>
        )}
      </div>
    </div>
  );
}

export default function ReadingPage({ apiUrl }) {
  const pickerSearchRef = useRef(null);
  const [pickerSearching, setPickerSearching] = useState(false);
  const [token, setToken] = useState(() => {
    const fromUrl = urlToken();
    if (fromUrl) return fromUrl;
    try {
      return sessionStorage.getItem("reading-active-token") || "";
    } catch {
      return "";
    }
  });
  const [data, setData] = useState(null);
  const [error, setError] = useState("");
  const [, setLoading] = useState(Boolean(token));
  const [step, setStep] = useState("read");
  const [result, setResult] = useState(null);
  const [submitting, setSubmitting] = useState(false);
  const [submitError, setSubmitError] = useState("");
  const [submittedAnswers, setSubmittedAnswers] = useState({});
  const [lastQuestions, setLastQuestions] = useState([]);
  const [verseChecking, setVerseChecking] = useState(false);
  const [verseError, setVerseError] = useState("");

  useEffect(() => {
    try {
      localStorage.removeItem(LEGACY_TOKEN_KEY);
      if (token) sessionStorage.setItem("reading-active-token", token);
      else sessionStorage.removeItem("reading-active-token");
    } catch {
      /* ignore */
    }
  }, [token]);

  // رجوع لشاشة البحث عن الاسم: بنمسح الاسم من اللينك ومن المتصفح
  // ونرجّع الواجهة لحالة ما قبل الاختيار، فتظهر شاشة البحث من تلقاء نفسها.
  // مفيش صفحة قراءة من غير اسم، فالدوس على الكتاب في المساحة الفاضية
  // بيوَدّي لمكان كتابة الاسم ويعمل focus عليه.
  const openPickerSearch = useCallback(() => {
    const input = pickerSearchRef.current;
    if (!input) return;
    const reduceMotion =
      typeof window.matchMedia === "function" && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    input.scrollIntoView({ behavior: reduceMotion ? "auto" : "smooth", block: "center" });
    window.setTimeout(() => input.focus({ preventScroll: true }), reduceMotion ? 0 : 320);
  }, []);

  const backToPicker = useCallback(() => {
    forgetStoredToken();
    dropUrlToken();
    setData(null);
    setError("");
    setResult(null);
    setStep("read");
    setToken("");
  }, []);

  const load = useCallback(
    async (day) => {
      if (!token) return;
      setLoading(true);
      setError("");
      try {
        const query = new URLSearchParams({ token });
        if (day !== undefined) query.set("day", String(day));
        const response = await fetch(`${apiUrl}/api/public/reading?${query}`, { cache: "no-store" });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) {
          if (response.status === 404) {
            // الاسم مش موجود في الخادم: بنشيله من اللينك ونرجّع اختيار الاسم
            dropUrlToken();
            setToken("");
          }
          throw new Error(body.error || "تعذر تحميل الصفحة");
        }
        setData(body);
      } catch (loadError) {
        setError(loadError.message);
      } finally {
        setLoading(false);
      }
    },
    [apiUrl, token],
  );

  useEffect(() => {
    load();
  }, [load]);

  const selected = data?.selected;
  const selectDay = (day) => {
    setStep("read");
    setResult(null);
    setSubmitError("");
    setVerseError("");
    load(day);
  };

  async function submit(answers) {
    setSubmitting(true);
    setSubmitError("");
    try {
      const response = await fetch(`${apiUrl}/api/public/reading/submit`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          token,
          day: selected.day,
          answers: selected.questions.map((question) => ({ id: question.id, choice: answers[question.id] })),
        }),
      });
      const body = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(body.error || "تعذر إرسال الإجابات");
      setSubmittedAnswers(answers);
      setLastQuestions(selected.questions);
      setResult(body);
      setStep("result");
      load(selected.day);
    } catch (submitFailure) {
      setSubmitError(submitFailure.message);
    } finally {
      setSubmitting(false);
    }
  }

  async function verseCheck(verses) {
    setVerseChecking(true);
    setVerseError("");
    try {
      const response = await fetch(`${apiUrl}/api/public/reading/verse-check`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ token, day: selected.day, verses }),
      });
      const body = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(body.error || "تعذر التحقق من العدد");
      if (body.passed) {
        // Reload first so the questions (server-gated until the gate passes) are in state before the quiz renders.
        await load(selected.day);
        setStep("quiz");
      } else {
        setVerseError(body.error || "العدد مش صح");
        load(selected.day);
      }
    } catch (checkFailure) {
      setVerseError(checkFailure.message);
    } finally {
      setVerseChecking(false);
    }
  }

  const stats = data?.stats;
  // A servant reads the same chapters but keeps their own running total; nothing of theirs reaches
  // the league, so the page shows their own points instead of the month's league points.
  const servant = data?.person?.role === "servant";
  const header = useMemo(
    () =>
      data?.person ? (
        <header className="reading-hero">
          <div>
            <p className="reading-kicker">قراءة الإنجيل اليومية</p>
            <h1>أهلًا يا {data.person.name.split(" ")[0]}</h1>
            {servant && <p className="reading-hero-note">قرايتك هنا لنفسك، ونقطك بتتجمع في رصيدك ومش بتدخل جدول الترتيب.</p>}
          </div>
          {stats && (
            <div className="reading-stats">
              {servant ? (
                <span>
                  <Trophy size={17} />
                  <strong>{num(stats.totalPoints)}</strong>
                  <small>من {num(stats.totalMaxPoints)} نقطة</small>
                </span>
              ) : (
                <span>
                  <Trophy size={17} />
                  <strong>{num(stats.monthPoints)}</strong>
                  <small>نقط الشهر</small>
                </span>
              )}
              <span>
                <BookOpen size={17} />
                <strong>{num(stats.chaptersRead)}</strong>
                <small>إصحاح اتحل</small>
              </span>
            </div>
          )}
        </header>
      ) : null,
    [data, stats, servant],
  );

  if (!token)
    return (
      <main className="reading-page" dir="rtl">
        <ChildPicker
          apiUrl={apiUrl}
          searchRef={pickerSearchRef}
          onSearchingChange={setPickerSearching}
          onPick={(picked) => {
            setLoading(true);
            setToken(picked);
          }}
        />
        <BibleFlip onOpen={openPickerSearch} paused={pickerSearching} />
      </main>
    );
  // Every path without data yet (first visit, a child just picked, a refetch in
  // flight) renders loading or the error: nothing below may touch data while null.
  if (!data)
    return (
      <main className="reading-page" dir="rtl">
        {error ? (
          <section className="reading-card reading-empty">
            <XCircle size={30} />
            <strong>{error}</strong>
          </section>
        ) : (
          <p className="reading-hint reading-center">جاري التحميل…</p>
        )}
      </main>
    );

  // زرار ثابت فوق: يرجّع لشاشة البحث عشان يتختار اسم تاني
  const backBar = (
    <div className="reading-topbar">
      <button type="button" className="reading-back" onClick={backToPicker} aria-label="رجوع لاختيار اسم تاني">
        <ChevronRight size={17} />
        <span>رجوع</span>
      </button>
    </div>
  );

  const notice = (icon, title, text) => (
    <main className="reading-page" dir="rtl">
      {backBar}
      {header}
      <section className="reading-card reading-empty">
        {icon}
        <strong>{title}</strong>
        <span>{text}</span>
      </section>
    </main>
  );
  if (data && data.configured === false)
    return notice(
      <Sparkles size={30} />,
      "المسابقة هتبدأ قريب",
      "الخدام لسه بيجهزوا الأسئلة. هتلاقي إصحاح كل يوم هنا أول ما تبدأ.",
    );
  if (data?.started === false)
    return notice(<Sparkles size={30} />, "لسه ما بدأناش", `القراءة اليومية هتبدأ يوم ${data.startDate}.`);
  if (data?.paused)
    return notice(
      <Pause size={30} />,
      "الأسئلة واقفة مؤقتاً",
      "الخدام وقفوا الأسئلة دلوقتي. ارجع لقرايتك، وهتلاقي الأسئلة هنا أول ما تتفتح تاني.",
    );
  if (data?.finished)
    return notice(
      <Trophy size={30} />,
      "خلصنا العهد الجديد كله!",
      "ألف مبروك على القراءة المنتظمة. ربنا يبارك حياتك.",
    );
  // Defensive: a configured, running plan always has a selected day, but never render
  // the main flow without one.
  if (!selected) return notice(<Sparkles size={30} />, "جاري التحميل…", "لحظة كده ونجهز الإصحاح.");

  // بانوراما السفر: بتظهر طول فترة قراءة سفر ليه داتا بانوراما (دلوقتي: إنجيل متى).
  const panorama = panoramaForLabel(selected.label);

  return (
    <main className="reading-page" dir="rtl">
      {backBar}
      {header}
      {data.days?.length > 1 && (
        <nav className="reading-days" aria-label="إصحاحات الأسبوع">
          {data.days.map((day) => (
            <button
              type="button"
              key={day.day}
              className={`${selected?.day === day.day ? "active" : ""} ${day.done ? "done" : ""}`}
              onClick={() => selectDay(day.day)}
            >
              <small>{day.isToday ? "النهارده" : "فاتك"}</small>
              <span>{day.label.replace("إنجيل ", "")}</span>
              {day.done && <CheckCircle2 size={15} />}
            </button>
          ))}
        </nav>
      )}
      <section className="reading-card reading-main">
        <div className="reading-chapter">
          <span className="reading-badge">
            <BookOpen size={24} />
          </span>
          <div>
            <p className="reading-kicker">{selected.isToday ? "إصحاح النهارده" : "إصحاح فاتك"}</p>
            <h2 className="reading-chapter-title">{selected.label}</h2>
          </div>
        </div>

        {step === "result" && result ? (
          <ResultView
            result={result}
            questions={lastQuestions}
            answers={submittedAnswers}
            servant={servant}
            onBack={() => setStep("read")}
          />
        ) : selected.attempt ? (
          <div className="reading-done">
            <CheckCircle2 size={34} />
            <strong>خلصت أسئلة الإصحاح ده</strong>
            <p>
              جاوبت صح على {num(selected.attempt.correct)} من {num(selected.attempt.total)} وكسبت{" "}
              {num(selected.attempt.points)} نقطة.
            </p>
          </div>
        ) : !selected.hasQuiz ? (
          <div className="reading-done muted">
            <BookOpen size={32} />
            <strong>اقرأ الإصحاح النهارده</strong>
            <p>
              {selected.autoPending
                ? "أسئلة الإصحاح ده بتتجهز دلوقتي. اقرأ الإصحاح كويس وجرب تاني بعد شوية."
                : "أسئلة الإصحاح ده لسه ما اتجهزتش. كمل قراءتك وهتظهر لك أسئلة الإصحاحات الجاية."}
            </p>
          </div>
        ) : step === "read" ? (
          !selected.versePassed && selected.verseTriesLeft === 0 ? (
            <div className="reading-done muted">
              <XCircle size={32} />
              <strong>خلصت محاولاتك لإصحاح النهارده</strong>
              <p>اقرأ {selected.label} كويس، وهتقدر تجاوب على الإصحاحات الجاية.</p>
            </div>
          ) : (
            <div className="reading-read">
              <ol className="reading-steps">
                <li className="current">
                  <b>١</b>
                  <span>افتح الكتاب المقدس واقرأ {selected.label} بتركيز.</span>
                </li>
                <li>
                  <b>٢</b>
                  <span>
                    {servant
                      ? `دوس «تمت القراءة» وبعدين جاوب على ${num(selected.questionCount)} أسئلة.`
                      : `دوس «تمت القراءة» واكتب عدد آيات الإصحاح، وبعدين جاوب على ${num(selected.questionCount)} أسئلة.`}
                  </span>
                </li>
                <li>
                  <b>٣</b>
                  <span>
                    {servant
                      ? "نقطك بتتجمع في رصيدك الشخصي وتفضل معاك، ومش بتدخل جدول الترتيب."
                      : "النقط بتتضاف لترتيبك في دوري أبانوب."}
                  </span>
                </li>
              </ol>
              <button
                type="button"
                className="reading-primary reading-big"
                onClick={() => setStep(selected.versePassed ? "quiz" : "verses")}
              >
                <CheckCircle2 size={20} /> تمت القراءة
              </button>
              <p className="reading-hint">عندك محاولة واحدة لكل إصحاح، فاقرأ الأول وبعدين جاوب.</p>
            </div>
          )
        ) : step === "verses" ? (
          <VerseGate
            label={selected.label}
            triesLeft={selected.verseTriesLeft}
            checking={verseChecking}
            error={verseError}
            locked={!selected.versePassed && selected.verseTriesLeft === 0}
            onCheck={verseCheck}
          />
        ) : (
          <Quiz
            questions={selected.questions}
            onSubmit={submit}
            submitting={submitting}
            error={submitError}
          />
        )}
      </section>
      {panorama && (
        <DeferredPanorama>
          <Suspense
            fallback={
              <section className="reading-card panorama-card map-lazy" aria-label="جاري تحميل الخريطة…">
                <div className="map-lazy-box" />
                <p className="map-lazy-text">بنجهّز خريطة السفر…</p>
              </section>
            }
          >
            <PanoramaCard bookName={panorama.bookName} chapter={panorama.chapter} />
          </Suspense>
        </DeferredPanorama>
      )}
      {!servant && (
        <p className="reading-hint reading-center">
          <a href="/league">شوف ترتيبك في دوري أبانوب</a>
        </p>
      )}
    </main>
  );
}
