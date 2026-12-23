import assert from "node:assert/strict";
import test from "node:test";
import { READING_PLAN_CHAPTERS, readingPlanTotal } from "../react-app/src/readingProgress.js";

test("the report counts against the chapters the plan expects by today", () => {
  assert.equal(readingPlanTotal(1), 1);
  assert.equal(readingPlanTotal(11), 11);
  assert.equal(readingPlanTotal(137), 137);
});

test("the expected count never runs past the whole New Testament", () => {
  assert.equal(readingPlanTotal(260), 260);
  assert.equal(readingPlanTotal(261), READING_PLAN_CHAPTERS);
  assert.equal(readingPlanTotal(9999), 260);
});

test("before the plan starts the report falls back to the full plan", () => {
  assert.equal(readingPlanTotal(0), 260);
  assert.equal(readingPlanTotal(undefined), 260);
  assert.equal(readingPlanTotal(null), 260);
  assert.equal(readingPlanTotal(""), 260);
  assert.equal(readingPlanTotal(-3), 260);
  assert.equal(readingPlanTotal("not a number"), 260);
});

test("a fractional count is floored instead of showing a fraction of a chapter", () => {
  assert.equal(readingPlanTotal(10.7), 10);
  assert.equal(readingPlanTotal("12"), 12);
});
