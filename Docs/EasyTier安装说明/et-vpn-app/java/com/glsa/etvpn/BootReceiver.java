package com.glsa.etvpn;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;

import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;

/**
 * 系统重启、覆盖安装，以及小米电视待机唤醒后，按 auto_start 拉起 VPN。
 * 不处理用户手动划掉或强制停止之后的恢复。
 */
public class BootReceiver extends BroadcastReceiver {
    private static final String TAG = "EtVpn";
    private static final String ACTION_MITV_STR_BOOT = "mitv.action.STR_BOOT_COMPLETED";
    private static final long BOOT_DELAY_MS = 3000;

    private static final Handler HANDLER = new Handler(Looper.getMainLooper());

    @Override
    public void onReceive(Context context, Intent intent) {
        String action = intent != null ? intent.getAction() : null;
        if (action == null || !shouldHandle(action)) {
            return;
        }
        if (!autoStartEnabled(new File(context.getFilesDir(), "config.json"))) {
            Log.i(TAG, "未配置或未开启开机自启，跳过 action=" + action);
            return;
        }

        Log.i(TAG, "收到自启广播 action=" + action);
        final Context app = context.getApplicationContext();
        final PendingResult pending = goAsync();
        HANDLER.postDelayed(new Runnable() {
            @Override
            public void run() {
                try {
                    String status = EtVpnService.readStatus(app);
                    if (status != null && status.startsWith("Running")) {
                        Log.i(TAG, "VPN 已在运行，跳过");
                        return;
                    }
                    Log.i(TAG, "开机自启 VPN");
                    EtVpnService.launch(app);
                } finally {
                    pending.finish();
                }
            }
        }, BOOT_DELAY_MS);
    }

    private static boolean shouldHandle(String action) {
        return Intent.ACTION_BOOT_COMPLETED.equals(action)
                || Intent.ACTION_MY_PACKAGE_REPLACED.equals(action)
                || ACTION_MITV_STR_BOOT.equals(action);
    }

    private static boolean autoStartEnabled(File file) {
        if (!file.isFile()) {
            return false;
        }
        try (FileInputStream in = new FileInputStream(file)) {
            byte[] data = new byte[(int) file.length()];
            int read = in.read(data);
            if (read <= 0) {
                return false;
            }
            return new JSONObject(new String(data, 0, read, "UTF-8")).optBoolean("auto_start", true);
        } catch (IOException | org.json.JSONException e) {
            Log.w(TAG, "读取配置失败", e);
            return false;
        }
    }
}
