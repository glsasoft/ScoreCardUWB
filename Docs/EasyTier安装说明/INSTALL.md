# 安装与配置说明

本文按步骤写，人或 AI 助手都可以直接照着执行。文中用尖括号占位的内容需要使用者提供：

| 占位符 | 含义 |
|--------|------|
| `<NETWORK_NAME>` | EasyTier 网络名称 |
| `<NETWORK_SECRET>` | EasyTier 网络密码 |
| `<PEER_URI>` | 中继节点，例如 `tcp://1.2.3.4:11010` |
| `<VIRTUAL_IP>` | 本设备在虚拟网络中的固定 IP，带前缀，例如 `10.144.144.10/24` |
| `<HOSTNAME>` | 设备显示名，建议用英文，例如 `nanopc-t4` |

**网络密码、IP、节点地址不要写进仓库或文档。**

应用包名：`com.glsa.etvpn`。下文所有命令都在电脑上执行，设备已通过 adb 连接（`adb devices` 能看到）。多台设备时给 `adb` 加 `-s <序列号>`。

## 1. 选择 APK

先确认设备信息：

```bash
adb shell getprop ro.board.platform          # 芯片平台
adb shell getprop ro.build.version.release   # Android 版本
adb shell getprop ro.product.cpu.abilist     # 必须包含 arm64-v8a
```

| 设备 | 平台特征 | APK |
|------|----------|-----|
| rk3399（NanoPi T4，Android 8.1） | `ro.board.platform=rk3399` | `apk/etvpn-rk3399.apk` |
| Cx3568（Android 12） | 通常为 `ro.board.platform=rk3568`（以实机为准） | `apk/etvpn-cx3568.apk` |
| 其它设备 | - | 用自己的签名库按 README「构建」章节编译 |

说明：

- APK 的签名只影响"能否覆盖安装/是否能拿平台权限"，**VPN 功能本身不依赖平台签名**。如果设备上已经装了不同签名的同包名应用，`adb install -r` 会报 `INSTALL_FAILED_UPDATE_INCOMPATIBLE`，此时需要先 `adb uninstall com.glsa.etvpn`（会丢失本应用的配置，需要重新配置）。
- 本应用不使用 `sharedUserId=android.uid.system`，所以不会获得 system uid，这是有意为之（见 README）。
- 设备的 `abilist` 不含 `arm64-v8a`（例如 32 位系统的盒子）时，这份 APK 不能用，需要另行编译 `armeabi-v7a` 版本。

## 2. 安装并预授权 VPN

```bash
adb install -r apk/etvpn-rk3399.apk      # 按上一步选择的 APK
adb shell appops set com.glsa.etvpn ACTIVATE_VPN allow
```

`appops` 预授权后，首次启动 VPN 不会弹出系统授权对话框。如果这条命令在某台设备上不生效（后面日志出现"VPN 尚未授权"），可以在设备屏幕上打开应用，首次启动时在系统弹出的对话框里点"确定"，授权只需要一次。

## 3. 配置并启动

```bash
adb shell am broadcast -n com.glsa.etvpn/.ConfigReceiver -a com.glsa.etvpn.CONFIG \
  --es network_name "<NETWORK_NAME>" \
  --es network_secret "<NETWORK_SECRET>" \
  --es peer "<PEER_URI>" \
  --es ipv4 "<VIRTUAL_IP>" \
  --es hostname "<HOSTNAME>" \
  --ez auto_start true \
  --es cmd restart
```

输出的 `data=` 里是 JSON，其中 `saved` 为 `true` 表示配置已写入，`status` 为当前状态；密码只显示长度。

等待约 10 秒后验证：

```bash
# 状态：应为 "Running, peers: N"（N 为对端数量）
adb shell am broadcast -n com.glsa.etvpn/.ConfigReceiver -a com.glsa.etvpn.CONFIG

# 虚拟网卡与路由：应有 tunX 和虚拟网段路由
adb shell ip -o addr | grep tun
adb shell ip route | grep tun

# 连通性：ping 虚拟网络中的另一个节点
adb shell ping -c 3 <对端虚拟IP>
```

注意：

- `status` 刚启动时可能是 `Starting...`，几秒后变为 `Running`。
- 默认网络（以太网/WiFi）不会变化，`ip route` 里不应出现新的 `default` 路由。

## 4. 开机自启

应用在开机（`BOOT_COMPLETED`）和覆盖安装（`MY_PACKAGE_REPLACED`）后，如果 `auto_start` 为 `true` 就自动启动 VPN。

- 安装后至少启动过一次服务（第 3 步已经启动），应用才会脱离 Android 的"已停止"状态，开机广播才会送达。
- 建议安装完成后真实重启一次设备验证：重启后等 30 秒，再按第 3 步的命令检查状态和 ping。
- 关闭自启：`--ez auto_start false`。

## 5. 日常维护命令

所有命令都是同一个广播，只传需要修改的字段。修改后加 `--es cmd restart` 才会让新配置生效；不加 `cmd` 只保存不重启。

```bash
B="adb shell am broadcast -n com.glsa.etvpn/.ConfigReceiver -a com.glsa.etvpn.CONFIG"
```

| 目的 | 命令 |
|------|------|
| 查看当前配置和状态 | `$B` |
| 追加一个中继节点 | `$B --es peer_add "tcp://5.6.7.8:11010" --es cmd restart` |
| 一次追加多个 | `$B --es peer_add "tcp://a:11010,udp://a:11010" --es cmd restart` |
| 删除一个中继节点 | `$B --es peer_remove "tcp://5.6.7.8:11010" --es cmd restart` |
| 替换全部中继节点 | `$B --es peer "tcp://a:11010,tcp://b:11010" --es cmd restart` |
| 修改网络名称/密码 | `$B --es network_name "<NETWORK_NAME>" --es network_secret "<NETWORK_SECRET>" --es cmd restart` |
| 修改虚拟 IP | `$B --es ipv4 "<VIRTUAL_IP>" --es cmd restart` |
| 修改设备显示名 | `$B --es hostname "<HOSTNAME>" --es cmd restart` |
| 停止 | `$B --es cmd stop` |
| 启动 | `$B --es cmd start` |
| 重启（先停，等 3 秒再启） | `$B --es cmd restart` |
| 开启/关闭开机自启 | `$B --ez auto_start true` / `$B --ez auto_start false` |

说明：

- 中继节点用英文逗号（也可用空格、分号）分隔；`peer_add` 会自动去重；`peer_remove` 删除不存在的节点不会报错。
- 至少保留一个中继节点，否则启动时会提示 `peer uri is empty`。
- 带 `://`、空格的值在 shell 里要加引号。Windows `cmd` 下请用双引号，不要用单引号。
- `peer`、`peer_add`、`peer_remove` 同时出现时，处理顺序是：`peer` 替换 → `peer_add` → `peer_remove`。

## 6. 设备上直接操作界面

桌面启动图标 `EasyTier VPN`，或：

```bash
adb shell monkey -p com.glsa.etvpn -c android.intent.category.LAUNCHER 1
```

- 每个输入框右边有 `Paste` 和 `Copy` 按钮：Paste 读取系统剪贴板并替换当前内容（会去掉首尾空白），Copy 把当前内容复制到剪贴板；外接键盘可用 Ctrl+V / Ctrl+C。
- `Save` 只保存；`Save & Start` 保存并重启服务（先停，3 秒后启动）；`Stop` 停止。
- 界面顶部 `Status` 显示运行状态。

## 7. 卸载

```bash
adb shell am broadcast -n com.glsa.etvpn/.ConfigReceiver -a com.glsa.etvpn.CONFIG --es cmd stop
adb uninstall com.glsa.etvpn
```

## 8. 排错

| 现象 | 原因与处理 |
|------|-----------|
| `status` 一直是 `Stopped` | 看日志：`adb logcat -d \| grep EtVpn`（日志 tag 为 `EtVpn`）。 |
| 日志出现"VPN 尚未授权" | `appops` 没生效。在设备屏幕上打开应用，点系统弹出的授权对话框。 |
| 日志出现"establish 返回 null" | 通常是应用用了 `sharedUserId=android.uid.system`（本应用不会）或系统里存在其它常驻 VPN，需要先关闭其它 VPN。 |
| `Running` 但 ping 不通 | 刚启动 10 秒内路由还没收敛，等一会儿再试；确认对端在线且虚拟 IP 与对端在同一网段；确认没有和其它设备使用同一个虚拟 IP。 |
| `peers: 0` | 中继节点不可达或网络名称/密码不一致，核对配置（密码只能看到长度，需要重新写入确认）。 |
| `INSTALL_FAILED_UPDATE_INCOMPATIBLE` | 设备上已有不同签名的同包名应用，先 `adb uninstall com.glsa.etvpn` 再装。 |
| 重启后没自动连上 | 确认 `auto_start` 为 `true`；确认安装后启动过一次服务；部分电视系统有"自启动管理"，需要允许本应用自启动。 |
| 修改配置后没生效 | 修改后必须加 `--es cmd restart`，或者在界面点 `Save & Start`。 |

## 9. 已验证与未验证

已在 rk3399（NanoPi T4，Android 8.1）上验证：安装、adb 配置、追加/删除中继节点、启动/停止/反复重启（每次只有一个 tun，进程干净退出）、与虚拟网络内其它节点互通、VPN 运行时其它应用启动和联网不受影响、界面输入与按钮、`BOOT_COMPLETED` 广播模拟自启。

尚未验证：Cx3568（Android 12）上的实机运行、真实重启后的自启、非 arm64 设备、没有 root/平台签名的普通电视盒子。
