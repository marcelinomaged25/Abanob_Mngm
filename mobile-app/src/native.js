// Native glue for the mobile app (Capacitor). The web site does not use this file.
import { Capacitor, registerPlugin } from "@capacitor/core";

export const isNative = Capacitor.isNativePlatform();

// QR codes must point to the public web site, not to the app's internal origin.
export const publicSiteUrl = (import.meta.env.VITE_PUBLIC_SITE_URL || "https://abanob-mngm.vercel.app").replace(
  /\/$/,
  "",
);

const Printer = registerPlugin("Printer");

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
    // Closing the share sheet without choosing an app is not an error for the user.
    if (!/cancel/i.test(String(error?.message || error))) throw error;
  }
}

export async function setupNative() {
  if (!isNative) return;
  document.documentElement.classList.add("native-app");

  // window.print() does nothing inside an Android WebView; route it to the system print dialog
  // (which also offers "Save as PDF").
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

  if (Capacitor.getPlatform() === "android") {
    try {
      const { EdgeToEdge } = await import("@capawesome/capacitor-android-edge-to-edge-support");
      await EdgeToEdge.setBackgroundColor({ color: "#07152f" });
    } catch {
      // Optional cosmetic step.
    }
  }
}
