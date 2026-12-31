import { useState } from "react";
import { BookOpen, Check, Heart, HeartHandshake, Lock, RotateCcw, ShieldCheck, Sparkles } from "lucide-react";
import "./confession.css";

const POSITIVE_GROUPS = [
  {
    id: "prayer",
    title: "الصلاة",
    items: ["الاهتمام بها", "مقدارها", "نوعيتها", "المشاكل المتعلقة بها"],
  },
  {
    id: "bible",
    title: "الكتاب المقدس",
    subtitle: "العهد الجديد والعهد القديم",
    items: ["المواظبة على القراءة", "التأمل والتطبيق"],
  },
  {
    id: "mercy",
    title: "أعمال الرحمة",
    items: ["الصدقة", "العشور", "البكور"],
  },
  {
    id: "practices",
    title: "الممارسات الروحية",
    items: ["القراءة الروحية", "التداريب", "الصوم", "التناول", "الذهاب للكنيسة"],
  },
];

const NEGATIVE_GROUPS = [
  {
    id: "people",
    title: "علاقتي بالناس",
    items: [
      "غضب",
      "خصام",
      "إساءة",
      "تقصير",
      "كبرياء",
      "معاشرات رديئة",
      "قساوة",
      "محبة المديح والكرامة",
      "الرياء",
      "نفاق",
      "ظلم",
      "غش",
      "عثرة الآخرين",
    ],
  },
  {
    id: "tongue",
    title: "خطايا اللسان",
    items: [
      "كذب",
      "نميمة",
      "إدانة",
      "تجديف",
      "حلفان",
      "شتيمة",
      "تهكم",
      "ثرثرة",
      "هزار سخيف",
      "مناقشات غبية",
      "كلام غير لائق",
    ],
  },
  {
    id: "thought",
    title: "خطايا الفكر",
    items: [
      "أفكار زنا أو شهوة أخرى",
      "غضب",
      "حقد",
      "حسد",
      "إدانة",
      "انتقام",
      "سوء ظن",
      "أحلام يقظة",
      "شك",
      "كبرياء (بالفكر)",
    ],
  },
  {
    id: "heart",
    title: "خطايا القلب",
    items: ["حسد", "غيرة", "كراهية", "تذمر", "شهوة جسد", "غيظ"],
  },
  {
    id: "deed",
    title: "خطايا الفعل",
    items: ["زنا", "سرقة", "شجار", "سكر", "إهمال", "عصيان", "عادات رديئة"],
  },
  {
    id: "senses",
    title: "خطايا الحواس",
    items: ["النظر", "السمع", "اللمس"],
  },
];

const ETIQUETTE_POINTS = [
  "اجلس أمام أب اعترافك، واعترف له بكل ما فعلت بالتفصيل وبكل ضعفاتك دون أن تخفي أو تؤجل شيئًا.",
  "راعِ أن تكون مركزًا في اعترافك.",
  "لا تبرر الخطية أنك فعلتها لتصرفات الآخرين.",
  "راعِ وقت الكاهن وصحته ووقت باقي المعترفين أثناء الاعتراف فلا تُطِل بدون داعٍ.",
  "راعِ سرية اعترافك والتوجيهات التي يعطيها لك أب الاعتراف.",
  "يجب أن تصلي قبل الاعتراف واطلب من الله أن يكلمك على لسان أب الاعتراف ويعطيك الإرشاد والنصح والتدريب الذي ينفع حياتك الروحية.",
  "بعد الاعتراف: ليتك تعود إلى المنزل مباشرة وحافظ على هدوئك الداخلي وأكمل اليوم في صلاتك وتأملاتك.",
];

const VERSES = [
  {
    text: "«مَنْ يَكْتُمُ خَطَايَاهُ لَا يَنْجَحُ، وَمَنْ يُقِرُّ بِهَا وَيَتْرُكُهَا يُرْحَمُ»",
    ref: "أمثال 28: 13",
  },
  {
    text: "«إِنِ اعْتَرَفْنَا بِخَطَايَانَا فَهُوَ أَمِينٌ وَعَادِلٌ، حَتَّى يَغْفِرَ لَنَا خَطَايَانَا وَيُطَهِّرَنَا مِنْ كُلِّ إِثْمٍ»",
    ref: "1 يوحنا 1: 9",
  },
  {
    text: "«أَنْتَ لَمْ تَكْذِبْ عَلَى النَّاسِ بَلْ عَلَى اللهِ»",
    ref: "قصة حنانيا وسفيرة — أعمال الرسل 5: 3",
  },
  {
    text: "«يَكُونُ فَرَحٌ فِي السَّمَاءِ بِخَاطِئٍ وَاحِدٍ يَتُوبُ أَكْثَرَ مِنْ تِسْعَةٍ وَتِسْعِينَ بَارًّا لَا يَحْتَاجُونَ إِلَى تَوْبَةٍ»",
    ref: "لوقا 15: 7",
  },
];

export default function ConfessionGuidePage() {
  const [tab, setTabState] = useState(() => {
    const t = new URLSearchParams(window.location.search).get("tab");
    return ["positive", "negative", "etiquette", "verses"].includes(t) ? t : "positive";
  });
  const setTab = (next) => {
    setTabState(next);
    try {
      const url = new URL(window.location.href);
      url.searchParams.set("tab", next);
      window.history.replaceState(null, "", `${url.pathname}${url.search}${url.hash}`);
    } catch {
      /* ignore */
    }
  };
  // Kept strictly in memory (never sent to any server or saved to localStorage) for complete privacy.
  const [selected, setSelected] = useState([]);

  const toggleItem = (groupTitle, item) => {
    const key = `${groupTitle} — ${item}`;
    setSelected((prev) => (prev.includes(key) ? prev.filter((k) => k !== key) : [...prev, key]));
  };

  return (
    <main className="confession-page">
      <section className="confession-hero">
        <div className="confession-hero-badge">
          <Sparkles size={14} />
          <span>استعداد هادئ قبل الاعتراف</span>
        </div>
        <h1>إرشادات الاعتراف</h1>
        <p className="confession-hero-sub">
          خد دقيقتين في هدوء مع ربنا قبل ما تقعد مع أبونا. راجع قلبك بوداعة ومن غير خوف، واضغط على أي نقطة عايز
          تفتكر تقولها لأبونا.
        </p>
        <div className="confession-hero-verse">
          «يَكُونُ فَرَحٌ فِي السَّمَاءِ بِخَاطِئٍ وَاحِدٍ يَتُوبُ أَكْثَرَ مِنْ تِسْعَةٍ وَتِسْعِينَ بَارًّا لَا
          يَحْتَاجُونَ إِلَى تَوْبَةٍ»
          <small>لوقا 15: 7</small>
        </div>
        <div className="confession-privacy-note">
          <Lock size={14} />
          <span>اختياراتك هنا خاصة بيك لوحدك ومش بتتحفظ في أي مكان</span>
        </div>
      </section>

      <nav className="confession-tabs" aria-label="أقسام إرشادات الاعتراف">
        <button
          type="button"
          className={`confession-tab ${tab === "positive" ? "active" : ""}`}
          onClick={() => setTab("positive")}
        >
          <Sparkles size={16} />
          <span>الجهاد الإيجابي</span>
        </button>
        <button
          type="button"
          className={`confession-tab ${tab === "negative" ? "active" : ""}`}
          onClick={() => setTab("negative")}
        >
          <ShieldCheck size={16} />
          <span>الجهاد السلبي</span>
        </button>
        <button
          type="button"
          className={`confession-tab ${tab === "etiquette" ? "active" : ""}`}
          onClick={() => setTab("etiquette")}
        >
          <HeartHandshake size={16} />
          <span>عند الاعتراف وآدابه</span>
        </button>
        <button
          type="button"
          className={`confession-tab ${tab === "verses" ? "active" : ""}`}
          onClick={() => setTab("verses")}
        >
          <BookOpen size={16} />
          <span>آيات وتشجيع</span>
        </button>
      </nav>

      {tab === "positive" && (
        <section className="confession-card">
          <div className="confession-card-head">
            <div>
              <span className="confession-kicker">أولاً</span>
              <h2>الجهاد الإيجابي (النمو الروحي واقتناء الفضيلة)</h2>
              <p>اضغط على أي نقطة محتاج تتكلم فيها مع أبونا أو تطلب فيها تدريب روحي.</p>
            </div>
          </div>
          <div className="confession-groups">
            {POSITIVE_GROUPS.map((group) => (
              <div key={group.id} className="confession-group">
                <h3 className="confession-group-title">
                  <span>{group.title}</span>
                  {group.subtitle ? <span className="confession-group-sub">({group.subtitle})</span> : null}
                </h3>
                <div className="confession-chips">
                  {group.items.map((item) => {
                    const key = `${group.title} — ${item}`;
                    const isSelected = selected.includes(key);
                    return (
                      <button
                        key={item}
                        type="button"
                        className={`confession-chip ${isSelected ? "selected" : ""}`}
                        onClick={() => toggleItem(group.title, item)}
                        aria-pressed={isSelected}
                      >
                        {isSelected ? <Check size={14} /> : null}
                        <span>{item}</span>
                      </button>
                    );
                  })}
                </div>
              </div>
            ))}
          </div>
        </section>
      )}

      {tab === "negative" && (
        <section className="confession-card">
          <div className="confession-card-head">
            <div>
              <span className="confession-kicker">ثانيًا</span>
              <h2>الجهاد السلبي (مقاومة الخطية)</h2>
              <p>راجع نفسك بصدق ووداعة أمام الله، وعلّم على النقاط اللي عايز تفتكرها وقت الاعتراف.</p>
            </div>
          </div>
          <div className="confession-groups">
            {NEGATIVE_GROUPS.map((group) => (
              <div key={group.id} className="confession-group">
                <h3 className="confession-group-title">{group.title}</h3>
                <div className="confession-chips">
                  {group.items.map((item) => {
                    const key = `${group.title} — ${item}`;
                    const isSelected = selected.includes(key);
                    return (
                      <button
                        key={item}
                        type="button"
                        className={`confession-chip ${isSelected ? "selected" : ""}`}
                        onClick={() => toggleItem(group.title, item)}
                        aria-pressed={isSelected}
                      >
                        {isSelected ? <Check size={14} /> : null}
                        <span>{item}</span>
                      </button>
                    );
                  })}
                </div>
              </div>
            ))}
          </div>
        </section>
      )}

      {tab === "etiquette" && (
        <section className="confession-card">
          <div className="confession-prayer-box">
            <span className="confession-kicker">في ذهابك لأب اعترافك ردّد في قلبك</span>
            <p>«قَلْبًا نَقِيًّا اخْلُقْ فِيَّ يَا اللهُ، وَرُوحًا مُسْتَقِيمًا جَدِّدْ فِي أَحْشَائِي»</p>
          </div>
          <div className="confession-card-head">
            <div>
              <span className="confession-kicker">بهدوء وتركيز</span>
              <h2>عند الاعتراف وآداب الاعتراف</h2>
            </div>
          </div>
          <ol className="confession-list">
            {ETIQUETTE_POINTS.map((point, index) => (
              <li key={index}>
                <span className="confession-list-num">{index + 1}</span>
                <span>{point}</span>
              </li>
            ))}
          </ol>
        </section>
      )}

      {tab === "verses" && (
        <section className="confession-card">
          <div className="confession-card-head">
            <div>
              <span className="confession-kicker">ماذا تقول عند الاعتراف</span>
              <h2>الاعتراف توبة صادقة وفرح في السماء</h2>
              <p>
                اعلم أنه ليس سرد خطايانا، إنما هو توبة صادقة دافعها الندم ورغبة قوية على تغيير السيرة. والاعتراف هو أن
                نذكر جميع الخطايا أمام الله في سمع الأب الكاهن لنأخذ الحل منه.
              </p>
            </div>
          </div>
          <div className="confession-verses">
            {VERSES.map((v) => (
              <article key={v.ref} className="confession-verse-card">
                <blockquote>{v.text}</blockquote>
                <span>{v.ref}</span>
              </article>
            ))}
          </div>
        </section>
      )}

      {selected.length > 0 && (
        <section className="confession-summary" aria-live="polite">
          <div className="confession-summary-head">
            <div>
              <span className="confession-kicker">
                <Heart size={13} style={{ verticalAlign: "middle", marginLeft: 4 }} />
                نقاطك الخاصة ({selected.length})
              </span>
              <h2 style={{ margin: 0, fontSize: 16 }}>الحاجات اللي علّمت عليها عشان تفتكرها قدام أبونا</h2>
            </div>
            <button type="button" className="confession-clear-btn" onClick={() => setSelected([])}>
              <RotateCcw size={14} />
              <span>امسح اختياراتي</span>
            </button>
          </div>
          <div className="confession-chips">
            {selected.map((entry) => (
              <button
                key={entry}
                type="button"
                className="confession-chip selected"
                onClick={() => setSelected((prev) => prev.filter((k) => k !== entry))}
                title="اضغط لإزالة النقطة"
              >
                <Check size={14} />
                <span>{entry}</span>
              </button>
            ))}
          </div>
        </section>
      )}
    </main>
  );
}
