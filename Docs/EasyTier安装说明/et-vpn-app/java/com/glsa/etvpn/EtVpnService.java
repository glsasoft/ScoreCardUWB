package com.glsa.etvpn;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.content.Context;
import android.content.Intent;
import android.net.VpnService;
import android.os.Build;
import android.os.ParcelFileDescriptor;
import android.os.Process;
import android.util.Log;

import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;

public class EtVpnService extends VpnService {
    private static final String TAG = "EtVpn";
    private static final String CHANNEL_ID = "etvpn";
    private static final int NOTIFICATION_ID = 1;

    static {
        System.loadLibrary("etvpn");
    }

    private static native String nativeStart(String filesDir);

    private static native String nativeSetTunFd(int fd);

    private static native void nativeStop();

    private static native String nativeStatus();

    private ParcelFileDescriptor tun;
    private volatile boolean running;
    private Thread statusThread;

    private static final String STATUS_FILE = "status.txt";
    private static final long STATUS_FRESH_MS = 6000;

    /** 服务运行在独立进程，其它进程通过状态文件读取运行状态；超过几秒没更新视为已停止 */
    static String readStatus(Context context) {
        File file = new File(context.getFilesDir(), STATUS_FILE);
        if (!file.isFile() || System.currentTimeMillis() - file.lastModified() > STATUS_FRESH_MS) {
            return "Stopped";
        }
        try (FileInputStream in = new FileInputStream(file)) {
            byte[] data = new byte[(int) file.length()];
            int read = in.read(data);
            return read > 0 ? new String(data, 0, read, "UTF-8") : "Stopped";
        } catch (Exception e) {
            return "Stopped";
        }
    }

    private void writeStatus(String text) {
        File dir = getFilesDir();
        File tmp = new File(dir, STATUS_FILE + ".tmp");
        try (FileOutputStream out = new FileOutputStream(tmp)) {
            out.write(text.getBytes("UTF-8"));
        } catch (Exception e) {
            return;
        }
        tmp.renameTo(new File(dir, STATUS_FILE));
    }

    private void startStatusThread() {
        statusThread = new Thread(new Runnable() {
            @Override
            public void run() {
                while (running) {
                    writeStatus(nativeStatus());
                    try {
                        Thread.sleep(2000);
                    } catch (InterruptedException e) {
                        return;
                    }
                }
            }
        }, "etvpn-status");
        statusThread.setDaemon(true);
        statusThread.start();
    }

    private void cleanup() {
        running = false;
        nativeStop();
        closeTun();
        writeStatus("Stopped");
    }

    static final String ACTION_STOP = "com.glsa.etvpn.STOP";

    /** Android 8 起后台不能直接 startService，统一走前台服务启动 */
    static void launch(Context context) {
        send(context, null);
    }

    /** VPN 服务会被系统绑定，stopService 停不掉，必须由服务自己收到指令后 stopSelf */
    static void stop(Context context) {
        send(context, ACTION_STOP);
    }

    private static void send(Context context, String action) {
        Intent intent = new Intent(context, EtVpnService.class);
        if (action != null) {
            intent.setAction(action);
        }
        if (Build.VERSION.SDK_INT >= 26) {
            context.startForegroundService(intent);
        } else {
            context.startService(intent);
        }
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        startForeground(NOTIFICATION_ID, buildNotification());

        if (intent != null && ACTION_STOP.equals(intent.getAction())) {
            cleanup();
            return fail();
        }

        if (running) {
            return START_STICKY;
        }

        Intent consent = VpnService.prepare(this);
        if (consent != null) {
            Log.w(TAG, "VPN 尚未授权，弹出系统授权页面");
            consent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivity(consent);
            return fail();
        }

        String result = nativeStart(getFilesDir().getAbsolutePath());
        if (result == null || result.startsWith("ERR:")) {
            Log.e(TAG, "启动失败: " + result);
            return fail();
        }

        try {
            JSONObject p = new JSONObject(result);
            int prefix = p.getInt("prefix");
            Builder builder = new Builder()
                    .setSession("EasyTier")
                    .setMtu(p.getInt("mtu"))
                    .addAddress(p.getString("addr"), prefix)
                    .addRoute(p.getString("route"), prefix);
            // 只接管虚拟网段，不加默认路由、不设 DNS，其它应用的网络不受影响
            try {
                builder.addDisallowedApplication(getPackageName());
            } catch (Exception ignored) {
            }
            closeTun();
            tun = builder.establish();
            if (tun == null) {
                throw new IllegalStateException("establish 返回 null");
            }
            // 核心不会关闭 fd，所有权留在 Java，停止时由 closeTun 释放
            String err = nativeSetTunFd(tun.getFd());
            if (err != null && !err.isEmpty()) {
                throw new IllegalStateException(err);
            }
            Log.i(TAG, "VPN 已建立: " + result);
            running = true;
            startStatusThread();
        } catch (Exception e) {
            Log.e(TAG, "建立 VPN 失败", e);
            cleanup();
            return fail();
        }
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        cleanup();
        super.onDestroy();
        // 核心在同一进程内重启不可靠，服务进程用完即退，下次启动是全新进程
        Process.killProcess(Process.myPid());
    }

    @Override
    public void onRevoke() {
        cleanup();
        super.onRevoke();
    }

    private int fail() {
        stopForeground(true);
        stopSelf();
        return START_NOT_STICKY;
    }

    private Notification buildNotification() {
        Notification.Builder builder;
        if (Build.VERSION.SDK_INT >= 26) {
            NotificationManager manager = getSystemService(NotificationManager.class);
            manager.createNotificationChannel(new NotificationChannel(
                    CHANNEL_ID, "EasyTier VPN", NotificationManager.IMPORTANCE_MIN));
            builder = new Notification.Builder(this, CHANNEL_ID);
        } else {
            builder = new Notification.Builder(this);
        }
        return builder
                .setContentTitle("EasyTier VPN")
                .setContentText("虚拟网络服务运行中")
                .setSmallIcon(android.R.drawable.ic_lock_idle_lock)
                .build();
    }

    private void closeTun() {
        if (tun != null) {
            try {
                tun.close();
            } catch (Exception ignored) {
            }
            tun = null;
        }
    }
}
