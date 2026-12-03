import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { Map, MapPin } from "lucide-react";
import matthew from "./panorama/matthew.js";

// داتا الأسفار بتتحمّل مع المكوّن ده (React.lazy في صفحة القراءة)، مش مع الصفحة.
const BOOKS = { "إنجيل متى": matthew };

// كارت بانوراما السفر: خريطة توضيحية لرحلة السفر بتظهر في صفحة القراءة
// اليومية طول فترة قراءة السفر، وإصحاح النهارده متعلّم عليها.
// الخريطة طريق متعرّج على جغرافيا تقريبية واقعية (الجليل شمالاً وأورشليم
// جنوباً)، كل إصحاح ليه نقطة على الطريق، وضغطة على أي نقطة بتعرض كارت
// الإصحاح: حدثه بصياغة بسيطة ومكانه وقسمه.
// الداتا كلها جاية من src/panorama/ وكل سفر بيتضاف كداتا مش كود.
// الرسم توضيحي وتقريبي، مش خريطة جغرافية دقيقة.

// توسيط عنصر أفقيًا جوّه شريط سكرول من غير ما نحرّك سكرول الصفحة نفسها.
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
  const book = BOOKS[bookName] || null;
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
          <Map size={24} />
        </span>
        <div>
          <p className="reading-kicker">خريطة السفر</p>
          <h3 className="panorama-title">{book.book}</h3>
          <p className="panorama-theme">{book.theme}</p>
        </div>
      </div>

      <div className="map-scroll" ref={scrollRef}>
        <svg
          className="panorama-map"
          width={map.width}
          height={map.height}
          viewBox={map.viewBox}
          role="img"
          aria-label={`خريطة توضيحية لرحلة ${book.book}`}
        >
          <defs>
            <linearGradient id="pano-wood" x1="0" y1="0" x2="0" y2="1">
              <stop offset="0" stopColor="#a6702f" />
              <stop offset="0.7" stopColor="#7c4f1e" />
              <stop offset="1" stopColor="#6e4419" />
            </linearGradient>
            <radialGradient id="pano-seal" cx="0.35" cy="0.3" r="0.9">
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
                    onClick={() => setSelected(m.c)}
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

    </section>
  );
}
