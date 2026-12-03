import { useEffect, useRef } from "react";
import { Map, MapPin } from "lucide-react";

// كارت بانوراما السفر: بيظهر في صفحة القراءة اليومية طول فترة قراءة السفر،
// وبيحدد مكان إصحاح النهارده جوّه تقسيم السفر وأحداثه وأماكنه.
// الداتا جاية من src/panorama/ وكل سفر بيتضاف كداتا مش كود.

function sectionChapters(section) {
  const from = section.tickFrom ?? section.from.ch;
  const to = section.tickTo ?? section.to.ch;
  const chapters = [];
  for (let chapter = from; chapter <= to; chapter += 1) chapters.push(chapter);
  return chapters;
}

function isCurrentSection(section, chapter) {
  // إصحاح 11 متقسّم آيًا بين قسمين؛ tickFrom/tickTo بيحددوا القسم اللي
  // بياخد الإصحاح في العرض عشان ما يتحددش قسمين مع بعض.
  const from = section.tickFrom ?? section.from.ch;
  const to = section.tickTo ?? section.to.ch;
  return chapter >= from && chapter <= to;
}

// توسيط عنصر أفقيًا جوّه شريط سكرول من غير ما نحرّك سكرول الصفحة نفسها.
// (scrollLeft + delta شغال في الاتجاهين LTR و RTL-السالب في كروم)
function centerHorizontally(container, element) {
  if (!container || !element) return;
  const cRect = container.getBoundingClientRect();
  const eRect = element.getBoundingClientRect();
  const delta = (eRect.left + eRect.right) / 2 - (cRect.left + cRect.right) / 2;
  container.scrollTo({ left: container.scrollLeft + delta, behavior: "smooth" });
}

export default function PanoramaCard({ book, chapter }) {
  const trackRef = useRef(null);
  const activeSectionRef = useRef(null);
  const eventsRef = useRef(null);
  const activeEventRef = useRef(null);
  const placesRef = useRef(null);
  const activePlaceRef = useRef(null);

  // لفّ الشرائط عشان موضع إصحاح النهارده يكون ظاهر في النص.
  useEffect(() => {
    centerHorizontally(trackRef.current, activeSectionRef.current);
    centerHorizontally(eventsRef.current, activeEventRef.current);
    centerHorizontally(placesRef.current, activePlaceRef.current);
  }, [chapter]);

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

      <div className="panorama-track" role="list" ref={trackRef}>
        {book.sections.map((section, index) => {
          const active = isCurrentSection(section, chapter);
          return (
            <div
              key={section.title}
              role="listitem"
              ref={active ? activeSectionRef : null}
              className={`pano-section${active ? " active" : ""}`}
            >
              {section.partOf && <span className="pano-partof">{section.partOf}</span>}
              <div className="pano-section-top">
                <span className="pano-section-num">{index + 1}</span>
                <h4>{section.title}</h4>
              </div>
              <span className="pano-range">إصحاح {section.range}</span>
              <div className="pano-chapters">
                {sectionChapters(section).map((c) => (
                  <span
                    key={c}
                    className={`pano-ch${c === chapter ? " current" : ""}`}
                    title={book.chapterTitles?.[c - 1]}
                  >
                    {c}
                  </span>
                ))}
              </div>
              {active && <span className="pano-here">إنت هنا: إصحاح {chapter}</span>}
            </div>
          );
        })}
      </div>

      {book.events?.length > 0 && (
        <div className="panorama-block">
          <h4 className="panorama-block-title">أحداث رئيسية</h4>
          <div className="panorama-events" ref={eventsRef}>
            {book.events.map((event) => (
              <span
                key={`${event.chapter}-${event.title}`}
                ref={event.chapter === chapter ? activeEventRef : null}
                className={`pano-event${event.chapter === chapter ? " current" : ""}`}
              >
                <b>{event.chapter}</b>
                {event.title}
              </span>
            ))}
          </div>
        </div>
      )}

      {book.places?.length > 0 && (
        <div className="panorama-block">
          <h4 className="panorama-block-title">
            <MapPin size={15} /> أماكن في رحلة السفر
          </h4>
          <div className="panorama-places" ref={placesRef}>
            {book.places.map((place) => (
              <span
                key={`${place.name}-${place.chapter}`}
                ref={place.chapter === chapter ? activePlaceRef : null}
                className={`pano-place${place.chapter === chapter ? " current" : ""}`}
              >
                <i aria-hidden="true" />
                <b>{place.name}</b>
                <small>
                  {place.note} · إصحاح {place.chapter}
                </small>
              </span>
            ))}
          </div>
          <p className="panorama-note">ترتيب الأماكن تقريبي، من نصوص الأصحاحات نفسها.</p>
        </div>
      )}

      <p className="panorama-source">
        المحتوى من {book.source.name} ·{" "}
        <a href={book.source.url} target="_blank" rel="noreferrer">
          المصدر
        </a>
      </p>
    </section>
  );
}
