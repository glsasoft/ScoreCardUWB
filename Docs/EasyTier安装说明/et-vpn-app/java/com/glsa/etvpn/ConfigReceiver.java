package com.glsa.etvpn;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.os.Bundle;
import android.util.Log;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.util.LinkedHashSet;

/**
 * 通过 adb 修改配置并控制服务，例如：
 * adb shell am broadcast -n com.glsa.etvpn/.ConfigReceiver -a com.glsa.etvpn.CONFIG \
 *     --es network_name mynet --es network_secret xxx --es peer tcp://1.2.3.4:11010 \
 *     --es ipv4 10.144.144.10/24 --es cmd restart
 * 执行结果（当前配置和状态）通过广播结果 data 返回。
 */
public class ConfigReceiver extends BroadcastReceiver {
    private static final String TAG = "EtVpn";
    private static final String[] STRING_KEYS = {
            "network_name", "network_secret", "peer", "ipv4", "hostname"
    };

    @Override
    public void onReceive(Context context, Intent intent) {
        File file = new File(context.getFilesDir(), "config.json");
        JSONObject config = readConfig(file);
        Bundle extras = intent.getExtras();
        String result;

        try {
            boolean changed = false;
            if (extras != null) {
                for (String key : STRING_KEYS) {
                    if (extras.containsKey(key)) {
                        config.put(key, String.valueOf(extras.get(key)));
                        changed = true;
                    }
                }
                if (extras.containsKey("peer_add") || extras.containsKey("peer_remove")) {
                    config.put("peer", editPeers(config.optString("peer"),
                            extras.getString("peer_add"), extras.getString("peer_remove")));
                    changed = true;
                }
                if (extras.containsKey("auto_start")) {
                    config.put("auto_start", Boolean.parseBoolean(String.valueOf(extras.get("auto_start"))));
                    changed = true;
                }
            }
            if (changed) {
                writeConfig(file, config);
            }

            String cmd = extras == null ? "" : String.valueOf(extras.getString("cmd", ""));
            if ("start".equals(cmd)) {
                EtVpnService.launch(context);
            } else if ("stop".equals(cmd)) {
                EtVpnService.stop(context);
            } else if ("restart".equals(cmd)) {
                restart(context);
            }

            result = summary(context, config, changed, cmd).toString();
        } catch (JSONException | IOException e) {
            Log.e(TAG, "处理 adb 配置失败", e);
            result = "ERR:" + e.getMessage();
        }

        Log.i(TAG, "adb 配置结果: " + result);
        if (isOrderedBroadcast()) {
            setResultData(result);
        }
    }

    /** peer 为逗号分隔的中继节点列表；追加和删除都支持一次传多个（逗号分隔） */
    private static String editPeers(String current, String add, String remove) {
        LinkedHashSet<String> peers = splitPeers(current);
        peers.addAll(splitPeers(add));
        peers.removeAll(splitPeers(remove));
        StringBuilder out = new StringBuilder();
        for (String peer : peers) {
            if (out.length() > 0) {
                out.append(',');
            }
            out.append(peer);
        }
        return out.toString();
    }

    private static LinkedHashSet<String> splitPeers(String text) {
        LinkedHashSet<String> peers = new LinkedHashSet<>();
        if (text != null) {
            for (String part : text.split("[,;\\s]+")) {
                if (!part.isEmpty()) {
                    peers.add(part);
                }
            }
        }
        return peers;
    }

    /** 先停掉服务进程，等它退出后再拉起新的 */
    private static void restart(Context context) {
        Context app = context.getApplicationContext();
        EtVpnService.stop(app);
        new Thread(new Runnable() {
            @Override
            public void run() {
                try {
                    Thread.sleep(3000);
                } catch (InterruptedException ignored) {
                }
                EtVpnService.launch(app);
            }
        }, "etvpn-restart").start();
    }

    /** 状态里的密钥只显示长度，避免出现在命令行输出里 */
    private static JSONObject summary(Context context, JSONObject config, boolean saved, String cmd) throws JSONException {
        JSONObject out = new JSONObject();
        out.put("network_name", config.optString("network_name"));
        out.put("network_secret", "(" + config.optString("network_secret").length() + " chars)");
        out.put("peer", config.optString("peer"));
        out.put("ipv4", config.optString("ipv4", "10.144.144.10/24"));
        out.put("hostname", config.optString("hostname"));
        out.put("auto_start", config.optBoolean("auto_start", true));
        out.put("saved", saved);
        out.put("cmd", cmd);
        out.put("status", EtVpnService.readStatus(context));
        return out;
    }

    private static JSONObject readConfig(File file) {
        if (!file.isFile()) {
            return new JSONObject();
        }
        try (FileInputStream in = new FileInputStream(file)) {
            byte[] data = new byte[(int) file.length()];
            int read = in.read(data);
            return read > 0 ? new JSONObject(new String(data, 0, read, "UTF-8")) : new JSONObject();
        } catch (IOException | JSONException e) {
            Log.w(TAG, "读取配置失败，按空配置处理", e);
            return new JSONObject();
        }
    }

    private static void writeConfig(File file, JSONObject config) throws IOException, JSONException {
        File tmp = new File(file.getParentFile(), "config.json.tmp");
        try (FileOutputStream out = new FileOutputStream(tmp)) {
            out.write(config.toString(2).getBytes("UTF-8"));
        }
        if (!tmp.renameTo(file)) {
            throw new IOException("无法替换 config.json");
        }
    }
}
