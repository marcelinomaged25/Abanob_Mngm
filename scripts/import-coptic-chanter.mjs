#!/usr/bin/env node
// يستورد كتالوج Coptic Chanter العام (catalog/v1) ويحوّله لملف واحد جوه الريبو،
// عشان التطبيق ما يتصلش بموقعهم وقت التشغيل.
//
// التشغيل:  node scripts/import-coptic-chanter.mjs
//
// الملف الناتج بيتكتب مرتين: react-app/src/hymnsCatalog.json و mobile-app/src/hymnsCatalog.json،
// لأن الويب والموبايل مشروعين Vite منفصلين ومش بيتشاركوا ملفات.
//
// اللي بناخده من الكتالوج: المعرّفات والعناوين (عربي/إنجليزي) وشجرة التصنيف بس.
// مش بناخد الصوت ولا التوقيتات ولا النوتة ولا كلمات الألحان — إحنا بنعمل لينك لصفحة اللحن عندهم.

import { writeFile } from "node:fs/promises";

const CATALOG_URL = "https://www.copticchanter.com/catalog/v1/index.json";
const HYMN_URL = "https://www.copticchanter.com/hymn/?id=";
const OUTPUTS = ["../react-app/src/hymnsCatalog.json", "../mobile-app/src/hymnsCatalog.json"];

const entryId = (entry) => {
  if (typeof entry === "string") return entry;
  if (!entry || typeof entry !== "object") return "";
  return entry.id || entry.recording || entry.text || "";
};

const response = await fetch(CATALOG_URL, { headers: { accept: "application/json" } });
if (!response.ok) throw new Error(`تعذر تحميل الكتالوج: ${response.status} ${response.statusText}`);
const catalog = await response.json();
if (catalog.schema !== 2) throw new Error(`schema ${catalog.schema} مش مدعوم — السكربت متظبط على schema 2`);

const textById = new Map((catalog.texts || []).map((text) => [text.id, text]));
const recordingById = new Map((catalog.recordings || []).map((recording) => [recording.id, recording]));

// اللحن في الشجرة ممكن يكون معرّف نص، أو معرّف تسجيل بيشاور على النص.
const titlesOf = (id) => {
  const text = textById.get(id) || textById.get(recordingById.get(id)?.text);
  if (!text) return null;
  return { ar: text.titles?.arabic || "", en: text.titles?.english || "" };
};

const hymns = {};
const dropped = new Set();

// أسماء الخدمات (التسبحة، رفع البخور، القداس، ألحان خاصة) من الكتالوج نفسه.
const serviceTitles = new Map(
  (catalog.services || []).map((service) => [service.id, service.titles || {}]),
);

// كل مجموعة جوه الـcollection بتبقى صف واحد في التطبيق، واللي جواه هو الألحان.
// القسم اللي له service بياخد اسم الخدمة، والقسم اللي من غير service بياخد اسم الـpart
// اللي هو جواه (زي "التسبحة" اللي بتلم تسبحة عشية ونص الليل وباكر)، وإلا اسمه هو.
const groupKeyOf = (section, partBySection) => {
  const sectionKey = section.service || section.id || "";
  const part = partBySection.get(sectionKey);
  return section.service || (part && part.id) || sectionKey;
};

const groupTitlesOf = (section, partBySection) => {
  if (section.service) return serviceTitles.get(section.service) || {};
  const part = partBySection.get(section.service || section.id || "");
  return (part && part.titles) || section.titles || {};
};

const shelves = [];
for (const shelf of catalog.library || []) {
  const collections = [];
  for (const collection of shelf.collections || []) {
    const partBySection = new Map();
    for (const part of collection.parts || []) {
      for (const key of part.sections || []) partBySection.set(key, part);
    }

    const seen = new Set();
    const groups = [];
    const byKey = new Map();
    for (const section of collection.sections || []) {
      const key = groupKeyOf(section, partBySection);
      let bucket = byKey.get(key);
      if (!bucket) {
        const titles = groupTitlesOf(section, partBySection);
        bucket = {
          key,
          titles: { ar: titles.arabic || "", en: titles.english || "" },
          entries: [],
        };
        byKey.set(key, bucket);
        groups.push(bucket);
      }
      for (const raw of section.entries || []) {
        const id = entryId(raw);
        if (!id || seen.has(id)) continue;
        const titles = titlesOf(id);
        if (!titles) {
          dropped.add(id);
          continue;
        }
        seen.add(id);
        hymns[id] = titles;
        bucket.entries.push(id);
      }
    }

    for (let index = groups.length - 1; index >= 0; index -= 1) {
      if (!groups[index].entries.length) groups.splice(index, 1);
    }
    if (!groups.length) continue;

    // لو فيه مجموعة من غير اسم، بنلم الكل في مجموعة واحدة باسم الـcollection نفسها
    // بدل ما يظهر صف من غير عنوان. (مش بيحصل في الكتالوج الحالي.)
    if (groups.some((group) => !group.titles.ar && !group.titles.en)) {
      groups.splice(
        0,
        groups.length,
        {
          key: collection.id,
          titles: {
            ar: collection.titles?.arabic || "",
            en: collection.titles?.english || "",
          },
          entries: groups.flatMap((group) => group.entries),
        },
      );
    }

    collections.push({
      id: collection.id,
      titles: {
        ar: collection.titles?.arabic || "",
        en: collection.titles?.english || "",
      },
      groups,
    });
  }
  if (!collections.length) continue;
  shelves.push({
    id: shelf.id,
    titles: { ar: shelf.titles?.arabic || "", en: shelf.titles?.english || "" },
    collections,
  });
}

const snapshot = {
  source: CATALOG_URL,
  schema: catalog.schema,
  version: catalog.version || "",
  catalogUpdated: catalog.updated || "",
  importedAt: new Date().toISOString().slice(0, 10),
  hymnUrlTemplate: HYMN_URL,
  shelves,
  hymns,
};

const body = `${JSON.stringify(snapshot, null, 2)}\n`;
for (const relative of OUTPUTS) {
  const target = new URL(relative, import.meta.url);
  await writeFile(target, body, "utf8");
  console.log(`كتبت ${target.pathname.replace(/^.*\/(react-app|mobile-app)\//, "$1/")}`);
}

const hymnCount = Object.keys(hymns).length;
const collectionCount = shelves.reduce((total, shelf) => total + shelf.collections.length, 0);
const groupCount = shelves.reduce(
  (total, shelf) =>
    total + shelf.collections.reduce((inner, collection) => inner + collection.groups.length, 0),
  0,
);
console.log(
  `الأقسام: ${shelves.length} • المجموعات: ${collectionCount} • الصفوف: ${groupCount} • الألحان: ${hymnCount} • ` +
    `معرّفات في الشجرة من غير عنوان (اتخطّت): ${dropped.size}`,
);
if (dropped.size) console.log([...dropped].sort().join("\n"));
