import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { Map as MapIcon, MapPin, Maximize2, X } from "lucide-react";

// تحميل كل سفر ديناميكيًا عند الحاجة فقط لتقليل حجم الـ Bundle (~250KB توفير)
const BOOK_LOADERS = {
  "إنجيل متى": () => import("./panorama/matthew.js"),
  "إنجيل مرقس": () => import("./panorama/mark.js"),
  "إنجيل لوقا": () => import("./panorama/luke.js"),
  "إنجيل يوحنا": () => import("./panorama/john.js"),
  "أعمال الرسل": () => import("./panorama/acts.js"),
  "رسالة رومية": () => import("./panorama/romans.js"),
  "رسالة كورنثوس الأولى": () => import("./panorama/cor1.js"),
  "رسالة كورنثوس الثانية": () => import("./panorama/cor2.js"),
  "رسالة غلاطية": () => import("./panorama/gal.js"),
  "رسالة أفسس": () => import("./panorama/eph.js"),
  "رسالة فيلبي": () => import("./panorama/phil.js"),
  "رسالة كولوسي": () => import("./panorama/col.js"),
  "رسالة تسالونيكي الأولى": () => import("./panorama/th1.js"),
  "رسالة تسالونيكي الثانية": () => import("./panorama/th2.js"),
  "رسالة تيموثاوس الأولى": () => import("./panorama/tim1.js"),
  "رسالة تيموثاوس الثانية": () => import("./panorama/tim2.js"),
  "رسالة تيطس": () => import("./panorama/tit.js"),
  "رسالة فليمون": () => import("./panorama/phm.js"),
  "رسالة يهوذا": () => import("./panorama/jud.js"),
  "رسالة يوحنا الثانية": () => import("./panorama/jn2.js"),
  "رسالة يوحنا الثالثة": () => import("./panorama/jn3.js"),
  "رسالة بطرس الثانية": () => import("./panorama/pe2.js"),
  "رسالة يوحنا الأولى": () => import("./panorama/jn1.js"),
  "رسالة بطرس الأولى": () => import("./panorama/pe1.js"),
  "رسالة يعقوب": () => import("./panorama/jas.js"),
  "الرسالة إلى العبرانيين": () => import("./panorama/heb.js"),
  "سفر الرؤيا": () => import("./panorama/rev.js"),
};
const BOOK_CACHE = new Map();

// كارت بانوراما السفر: خريطة توضيحية لرحلة السفر بتظهر في صفحة القراءة
// اليومية طول فترة قراءة السفر، وإصحاح النهارده متعلّم عليها.
// الخريطة طريق متعرّج على جغرافيا تقريبية واقعية (الجليل شمالاً وأورشليم
// جنوباً)، كل إصحاح ليه نقطة على الطريق، وضغطة على أي نقطة بتعرض كارت
// الإصحاح: حدثه بصياغة بسيطة ومكانه وقسمه.
// الداتا كلها جاية من src/panorama/ وكل سفر بيتضاف كداتا مش كود.
// الرسم توضيحي وتقريبي، مش خريطة جغرافية دقيقة.

// رسم الخريطة نفسه - بيتستخدم في الكارت وفي شاشة التكبير.
// idSuffix بيميّز تعريفات التدرجات لما النسختين يبقوا موجودين مع بعض.
function MapSvg({ map, book, layout, chapter, selected, onSelect, routeRef, todayRef, idSuffix }) {
  return (
<svg
          className="panorama-map"
          width={map.width}
          height={map.height}
          viewBox={map.viewBox}
          role="img"
          aria-label={`خريطة توضيحية لرحلة ${book.book}`}
        >
          <defs>
            <linearGradient id={`pano-wood-${idSuffix}`} x1="0" y1="0" x2="0" y2="1">
              <stop offset="0" stopColor="#a6702f" />
              <stop offset="0.7" stopColor="#7c4f1e" />
              <stop offset="1" stopColor="#6e4419" />
            </linearGradient>
            <radialGradient id={`pano-seal-${idSuffix}`} cx="0.35" cy="0.3" r="0.9">
              <stop offset="0" stopColor="#c6553f" />
              <stop offset="0.62" stopColor="#9c3a2b" />
              <stop offset="1" stopColor="#7e2c1f" />
            </radialGradient>
          </defs>

          {/* طبقة الطبيعة والزينة (رسم ثابت من داتا السفر) */}
          <g dangerouslySetInnerHTML={{ __html: map.terrainSvg }} />
          <path ref={routeRef} d={map.route} className="map-route" />
          <text className="map-caption" x={map.captionAt[0]} y={map.captionAt[1]}>
            {map.caption}
          </text>
          <g dangerouslySetInnerHTML={{ __html: map.decorSvg }} />

          {/* الأماكن */}
          {map.markers.map((pl) => (
            <g key={pl.name} className="map-place">
              <circle cx={pl.x} cy={pl.y} r={5} />
              <text className="map-place-name" x={pl.x + pl.dx} y={pl.y + pl.dy}>
                {pl.name}
              </text>
              <text className="map-place-note" x={pl.x + pl.dx} y={pl.y + pl.dy + 14}>
                {pl.note}
              </text>
            </g>
          ))}

          {layout && (
            <>
              {/* لافتات أقسام السفر */}
              {layout.signposts.map((s) => (
                <g key={s.title} className="map-signpost">
                  <line className="map-signpost-leader" x1={s.x} y1={s.y} x2={s.anchorX} y2={s.anchorY} />
                  <rect
                    x={s.x - s.width / 2}
                    y={s.y - s.height / 2}
                    width={s.width}
                    height={s.height}
                    rx={5}
                  />
                  {s.lines.map((line, i) => (
                    <text
                      key={line}
                      className="map-signpost-title"
                      x={s.x}
                      y={s.y - s.height / 2 + 16 + i * 13}
                    >
                      {line}
                    </text>
                  ))}
                  <text
                    className="map-signpost-plain"
                    x={s.x}
                    y={s.y - s.height / 2 + 16 + s.lines.length * 13 + 11}
                  >
                    {s.plain}
                  </text>
                  <text className="map-signpost-range" x={s.x} y={s.y + s.height / 2 - 6}>
                    إصحاح {s.range}
                  </text>
                </g>
              ))}

              {/* أعلام الأحداث الرئيسية */}
              {layout.flags.map((f) => {
                const fy2 = f.y + f.side * 46;
                const pennantY = f.side < 0 ? fy2 : fy2 - 15;
                return (
                  <g key={`${f.chapter}-${f.title}`} className="map-flag">
                    <line x1={f.x} y1={f.y + f.side * 14} x2={f.x} y2={fy2} />
                    <path d={`M ${f.x} ${pennantY} l 26 7.5 l -26 7.5 z`} />
                    <text x={f.x + (f.dx || 0)} y={fy2 + f.side * 14 + (f.dy || 0)}>
                      {f.title}
                    </text>
                  </g>
                );
              })}

              {/* نقاط الإصحاحات على الطريق - دوس على أي رقم يعرض كارت الإصحاح */}
              {layout.milestones.map((m) => {
                const current = m.c === chapter;
                const picked = m.c === selected;
                return (
                  <g
                    key={m.c}
                    ref={current ? todayRef : null}
                    className={`map-ms${current ? " current" : ""}${picked ? " picked" : ""}`}
                    onClick={() => onSelect(m.c)}
                    role="button"
                    tabIndex={0}
                    aria-label={`إصحاح ${m.c}: ${book.chapterCards?.[m.c - 1]?.title ?? ""}`}
                  >
                    <title>{book.chapterCards?.[m.c - 1]?.title}</title>
                    {current && <circle className="map-ms-halo" cx={m.x} cy={m.y} r={19} />}
                    {picked && !current && (
                      <circle className="map-ms-pick" cx={m.x} cy={m.y} r={15} />
                    )}
                    <circle className="map-ms-circle" cx={m.x} cy={m.y} r={current ? 13 : 10} />
                    <text className="map-ms-num" x={m.x} y={m.y + 3.5}>
                      {m.c}
                    </text>
                  </g>
                );
              })}

              {/* لافتة "إنت هنا" */}
              <g className="map-here">
                <line
                  x1={layout.today.x}
                  y1={layout.today.y + layout.bannerDir * 14}
                  x2={layout.today.x}
                  y2={layout.bannerDir < 0 ? layout.today.y - 26 : layout.today.y + 26}
                />
                <rect
                  x={layout.today.x - 37}
                  y={layout.bannerDir < 0 ? layout.today.y - 46 : layout.today.y + 26}
                  width={74}
                  height={20}
                  rx={4}
                />
                <text
                  x={layout.today.x}
                  y={(layout.bannerDir < 0 ? layout.today.y - 46 : layout.today.y + 26) + 14}
                >
                  إنت هنا
                </text>
              </g>
            </>
          )}
        </svg>
  );
}

// سطح التكبير: قرّب بصباعين (pinch) واتحرك بالسحب، وعلى الديسكتوب عجلة الماوس.
function ZoomPan({ children, mapWidth, mapHeight, yOffset, center }) {
  const surfaceRef = useRef(null);
  const innerRef = useRef(null);
  const pointers = useRef(new Map());
  const gesture = useRef(null);
  const tf = useRef(null);

  const apply = (next) => {
    tf.current = next;
    if (innerRef.current) {
      innerRef.current.style.transform = `translate3d(${next.x}px, ${next.y}px, 0) scale(${next.k})`;
    }
  };

  const clampK = (k) => Math.min(6, Math.max(0.4, k));
  const clampPan = (x, y, k, vw, vh) => ({
    x: Math.min(vw * 0.6, Math.max(vw - mapWidth * k - vw * 0.4, x)),
    y: Math.min(vh * 0.6, Math.max(vh - mapHeight * k - vh * 0.4, y)),
  });

  // الوضع الابتدائي: عرض الخريطة يملأ الشاشة، مكبّرة شوية ومتوسّطة على إصحاح النهارده
  useLayoutEffect(() => {
    const el = surfaceRef.current;
    if (!el || tf.current) return undefined;
    const vw = el.clientWidth;
    const vh = el.clientHeight;
    const kFit = vw / mapWidth;
    const k = clampK(kFit * 2.6);
    let x = (vw - mapWidth * k) / 2;
    let y = (vh - mapHeight * k) / 2;
    if (center) {
      x = vw / 2 - center.x * k;
      y = vh / 2 - (center.y + yOffset) * k;
      // الخريطة لازم تملا الشاشة في البداية (من غير مساحة فاضية فوق أو جنب) حتى لو إصحاح النهارده على الحرف
      const fitAxis = (pos, view, size) => (size <= view ? (view - size) / 2 : Math.min(0, Math.max(view - size, pos)));
      x = fitAxis(x, vw, mapWidth * k);
      y = fitAxis(y, vh, mapHeight * k);
    }
    apply({ x, y, ...clampPan(x, y, k, vw, vh), k });
    return undefined;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    const el = surfaceRef.current;
    if (!el) return undefined;
    const onWheel = (e) => {
      e.preventDefault();
      if (!tf.current) return;
      const rect = el.getBoundingClientRect();
      const cx = e.clientX - rect.left;
      const cy = e.clientY - rect.top;
      const k = clampK(tf.current.k * (e.deltaY < 0 ? 1.15 : 1 / 1.15));
      const x = cx - ((cx - tf.current.x) * k) / tf.current.k;
      const y = cy - ((cy - tf.current.y) * k) / tf.current.k;
      apply({ x, y, ...clampPan(x, y, k, rect.width, rect.height), k });
    };
    el.addEventListener("wheel", onWheel, { passive: false });
    return () => el.removeEventListener("wheel", onWheel);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const onPointerDown = (e) => {
    e.currentTarget.setPointerCapture(e.pointerId);
    pointers.current.set(e.pointerId, { x: e.clientX, y: e.clientY });
    gesture.current = null;
  };
  const onPointerMove = (e) => {
    if (!pointers.current.has(e.pointerId) || !tf.current) return;
    pointers.current.set(e.pointerId, { x: e.clientX, y: e.clientY });
    const pts = [...pointers.current.values()];
    const el = surfaceRef.current;
    const rect = el.getBoundingClientRect();
    if (pts.length === 1) {
      const p = pts[0];
      if (gesture.current?.type === "pan") {
        const dx = p.x - gesture.current.x;
        const dy = p.y - gesture.current.y;
        const { k } = tf.current;
        const x = tf.current.x + dx;
        const y = tf.current.y + dy;
        apply({ x, y, ...clampPan(x, y, k, rect.width, rect.height), k });
      }
      gesture.current = { type: "pan", x: p.x, y: p.y };
    } else if (pts.length >= 2) {
      const [a, b] = pts;
      const d = Math.hypot(a.x - b.x, a.y - b.y);
      const mid = { x: (a.x + b.x) / 2 - rect.left, y: (a.y + b.y) / 2 - rect.top };
      if (gesture.current?.type === "pinch" && gesture.current.d > 0) {
        const k = clampK((tf.current.k * d) / gesture.current.d);
        const x = mid.x - ((mid.x - tf.current.x) * k) / tf.current.k;
        const y = mid.y - ((mid.y - tf.current.y) * k) / tf.current.k;
        apply({ x, y, ...clampPan(x, y, k, rect.width, rect.height), k });
      }
      gesture.current = { type: "pinch", d };
    }
  };
  const onPointerEnd = (e) => {
    pointers.current.delete(e.pointerId);
    gesture.current = null;
  };

  // أزرار + / − وإعادة الضبط: بديل للمس بصباعين (مرجع ui-ux-pro-max: تنقّل الخريطة من غير سحب)
  const zoomBy = (factor) => {
    const el = surfaceRef.current;
    if (!el || !tf.current) return;
    const rect = el.getBoundingClientRect();
    const cx = rect.width / 2;
    const cy = rect.height / 2;
    const k = clampK(tf.current.k * factor);
    const x = cx - ((cx - tf.current.x) * k) / tf.current.k;
    const y = cy - ((cy - tf.current.y) * k) / tf.current.k;
    apply({ x, y, ...clampPan(x, y, k, rect.width, rect.height), k });
  };
  const panBy = (dx, dy) => {
    const el = surfaceRef.current;
    if (!el || !tf.current) return;
    const rect = el.getBoundingClientRect();
    const { k } = tf.current;
    const x = tf.current.x + dx;
    const y = tf.current.y + dy;
    apply({ x, y, ...clampPan(x, y, k, rect.width, rect.height), k });
  };
  const resetView = () => {
    const el = surfaceRef.current;
    if (!el) return;
    const vw = el.clientWidth;
    const vh = el.clientHeight;
    const k = clampK((vw / mapWidth) * 2.6);
    let x = (vw - mapWidth * k) / 2;
    let y = (vh - mapHeight * k) / 2;
    if (center) {
      x = vw / 2 - center.x * k;
      y = vh / 2 - (center.y + yOffset) * k;
      // الخريطة لازم تملا الشاشة في البداية (من غير مساحة فاضية فوق أو جنب) حتى لو إصحاح النهارده على الحرف
      const fitAxis = (pos, view, size) => (size <= view ? (view - size) / 2 : Math.min(0, Math.max(view - size, pos)));
      x = fitAxis(x, vw, mapWidth * k);
      y = fitAxis(y, vh, mapHeight * k);
    }
    apply({ ...clampPan(x, y, k, vw, vh), k });
  };
  const onKeyDown = (e) => {
    const step = 60;
    if (e.key === "+" || e.key === "=") zoomBy(1.25);
    else if (e.key === "-" || e.key === "_") zoomBy(1 / 1.25);
    else if (e.key === "ArrowLeft") panBy(step, 0);
    else if (e.key === "ArrowRight") panBy(-step, 0);
    else if (e.key === "ArrowUp") panBy(0, step);
    else if (e.key === "ArrowDown") panBy(0, -step);
    else return;
    e.preventDefault();
  };

  return (
    <div className="map-zoom-stage">
      <div
        ref={surfaceRef}
        className="map-zoom-surface"
        tabIndex={0}
        role="application"
        aria-label="الخريطة: الأسهم للتحريك وعلامتا + و − للتكبير"
        onKeyDown={onKeyDown}
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={onPointerEnd}
        onPointerCancel={onPointerEnd}
      >
        <div ref={innerRef} className="map-zoom-inner">
          {children}
        </div>
      </div>
      <div className="map-zoom-controls" dir="ltr">
        <button type="button" onClick={() => zoomBy(1.3)} aria-label="تكبير">+</button>
        <button type="button" onClick={() => zoomBy(1 / 1.3)} aria-label="تصغير">−</button>
        <button type="button" onClick={resetView} aria-label="ارجع لمكان النهارده" className="map-zoom-reset">◎</button>
      </div>
    </div>
  );
}

function centerHorizontally(container, element) {
  if (!container || !element) return;
  const cRect = container.getBoundingClientRect();
  const eRect = element.getBoundingClientRect();
  const delta = (eRect.left + eRect.right) / 2 - (cRect.left + cRect.right) / 2;
  container.scrollTo({ left: container.scrollLeft + delta, behavior: "smooth" });
}

// قسم عنوان اللافتة لسطرين لو طويل
function splitTitle(title) {
  const words = title.split(" ");
  if (words.length <= 2) return [title];
  const mid = Math.ceil(words.length / 2);
  return [words.slice(0, mid).join(" "), words.slice(mid).join(" ")];
}

export default function PanoramaCard({ bookName, chapter }) {
  const [book, setBook] = useState(() => BOOK_CACHE.get(bookName) || null);
  useEffect(() => {
    const cached = BOOK_CACHE.get(bookName);
    if (cached) {
      setBook(cached);
      return undefined;
    }
    const loader = BOOK_LOADERS[bookName];
    if (!loader) {
      setBook(null);
      return undefined;
    }
    let cancelled = false;
    loader().then((mod) => {
      const loaded = mod?.default || null;
      if (loaded) BOOK_CACHE.set(bookName, loaded);
      if (!cancelled) setBook(loaded);
    }).catch(() => {
      if (!cancelled) setBook(null);
    });
    return () => {
      cancelled = true;
    };
  }, [bookName]);
  const map = book ? book.map : null;
  const scrollRef = useRef(null);
  const routeRef = useRef(null);
  const todayRef = useRef(null);
  const [layout, setLayout] = useState(null);
  // الإصحاح اللي كارته معروض - الافتراضي إصحاح النهارده، وأي نقطة تتضغط بتغيّره
  const [selected, setSelected] = useState(chapter);
  useEffect(() => setSelected(chapter), [chapter]);

  // قياس الطريق وتوزيع الإصحاحات واللافتات والأعلام عليه
  useLayoutEffect(() => {
    const path = routeRef.current;
    if (!path || !map) return undefined;
    const total = path.getTotalLength();
    // anchorFracs بتيجي محسوبة جاهزة في الداتا (اتحسبت مرة واحدة وقت الكتابة).
    // احتسابها على التليفون كان بيعلّق الصفحة كلها (30,000 استدعاء getPointAtLength).
    // لو سفر جديد لسه مفيهوش الكسور المحسوبة، بنحسبها هنا من عيّنة واحدة مخزّنة.
    let anchorFracs = map.anchorFracs;
    if (!anchorFracs) {
      const SAMPLES = 600;
      const sampled = [];
      for (let i = 0; i <= SAMPLES; i += 1) {
        sampled.push(path.getPointAtLength((total * i) / SAMPLES));
      }
      const nearestFrac = (x, y) => {
        let best = 0;
        let bestDist = Infinity;
        for (let i = 0; i <= SAMPLES; i += 1) {
          const sp = sampled[i];
          const d = (sp.x - x) ** 2 + (sp.y - y) ** 2;
          if (d < bestDist) {
            bestDist = d;
            best = i / SAMPLES;
          }
        }
        return best;
      };
      anchorFracs = map.anchors.map(([c, x, y]) => [c, nearestFrac(x, y)]);
    }
    const fracOf = (c) => {
      for (let i = 0; i < anchorFracs.length - 1; i += 1) {
        const [c1, f1] = anchorFracs[i];
        const [c2, f2] = anchorFracs[i + 1];
        if (c >= c1 && c <= c2) return f1 + ((f2 - f1) * (c - c1)) / (c2 - c1);
      }
      return 1;
    };
    const pt = (c) => path.getPointAtLength(total * fracOf(c));
    const milestones = [];
    for (let c = 1; c <= book.chapters; c += 1) {
      const p = pt(c);
      milestones.push({ c, x: p.x, y: p.y });
    }
    const signposts = map.signposts.map((s) => {
      const anchor = pt(s.chapter);
      const lines = splitTitle(s.title);
      const width = Math.max(...lines.map((l) => l.length * 0.98), Math.ceil(s.plain.length * 1.02)) * 9.4 + 24;
      const height = 26 + lines.length * 13 + 12 + 11;
      return { ...s, lines, width, height, anchorX: anchor.x, anchorY: anchor.y };
    });
    const flags = map.flags.map((f) => {
      const p = pt(f.chapter);
      return { ...f, x: p.x, y: p.y };
    });
    const today = pt(chapter);
    const bannerDir = map.bannerSide?.[chapter] || -1;
    setLayout({ milestones, signposts, flags, today, bannerDir });
  }, [map, book?.chapters, chapter]);

  // لفّ الخريطة عشان إصحاح النهارده يكون في النص
  useEffect(() => {
    if (layout) centerHorizontally(scrollRef.current, todayRef.current);
  }, [layout, chapter]);

  // شاشة التكبير: فتحها بيضيف خطوة في الهيستوري عشان زرار «رجوع» في الموبايل يقفلها
  const [zoomOpen, setZoomOpen] = useState(false);
  const openBtnRef = useRef(null);
  const closeBtnRef = useRef(null);
  const openZoom = useCallback(() => {
    window.history.pushState({ panoZoom: true }, "");
    setZoomOpen(true);
  }, []);
  const closeZoom = useCallback(() => {
    if (window.history.state?.panoZoom) window.history.back();
    else setZoomOpen(false);
  }, []);
  useEffect(() => {
    const onPop = () => setZoomOpen(false);
    window.addEventListener("popstate", onPop);
    return () => window.removeEventListener("popstate", onPop);
  }, []);
  useEffect(() => {
    if (!zoomOpen) return undefined;
    const onKey = (e) => {
      if (e.key === "Escape") closeZoom();
    };
    document.addEventListener("keydown", onKey);
    closeBtnRef.current?.focus();
    const opener = openBtnRef.current;
    const prevOverflow = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return () => {
      document.removeEventListener("keydown", onKey);
      document.body.style.overflow = prevOverflow;
      opener?.focus();
    };
  }, [zoomOpen, closeZoom]);

  if (!map) return null;
  const card = book.chapterCards?.[selected - 1];
  const section = book.sections.find((s) => {
    const from = s.tickFrom ?? s.from.ch;
    const to = s.tickTo ?? s.to.ch;
    return selected >= from && selected <= to;
  });
  const sectionSign = map.signposts.find((s) => s.title === section?.title);

  return (
    <section className="reading-card panorama-card" aria-label={`خريطة ${book.book}`}>
      <div className="panorama-head">
        <span className="reading-badge">
          <MapIcon size={24} />
        </span>
        <div>
          <p className="reading-kicker">خريطة السفر</p>
          <h3 className="panorama-title">{book.book}</h3>
          <p className="panorama-theme">{book.theme}</p>
        </div>
        <button type="button" ref={openBtnRef} className="map-zoom-open" onClick={openZoom} aria-label="تكبير الخريطة ملء الشاشة">
          <Maximize2 size={17} />
          <span>تكبير</span>
        </button>
      </div>

      <div className="map-scroll" ref={scrollRef}>
<MapSvg
          idSuffix="card"
          map={map}
          book={book}
          layout={layout}
          chapter={chapter}
          selected={selected}
          onSelect={setSelected}
          routeRef={routeRef}
          todayRef={todayRef}
        />
      </div>

      {/* كارت الإصحاح: الحدث بصياغة بسيطة + المكان + القسم */}
      {card && (
        <div className="map-chapter-card" key={selected}>
          <p className="map-chapter-head">
            إصحاح {selected} · {card.title}
            {selected === chapter && <span className="map-chapter-today">إصحاح النهارده</span>}
          </p>
          <p className="map-chapter-plain">{card.plain}</p>
          <p className="map-chapter-meta">
            <MapPin size={13} aria-hidden="true" /> {card.place}
            {section && (
              <>
                {" · "}
                {section.title}
                {sectionSign ? ` (${sectionSign.plain})` : ""}
              </>
            )}
          </p>
        </div>
      )}

      {/* شاشة التكبير: الخريطة لوحدها ملء الشاشة على خلفية برشمنت، من غير أي حاجة حواليها */}
      {zoomOpen &&
        createPortal(
          <div className="map-zoom-overlay" role="dialog" aria-modal="true" aria-label={`خريطة ${book.book} مكبّرة`}>
            <div className="map-zoom-bar">
              <p className="map-zoom-title">خريطة {book.book}</p>
              <button type="button" ref={closeBtnRef} className="map-zoom-close" onClick={closeZoom} aria-label="قفل التكبير">
                <X size={19} />
                <span>قفل</span>
              </button>
            </div>
            <ZoomPan mapWidth={map.width} mapHeight={map.height} yOffset={-Number(map.viewBox.split(" ")[1])} center={layout?.today}>
              <MapSvg
                idSuffix="zoom"
                map={map}
                book={book}
                layout={layout}
                chapter={chapter}
                selected={selected}
                onSelect={setSelected}
                routeRef={null}
                todayRef={null}
              />
            </ZoomPan>
            <p className="map-zoom-hint">قرّب بصباعين واتحرّك جوّه الخريطة · أي رقم إصحاح بيحدّد كارته</p>
          </div>,
          document.body,
        )}
    </section>
  );
}
