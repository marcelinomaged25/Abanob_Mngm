package com.abanoub.choir;

import android.Manifest;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.os.Build;
import androidx.core.app.NotificationCompat;
import androidx.core.app.NotificationManagerCompat;
import androidx.core.content.ContextCompat;
import com.getcapacitor.JSArray;
import com.getcapacitor.JSObject;
import com.getcapacitor.PermissionState;
import com.getcapacitor.Plugin;
import com.getcapacitor.PluginCall;
import com.getcapacitor.PluginMethod;
import com.getcapacitor.annotation.CapacitorPlugin;
import com.getcapacitor.annotation.Permission;
import com.getcapacitor.annotation.PermissionCallback;
import java.util.HashSet;
import java.util.Set;

/**
 * Posts real Android system notifications and schedules WorkManager background
 * polling so notifications arrive even when the app is completely closed.
 */
@CapacitorPlugin(
    name = "NativeNotifications",
    permissions = {
        @Permission(strings = { Manifest.permission.POST_NOTIFICATIONS }, alias = "notifications")
    }
)
public class NativeNotificationsPlugin extends Plugin {

    private static final String CHANNEL_ID = "abanoub_choir_alerts";
    private static final String CHANNEL_NAME = "تنبيهات خورس أبانوب";
    private static final String EXTRA_TARGET_URL = "notification_target_url";
    private static final String EXTRA_TARGET_MODE = "notification_target_mode";

    @Override
    public void load() {
        ensureChannel(getContext());
        NotificationPollWorker.schedule(getContext());
        Intent launchIntent = getActivity() != null ? getActivity().getIntent() : null;
        if (launchIntent != null) {
            dispatchTapIntent(launchIntent);
        }
    }

    @Override
    protected void handleOnNewIntent(Intent intent) {
        super.handleOnNewIntent(intent);
        if (intent != null) {
            dispatchTapIntent(intent);
        }
    }

    public static void ensureChannel(Context context) {
        if (context == null || Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return;
        NotificationManager manager = (NotificationManager) context.getSystemService(Context.NOTIFICATION_SERVICE);
        if (manager == null) return;
        NotificationChannel existing = manager.getNotificationChannel(CHANNEL_ID);
        if (existing != null) return;
        NotificationChannel channel = new NotificationChannel(
            CHANNEL_ID,
            CHANNEL_NAME,
            NotificationManager.IMPORTANCE_HIGH
        );
        channel.setDescription("تنبيهات التحديثات وطلبات وملاحظات الافتقاد");
        channel.enableVibration(true);
        manager.createNotificationChannel(channel);
    }

    public static boolean canPostNotifications(Context context) {
        if (context == null) return false;
        if (!NotificationManagerCompat.from(context).areNotificationsEnabled()) return false;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            return ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS)
                == PackageManager.PERMISSION_GRANTED;
        }
        return true;
    }

    public static boolean postSystemNotification(
        Context context,
        String idStr,
        String title,
        String body,
        String targetUrl,
        String targetMode
    ) {
        ensureChannel(context);
        if (!canPostNotifications(context)) return false;

        int notificationId = (idStr != null ? idStr : String.valueOf(System.currentTimeMillis())).hashCode();
        Intent tapIntent = new Intent(context, MainActivity.class);
        tapIntent.setFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        if (targetUrl != null && !targetUrl.isEmpty()) {
            tapIntent.putExtra(EXTRA_TARGET_URL, targetUrl);
        }
        if (targetMode != null && !targetMode.isEmpty()) {
            tapIntent.putExtra(EXTRA_TARGET_MODE, targetMode);
        }

        int pendingFlags = PendingIntent.FLAG_UPDATE_CURRENT;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            pendingFlags |= PendingIntent.FLAG_IMMUTABLE;
        }
        PendingIntent pendingIntent = PendingIntent.getActivity(context, notificationId, tapIntent, pendingFlags);

        NotificationCompat.Builder builder = new NotificationCompat.Builder(context, CHANNEL_ID)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle(title != null ? title : "خورس أبانوب")
            .setContentText(body != null ? body : "")
            .setStyle(new NotificationCompat.BigTextStyle().bigText(body != null ? body : ""))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setDefaults(NotificationCompat.DEFAULT_ALL)
            .setAutoCancel(true)
            .setContentIntent(pendingIntent);

        try {
            NotificationManagerCompat.from(context).notify(notificationId, builder.build());
            return true;
        } catch (SecurityException se) {
            return false;
        }
    }

    private String currentPermissionStatus() {
        Context context = getContext();
        boolean systemEnabled = NotificationManagerCompat.from(context).areNotificationsEnabled();
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            PermissionState state = getPermissionState("notifications");
            if (state == PermissionState.GRANTED && systemEnabled) return "granted";
            if (state == PermissionState.DENIED) return "denied";
            return systemEnabled ? "default" : "denied";
        }
        return systemEnabled ? "granted" : "denied";
    }

    @PluginMethod
    public void getPermissionStatus(PluginCall call) {
        JSObject result = new JSObject();
        result.put("permission", currentPermissionStatus());
        call.resolve(result);
    }

    @PluginMethod
    public void requestNotificationPermission(PluginCall call) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            if (getPermissionState("notifications") != PermissionState.GRANTED) {
                requestPermissionForAlias("notifications", call, "notificationPermissionCallback");
                return;
            }
        }
        JSObject result = new JSObject();
        result.put("permission", currentPermissionStatus());
        call.resolve(result);
    }

    @PermissionCallback
    private void notificationPermissionCallback(PluginCall call) {
        JSObject result = new JSObject();
        result.put("permission", currentPermissionStatus());
        call.resolve(result);
    }

    @PluginMethod
    public void show(PluginCall call) {
        boolean shown = postSystemNotification(
            getContext(),
            call.getString("id", String.valueOf(System.currentTimeMillis())),
            call.getString("title", "خورس أبانوب"),
            call.getString("body", ""),
            call.getString("targetUrl", ""),
            call.getString("targetMode", "")
        );
        JSObject result = new JSObject();
        result.put("shown", shown);
        call.resolve(result);
    }

    @PluginMethod
    public void syncBackgroundConfig(PluginCall call) {
        Context context = getContext();
        SharedPreferences prefs = context.getSharedPreferences(NotificationPollWorker.PREFS_NAME, Context.MODE_PRIVATE);
        SharedPreferences.Editor editor = prefs.edit();

        if (call.hasOption("apiUrl")) {
            String candidateUrl = call.getString("apiUrl", "");
            if (candidateUrl != null && candidateUrl.startsWith("https://")) {
                editor.putString("api_url", candidateUrl);
            }
        }
        if (call.hasOption("childToken")) {
            editor.putString("child_token", call.getString("childToken", ""));
        }
        if (call.hasOption("servantEnabled")) {
            boolean enabled = Boolean.TRUE.equals(call.getBoolean("servantEnabled", false));
            editor.putBoolean("servant_enabled", enabled);
            if (!enabled) {
                editor.remove("servant_username");
                editor.remove("servant_password");
            }
        }
        if (call.hasOption("servantUsername")) {
            editor.putString("servant_username", call.getString("servantUsername", ""));
        }
        if (call.hasOption("servantPassword")) {
            editor.putString("servant_password", call.getString("servantPassword", ""));
        }

        mergeScopeSync(prefs, editor, call, "parent");
        mergeScopeSync(prefs, editor, call, "servant");

        editor.apply();
        NotificationPollWorker.schedule(context);
        call.resolve(new JSObject());
    }

    private void mergeScopeSync(
        SharedPreferences prefs,
        SharedPreferences.Editor editor,
        PluginCall call,
        String scope
    ) {
        String tsOpt = scope + "LastTs";
        String idsOpt = scope + "SeenIds";
        boolean touched = false;

        if (call.hasOption(tsOpt)) {
            String incomingTs = call.getString(tsOpt, "");
            String existingTs = prefs.getString(scope + "_last_ts", "");
            if (existingTs == null) existingTs = "";
            if (incomingTs != null && incomingTs.compareTo(existingTs) > 0) {
                editor.putString(scope + "_last_ts", incomingTs);
            }
            touched = true;
        }
        if (call.hasOption(idsOpt)) {
            JSArray arr = call.getArray(idsOpt);
            if (arr != null) {
                Set<String> merged = new HashSet<>(prefs.getStringSet(scope + "_seen_ids", new HashSet<>()));
                for (int i = 0; i < arr.length(); i++) {
                    String val = arr.optString(i, "");
                    if (!val.isEmpty()) merged.add(val);
                }
                editor.putStringSet(scope + "_seen_ids", merged);
            }
            touched = true;
        }
        if (touched) {
            editor.putBoolean(scope + "_initialized", true);
        }
    }

    private void dispatchTapIntent(Intent intent) {
        String targetUrl = intent.getStringExtra(EXTRA_TARGET_URL);
        String targetMode = intent.getStringExtra(EXTRA_TARGET_MODE);
        if ((targetUrl == null || targetUrl.isEmpty()) && (targetMode == null || targetMode.isEmpty())) {
            return;
        }
        intent.removeExtra(EXTRA_TARGET_URL);
        intent.removeExtra(EXTRA_TARGET_MODE);
        String safeUrl = (targetUrl != null && targetUrl.startsWith("/") && !targetUrl.startsWith("//")) ? targetUrl : "";
        String safeMode = (targetMode != null && (targetMode.isEmpty() || "requests".equals(targetMode) || "notes".equals(targetMode) || "notifications".equals(targetMode))) ? targetMode : "";
        if (safeUrl.isEmpty() && safeMode.isEmpty()) {
            return;
        }
        JSObject data = new JSObject();
        data.put("targetUrl", safeUrl);
        data.put("targetMode", safeMode);
        notifyListeners("notificationTap", data, true);
    }
}
