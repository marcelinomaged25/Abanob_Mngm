/**
 * DictationLayer — mic button for every free-text field in the app.
 *
 * Mounted once (in main.jsx) and never per field: it watches focus, and when a
 * free-text input or textarea gets focus it shows a single mic button inside
 * that field. Speaking writes Egyptian Arabic (ar-EG) text into the field,
 * appended to whatever is already there, with live interim results.
 *
 * Uses the browser's own SpeechRecognition (Web Speech API): no server cost and
 * no audio handled by this app. The browser's speech service may still process
 * the audio — Chrome and Safari send it to their own recognisers.
 *
 * If the browser has no SpeechRecognition at all (Firefox, Android WebView /
 * the Capacitor shell), this component renders nothing at all.
 */
import { useCallback, useEffect, useRef, useState } from "react";

const LANG = "ar-EG";
const MIC = 30; // button size for single-line inputs
const INSET = 6; // gap between the button and the field edge
const NOTICE_MS = 6000;

const MIC_SVG = (
  <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true" focusable="false">
    <path
      d="M12 3a3 3 0 0 0-3 3v6a3 3 0 0 0 6 0V6a3 3 0 0 0-3-3Z"
      fill="currentColor"
      opacity="0.95"
    />
    <path
      d="M5.5 11.5a.9.9 0 0 1 1.8 0 4.7 4.7 0 0 0 9.4 0 .9.9 0 0 1 1.8 0 6.5 6.5 0 0 1-5.6 6.43V20h2.3a.9.9 0 0 1 0 1.8H8.8a.9.9 0 0 1 0-1.8h2.3v-2.07A6.5 6.5 0 0 1 5.5 11.5Z"
      fill="currentColor"
    />
  </svg>
);

const STOP_SVG = (
  <svg viewBox="0 0 24 24" width="14" height="14" aria-hidden="true" focusable="false">
    <rect x="6.5" y="6.5" width="11" height="11" rx="2.4" fill="currentColor" />
  </svg>
);

const CSS = `
.dictation-mic {
  position: fixed;
  z-index: var(--z-dictation, 750);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  margin: 0;
  padding: 0;
  border: 1px solid rgba(15, 35, 70, 0.18);
  border-radius: 999px;
  background: rgba(255, 255, 255, 0.94);
  color: #0b2a5b;
  box-shadow: 0 2px 8px rgba(9, 22, 45, 0.18);
  cursor: pointer;
  touch-action: manipulation;
  -webkit-tap-highlight-color: transparent;
  transition: background 0.15s ease, color 0.15s ease, transform 0.1s ease;
}
.dictation-mic:hover { background: #fff; }
.dictation-mic:active { transform: scale(0.94); }
.dictation-mic:focus-visible { outline: 2px solid #2f6fed; outline-offset: 2px; }
.dictation-mic.is-listening {
  background: #d92d20;
  border-color: #b42318;
  color: #fff;
  animation: dictation-pulse 1.5s ease-out infinite;
}
@keyframes dictation-pulse {
  0%, 100% { transform: scale(1); opacity: 1; }
  50% { transform: scale(1.08); opacity: 0.88; }
}
@media (prefers-reduced-motion: reduce) {
  .dictation-mic.is-listening { animation: none; }
}
.dictation-notice {
  position: fixed;
  z-index: calc(var(--z-dictation, 750) + 1);
  direction: rtl;
  max-width: min(300px, 82vw);
  padding: 8px 11px;
  border-radius: 10px;
  background: #101c31;
  color: #fff;
  font-family: "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif;
  font-size: 12px;
  font-weight: 600;
  line-height: 1.5;
  box-shadow: 0 6px 18px rgba(4, 12, 26, 0.32);
  pointer-events: none;
}
input.dictation-host::-webkit-search-cancel-button,
input.dictation-host::-webkit-search-decoration {
  -webkit-appearance: none;
  display: none;
}
`;

function recognitionCtor() {
  if (typeof window === "undefined") return null;
  return window.SpeechRecognition || window.webkitSpeechRecognition || null;
}

/** The installed app has no Web Speech API; nativeSpeech.js installs this bridge. */
function nativeBridge() {
  if (typeof window === "undefined") return null;
  const bridge = window.__nativeSpeech;
  return bridge && typeof bridge.start === "function" ? bridge : null;
}

/** Free-text fields only: text/search inputs and textareas. */
function isFreeTextField(el) {
  if (!el || el.nodeType !== 1) return false;
  if (el.disabled || el.readOnly) return false;
  if (el.dataset && el.dataset.noDictation !== undefined) return false;
  if (el.getAttribute("aria-hidden") === "true") return false;
  if (el.tagName === "TEXTAREA") return true;
  if (el.tagName !== "INPUT") return false;
  const type = (el.getAttribute("type") || "text").toLowerCase();
  if (type !== "text" && type !== "search") return false;
  const mode = (el.getAttribute("inputmode") || "").toLowerCase();
  if (mode && mode !== "text" && mode !== "search") return false;
  return true;
}

/** Write through the native setter so React's onChange sees the change. */
function writeValue(el, value) {
  const proto = el.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  const setter = Object.getOwnPropertyDescriptor(proto, "value")?.set;
  if (setter) setter.call(el, value);
  else el.value = value;
  el.dispatchEvent(new Event("input", { bubbles: true }));
  try {
    const end = el.value.length;
    el.setSelectionRange(end, end);
  } catch {
    /* not every input type supports a caret */
  }
}

/** Append spoken text to whatever is already in the field. */
function compose(base, spoken) {
  const right = spoken.replace(/\s+/g, " ").trim();
  if (!right) return base;
  const left = base.replace(/\s+$/, "");
  return left ? `${left} ${right}` : right;
}

export default function DictationLayer() {
  const [supported, setSupported] = useState(false);
  const [field, setField] = useState(null);
  const [box, setBox] = useState(null);
  const [listening, setListening] = useState(false);
  const [notice, setNotice] = useState("");

  const fieldRef = useRef(null);
  const recRef = useRef(null);
  const nativeRef = useRef(null);
  const sessionRef = useRef(null);
  const wantRef = useRef(false);
  const restartsRef = useRef(0);
  const paddingRef = useRef(null);
  const noticeTimer = useRef(0);

  const flash = useCallback((message) => {
    setNotice(message);
    window.clearTimeout(noticeTimer.current);
    noticeTimer.current = window.setTimeout(() => setNotice(""), NOTICE_MS);
  }, []);

  const stop = useCallback((reason) => {
    wantRef.current = false;
    const bridge = nativeRef.current;
    nativeRef.current = null;
    if (bridge) {
      try {
        bridge.stop();
      } catch {
        /* nothing was listening */
      }
    }
    const rec = recRef.current;
    recRef.current = null;
    if (rec) {
      rec.onresult = null;
      rec.onerror = null;
      rec.onend = null;
      try {
        rec.stop();
      } catch {
        /* already stopped */
      }
    }
    sessionRef.current = null;
    setListening(false);
    if (reason === "switch") restartsRef.current = 0;
  }, []);

  const start = useCallback(() => {
    const Ctor = recognitionCtor();
    const bridge = Ctor ? null : nativeBridge();
    const el = fieldRef.current;
    if ((!Ctor && !bridge) || !el) return;

    stop("switch");
    sessionRef.current = { el, base: el.value, finals: [], interim: "", written: el.value };

    const render = () => {
      const session = sessionRef.current;
      if (!session) return;
      // The user typed while dictating: keep their text as the new base.
      if (session.el.value !== session.written) {
        session.base = session.el.value;
        session.finals = [];
      }
      const spoken = [...session.finals, session.interim].filter(Boolean).join(" ");
      const next = compose(session.base, spoken);
      session.written = next;
      if (session.el.value !== next) writeValue(session.el, next);
    };

    const fail = (code) => {
      stop("error");
      if (code === "no-speech") return;
      if (code === "not-allowed" || code === "service-not-allowed") {
        flash("الميكروفون مقفول. اسمح للموقع باستخدام الميكروفون من إعدادات المتصفح وجرّب تاني.");
      } else if (code === "audio-capture") {
        flash("مفيش ميكروفون متاح على الجهاز ده.");
      } else if (code === "network") {
        flash("تحويل الكلام محتاج إنترنت. اتأكد من الاتصال وجرّب تاني.");
      } else {
        flash("حصلت مشكلة في الإملاء. جرّب تاني.");
      }
    };

    // Inside the installed app: the phone's own recogniser, through the bridge.
    if (bridge) {
      const handlers = {
        onLive: (text) => {
          const session = sessionRef.current;
          if (!session) return;
          session.finals = [];
          session.interim = text || "";
          render();
        },
        onCommit: (text) => {
          const session = sessionRef.current;
          if (!session) return;
          session.finals = text ? [text] : [];
          session.interim = "";
          render();
        },
        onError: fail,
        onEnd: () => {
          if (!wantRef.current) {
            setListening(false);
            return;
          }
          if (restartsRef.current >= 40 || document.activeElement !== fieldRef.current) {
            stop("end");
            return;
          }
          restartsRef.current += 1;
          window.setTimeout(() => {
            const again = nativeRef.current;
            if (!wantRef.current || !again) return;
            again.start(handlers);
          }, 250);
        },
      };
      nativeRef.current = bridge;
      wantRef.current = true;
      restartsRef.current = 0;
      setListening(true);
      bridge.start(handlers);
      return;
    }

    const rec = new Ctor();
    rec.lang = LANG;
    rec.continuous = true;
    rec.interimResults = true;
    rec.maxAlternatives = 1;

    rec.onresult = (event) => {
      const session = sessionRef.current;
      if (!session) return;
      let interim = "";
      for (let i = event.resultIndex; i < event.results.length; i += 1) {
        const result = event.results[i];
        const text = (result[0]?.transcript || "").trim();
        if (!text) continue;
        if (result.isFinal) session.finals.push(text);
        else interim = text;
      }
      session.interim = interim;
      render();
    };

    rec.onerror = (event) => {
      const code = event?.error || "";
      if (code === "aborted") return;
      fail(code);
    };

    rec.onend = () => {
      if (!wantRef.current) {
        setListening(false);
        return;
      }
      // iOS Safari ends the session after each phrase; keep going while the
      // field still has focus.
      if (restartsRef.current >= 40 || document.activeElement !== fieldRef.current) {
        stop("end");
        return;
      }
      restartsRef.current += 1;
      window.setTimeout(() => {
        if (!wantRef.current || !fieldRef.current) return;
        try {
          recRef.current = rec;
          rec.start();
        } catch {
          stop("end");
        }
      }, 250);
    };

    recRef.current = rec;
    wantRef.current = true;
    restartsRef.current = 0;
    try {
      rec.start();
      setListening(true);
    } catch {
      stop("error");
      flash("تعذر بدء الإملاء. جرّب تاني.");
    }
  }, [flash, stop]);

  // Support check + focus tracking.
  useEffect(() => {
    if (!recognitionCtor() && !nativeBridge()) return undefined;
    setSupported(true);

    const onFocusIn = (event) => {
      const el = event.target;
      if (!isFreeTextField(el)) return;
      if (fieldRef.current && fieldRef.current !== el) stop("switch");
      fieldRef.current = el;
      setField(el);
    };

    const onFocusOut = () => {
      window.setTimeout(() => {
        const active = document.activeElement;
        if (active && isFreeTextField(active)) return;
        if (recRef.current) stop("blur");
        fieldRef.current = null;
        setField(null);
      }, 140);
    };

    const onNativeReady = () => {
      if (nativeBridge()) setSupported(true);
    };
    window.addEventListener("native-speech-ready", onNativeReady);
    document.addEventListener("focusin", onFocusIn, true);
    document.addEventListener("focusout", onFocusOut, true);
    return () => {
      window.removeEventListener("native-speech-ready", onNativeReady);
      document.removeEventListener("focusin", onFocusIn, true);
      document.removeEventListener("focusout", onFocusOut, true);
      stop("unmount");
      fieldRef.current = null;
    };
  }, [stop]);

  // Keep the button glued to the focused field, and reserve room for it.
  useEffect(() => {
    if (!field) {
      setBox(null);
      return undefined;
    }
    let lastKey = "";
    let rafId = 0;
    const rtl = getComputedStyle(field).direction === "rtl";

    const placeNow = () => {
      rafId = 0;
      if (!document.contains(field)) {
        setBox(null);
        return;
      }
      const rect = field.getBoundingClientRect();
      if (rect.width < 60 || rect.height < 20) {
        setBox(null);
        return;
      }
      const viewH = window.innerHeight || 0;
      if (rect.bottom < 4 || rect.top > viewH - 4) {
        setBox(null);
        return;
      }
      const area = field.tagName === "TEXTAREA";
      const size = area ? MIC : Math.min(MIC, Math.max(24, rect.height - 12));
      const top = area ? rect.bottom - size - INSET : rect.top + (rect.height - size) / 2;
      const left = rtl ? rect.left + INSET : rect.right - size - INSET;
      const key = `${Math.round(top)}:${Math.round(left)}:${Math.round(size)}`;
      if (key === lastKey) return;
      lastKey = key;
      setBox({ top, left, size });
    };

    const place = () => {
      if (!rafId) rafId = window.requestAnimationFrame(placeNow);
    };

    const reserve = () => {
      const cs = getComputedStyle(field);
      const area = field.tagName === "TEXTAREA";
      const room = area ? MIC + INSET * 2 + 2 : Math.min(MIC, Math.max(24, field.clientHeight - 12)) + INSET * 2;
      paddingRef.current = {
        el: field,
        value: field.style.getPropertyValue("padding-inline-end"),
        priority: field.style.getPropertyPriority("padding-inline-end"),
      };
      const current = parseFloat(cs.paddingInlineEnd) || 0;
      field.style.setProperty("padding-inline-end", `${Math.round(current + room)}px`, "important");
      if (field.getAttribute("type") === "search") field.classList.add("dictation-host");
      placeNow();
    };

    reserve();
    const ro = typeof ResizeObserver !== "undefined" ? new ResizeObserver(place) : null;
    ro?.observe(field);
    window.addEventListener("scroll", place, { capture: true, passive: true });
    window.addEventListener("resize", place, { passive: true });
    window.visualViewport?.addEventListener("resize", place, { passive: true });

    return () => {
      if (rafId) window.cancelAnimationFrame(rafId);
      ro?.disconnect();
      window.removeEventListener("scroll", place, { capture: true });
      window.removeEventListener("resize", place);
      window.visualViewport?.removeEventListener("resize", place);
      if (noticeTimer.current) {
        window.clearTimeout(noticeTimer.current);
        noticeTimer.current = 0;
      }
      const saved = paddingRef.current;
      if (saved && saved.el === field) {
        if (saved.value) saved.el.style.setProperty("padding-inline-end", saved.value, saved.priority);
        else saved.el.style.removeProperty("padding-inline-end");
        saved.el.classList.remove("dictation-host");
        paddingRef.current = null;
      }
      setBox(null);
    };
  }, [field]);

  const toggle = (event) => {
    event.preventDefault();
    const el = fieldRef.current;
    if (!el) return;
    if (recRef.current || nativeRef.current) {
      stop("user");
      return;
    }
    if (document.activeElement !== el) {
      el.focus({ preventScroll: true });
      fieldRef.current = el;
    }
    start();
  };

  if (!supported) return null;

  const noticeTop = box ? (box.top > 56 ? box.top - 46 : box.top + box.size + 10) : 16;
  const noticeLeft = box
    ? Math.min(Math.max(8, box.left - 120), Math.max(8, window.innerWidth - 300))
    : 16;

  return (
    <>
      <style>{CSS}</style>
      {field && box ? (
        <button
          type="button"
          className={`dictation-mic${listening ? " is-listening" : ""}`}
          style={{ top: box.top, left: box.left, width: box.size, height: box.size }}
          aria-label={listening ? "إيقاف الإملاء بالصوت" : "إملاء بالصوت بالعربي"}
          aria-pressed={listening}
          title={listening ? "إيقاف الإملاء" : "إملاء بالصوت (عربي)"}
          onMouseDown={(event) => event.preventDefault()}
          onPointerDown={(event) => {
            if (event.pointerType === "mouse") event.preventDefault();
          }}
          onClick={toggle}
        >
          {listening ? STOP_SVG : MIC_SVG}
        </button>
      ) : null}
      {notice ? (
        <div
          className="dictation-notice"
          role="status"
          style={{ top: noticeTop, left: noticeLeft }}
        >
          {notice}
        </div>
      ) : null}
    </>
  );
}
