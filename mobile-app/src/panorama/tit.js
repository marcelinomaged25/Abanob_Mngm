// بانوراما رسالة تيطس.
//
// كل المحتوى هنا موثّق من مصادر منشورة، ومفيش حاجة متألّفة:
//
// 1) تقسيم الرسالة (sections): القمص تادرس يعقوب ملاطي، "مقدمة رسالة تيطس"،
//    فقرة "أقسام الرسالة": إصحاح 1 وإصحاح 2 وإصحاح 3، قسم لكل إصحاح.
//
// 2) عناوين الأصحاحات (chapterTitles, events): قائمة الأصحاحات في المقدمة بتبدأ من إصحاح 2
//    ومبتجيبش 1، فاتاخد العنوان الرئيسي لتفسير إصحاح 1 ("شروط الأسقف").
//    الصياغة البسيطة لكل إصحاح من التفسير ومن نص الإصحاح نفسه.
//
// الرسالة مفيهاش جغرافيا فالخريطة بانوراما أحداث بس: طريق بيمر على الإصحاحات بالترتيب.

export default {
  book: "رسالة تيطس",
  chapters: 3,
  theme: "الحياة المسيحية العملية وخدمة الرعاية",
  source: {
    name: "تفسير القمص تادرس يعقوب ملاطي - موقع الأنبا تكلا هيمانوت",
    url: "https://st-takla.org/pub_Bible-Interpretations/Holy-Bible-Tafsir-02-New-Testament/Father-Tadros-Yacoub-Malaty/17-Resalet-Titas/Tafseer-Resalat-Titus__00-introduction.html",
  },

  sections: [
    { title: "القسم الأول", range: "1", from: { ch: 1 }, to: { ch: 1 } },
    { title: "القسم الثاني", range: "2", from: { ch: 2 }, to: { ch: 2 } },
    { title: "القسم الثالث", range: "3", from: { ch: 3 }, to: { ch: 3 } },
  ],

  events: [
    { chapter: 1, title: "شروط الأسقف" },
    { chapter: 2, title: "تعاليم فئات الشعب" },
    { chapter: 3, title: "العلاقات بالآخرين" },
  ],

  places: [],

  chapterTitles: [
    "شروط الأسقف",
    "تعاليم فئات الشعب",
    "العلاقات بالآخرين",
  ],

  // خريطة بانوراما أحداث (SVG): طريق بيمر على الإصحاحات بالترتيب.
  map: {
    width: 1100,
    height: 760,
    viewBox: "0 0 1100 760",
    route: `M 300 372
      C 330 379, 490 428, 550 428
      C 610 428, 770 379, 800 372`,
    anchors: [
      [1, 300, 372],
      [2, 550, 428],
      [3, 800, 372],
    ],
    anchorFracs: [[1, 0.0], [2, 0.5], [3, 1.0]],
    signposts: [
      { title: "القسم الأول", plain: "سيامة القسوس وشروطهم", range: "1", chapter: 1, x: 300, y: 250 },
      { title: "القسم الثاني", plain: "تعليم كل فئة من الشعب", range: "2", chapter: 2, x: 550, y: 250 },
      { title: "القسم الثالث", plain: "السلوك مع الآخرين", range: "3", chapter: 3, x: 800, y: 250 },
    ],
    flags: [],
    markers: [],
    caption: "",
    captionAt: [0, 0],
    bannerSide: {},
    terrainSvg: `
      <g stroke="#c9b27a" stroke-width="2" fill="none" stroke-linecap="round" opacity="0.8">
        <path d="M 40 700 C 200 660 330 720 480 690 C 640 660 780 725 1060 680"/>
        <path d="M 40 90 C 220 60 380 110 540 80 C 700 50 880 110 1060 70"/>
      </g>
`,
    decorSvg: `
      <g stroke="#7c5a33" stroke-width="2" fill="none" stroke-linecap="round">
        <g transform="translate(90,690)"><line x1="0" y1="0" x2="0" y2="-26" stroke="#6e4a1f" stroke-width="3"/><path d="M 0 -26 q -16 -8 -24 2 M 0 -26 q -8 -14 -22 -12 M 0 -26 q 16 -8 24 2 M 0 -26 q 8 -14 22 -12 M 0 -26 q 0 -10 0 -14" stroke="#5d7a3a" stroke-width="2.4"/></g>
        <g transform="translate(1010,700) scale(0.8)"><line x1="0" y1="0" x2="0" y2="-26" stroke="#6e4a1f" stroke-width="3"/><path d="M 0 -26 q -16 -8 -24 2 M 0 -26 q -8 -14 -22 -12 M 0 -26 q 16 -8 24 2 M 0 -26 q 8 -14 22 -12 M 0 -26 q 0 -10 0 -14" stroke="#5d7a3a" stroke-width="2.4"/></g>
      </g>
`,
  },

  chapterCards: [
    { title: "شروط الأسقف", plain: "بولس ترك تيطس في كريت ليرتب الأمور ويقيم قسوسا في كل مدينة، وبين شروط الأسقف، وطلب توبيخ المعلمين الفاسدين", place: "كريت" },
    { title: "تعاليم فئات الشعب", plain: "تيطس يعلّم الشيوخ والعجائز والشباب والعبيد، ويذكرهم أن نعمة الله ظهرت لتعلمنا أن نعيش بالتقوى", place: "كريت" },
    { title: "العلاقات بالآخرين", plain: "المؤمنون يخضعون للحكام ويكونون مستعدين لكل عمل صالح، ويتجنبون المباحثات الغبية، وبولس يختم بتحيات وأوصاف ختامية", place: "كريت" },
  ],
};
