package com.abanoub.choir;

import android.content.Context;
import android.content.SharedPreferences;
import androidx.annotation.NonNull;
import androidx.work.Constraints;
import androidx.work.ExistingPeriodicWorkPolicy;
import androidx.work.NetworkType;
import androidx.work.PeriodicWorkRequest;
import androidx.work.WorkManager;
import androidx.work.Worker;
import androidx.work.WorkerParameters;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.concurrent.TimeUnit;
import org.json.JSONArray;
import org.json.JSONObject;

/**
 * Periodic Android WorkManager task that checks for new notifications even when
 * the app is swiped away / killed. Survives app closure and device reboot.
 */
public class NotificationPollWorker extends Worker {

    public static final String PREFS_NAME = "abanoub_bg_notifications";
    public static final String WORK_NAME = "abanoub_notification_poll";
    private static final String DEFAULT_API_URL = "https://abanob-mngm.onrender.com";
    private static final int MAX_NOTIFICATIONS_PER_RUN = 5;
    private static final int MAX_STORED_IDS = 200;

    public NotificationPollWorker(@NonNull Context context, @NonNull WorkerParameters params) {
        super(context, params);
    }

    public static void schedule(@NonNull Context context) {
        Constraints constraints = new Constraints.Builder()
            .setRequiredNetworkType(NetworkType.CONNECTED)
            .build();
        PeriodicWorkRequest request = new PeriodicWorkRequest.Builder(
            NotificationPollWorker.class,
            15,
            TimeUnit.MINUTES
        )
            .setConstraints(constraints)
            .build();
        WorkManager.getInstance(context).enqueueUniquePeriodicWork(
            WORK_NAME,
            ExistingPeriodicWorkPolicy.KEEP,
            request
        );
    }

    @NonNull
    @Override
    public Result doWork() {
        Context context = getApplicationContext();
        if (!NativeNotificationsPlugin.canPostNotifications(context)) {
            return Result.success();
        }

        SharedPreferences prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE);
        String apiUrl = prefs.getString("api_url", DEFAULT_API_URL);
        if (apiUrl == null || apiUrl.trim().isEmpty()) {
            apiUrl = DEFAULT_API_URL;
        }
        apiUrl = apiUrl.replaceAll("/+$", "");

        boolean servantEnabled = prefs.getBoolean("servant_enabled", false);
        try {
            if (servantEnabled) {
                pollServantNotifications(context, prefs, apiUrl);
            } else {
                pollParentNotifications(context, prefs, apiUrl);
            }
            return Result.success();
        } catch (Exception e) {
            return Result.retry();
        }
    }

    private void pollParentNotifications(Context context, SharedPreferences prefs, String apiUrl) throws Exception {
        String childToken = prefs.getString("child_token", "");
        String endpoint = apiUrl + "/api/public/notifications";
        if (childToken != null && !childToken.isEmpty()) {
            endpoint += "?token=" + URLEncoder.encode(childToken, "UTF-8");
        }

        String raw = fetchJson(endpoint, null, null);
        if (raw == null) return;
        JSONArray array = new JSONArray(raw);

        List<Item> items = new ArrayList<>();
        for (int i = 0; i < array.length(); i++) {
            JSONObject obj = array.optJSONObject(i);
            if (obj == null) continue;
            String id = "parent-" + obj.optString("id", "");
            String title = obj.optString("title", "تحديث جديد");
            String body = obj.optString("body", "");
            String targetUrl = obj.optString("targetUrl", "/");
            String ts = obj.optString("createdAt", obj.optString("date", ""));
            if (!id.equals("parent-")) {
                items.add(new Item(id, title, body, targetUrl, "", ts));
            }
        }
        processItems(context, prefs, "parent", items);
    }

    private void pollServantNotifications(Context context, SharedPreferences prefs, String apiUrl) throws Exception {
        String username = prefs.getString("servant_username", "");
        String password = prefs.getString("servant_password", "");
        if (username == null || username.isEmpty() || password == null || password.isEmpty()) {
            return;
        }

        List<Item> items = new ArrayList<>();

        String requestsRaw = fetchJson(apiUrl + "/api/followup-requests", username, password);
        if (requestsRaw != null) {
            JSONArray requests = new JSONArray(requestsRaw);
            for (int i = 0; i < requests.length(); i++) {
                JSONObject obj = requests.optJSONObject(i);
                if (obj == null) continue;
                String id = "parent-request-" + obj.optString("id", "");
                String name = obj.optString("name", "");
                String type = "call".equals(obj.optString("type", "")) ? "اتصالًا" : "زيارة";
                String message = obj.optString("message", "");
                String body = name + " طلب " + type + (message.isEmpty() ? "" : ": " + message);
                String ts = obj.optString("createdAt", "");
                if (!id.equals("parent-request-")) {
                    items.add(new Item(id, "طلب متابعة جديد من ولي أمر", body, "", "requests", ts));
                }
            }
        }

        String noticesRaw = fetchJson(apiUrl + "/api/notifications", username, password);
        if (noticesRaw != null) {
            JSONArray notices = new JSONArray(noticesRaw);
            for (int i = 0; i < notices.length(); i++) {
                JSONObject obj = notices.optJSONObject(i);
                if (obj == null) continue;
                String targetMode = obj.optString("targetMode", "");
                String title = obj.optString("title", "ملاحظة افتقاد جديدة");
                if (!"notes".equals(targetMode) && !"ملاحظة افتقاد جديدة".equals(title)) {
                    continue;
                }
                String id = obj.optString("id", "");
                String body = obj.optString("body", "");
                String ts = obj.optString("createdAt", "");
                if (!id.isEmpty()) {
                    items.add(new Item(id, title, body, "", "notes", ts));
                }
            }
        }

        processItems(context, prefs, "servant", items);
    }

    private void processItems(Context context, SharedPreferences prefs, String scope, List<Item> items) {
        String lastTsKey = scope + "_last_ts";
        String seenIdsKey = scope + "_seen_ids";
        String initializedKey = scope + "_initialized";

        boolean initialized = prefs.getBoolean(initializedKey, false);
        String lastTs = prefs.getString(lastTsKey, "");
        if (lastTs == null) lastTs = "";
        Set<String> seenIds = new HashSet<>(prefs.getStringSet(seenIdsKey, new HashSet<>()));

        String maxTs = lastTs;
        for (Item item : items) {
            if (item.ts != null && !item.ts.isEmpty() && item.ts.compareTo(maxTs) > 0) {
                maxTs = item.ts;
            }
        }

        if (!initialized) {
            for (Item item : items) {
                seenIds.add(item.id);
            }
            saveScopeState(prefs, initializedKey, lastTsKey, seenIdsKey, maxTs, seenIds);
            return;
        }

        int posted = 0;
        for (Item item : items) {
            boolean alreadySeen = seenIds.contains(item.id)
                || (!lastTs.isEmpty() && item.ts != null && !item.ts.isEmpty() && item.ts.compareTo(lastTs) < 0);
            if (!alreadySeen && posted < MAX_NOTIFICATIONS_PER_RUN) {
                NativeNotificationsPlugin.postSystemNotification(
                    context,
                    item.id,
                    item.title,
                    item.body,
                    item.targetUrl,
                    item.targetMode
                );
                posted++;
            }
            seenIds.add(item.id);
        }

        saveScopeState(prefs, initializedKey, lastTsKey, seenIdsKey, maxTs, seenIds);
    }

    private void saveScopeState(
        SharedPreferences prefs,
        String initializedKey,
        String lastTsKey,
        String seenIdsKey,
        String maxTs,
        Set<String> seenIds
    ) {
        Set<String> trimmed = seenIds;
        if (seenIds.size() > MAX_STORED_IDS) {
            trimmed = new HashSet<>();
            int count = 0;
            for (String id : seenIds) {
                trimmed.add(id);
                if (++count >= MAX_STORED_IDS) break;
            }
        }
        prefs.edit()
            .putBoolean(initializedKey, true)
            .putString(lastTsKey, maxTs)
            .putStringSet(seenIdsKey, trimmed)
            .apply();
    }

    private String fetchJson(String urlStr, String username, String password) throws Exception {
        HttpURLConnection conn = null;
        try {
            URL url = new URL(urlStr);
            if (!"https".equalsIgnoreCase(url.getProtocol())) {
                return null;
            }
            conn = (HttpURLConnection) url.openConnection();
            conn.setInstanceFollowRedirects(false);
            conn.setRequestMethod("GET");
            conn.setConnectTimeout(15000);
            conn.setReadTimeout(15000);
            conn.setRequestProperty("Accept", "application/json");
            if (username != null && !username.isEmpty() && password != null && !password.isEmpty()) {
                conn.setRequestProperty("X-App-Username", username);
                conn.setRequestProperty("X-App-Password", password);
            }
            int code = conn.getResponseCode();
            if (code < 200 || code >= 300) {
                return null;
            }
            StringBuilder sb = new StringBuilder();
            try (BufferedReader reader = new BufferedReader(
                new InputStreamReader(conn.getInputStream(), StandardCharsets.UTF_8)
            )) {
                String line;
                while ((line = reader.readLine()) != null) {
                    sb.append(line);
                }
            }
            return sb.toString();
        } finally {
            if (conn != null) {
                conn.disconnect();
            }
        }
    }

    private static final class Item {
        final String id;
        final String title;
        final String body;
        final String targetUrl;
        final String targetMode;
        final String ts;

        Item(String id, String title, String body, String targetUrl, String targetMode, String ts) {
            this.id = id;
            this.title = title;
            this.body = body;
            this.targetUrl = targetUrl;
            this.targetMode = targetMode;
            this.ts = ts;
        }
    }
}
