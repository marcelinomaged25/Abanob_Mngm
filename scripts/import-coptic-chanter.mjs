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

const shelves = [];
for (const shelf of catalog.library || []) {
  const collections = [];
  for (const collection of shelf.collections || []) {
    const seen = new Set();
    const sections = [];
    const byService = new Map();
    for (const section of collection.sections || []) {
      // أقسام الخدمة اللي من غير اسم (service فاضي) بتتجمّع في قسم واحد بدل ما تتفرّق.
      const service = section.service || "";
      let bucket = byService.get(service);
      if (!bucket) {
        bucket = { service, entries: [] };
        byService.set(service, bucket);
        sections.push(bucket);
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
    for (let index = sections.length - 1; index >= 0; index -= 1) {
      if (!sections[index].entries.length) sections.splice(index, 1);
    }
    if (!sections.length) continue;
    collections.push({
      id: collection.id,
      titles: {
        ar: collection.titles?.arabic || "",
        en: collection.titles?.english || "",
      },
      sections,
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
console.log(
  `الأقسام: ${shelves.length} • المجموعات: ${collectionCount} • الألحان: ${hymnCount} • ` +
    `معرّفات في الشجرة من غير عنوان (اتخطّت): ${dropped.size}`,
);
if (dropped.size) console.log([...dropped].sort().join("\n"));
