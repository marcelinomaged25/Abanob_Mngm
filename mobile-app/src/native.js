// Native glue for the mobile app (Capacitor). The web site does not use this file.
import { Capacitor, registerPlugin } from "@capacitor/core";

export const isNative = Capacitor.isNativePlatform();

// QR codes must point to the public web site, not to the app's internal origin.
export const publicSiteUrl = (import.meta.env.VITE_PUBLIC_SITE_URL || "https://abanob-mngm.vercel.app").replace(
  /\/$/,
  "",
);

// Self-hosted OTA manifest published automatically by GitHub Actions on every push to `mobile-app`.
const OTA_MANIFEST_URL =
  import.meta.env.VITE_OTA_MANIFEST_URL ||
  "https://github.com/marcelinomaged25/Abanob_Mngm/releases/download/mobile-ota/update.json";

const Printer = registerPlugin("Printer");
const NativeNotifications = registerPlugin("NativeNotifications");

export async function getNotificationPermission() {
  if (isNative) {
    try {
      const res = await NativeNotifications.getPermissionStatus();
      return res?.permission || "default";
    } catch {
      return "unsupported";
    }
  }
  return "Notification" in window ? Notification.permission : "unsupported";
}

export async function requestNotificationPermission() {
  if (isNative) {
    try {
      const res = await NativeNotifications.requestNotificationPermission();
      return res?.permission || "denied";
    } catch {
      return "unsupported";
    }
  }
  if (!("Notification" in window)) return "unsupported";
  return Notification.requestPermission();
}

export async function showSystemNotification({ id, title, body, targetUrl = "", targetMode = "", onClick } = {}) {
  if (isNative) {
    try {
      await NativeNotifications.show({
        id: String(id ?? Date.now()),
        title: String(title || "خورس أبانوب"),
        body: String(body || ""),
        targetUrl: String(targetUrl || ""),
        targetMode: String(targetMode || ""),
      });
      return true;
    } catch {
      return false;
    }
  }
  if (!("Notification" in window) || Notification.permission !== "granted") return false;
  const alert = new Notification(title, {
    body,
    icon: "/saint-abanoub.png",
    tag: String(id ?? ""),
  });
  alert.onclick = () => {
    window.focus();
    if (onClick) onClick();
    alert.close();
  };
  return true;
}

export function subscribeNotificationTap(handler) {
  if (!isNative) return () => {};
  let handle = null;
  let cancelled = false;
  Promise.resolve(
    NativeNotifications.addListener("notificationTap", (data) => {
      if (!cancelled) handler(data || {});
    }),
  )
    .then((listenerHandle) => {
      if (cancelled) listenerHandle?.remove?.();
      else handle = listenerHandle;
    })
    .catch(() => {});
  return () => {
    cancelled = true;
    handle?.remove?.();
  };
}

export async function syncBackgroundNotifications(config = {}) {
  if (!isNative) return;
  try {
    await NativeNotifications.syncBackgroundConfig(config);
  } catch {
    /* Ignore if older APK doesn't expose syncBackgroundConfig yet. */
  }
}

const blobToBase64 = (blob) =>
  new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(",")[1] || "");
    reader.onerror = () => reject(reader.error || new Error("تعذر قراءة الملف"));
    reader.readAsDataURL(blob);
  });

// Save a downloaded file: on the phone open the share sheet (save to Files, WhatsApp, Drive...),
// on a normal browser fall back to a regular download.
export async function saveBlob(blob, filename) {
  if (!isNative) {
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = filename;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    return;
  }
  const [{ Filesystem, Directory }, { Share }] = await Promise.all([
    import("@capacitor/filesystem"),
    import("@capacitor/share"),
  ]);
  const data = await blobToBase64(blob);
  const { uri } = await Filesystem.writeFile({ path: filename, data, directory: Directory.Cache });
  try {
    await Share.share({ title: filename, files: [uri], dialogTitle: "حفظ أو مشاركة الملف" });
  } catch (error) {
    if (!/cancel/i.test(String(error?.message || error))) throw error;
  }
}

let checkingOta = false;
async function checkForOtaUpdate() {
  if (!isNative || checkingOta || !OTA_MANIFEST_URL) return;
  checkingOta = true;
  try {
    const { CapacitorUpdater } = await import("@capgo/capacitor-updater");
    const response = await fetch(`${OTA_MANIFEST_URL}?t=${Date.now()}`, { cache: "no-store" });
    if (!response.ok) return;
    const manifest = await response.json();
    if (!manifest?.version || !manifest?.url) return;
    if (typeof manifest.url !== "string" || !manifest.url.startsWith("https://github.com/marcelinomaged25/Abanob_Mngm/releases/download/")) return;

    const current = await CapacitorUpdater.current();
    if (current?.bundle?.version === manifest.version) return;

    const downloaded = await CapacitorUpdater.download({
      url: manifest.url,
      version: manifest.version,
      ...(manifest.checksum ? { checksum: manifest.checksum } : {}),
    });
    // Apply smoothly on the next app launch/background-resume so we never interrupt the user mid-screen.
    await CapacitorUpdater.next({ id: downloaded.id });
  } catch {
    // Offline or no release published yet — silently ignore.
  } finally {
    checkingOta = false;
  }
}

export async function setupNative() {
  if (!isNative) return;
  document.documentElement.classList.add("native-app");

  // Tell Capgo the current bundle booted cleanly so it never rolls back.
  try {
    const { CapacitorUpdater } = await import("@capgo/capacitor-updater");
    await CapacitorUpdater.notifyAppReady();
  } catch {
    // Ignore if plugin unavailable.
  }

  // window.print() does nothing inside an Android WebView; route it to the system print dialog.
  if (Capacitor.getPlatform() === "android") {
    window.print = () => {
      Printer.print({ name: document.title || "خورس أبانوب" }).catch(() => {});
    };
  }

  const { App } = await import("@capacitor/app");
  App.addListener("backButton", ({ canGoBack }) => {
    if (canGoBack && window.location.pathname !== "/") window.history.back();
    else App.exitApp();
  });

  // Check for OTA updates shortly after startup (so it never competes with initial render)
  // and whenever the user returns to the app.
  setTimeout(() => void checkForOtaUpdate(), 6000);
  App.addListener("appStateChange", ({ isActive }) => {
    if (isActive) void checkForOtaUpdate();
  });

  if (Capacitor.getPlatform() === "android") {
    try {
      const { EdgeToEdge } = await import("@capawesome/capacitor-android-edge-to-edge-support");
      await EdgeToEdge.setBackgroundColor({ color: "#07152f" });
    } catch {
      // Optional cosmetic step.
    }
  }
}
