use crate::config;
use easytier::{
    common::config::{ConfigFileControl, TomlConfigLoader},
    instance_manager::NetworkInstanceManager,
};
use once_cell::sync::Lazy;
use std::path::Path;
use std::sync::Mutex;

static MANAGER: Lazy<NetworkInstanceManager> = Lazy::new(NetworkInstanceManager::new);
static CURRENT: Mutex<Option<uuid::Uuid>> = Mutex::new(None);

/// 读取配置并启动 EasyTier 实例，返回 VpnService 需要的地址/路由参数（JSON）
pub fn start(files_dir: &Path) -> Result<String, String> {
    let cfg = config::load(files_dir);
    cfg.validate()?;
    let params = cfg.vpn_params()?;

    stop();

    let loader = TomlConfigLoader::new_from_str(&cfg.to_toml())
        .map_err(|e| format!("invalid config: {e}"))?;
    let id = MANAGER
        .run_network_instance(loader, false, ConfigFileControl::STATIC_CONFIG)
        .map_err(|e| format!("start failed: {e}"))?;
    *CURRENT.lock().unwrap() = Some(id);

    serde_json::to_string(&params).map_err(|e| e.to_string())
}

/// 把 VpnService 建好的 TUN 文件描述符交给 EasyTier
pub fn set_tun_fd(fd: i32) -> Result<(), String> {
    let id = (*CURRENT.lock().unwrap()).ok_or("instance not started")?;
    wait_instance_ready()?;
    MANAGER.set_tun_fd(&id, fd).map_err(|e| e.to_string())
}

/// 核心在 instance.run() 里会重置虚拟网卡，fd 来得太早会被清掉；
/// 能取到运行信息说明 run() 已完成，此时再交 fd 才可靠
fn wait_instance_ready() -> Result<(), String> {
    for _ in 0..100 {
        if let Ok(infos) = MANAGER.collect_network_infos_sync() {
            if let Some(info) = infos.values().next() {
                let value = serde_json::to_value(info).unwrap_or_default();
                return match value.get("error_msg").and_then(|v| v.as_str()) {
                    Some(err) if !err.is_empty() => Err(format!("instance error: {err}")),
                    _ => Ok(()),
                };
            }
        }
        std::thread::sleep(std::time::Duration::from_millis(100));
    }
    Err("instance not ready in 10s".to_string())
}

pub fn stop() {
    if CURRENT.lock().unwrap().take().is_some() {
        let _ = MANAGER.retain_network_instance(Vec::new());
    }
}

/// 面向界面的一行状态文本
pub fn status() -> String {
    if CURRENT.lock().unwrap().is_none() {
        return "Stopped".to_string();
    }
    let infos = match MANAGER.collect_network_infos_sync() {
        Ok(infos) => infos,
        Err(e) => return format!("Starting... ({e})"),
    };
    let Some(info) = infos.values().next() else {
        return "Starting...".to_string();
    };
    let value = serde_json::to_value(info).unwrap_or_default();
    if let Some(err) = value.get("error_msg").and_then(|v| v.as_str()) {
        if !err.is_empty() {
            return format!("Error: {err}");
        }
    }
    let running = value.get("running").and_then(|v| v.as_bool()).unwrap_or(false);
    let peers = value
        .get("peer_route_pairs")
        .and_then(|v| v.as_array())
        .map(|a| a.len().saturating_sub(1))
        .unwrap_or(0);
    if running {
        format!("Running, peers: {peers}")
    } else {
        "Starting...".to_string()
    }
}
