import { useState } from "react";
import { isChristmasSeasonActive } from "./christmasTheme.js";
import "./christmas.css";

const DISMISS_KEY = "abanoub-christmas-banner-dismissed-v1";

const FLAKES = [
  { x: "5%", sz: "6px", dur: "13s", delay: "-2s", drift: "16px", op: "0.75", star: false },
  { x: "13%", sz: "9px", dur: "16s", delay: "-7s", drift: "-18px", op: "0.78", star: true },
  { x: "22%", sz: "5px", dur: "11s", delay: "-4s", drift: "14px", op: "0.62", star: false },
  { x: "31%", sz: "7px", dur: "15s", delay: "-9s", drift: "-14px", op: "0.70", star: false },
  { x: "42%", sz: "5px", dur: "12s", delay: "-1s", drift: "20px", op: "0.65", star: false },
  { x: "54%", sz: "9px", dur: "17s", delay: "-11s", drift: "-16px", op: "0.80", star: true },
  { x: "66%", sz: "6px", dur: "14s", delay: "-5s", drift: "15px", op: "0.68", star: false },
  { x: "76%", sz: "5px", dur: "12s", delay: "-8s", drift: "-20px", op: "0.64", star: false },
  { x: "86%", sz: "8px", dur: "16s", delay: "-3s", drift: "14px", op: "0.74", star: true },
  { x: "94%", sz: "6px", dur: "13s", delay: "-10s", drift: "-14px", op: "0.70", star: false },
  { x: "18%", sz: "4px", dur: "10s", delay: "-6s", drift: "12px", op: "0.55", star: false },
  { x: "48%", sz: "4px", dur: "11s", delay: "-3s", drift: "-12px", op: "0.58", star: false },
  { x: "72%", sz: "5px", dur: "15s", delay: "-12s", drift: "16px", op: "0.62", star: false },
  { x: "90%", sz: "4px", dur: "12s", delay: "-5s", drift: "-12px", op: "0.56", star: false },
];

const BULBS = [
  { x: 42, y: 12, color: "#f2c14e", cls: "" },
  { x: 118, y: 17, color: "#ffdf85", cls: "christmas-bulb--b2" },
  { x: 196, y: 13, color: "#d99b26", cls: "christmas-bulb--b3" },
  { x: 274, y: 18, color: "#fff3cc", cls: "christmas-bulb--b4" },
  { x: 356, y: 12, color: "#f2c14e", cls: "" },
  { x: 438, y: 17, color: "#ffdf85", cls: "christmas-bulb--b2" },
  { x: 520, y: 13, color: "#d99b26", cls: "christmas-bulb--b3" },
  { x: 602, y: 18, color: "#fff3cc", cls: "christmas-bulb--b4" },
  { x: 684, y: 12, color: "#f2c14e", cls: "" },
  { x: 766, y: 17, color: "#ffdf85", cls: "christmas-bulb--b2" },
  { x: 848, y: 13, color: "#d99b26", cls: "christmas-bulb--b3" },
  { x: 930, y: 18, color: "#fff3cc", cls: "christmas-bulb--b4" },
  { x: 1012, y: 12, color: "#f2c14e", cls: "" },
  { x: 1094, y: 17, color: "#ffdf85", cls: "christmas-bulb--b2" },
  { x: 1176, y: 13, color: "#d99b26", cls: "christmas-bulb--b3" },
  { x: 1258, y: 17, color: "#fff3cc", cls: "christmas-bulb--b4" },
  { x: 1340, y: 12, color: "#f2c14e", cls: "" },
  { x: 1410, y: 16, color: "#ffdf85", cls: "christmas-bulb--b2" },
];

export function ChristmasGreetingBanner() {
  const active = isChristmasSeasonActive();
  const [dismissed, setDismissed] = useState(() => {
    try {
      return sessionStorage.getItem(DISMISS_KEY) === "1";
    } catch {
      return false;
    }
  });

  if (!active || dismissed) return null;

  const dismiss = () => {
    setDismissed(true);
    try {
      sessionStorage.setItem(DISMISS_KEY, "1");
    } catch {
      /* optional */
    }
  };

  return (
    <div className="christmas-banner" role="note" aria-label="تهنئة عيد الميلاد المجيد">
      <span className="christmas-banner-star" aria-hidden="true">
        ✦
      </span>
      <span className="christmas-banner-text">
        <span>«المجد لله في الأعالي، وعلى الأرض السلام، وبالناس المسرة»</span>
        <span className="christmas-banner-badge">ميلاد مجيد ✦</span>
      </span>
      <button
        type="button"
        className="christmas-banner-close"
        aria-label="إخفاء تهنئة الميلاد"
        onClick={dismiss}
      >
        ×
      </button>
    </div>
  );
}

export default function ChristmasDecor() {
  if (!isChristmasSeasonActive()) return null;

  return (
    <>
      <div className="christmas-garland" aria-hidden="true">
        <svg viewBox="0 0 1440 28" preserveAspectRatio="none">
          <path
            d="M0,4 Q120,22 240,8 T480,10 T720,9 T960,10 T1200,9 T1440,5"
            fill="none"
            stroke="rgba(242, 193, 78, 0.34)"
            strokeWidth="1.8"
          />
          {BULBS.map((bulb) => (
            <g key={bulb.x} className={`christmas-bulb ${bulb.cls}`}>
              <circle cx={bulb.x} cy={bulb.y} r="6.5" fill={bulb.color} opacity="0.22" />
              <circle cx={bulb.x} cy={bulb.y} r="3.4" fill={bulb.color} />
              <circle cx={bulb.x - 1} cy={bulb.y - 1} r="1.1" fill="#ffffff" opacity="0.85" />
            </g>
          ))}
        </svg>
      </div>
      <div className="christmas-snow" aria-hidden="true">
        {FLAKES.map((flake, index) => (
          <span
            key={index}
            className={`christmas-flake${flake.star ? " christmas-flake--star" : ""}`}
            style={{
              "--x": flake.x,
              "--sz": flake.sz,
              "--dur": flake.dur,
              "--delay": flake.delay,
              "--drift": flake.drift,
              "--op": flake.op,
            }}
          >
            {flake.star ? "✦" : ""}
          </span>
        ))}
      </div>
    </>
  );
}
