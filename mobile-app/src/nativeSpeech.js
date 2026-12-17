/**
 * Native speech recognition bridge for the installed Android app.
 *
 * The Capacitor WebView has no Web Speech API, so inside the app dictation goes
 * through the phone's own SpeechRecognizer via @capgo/capacitor-speech-recognition.
 * This module exposes a tiny bridge on window.__nativeSpeech that dictation.jsx
 * picks up when the browser API is missing. In a normal browser nothing here runs.
 */
import { Capacitor } from "@capacitor/core";
import { SpeechRecognition } from "@capgo/capacitor-speech-recognition";

const LANG = "ar-EG";

let handles = [];
let session = null; // { handlers, committed }
let active = false;

async function dropListeners() {
  const list = handles;
  handles = [];
  for (const handle of list) {
    try {
      await handle.remove();
    } catch {
      /* listener already gone */
    }
  }
}

function fullText(current) {
  const done = session?.committed || "";
  const live = (current || "").trim();
  if (!live) return done;
  return done ? `${done} ${live}` : live;
}

async function start(handlers) {
  if (active) return;
  active = true;
  // A restart after the recogniser ended on its own keeps the text already
  // spoken; a fresh tap starts from empty because stop() cleared the session.
  session = { handlers, committed: session?.committed || "" };
  try {
    let permission = await SpeechRecognition.checkPermissions();
    if (permission.speechRecognition !== "granted") {
      permission = await SpeechRecognition.requestPermissions();
    }
    if (permission.speechRecognition !== "granted") {
      active = false;
      session = null;
      handlers.onError("not-allowed");
      return;
    }
    const { available } = await SpeechRecognition.available();
    if (!available) {
      active = false;
      session = null;
      handlers.onError("service-not-allowed");
      return;
    }

    handles.push(
      await SpeechRecognition.addListener("partialResults", (event) => {
        if (!session) return;
        const segment = (event?.matches && event.matches[0]) || "";
        session.handlers.onLive(fullText(segment));
      }),
    );
    handles.push(
      await SpeechRecognition.addListener("segmentResults", (event) => {
        if (!session) return;
        const text = (event?.matches && event.matches[0]) || "";
        if (text) session.committed = fullText(text);
      }),
    );
    handles.push(
      await SpeechRecognition.addListener("endOfSegmentedSession", () => {
        if (!session) return;
        session.handlers.onCommit(session.committed);
      }),
    );
    handles.push(
      await SpeechRecognition.addListener("error", (event) => {
        const code = String(event?.code || "");
        if (/permission|not.?allowed/i.test(code)) session?.handlers.onError("not-allowed");
        else if (/no.?speech|no.?match|speech.?timeout/i.test(code)) session?.handlers.onError("no-speech");
        else if (/network/i.test(code)) session?.handlers.onError("network");
        else session?.handlers.onError("native-error");
      }),
    );
    handles.push(
      await SpeechRecognition.addListener("listeningState", (event) => {
        if (event?.status === "stopped" && !event?.errorCode) session?.handlers.onEnd();
      }),
    );

    await SpeechRecognition.start({
      language: LANG,
      partialResults: true,
      maxResults: 1,
      // Android 13+ keeps one session open across pauses; older recognisers
      // simply stop at the first pause and the control restarts them.
      allowForSilence: 4000,
    });
  } catch {
    active = false;
    session = null;
    await dropListeners();
    handlers.onError("native-error");
  }
}

async function stop() {
  const current = session;
  active = false;
  try {
    await SpeechRecognition.stop();
  } catch {
    /* nothing was listening */
  }
  await dropListeners();
  if (current) {
    current.handlers.onCommit(current.committed);
    session = null;
  }
}

export function installNativeSpeech() {
  try {
    if (!Capacitor.isNativePlatform()) return;
    window.__nativeSpeech = { start, stop, platform: Capacitor.getPlatform() };
    window.dispatchEvent(new Event("native-speech-ready"));
  } catch {
    /* no Capacitor runtime: plain browser, the web API path is used instead */
  }
}
