mod config;
mod core;
mod jni_api;
mod ui;

use android_activity::AndroidApp;
use std::sync::Once;

pub(crate) fn init_logging() {
    static INIT: Once = Once::new();
    INIT.call_once(|| {
        android_logger::init_once(
            android_logger::Config::default()
                .with_max_level(log::LevelFilter::Info)
                .with_tag("EtVpn"),
        );
    });
}

#[unsafe(no_mangle)]
fn android_main(app: AndroidApp) {
    init_logging();
    let options = eframe::NativeOptions {
        android_app: Some(app.clone()),
        ..Default::default()
    };
    let result = eframe::run_native(
        "EasyTier VPN",
        options,
        Box::new(move |_cc| Ok(Box::new(ui::App::new(app)))),
    );
    if let Err(e) = result {
        log::error!("ui exited with error: {e}");
    }
}
