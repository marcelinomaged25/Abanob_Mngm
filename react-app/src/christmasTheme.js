// Coptic Christmas / Nativity seasonal theme controller.
// Auto-active from Dec 1 through Jan 7 (Africa/Cairo time), then auto-reverts on Jan 8.
// Override anytime via VITE_CHRISTMAS_THEME="on" | "off" or URL ?christmas=1 / ?christmas=0.

const CAIRO_PARTS_FORMATTER = new Intl.DateTimeFormat("en-US", {
  timeZone: "Africa/Cairo",
  month: "numeric",
  day: "numeric",
});

// Change to "off" at any time to immediately disable the seasonal theme everywhere,
// or leave as "auto" so it runs through Jan 7 and turns off automatically on Jan 8.
export const CHRISTMAS_MODE_OVERRIDE = (import.meta.env.VITE_CHRISTMAS_THEME || "auto").toLowerCase();

export function isChristmasSeasonActive(now = new Date()) {
  if (typeof window !== "undefined") {
    const param = new URLSearchParams(window.location.search).get("christmas");
    if (param === "1" || param === "true") return true;
    if (param === "0" || param === "false") return false;
  }
  if (CHRISTMAS_MODE_OVERRIDE === "on" || CHRISTMAS_MODE_OVERRIDE === "true") return true;
  if (CHRISTMAS_MODE_OVERRIDE === "off" || CHRISTMAS_MODE_OVERRIDE === "false") return false;

  try {
    const parts = CAIRO_PARTS_FORMATTER.formatToParts(now);
    const month = Number(parts.find((p) => p.type === "month")?.value || 0);
    const day = Number(parts.find((p) => p.type === "day")?.value || 0);
    // Active throughout December (Kiahk / Advent) and through Coptic Christmas Day (Jan 7).
    // Automatically turns off starting Jan 8.
    return month === 12 || (month === 1 && day <= 7);
  } catch {
    const month = now.getMonth() + 1;
    const day = now.getDate();
    return month === 12 || (month === 1 && day <= 7);
  }
}

export function applyChristmasTheme() {
  if (typeof document === "undefined") return false;
  const active = isChristmasSeasonActive();
  const root = document.documentElement;
  root.classList.toggle("christmas-mode", active);

  const iconHref = active ? "/app-icon-christmas.png" : "/app-icon.png";
  const manifestHref = active ? "/manifest-christmas.webmanifest" : "/manifest.webmanifest";

  const iconLink = document.querySelector('link[rel="icon"]');
  if (iconLink) iconLink.setAttribute("href", iconHref);

  const appleIcon = document.querySelector('link[rel="apple-touch-icon"]');
  if (appleIcon) appleIcon.setAttribute("href", iconHref);

  const manifestLink = document.querySelector('link[rel="manifest"]');
  if (manifestLink) manifestLink.setAttribute("href", manifestHref);

  const themeColor = document.querySelector('meta[name="theme-color"]');
  if (themeColor) themeColor.setAttribute("content", active ? "#0b2238" : "#07152f");

  return active;
}
