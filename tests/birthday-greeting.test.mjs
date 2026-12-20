import assert from "node:assert/strict";
import test from "node:test";
import {
  birthdayGreetingName,
  birthdayWhatsAppLink,
  birthdayWhatsAppMessage,
  birthdayWhatsAppNumber,
  birthdayWhatsAppNumberFor,
  birthdayWhatsAppTargets,
} from "../react-app/src/birthdayGreeting.js";

test("the given name is the first word for an ordinary triple name", () => {
  assert.equal(birthdayGreetingName("ماثيو مايكل مينا"), "ماثيو");
  assert.equal(birthdayGreetingName("مينا صابر"), "مينا");
  assert.equal(birthdayGreetingName("  مريم   جرجس "), "مريم");
});

test("compound given names keep their second word", () => {
  assert.equal(birthdayGreetingName("عبد الله مينا"), "عبد الله");
  assert.equal(birthdayGreetingName("عبد الرحمن صابر"), "عبد الرحمن");
  assert.equal(birthdayGreetingName("أبو بكر ميلاد"), "أبو بكر");
  assert.equal(birthdayGreetingName("محمد أمين رزق"), "محمد أمين");
});

test("a plain محمد stays one word", () => {
  assert.equal(birthdayGreetingName("محمد جرجس"), "محمد");
});

test("Egyptian numbers are normalized to the form wa.me needs", () => {
  assert.equal(birthdayWhatsAppNumber("01012345678"), "201012345678");
  assert.equal(birthdayWhatsAppNumber("0100 123 4567"), "201001234567");
  assert.equal(birthdayWhatsAppNumber("+20 106 000 1111"), "201060001111");
  assert.equal(birthdayWhatsAppNumber("00201060001111"), "201060001111");
  assert.equal(birthdayWhatsAppNumber("1060001111"), "201060001111");
  assert.equal(birthdayWhatsAppNumber("٠١٠٦٠٠٠١١١١"), "201060001111");
});

test("unusable numbers come back empty instead of a broken chat link", () => {
  assert.equal(birthdayWhatsAppNumber(""), "");
  assert.equal(birthdayWhatsAppNumber("12345"), "");
  assert.equal(birthdayWhatsAppNumber("02 2345 6789"), "");
  assert.equal(birthdayWhatsAppNumber("+1 415 555 0100"), "");
});

test("the first usable mobile wins, so a bad first slot still works", () => {
  assert.equal(birthdayWhatsAppNumberFor({ phone1: "01000000000", phone2: "01111111111" }), "201000000000");
  assert.equal(birthdayWhatsAppNumberFor({ phone1: "", phone2: "01222222222" }), "201222222222");
  assert.equal(birthdayWhatsAppNumberFor({ phone1: "—", phone2: "" }), "");
  assert.equal(birthdayWhatsAppNumberFor({}), "");
});

test("the greeting uses the given name and the exact wording", () => {
  assert.equal(
    birthdayWhatsAppMessage("ماثيو مايكل مينا"),
    "كل سنة وانت طيب يا ماثيو 🎂 سنة حلوة مليانة فرح وبركة، وعقبال سنين كتير مع بابا يسوع ❤️",
  );
  assert.equal(
    birthdayWhatsAppMessage("عبد الله مينا"),
    "كل سنة وانت طيب يا عبد الله 🎂 سنة حلوة مليانة فرح وبركة، وعقبال سنين كتير مع بابا يسوع ❤️",
  );
  assert.equal(birthdayWhatsAppMessage(""), "كل سنة وانت طيب 🎂 سنة حلوة مليانة فرح وبركة، وعقبال سنين كتير مع بابا يسوع ❤️");
});

test("the link carries the greeting as the prefilled text", () => {
  const link = birthdayWhatsAppLink({ name: "ماثيو مايكل مينا", phone1: "01012345678" });
  const url = new URL(link);
  assert.equal(url.origin + url.pathname, "https://api.whatsapp.com/send");
  assert.equal(url.searchParams.get("phone"), "201012345678");
  assert.equal(url.searchParams.get("text"), "كل سنة وانت طيب يا ماثيو 🎂 سنة حلوة مليانة فرح وبركة، وعقبال سنين كتير مع بابا يسوع ❤️");
});

test("no usable number means no link", () => {
  assert.equal(birthdayWhatsAppLink({ name: "ماثيو مايكل مينا", phone1: "", phone2: "" }), "");
});

test("both numbers are offered, each with its own link and the same greeting", () => {
  const [child, parent] = birthdayWhatsAppTargets({
    name: "ماثيو مايكل مينا",
    phone1: "01288120635",
    phone2: "+20 122 353 3552",
  });
  assert.equal(child.key, "child");
  assert.equal(child.label, "واتساب الولد");
  assert.equal(new URL(child.href).origin + new URL(child.href).pathname, "https://api.whatsapp.com/send");
  assert.equal(new URL(child.href).searchParams.get("phone"), "201288120635");
  assert.equal(parent.key, "parent");
  assert.equal(parent.label, "واتساب ولي الأمر");
  assert.equal(new URL(parent.href).origin + new URL(parent.href).pathname, "https://api.whatsapp.com/send");
  assert.equal(new URL(parent.href).searchParams.get("phone"), "201223533552");
  assert.equal(new URL(parent.href).searchParams.get("text"), new URL(child.href).searchParams.get("text"));
  assert.equal(child.reason, "");
});

test("a missing or invalid number disables only that option, with a reason", () => {
  const [child, parent] = birthdayWhatsAppTargets({ name: "مريم جرجس", phone1: "", phone2: "02 2345 6789" });
  assert.equal(child.href, "");
  assert.equal(child.reason, "مفيش رقم مسجل للولد");
  assert.equal(parent.href, "");
  assert.equal(parent.reason, "رقم ولي الأمر المسجل مش رقم موبايل صالح");

  const [onlyChild] = birthdayWhatsAppTargets({ name: "مريم جرجس", phone1: "01111111111", phone2: "" });
  assert.notEqual(onlyChild.href, "");
  assert.equal(onlyChild.reason, "");
});

test("the link avoids wa.me, which replaces emoji with U+FFFD when it redirects", () => {
  const [child] = birthdayWhatsAppTargets({ name: "ماثيو مايكل مينا", phone1: "01288120635" });
  assert.ok(!child.href.includes("wa.me"));
  const text = new URL(child.href).searchParams.get("text");
  assert.ok(text.includes("🎂"));
  assert.ok(text.includes("❤️"));
  assert.ok(!text.includes("\uFFFD"));
});
