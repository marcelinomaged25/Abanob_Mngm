import assert from "node:assert/strict";
import test from "node:test";
import {
  OUT_OF_AREA_HINT,
  OUT_OF_AREA_LABEL,
  isOutOfArea,
  outOfAreaClass,
  outOfAreaNameClass,
} from "../react-app/src/outOfArea.js";

test("only a real true flag marks the boy as living outside the area", () => {
  assert.equal(isOutOfArea({ outOfArea: true }), true);
  assert.equal(isOutOfArea({ outOfArea: false }), false);
  assert.equal(isOutOfArea({}), false);
  assert.equal(isOutOfArea(null), false);
  assert.equal(isOutOfArea(undefined), false);
  assert.equal(isOutOfArea({ outOfArea: "true" }), false);
});

test("a flagged boy keeps his row classes and gains the out-of-area one", () => {
  assert.equal(
    outOfAreaClass({ outOfArea: true }, "stray-person group-tone-2"),
    "stray-person group-tone-2 is-out-of-area",
  );
  assert.equal(outOfAreaClass({ outOfArea: false }, "stray-person"), "stray-person");
  assert.equal(outOfAreaClass({ outOfArea: true }), "is-out-of-area");
  assert.equal(outOfAreaClass({ outOfArea: true }, "   "), "is-out-of-area");
  assert.equal(outOfAreaClass({ outOfArea: false }, ""), "");
  assert.equal(outOfAreaClass({ outOfArea: true }, "attendance-person "), "attendance-person is-out-of-area");
});

test("the name class colours only a flagged boy", () => {
  assert.equal(outOfAreaNameClass({ outOfArea: true }, "person-link"), "person-link out-of-area-name");
  assert.equal(outOfAreaNameClass({ outOfArea: false }, "person-link"), "person-link");
  assert.equal(outOfAreaNameClass({ outOfArea: true }, ""), "out-of-area-name");
});

test("the Arabic label and hint are the ones the servant reads", () => {
  assert.equal(OUT_OF_AREA_LABEL, "خارج المنطقة");
  assert.equal(OUT_OF_AREA_HINT, "ساكن بره منطقة الكنيسة");
  assert.doesNotMatch(OUT_OF_AREA_HINT, /بانتظام/);
});
