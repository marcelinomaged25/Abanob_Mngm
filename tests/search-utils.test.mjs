import assert from "node:assert/strict";
import test from "node:test";
import {
  filterAndRankByText,
  filterAndRankPeople,
  normalizeSearchText,
  scoreTextMatch,
} from "../react-app/src/searchUtils.js";

const people = [
  { name: "جابر ميلاد", phone1: "01223334444", group: "1", servant: "أبانوب عادل", address: "شارع أبو بكر" },
  { name: "مينا صابر", phone1: "01005556666", group: "2", servant: "أبانوب عادل", address: "شبرا مصر" },
  { name: "أبانوب ملاك جرجس", phone1: "01287778888", group: "3", servant: "ميلاد عدلي", address: "المطرية" },
  { name: "مينا إبراهيم ثابت", phone1: "01119990000", group: "10", servant: "مارك", address: "العبور" },
  { name: "إبراهيم عادل", phone1: "01221112222", group: "1", servant: "أبانوب عادل", address: "شبرا" },
  { name: "بولا بيشوي", phone1: "01550001111", group: "2", servant: "ميلاد عدلي", address: "عين شمس" },
  { name: "عبد المسيح جرجس", phone1: "01200001234", group: "4", servant: "أبانوب عادل", address: "أبو زعبل" },
];

test("2-letter prefix 'اب' only matches word starts in names, not middle substrings or servant/address", () => {
  const results = filterAndRankPeople(people, "اب", {
    includePhone: true,
    includeGroup: true,
    includeServant: true,
    includeAddress: true,
  });
  assert.deepEqual(
    results.map((p) => p.name),
    ["أبانوب ملاك جرجس", "إبراهيم عادل", "مينا إبراهيم ثابت"],
  );
});

test("spaced letters 'ا ب' require distinct words starting with 'ا' and 'ب'", () => {
  const results = filterAndRankPeople(people, "ا ب");
  assert.deepEqual(results, []);
  const withMatch = filterAndRankPeople([...people, { name: "أبانوب بولس" }], "ا ب");
  assert.deepEqual(
    withMatch.map((p) => p.name),
    ["أبانوب بولس"],
  );
});

test("multi-word search supports skipping middle name and out-of-order words", () => {
  assert.deepEqual(
    filterAndRankPeople(people, "ابانوب جرجس").map((p) => p.name),
    ["أبانوب ملاك جرجس"],
  );
  assert.deepEqual(
    filterAndRankPeople(people, "جرجس ابانوب").map((p) => p.name),
    ["أبانوب ملاك جرجس"],
  );
});

test("compound Arabic names match with or without spaces", () => {
  assert.deepEqual(
    filterAndRankPeople(people, "عبدالمسيح").map((p) => p.name),
    ["عبد المسيح جرجس"],
  );
});

test("group number search matches exact group number without matching '10' for '1'", () => {
  assert.deepEqual(
    filterAndRankPeople(people, "1", { includeGroup: true }).map((p) => p.name),
    ["جابر ميلاد", "إبراهيم عادل"],
  );
  assert.deepEqual(
    filterAndRankPeople(people, "جروب ١", { includeGroup: true }).map((p) => p.name),
    ["جابر ميلاد", "إبراهيم عادل"],
  );
});

test("phone search supports Arabic-Indic digits and suffixes", () => {
  assert.deepEqual(
    filterAndRankPeople(people, "٨٨٨٨", { includePhone: true }).map((p) => p.name),
    ["أبانوب ملاك جرجس"],
  );
});

test("name matches always outrank servant matches for 3+ char queries", () => {
  const results = filterAndRankPeople(people, "ابانوب", { includeServant: true });
  assert.equal(results[0].name, "أبانوب ملاك جرجس");
  assert.equal(results.length, 5);
});

test("Arabic normalization handles hamza, taa marbuta, alif maqsura, diacritics, and Al- prefix", () => {
  assert.equal(normalizeSearchText("أَبَانُوبْ"), "ابانوب");
  assert.ok(scoreTextMatch("الأمير تادرس", "امير") > 0);
});

test("hymns text search ranks prefix matches above interior substring matches", () => {
  const hymns = [
    { title: "لحن في وسط الكلام شيرى" },
    { title: "شيرى نى ماريا" },
  ];
  const results = filterAndRankByText(hymns, "شيري", (h) => h.title, { allowSubstring: true });
  assert.equal(results[0].title, "شيرى نى ماريا");
});
