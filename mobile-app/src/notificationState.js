// Per-device notification state stored in localStorage.
// Tracks read and dismissed items using both explicit IDs and a timestamp watermark
// so cleared/read notifications never reappear on this device, while any newly
// created notifications immediately appear as unread.

const MAX_STORED_IDS = 300;

export function notificationTimestamp(item) {
  return String(item?.createdAt || item?.date || "");
}

export function sortNotificationsDesc(items = []) {
  return [...items].sort((a, b) => {
    const timeDiff = notificationTimestamp(b).localeCompare(notificationTimestamp(a));
    if (timeDiff !== 0) return timeDiff;
    return String(b?.id ?? "").localeCompare(String(a?.id ?? ""), undefined, { numeric: true });
  });
}

function emptyState() {
  return {
    initialized: false,
    readIds: {},
    dismissedIds: {},
    readBefore: "",
    dismissedBefore: "",
  };
}

function pruneMap(map) {
  const keys = Object.keys(map || {});
  if (keys.length <= MAX_STORED_IDS) return map || {};
  const kept = keys.slice(keys.length - MAX_STORED_IDS);
  return Object.fromEntries(kept.map((k) => [k, true]));
}

export function loadNotificationState(storageKey) {
  try {
    const raw = localStorage.getItem(storageKey);
    if (!raw) return emptyState();
    const parsed = JSON.parse(raw);
    if (!parsed || typeof parsed !== "object") return emptyState();
    return {
      initialized: Boolean(parsed.initialized),
      readIds: parsed.readIds && typeof parsed.readIds === "object" ? parsed.readIds : {},
      dismissedIds: parsed.dismissedIds && typeof parsed.dismissedIds === "object" ? parsed.dismissedIds : {},
      readBefore: typeof parsed.readBefore === "string" ? parsed.readBefore : "",
      dismissedBefore: typeof parsed.dismissedBefore === "string" ? parsed.dismissedBefore : "",
    };
  } catch {
    return emptyState();
  }
}

export function saveNotificationState(storageKey, state) {
  const compact = {
    initialized: Boolean(state.initialized),
    readIds: pruneMap(state.readIds),
    dismissedIds: pruneMap(state.dismissedIds),
    readBefore: state.readBefore || "",
    dismissedBefore: state.dismissedBefore || "",
  };
  try {
    localStorage.setItem(storageKey, JSON.stringify(compact));
  } catch {
    /* Ignore storage quota errors. */
  }
  return compact;
}

export function isNotificationDismissed(item, state) {
  if (!item || !state) return false;
  const id = String(item.id);
  if (state.dismissedIds?.[id]) return true;
  // Compare whole days: items carry either a date or a full timestamp, and mixing the two
  // lexicographically hid same-day notices that arrived after a "clear all".
  const ts = notificationTimestamp(item).slice(0, 10);
  const cleared = String(state.dismissedBefore || "").slice(0, 10);
  return Boolean(cleared && ts && ts < cleared);
}

export function isNotificationRead(item, state) {
  if (!item || !state) return false;
  if (isNotificationDismissed(item, state)) return true;
  const id = String(item.id);
  if (state.readIds?.[id]) return true;
  const ts = notificationTimestamp(item);
  return Boolean(state.readBefore && ts && ts < state.readBefore);
}

function latestTimestamp(items, current = "") {
  let max = current || "";
  for (const item of items || []) {
    const ts = notificationTimestamp(item);
    if (ts && ts > max) max = ts;
  }
  return max;
}

export function markNotificationReadState(storageKey, state, id) {
  const next = {
    ...state,
    initialized: true,
    readIds: { ...(state.readIds || {}), [String(id)]: true },
  };
  return saveNotificationState(storageKey, next);
}

export function dismissNotificationState(storageKey, state, id) {
  const key = String(id);
  const next = {
    ...state,
    initialized: true,
    readIds: { ...(state.readIds || {}), [key]: true },
    dismissedIds: { ...(state.dismissedIds || {}), [key]: true },
  };
  return saveNotificationState(storageKey, next);
}

export function markAllReadState(storageKey, state, items) {
  const nextReadIds = { ...(state.readIds || {}) };
  for (const item of items || []) nextReadIds[String(item.id)] = true;
  const next = {
    ...state,
    initialized: true,
    readIds: nextReadIds,
    readBefore: latestTimestamp(items, state.readBefore),
  };
  return saveNotificationState(storageKey, next);
}

export function dismissAllState(storageKey, state, items) {
  const nextReadIds = { ...(state.readIds || {}) };
  const nextDismissedIds = { ...(state.dismissedIds || {}) };
  for (const item of items || []) {
    const key = String(item.id);
    nextReadIds[key] = true;
    nextDismissedIds[key] = true;
  }
  const latest = latestTimestamp(items, state.dismissedBefore);
  const next = {
    ...state,
    initialized: true,
    readIds: nextReadIds,
    dismissedIds: nextDismissedIds,
    readBefore: latest > (state.readBefore || "") ? latest : state.readBefore || "",
    dismissedBefore: latest,
  };
  return saveNotificationState(storageKey, next);
}

/**
 * Establishes a clean baseline on a brand-new device (so historical notifications
 * do not flood the user as unread) and returns genuinely new unread items thereafter.
 */
export function reconcilePolledNotifications(storageKey, items, alertedIdsRef) {
  let state = loadNotificationState(storageKey);
  if (!state.initialized) {
    state = markAllReadState(storageKey, state, items);
    for (const item of items) alertedIdsRef.current.add(String(item.id));
    return { state, incoming: [] };
  }
  const incoming = [];
  for (const item of items) {
    const key = String(item.id);
    if (!isNotificationRead(item, state) && !alertedIdsRef.current.has(key)) {
      incoming.push(item);
    }
    alertedIdsRef.current.add(key);
  }
  return { state, incoming };
}
