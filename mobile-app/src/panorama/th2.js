// بانوراما رسالة تسالونيكي الثانية.
//
// كل المحتوى هنا موثّق من مصادر منشورة، ومفيش حاجة متألّفة:
//
// 1) تقسيم الرسالة (sections) وعناوين الأصحاحات (chapterTitles, events): القمص تادرس يعقوب ملاطي،
//    "مقدمة رسالة تسالونيكي الثانية"، فقرة "أقسام الرسالة": ثلاثة أقسام رئيسية، كل قسم إصحاح
//    (افتخاره بهم، إنسان الخطية، وصايا عملية).
//
// 2) الصياغة البسيطة لكل إصحاح من التفسير ومن نص الإصحاح نفسه.
//
// الرسالة مفيهاش جغرافيا فالخريطة بانوراما أحداث بس: طريق بيمر على الإصحاحات بالترتيب.

export default {
  book: "رسالة تسالونيكي الثانية",
  chapters: 3,
  theme: "الثبات في انتظار مجيء الرب",
  source: {
    name: "تفسير القمص تادرس يعقوب ملاطي - موقع الأنبا تكلا هيمانوت",
    url: "https://st-takla.org/pub_Bible-Interpretations/Holy-Bible-Tafsir-02-New-Testament/Father-Tadros-Yacoub-Malaty/14-Resalet-Tasaloneeky-2/Tafseer-Resalat-Tasaloneekie-2__00-introduction.html",
  },

  sections: [
    { title: "القسم الأول", range: "1", from: { ch: 1 }, to: { ch: 1 } },
    { title: "القسم الثاني", range: "2", from: { ch: 2 }, to: { ch: 2 } },
    { title: "القسم الثالث", range: "3", from: { ch: 3 }, to: { ch: 3 } },
  ],

  events: [
    { chapter: 1, title: "افتخاره بهم" },
    { chapter: 2, title: "إنسان الخطية" },
    { chapter: 3, title: "وصايا عملية" },
  ],

  places: [],

  chapterTitles: [
    "افتخاره بهم",
    "إنسان الخطية",
    "وصايا عملية",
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
      { title: "القسم الأول", plain: "افتخاره بهم", range: "1", chapter: 1, x: 300, y: 250 },
      { title: "القسم الثاني", plain: "إنسان الخطية", range: "2", chapter: 2, x: 550, y: 250 },
      { title: "القسم الثالث", plain: "وصايا عملية", range: "3", chapter: 3, x: 800, y: 250 },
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
    { title: "افتخاره بهم", plain: "بولس يشكر الله على نمو إيمانهم وصبرهم في الضيقات، ويعلن دينونة الله العادلة عند ظهور الرب يسوع، ويصلي لأجلهم", place: "تسالونيكي" },
    { title: "إنسان الخطية", plain: "لا تتزعزعوا سريعًا عن ذهنكم بخصوص مجيء الرب، لأنه يأتي الارتداد أولًا ويستعلن إنسان الخطية، والله اختاركم للخلاص", place: "تسالونيكي" },
    { title: "وصايا عملية", plain: "بولس يطلب صلواتهم، ويحذرهم من الأخ الذي يسلك بلا ترتيب، ومن لا يعمل لا يأكل، ويختم بالسلام", place: "تسالونيكي" },
  ],
};
