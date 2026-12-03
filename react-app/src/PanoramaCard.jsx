import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { Map } from "lucide-react";

// كارت بانوراما السفر: خريطة توضيحية لرحلة السفر بتظهر في صفحة القراءة
// اليومية طول فترة قراءة السفر، وإصحاح النهارده متعلّم عليها.
// الخريطة عبارة عن طريق متعرّج بيربط أماكن الأحداث بترتيب السفر، كل إصحاح
// ليه نقطة على الطريق، ولافتات لأقسام السفر وأعلام لأحداثه الرئيسية.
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

export default function PanoramaCard({ book, chapter }) {
  const map = book.map;
  const scrollRef = useRef(null);
  const routeRef = useRef(null);
  const todayRef = useRef(null);
  const [layout, setLayout] = useState(null);

  // قياس الطريق وتوزيع الإصحاحات واللافتات والأعلام عليه
  useLayoutEffect(() => {
    const path = routeRef.current;
    if (!path || !map) return undefined;
    const total = path.getTotalLength();
    const nearestFrac = (x, y) => {
      let best = 0;
      let bestDist = Infinity;
      for (let i = 0; i <= 3000; i += 1) {
        const p = path.getPointAtLength((total * i) / 3000);
        const d = (p.x - x) ** 2 + (p.y - y) ** 2;
        if (d < bestDist) {
          bestDist = d;
          best = i / 3000;
        }
      }
      return best;
    };
    const anchorFracs = map.anchors.map(([c, x, y]) => [c, nearestFrac(x, y)]);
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
      const p = pt(s.chapter);
      const lines = splitTitle(s.title);
      const width = Math.max(...lines.map((l) => l.length)) * 8.6 + 20;
      const height = 26 + (lines.length - 1) * 13 + 12;
      const boardY = p.y + s.side * 56 - (s.side < 0 ? height : 0);
      return { ...s, lines, width, height, x: p.x, y: p.y, boardY };
    });
    const flags = map.flags.map((f) => {
      const p = pt(f.chapter);
      return { ...f, x: p.x, y: p.y };
    });
    const today = pt(chapter);
    const hasSignUp = signposts.some((s) => s.chapter === chapter && s.side === -1);
    const bannerDir = map.bannerSide?.[chapter] || (hasSignUp ? 1 : -1);
    setLayout({ milestones, signposts, flags, today, bannerDir });
  }, [map, book.chapters, chapter]);

  // لفّ الخريطة عشان إصحاح النهارده يكون في النص
  useEffect(() => {
    if (layout) centerHorizontally(scrollRef.current, todayRef.current);
  }, [layout, chapter]);

  if (!map) return null;
  const todayMilestone = layout?.milestones.find((m) => m.c === chapter);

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
                  <line
                    x1={s.x}
                    y1={s.y + s.side * 12}
                    x2={s.x}
                    y2={s.boardY + (s.side < 0 ? s.height : 0)}
                  />
                  <rect
                    x={s.x - s.width / 2}
                    y={s.boardY}
                    width={s.width}
                    height={s.height}
                    rx={5}
                  />
                  {s.lines.map((line, i) => (
                    <text
                      key={line}
                      className="map-signpost-title"
                      x={s.x}
                      y={s.boardY + 16 + i * 13}
                    >
                      {line}
                    </text>
                  ))}
                  <text className="map-signpost-range" x={s.x} y={s.boardY + s.height - 6}>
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
                    <text x={f.x} y={fy2 + f.side * 14}>
                      {f.title}
                    </text>
                  </g>
                );
              })}

              {/* نقاط الإصحاحات على الطريق */}
              {layout.milestones.map((m) => {
                const current = m.c === chapter;
                return (
                  <g
                    key={m.c}
                    ref={current ? todayRef : null}
                    className={`map-ms${current ? " current" : ""}`}
                  >
                    <title>{book.chapterTitles?.[m.c - 1]}</title>
                    {current && <circle className="map-ms-halo" cx={m.x} cy={m.y} r={19} />}
                    <circle className="map-ms-circle" cx={m.x} cy={m.y} r={current ? 13 : 10} />
                    <text className="map-ms-num" x={m.x} y={m.y + 3.5}>
                      {m.c}
                    </text>
                  </g>
                );
              })}

              {/* لافتة "إنت هنا" */}
              {todayMilestone && (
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
              )}
            </>
          )}
        </svg>
      </div>

      <p className="panorama-note">
        الخريطة رسم توضيحي تقريبي لرحلة السفر، مش خريطة جغرافية دقيقة - والأماكن
        مأخوذة من نصوص الأصحاحات نفسها.
      </p>
      <p className="panorama-source">
        المحتوى من {book.source.name} ·{" "}
        <a href={book.source.url} target="_blank" rel="noreferrer">
          المصدر
        </a>
      </p>
    </section>
  );
}
