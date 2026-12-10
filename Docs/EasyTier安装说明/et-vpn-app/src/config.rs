use serde::{Deserialize, Serialize};
use std::net::Ipv4Addr;
use std::path::{Path, PathBuf};

const CONFIG_FILE: &str = "config.json";
pub const VPN_MTU: u32 = 1380;

#[derive(Serialize, Deserialize, Clone, PartialEq)]
#[serde(default)]
pub struct Config {
    pub network_name: String,
    pub network_secret: String,
    /// 中继节点，多个用英文逗号（或空格、分号）分隔
    pub peer: String,
    pub ipv4: String,
    pub hostname: String,
    pub auto_start: bool,
}

impl Default for Config {
    fn default() -> Self {
        Self {
            network_name: String::new(),
            network_secret: String::new(),
            peer: String::new(),
            ipv4: "10.144.144.10/24".to_string(),
            hostname: "android-box".to_string(),
            auto_start: true,
        }
    }
}

#[derive(Serialize)]
pub struct VpnParams {
    pub addr: String,
    pub prefix: u8,
    pub route: String,
    pub mtu: u32,
}

fn config_path(dir: &Path) -> PathBuf {
    dir.join(CONFIG_FILE)
}

pub fn load(dir: &Path) -> Config {
    std::fs::read_to_string(config_path(dir))
        .ok()
        .and_then(|text| serde_json::from_str(&text).ok())
        .unwrap_or_default()
}

pub fn save(dir: &Path, config: &Config) -> Result<(), String> {
    let text = serde_json::to_string_pretty(config).map_err(|e| e.to_string())?;
    std::fs::write(config_path(dir), text).map_err(|e| e.to_string())
}

fn toml_str(value: &str) -> String {
    format!("\"{}\"", value.replace('\\', "\\\\").replace('"', "\\\""))
}

impl Config {
    pub fn parse_ipv4(&self) -> Result<(Ipv4Addr, u8), String> {
        let (addr, prefix) = self
            .ipv4
            .split_once('/')
            .ok_or("ipv4 must look like 10.144.144.10/24")?;
        let addr: Ipv4Addr = addr.trim().parse().map_err(|_| "invalid ipv4 address")?;
        let prefix: u8 = prefix.trim().parse().map_err(|_| "invalid ipv4 prefix")?;
        if !(1..=30).contains(&prefix) {
            return Err("ipv4 prefix must be between 1 and 30".to_string());
        }
        Ok((addr, prefix))
    }

    pub fn vpn_params(&self) -> Result<VpnParams, String> {
        let (addr, prefix) = self.parse_ipv4()?;
        let mask = u32::MAX << (32 - u32::from(prefix));
        let route = Ipv4Addr::from(u32::from(addr) & mask);
        Ok(VpnParams {
            addr: addr.to_string(),
            prefix,
            route: route.to_string(),
            mtu: VPN_MTU,
        })
    }

    pub fn peers(&self) -> Vec<&str> {
        self.peer
            .split(|c: char| c == ',' || c == ';' || c.is_whitespace())
            .filter(|p| !p.is_empty())
            .collect()
    }

    pub fn validate(&self) -> Result<(), String> {
        if self.network_name.trim().is_empty() {
            return Err("network name is empty".to_string());
        }
        if self.network_secret.trim().is_empty() {
            return Err("network secret is empty".to_string());
        }
        if self.peers().is_empty() {
            return Err("peer uri is empty".to_string());
        }
        self.parse_ipv4().map(|_| ())
    }

    pub fn to_toml(&self) -> String {
        let (addr, prefix) = self.parse_ipv4().unwrap_or((Ipv4Addr::UNSPECIFIED, 24));
        format!(
            "instance_name = \"etvpn\"\n\
             hostname = {hostname}\n\
             ipv4 = \"{addr}/{prefix}\"\n\
             dhcp = false\n\
             listeners = [\"tcp://0.0.0.0:11010\", \"udp://0.0.0.0:11010\"]\n\
             \n\
             [network_identity]\n\
             network_name = {name}\n\
             network_secret = {secret}\n",
            hostname = toml_str(self.hostname.trim()),
            name = toml_str(self.network_name.trim()),
            secret = toml_str(self.network_secret.trim()),
        ) + &self
            .peers()
            .iter()
            .map(|p| format!("\n[[peer]]\nuri = {}\n", toml_str(p)))
            .collect::<String>()
    }
}
