# EasyTier VPN for Android 开发板

一个极简的 Android 应用：在 Android 开发板（电视盒子、工控板）上，用官方 [EasyTier](https://github.com/EasyTier/EasyTier) 核心通过系统 `VpnService` 接入虚拟组网，**开机自启，并支持用 adb 命令配置**。

- 核心：直接依赖官方 EasyTier（`v2.6.4`），不改动核心代码，只替换界面和 Android 外壳。
- 界面：Rust + egui，只有几个输入框和三个按钮，输入框带 Paste / Copy 按钮（Android 上 egui 没有系统剪贴板，这里通过 JNI 接入）。
- 只接管虚拟网段（例如 `10.x.x.0/24`）：不加默认路由，不改 DNS，不影响设备上其它应用的联网。
- VPN 服务运行在独立进程 `:vpn`，停止时进程直接退出，重启永远是干净的新进程。

## 目录

| 路径 | 说明 |
|------|------|
| `et-vpn-app/` | 源码（Rust 核心外壳 + Java 服务/广播接收器 + `build.sh` 打包脚本） |
| `apk/` | 预编译好的 APK，可直接 `adb install` |
| `INSTALL.md` | 安装、配置、维护说明（面向人和 AI 助手，按步骤执行即可） |

## 预编译 APK

| 文件 | 适用设备 | 签名 |
|------|----------|------|
| `apk/etvpn-rk3399.apk` | rk3399（NanoPi T4，Android 8.1） | rk3399 平台签名 |
| `apk/etvpn-cx3568.apk` | Cx3568（Android 12） | Cx3568 平台签名 |

仅 `arm64-v8a`，最低 Android 7.0（API 24）。

## 工作方式

```
adb / 界面 ──► config.json ──► EtVpnService（:vpn 进程）
                                 ├─ VpnService.Builder 建立 tun，只加虚拟网段路由
                                 └─ 把 tun fd 交给 EasyTier 核心（libetvpn.so）
```

1. `EtVpnService` 启动前台服务，读取 `config.json`，调用核心启动实例。
2. 等核心启动完成后，用 `VpnService.Builder` 建立 tun，把 fd 交给核心（核心不会关闭 fd，由 Java 在停止时关闭）。
3. 状态每 2 秒写入 `status.txt`，界面和 adb 命令都从这里读取。
4. `ConfigReceiver` 接收 adb 广播，修改配置并控制服务；`BootReceiver` 在开机和升级后按 `auto_start` 自动启动。

## 构建

依赖：

- Rust 1.95（`rust-toolchain.toml` 已固定，需要 `aarch64-linux-android` target）
- [`cargo-ndk`](https://github.com/bbqsrc/cargo-ndk)（脚本发现缺失会自动安装）
- Android SDK（build-tools 33.0.1、platform android-33）和 NDK
- `protoc`（EasyTier 编译需要）
- JDK 11 或更高

```bash
cd et-vpn-app
export ET_KEYSTORE=/path/to/your.jks
export ET_KS_PASS=<keystore 密码>
export ET_KEY_ALIAS=<密钥别名>      # 默认 wogemu
export ET_KEY_PASS=<密钥密码>       # 默认同 ET_KS_PASS
export PROTOC=/path/to/protoc       # 不在 PATH 时指定
./build.sh                          # 产物：out/etvpn.apk
```

`ET_APK_OUT=../apk/etvpn-xxx.apk` 可以同时把成品复制到指定位置。

### 关于签名

- **本应用的 VPN 功能不依赖平台签名**，任意签名的 APK 都能建立 VPN；使用平台签名只是为了和板子上其它平台签名应用保持一致，以及将来需要 `signature` 级权限时可直接使用。
- 本应用**刻意不使用** `sharedUserId=android.uid.system`：system uid 与系统的 Legacy VPN 属于同一个 uid，会导致 `VpnService.establish()` 返回 `null`。
- 签名库和密码**不在本仓库中**，通过环境变量传入。`.gitignore` 已忽略 `*.jks`、`*.pk8` 等文件。

## 配置字段

| 字段 | 说明 |
|------|------|
| `network_name` | 网络名称 |
| `network_secret` | 网络密码 |
| `peer` | 中继节点，多个用英文逗号分隔，例如 `tcp://host:11010,udp://host:11010` |
| `ipv4` | 本机虚拟 IP，带前缀，例如 `10.144.144.10/24` |
| `hostname` | 本机在网络中的显示名 |
| `auto_start` | 开机/升级后是否自动启动，默认 `true` |

配置保存在应用私有目录的 `files/config.json`；adb 查询结果里密码只显示长度。

adb 配置命令见 [INSTALL.md](INSTALL.md)。

## 安全说明

- 配置广播接收器要求调用方持有 `android.permission.DUMP`，只有 adb shell / root 能调用，普通应用不能修改配置。
- 仓库中不含任何网络名称、密码、节点地址或签名密码。

## 许可

EasyTier 使用 LGPL-3.0 许可，本项目以库的方式依赖它；发布二进制时请遵守 LGPL 的相关要求。本项目自身代码的许可证请在发布前补充 `LICENSE` 文件。
