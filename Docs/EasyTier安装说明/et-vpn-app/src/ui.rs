use crate::{
    config::{self, Config},
    jni_api,
};
use android_activity::AndroidApp;
use eframe::egui;
use std::{
    path::{Path, PathBuf},
    time::{Duration, Instant, SystemTime},
};

/// VPN 服务运行在独立进程，状态由服务定期写入 status.txt，超过 6 秒没更新视为已停止
fn read_status(dir: &Path) -> String {
    let file = dir.join("status.txt");
    let fresh = std::fs::metadata(&file)
        .and_then(|m| m.modified())
        .ok()
        .and_then(|t| SystemTime::now().duration_since(t).ok())
        .is_some_and(|age| age < Duration::from_secs(6));
    if !fresh {
        return "Stopped".to_string();
    }
    std::fs::read_to_string(&file).unwrap_or_else(|_| "Stopped".to_string())
}

pub struct App {
    android: AndroidApp,
    dir: PathBuf,
    config: Config,
    message: String,
    start_at: Option<Instant>,
}

impl App {
    pub fn new(android: AndroidApp) -> Self {
        let dir = android
            .internal_data_path()
            .unwrap_or_else(|| PathBuf::from("/data/local/tmp"));
        let config = config::load(&dir);
        Self {
            android,
            dir,
            config,
            message: String::new(),
            start_at: None,
        }
    }

    fn save(&mut self) -> bool {
        match config::save(&self.dir, &self.config) {
            Ok(()) => true,
            Err(e) => {
                self.message = format!("Save failed: {e}");
                false
            }
        }
    }

    fn start(&mut self) {
        if let Err(e) = self.config.validate() {
            self.message = format!("Config error: {e}");
            return;
        }
        if !self.save() {
            return;
        }
        // 服务进程需先退出再重新拉起，新配置才会生效
        self.message = match jni_api::control_service(&self.android, false) {
            Ok(()) => {
                self.start_at = Some(Instant::now() + Duration::from_secs(3));
                "Restarting...".to_string()
            }
            Err(e) => format!("Start failed: {e}"),
        };
    }

    fn stop(&mut self) {
        self.start_at = None;
        self.message = match jni_api::control_service(&self.android, false) {
            Ok(()) => "Stop requested".to_string(),
            Err(e) => format!("Stop failed: {e}"),
        };
    }
}

/// 一行输入框：左边标签，右边输入框加 Paste / Copy 按钮（外接键盘时 Ctrl+V / Ctrl+C 同样生效）
fn field(
    ui: &mut egui::Ui,
    android: &AndroidApp,
    message: &mut String,
    label: &str,
    value: &mut String,
    secret: bool,
) {
    ui.label(label);
    ui.horizontal(|ui| {
        let edit = ui.add(
            egui::TextEdit::singleline(value)
                .password(secret)
                .desired_width(360.0),
        );
        let (ctrl_v, ctrl_c) = ui.input(|i| {
            (
                i.modifiers.command && i.key_pressed(egui::Key::V),
                i.modifiers.command && i.key_pressed(egui::Key::C),
            )
        });
        let paste = ui.button("Paste").clicked() || (edit.has_focus() && ctrl_v);
        let copy = ui.button("Copy").clicked() || (edit.has_focus() && ctrl_c);

        if paste {
            match jni_api::clipboard_get(android) {
                Ok(text) => *value = text.trim().to_string(),
                Err(e) => *message = format!("Paste failed: {e}"),
            }
        }
        if copy {
            *message = match jni_api::clipboard_set(android, value) {
                Ok(()) => "Copied".to_string(),
                Err(e) => format!("Copy failed: {e}"),
            };
        }
    });
    ui.end_row();
}

impl eframe::App for App {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        ctx.set_zoom_factor(1.5);
        let mut action: Option<&str> = None;

        egui::CentralPanel::default().show(ctx, |ui| {
            ui.heading("EasyTier VPN");
            ui.label(format!("Status: {}", read_status(&self.dir)));
            ui.separator();

            let android = &self.android;
            let message = &mut self.message;
            let config = &mut self.config;
            egui::Grid::new("config").num_columns(2).show(ui, |ui| {
                field(ui, android, message, "Network name", &mut config.network_name, false);
                field(ui, android, message, "Network secret", &mut config.network_secret, true);
                field(ui, android, message, "Peers (comma separated)", &mut config.peer, false);
                field(ui, android, message, "IPv4/prefix", &mut config.ipv4, false);
                field(ui, android, message, "Hostname", &mut config.hostname, false);
            });
            ui.checkbox(&mut config.auto_start, "Start on boot");

            ui.horizontal(|ui| {
                if ui.button("Save").clicked() {
                    action = Some("save");
                }
                if ui.button("Save & Start").clicked() {
                    action = Some("start");
                }
                if ui.button("Stop").clicked() {
                    action = Some("stop");
                }
            });
            ui.label(&self.message);
        });

        match action {
            Some("save") => {
                if self.save() {
                    self.message = "Saved".to_string();
                }
            }
            Some("start") => self.start(),
            Some("stop") => self.stop(),
            _ => {}
        }
        if self.start_at.is_some_and(|t| Instant::now() >= t) {
            self.start_at = None;
            self.message = match jni_api::control_service(&self.android, true) {
                Ok(()) => "Start requested".to_string(),
                Err(e) => format!("Start failed: {e}"),
            };
        }
        ctx.request_repaint_after(Duration::from_secs(1));
    }
}
