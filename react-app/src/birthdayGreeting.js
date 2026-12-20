// Greeting helpers for the "هنّئه على واتساب" action on the dashboard birthday banner.

// The one place to change the emoji in the greeting (he may name others later).
export const BIRTHDAY_GREETING_EMOJI = "🎂";
export const BIRTHDAY_GREETING_END_EMOJI = "❤️";

const ARABIC_INDIC_DIGITS = "٠١٢٣٤٥٦٧٨٩";
const EXTENDED_ARABIC_INDIC_DIGITS = "۰۱۲۳۴۵۶۷۸۹";

const toAsciiDigits = (value) =>
  String(value || "").replace(/[٠-٩۰-۹]/g, (digit) => {
    const extended = EXTENDED_ARABIC_INDIC_DIGITS.indexOf(digit);
    if (extended !== -1) return String(extended);
    return String(ARABIC_INDIC_DIGITS.indexOf(digit));
  });

// First words that only make sense joined to the next one (عبد الله، أبو بكر، أم كلثوم).
const COMPOUND_HEADS = new Set(["عبد", "ابو", "ام", "بو"]);
// Two-word given names where the second word is part of the name, not the father's.
const COMPOUND_PAIRS = new Set(["محمد امين", "محمد نور", "محمد مصطفي"]);

const normalizeWord = (word) =>
  String(word || "")
    .replace(/[\u0610-\u061a\u064b-\u0652\u0670\u06d6-\u06ed\u0640]/g, "")
    .replace(/[أإآٱ]/g, "ا")
    .replace(/[ىئ]/g, "ي")
    .replace(/ؤ/g, "و")
    .replace(/ة/g, "ه")
    .trim();

// The given name only: "ماثيو مايكل مينا" -> "ماثيو", "عبد الله مينا" -> "عبد الله".
export const birthdayGreetingName = (name) => {
  const words = String(name || "")
    .trim()
    .split(/\s+/)
    .filter(Boolean);
  if (!words.length) return "";
  if (words.length > 1) {
    const first = normalizeWord(words[0]);
    const pair = `${first} ${normalizeWord(words[1])}`;
    if (COMPOUND_HEADS.has(first) || COMPOUND_PAIRS.has(pair)) return words.slice(0, 2).join(" ");
  }
  return words[0];
};

// Egyptian mobile in the international form wa.me needs, or "" when the number is unusable.
export const birthdayWhatsAppNumber = (value) => {
  let digits = toAsciiDigits(value).replace(/\D/g, "");
  if (digits.startsWith("00")) digits = digits.slice(2);
  if (digits.startsWith("20")) {
    // already international
  } else if (digits.startsWith("0")) {
    digits = `20${digits.slice(1)}`;
  } else if (digits.startsWith("1") && digits.length === 10) {
    digits = `20${digits}`;
  }
  return /^20(10|11|12|15)\d{8}$/.test(digits) ? digits : "";
};

// The record has two phone slots and no parent/child label: use the first usable mobile.
export const birthdayWhatsAppNumberFor = (person) => {
  const numbers = [person?.phone1, person?.phone2];
  for (const number of numbers) {
    const normalized = birthdayWhatsAppNumber(number);
    if (normalized) return normalized;
  }
  return "";
};

// wa.me replaces every emoji in `text` with U+FFFD when it redirects, so the chat is
// opened on the api.whatsapp.com/send endpoint it redirects to: there the UTF-8 text
// (emoji included) survives into WhatsApp.
export const whatsappChatUrl = (number, message) =>
  `https://api.whatsapp.com/send?phone=${number}&text=${encodeURIComponent(message)}`;

export const birthdayWhatsAppMessage = (name) => {
  const givenName = birthdayGreetingName(name);
  const emoji = BIRTHDAY_GREETING_EMOJI ? ` ${BIRTHDAY_GREETING_EMOJI}` : "";
  const endEmoji = BIRTHDAY_GREETING_END_EMOJI ? ` ${BIRTHDAY_GREETING_END_EMOJI}` : "";
  const greeting = givenName ? `كل سنة وانت طيب يا ${givenName}${emoji}` : `كل سنة وانت طيب${emoji}`;
  return `${greeting} سنة حلوة مليانة فرح وبركة، وعقبال سنين كتير مع بابا يسوع${endEmoji}`;
};

// phone1 is the child's number, phone2 the parent's: the banner offers both.
export const BIRTHDAY_WHATSAPP_TARGETS = [
  {
    key: "child",
    label: "واتساب الولد",
    phoneField: "phone1",
    missingReason: "مفيش رقم مسجل للولد",
    invalidReason: "رقم الولد المسجل مش رقم موبايل صالح",
  },
  {
    key: "parent",
    label: "واتساب ولي الأمر",
    phoneField: "phone2",
    missingReason: "مفيش رقم مسجل لولي الأمر",
    invalidReason: "رقم ولي الأمر المسجل مش رقم موبايل صالح",
  },
];

// One entry per number slot: an empty href means show the option disabled with `reason`.
export const birthdayWhatsAppTargets = (person) => {
  const message = birthdayWhatsAppMessage(person?.name);
  return BIRTHDAY_WHATSAPP_TARGETS.map(({ key, label, phoneField, missingReason, invalidReason }) => {
    const raw = String(person?.[phoneField] || "").trim();
    const number = birthdayWhatsAppNumber(raw);
    return {
      key,
      label,
      phoneField,
      number,
      display: number ? `+${number}` : "",
      message,
      href: number ? whatsappChatUrl(number, message) : "",
      reason: number ? "" : raw ? invalidReason : missingReason,
    };
  });
};

// "" when the record has no usable mobile, so callers can fall back instead of opening a broken chat.
export const birthdayWhatsAppLink = (person) => {
  const number = birthdayWhatsAppNumberFor(person);
  if (!number) return "";
  return whatsappChatUrl(number, birthdayWhatsAppMessage(person?.name));
};
