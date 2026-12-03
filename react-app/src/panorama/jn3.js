// بانوراما رسالة يوحنا الثالثة.
//
// كل المحتوى هنا موثّق من مصادر منشورة، ومفيش حاجة متألّفة:
//
// 1) تقسيم الرسالة (sections): القمص تادرس يعقوب ملاطي، مقدمة التفسير، فقرة "أقسام الرسالة" (أربعة أقسام على مستوى الأعداد في إصحاح واحد)، فاتجمعت في قسم واحد.
//
// 2) عناوين الأصحاحات (chapterTitles, events): الرسالة إصحاح واحد، فالعنوان من التفسير.
//    الصياغة البسيطة لكل إصحاح من التفسير ومن نص الإصحاح نفسه.
//
// الرسالة مفيهاش جغرافيا فالخريطة بانوراما أحداث بس: طريق بيمر على الإصحاحات بالترتيب.

export default {
  book: "رسالة يوحنا الثالثة",
  chapters: 1,
  theme: "إضافة الغرباء والسلوك في الحق",
  source: {
    name: "تفسير القمص تادرس يعقوب ملاطي - موقع الأنبا تكلا هيمانوت",
    url: "https://st-takla.org/pub_Bible-Interpretations/Holy-Bible-Tafsir-02-New-Testament/Father-Tadros-Yacoub-Malaty/25-Risalat-Uohana-El-Thaletha/Tafseer-John-III__00-introduction.html",
  },

  sections: [
    { title: "الرسالة كلها", range: "1", from: { ch: 1 }, to: { ch: 1 } },
  ],

  events: [
    { chapter: 1, title: "رسالة يوحنا الثالثة" },
  ],

  places: [],

  chapterTitles: [
    "رسالة يوحنا الثالثة",
  ],

  // خريطة بانوراما أحداث (SVG): طريق بيمر على الإصحاحات بالترتيب.
  map: {
    width: 1100,
    height: 760,
    viewBox: "0 0 1100 760",
    route: `M 490 372 L 550 372`,
    anchors: [
      [1, 550, 372],
    ],
    anchorFracs: [[1, 1.0]],
    signposts: [
      { title: "الرسالة كلها", plain: "الرسالة كلها", range: "1", chapter: 1, x: 550, y: 250 },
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
    { title: "رسالة يوحنا الثالثة", plain: "الشيخ يكتب لغايس الحبيب ويفرح بسلوكه في الحق وإضافته للإخوة الغرباء، ويذكر ديوتريفس الذي يحب أن يكون الأول، ويشهد لديمتريوس", place: "أفسس" },
  ],
};
