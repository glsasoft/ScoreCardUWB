use crate::core;
use android_activity::AndroidApp;
use jni::{
    JNIEnv, JavaVM,
    objects::{JClass, JObject, JString, JValue},
    sys::{jint, jstring},
};
use std::path::Path;

const SERVICE_CLASS: &str = "com.glsa.etvpn.EtVpnService";
const STOP_ACTION: &str = "com.glsa.etvpn.STOP";

fn to_jstring(env: &JNIEnv, text: &str) -> jstring {
    env.new_string(text)
        .map(|s| s.into_raw())
        .unwrap_or(std::ptr::null_mut())
}

/// 启动 EasyTier 实例。成功返回 JSON 参数，失败返回以 "ERR:" 开头的文本
#[unsafe(no_mangle)]
pub extern "system" fn Java_com_glsa_etvpn_EtVpnService_nativeStart(
    mut env: JNIEnv,
    _class: JClass,
    files_dir: JString,
) -> jstring {
    crate::init_logging();
    let dir: String = match env.get_string(&files_dir) {
        Ok(s) => s.into(),
        Err(e) => return to_jstring(&env, &format!("ERR:{e}")),
    };
    match core::start(Path::new(&dir)) {
        Ok(json) => to_jstring(&env, &json),
        Err(e) => {
            log::error!("start failed: {e}");
            to_jstring(&env, &format!("ERR:{e}"))
        }
    }
}

/// 交出 TUN fd。成功返回空串，失败返回错误文本
#[unsafe(no_mangle)]
pub extern "system" fn Java_com_glsa_etvpn_EtVpnService_nativeSetTunFd(
    env: JNIEnv,
    _class: JClass,
    fd: jint,
) -> jstring {
    match core::set_tun_fd(fd) {
        Ok(()) => to_jstring(&env, ""),
        Err(e) => {
            log::error!("set_tun_fd failed: {e}");
            to_jstring(&env, &e)
        }
    }
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_com_glsa_etvpn_EtVpnService_nativeStop(_env: JNIEnv, _class: JClass) {
    core::stop();
}

/// 给 adb 命令行（ConfigReceiver）查询当前状态
#[unsafe(no_mangle)]
pub extern "system" fn Java_com_glsa_etvpn_EtVpnService_nativeStatus(
    env: JNIEnv,
    _class: JClass,
) -> jstring {
    to_jstring(&env, &core::status())
}

/// 在当前线程附着 JVM，执行 f，并清理可能遗留的 Java 异常
fn with_env<T>(
    app: &AndroidApp,
    f: impl FnOnce(&mut JNIEnv, &JObject) -> jni::errors::Result<T>,
) -> Result<T, String> {
    let vm = unsafe { JavaVM::from_raw(app.vm_as_ptr() as *mut jni::sys::JavaVM) }
        .map_err(|e| e.to_string())?;
    let mut env = vm.attach_current_thread().map_err(|e| e.to_string())?;
    let activity = unsafe { JObject::from_raw(app.activity_as_ptr() as jni::sys::jobject) };

    let result = f(&mut env, &activity);
    if env.exception_check().unwrap_or(false) {
        let _ = env.exception_describe();
        let _ = env.exception_clear();
    }
    result.map_err(|e| e.to_string())
}

/// 通过显式 Intent 启动或停止 VpnService（只用到框架类，避免原生线程找不到应用类）
pub fn control_service(app: &AndroidApp, start: bool) -> Result<(), String> {
    with_env(app, |env, activity| {
        let intent = env.new_object("android/content/Intent", "()V", &[])?;
        let class_name = env.new_string(SERVICE_CLASS)?;
        env.call_method(
            &intent,
            "setClassName",
            "(Landroid/content/Context;Ljava/lang/String;)Landroid/content/Intent;",
            &[JValue::Object(activity), JValue::Object(&class_name)],
        )?;
        if !start {
            let action = env.new_string(STOP_ACTION)?;
            env.call_method(
                &intent,
                "setAction",
                "(Ljava/lang/String;)Landroid/content/Intent;",
                &[JValue::Object(&action)],
            )?;
        }
        env.call_method(
            activity,
            "startForegroundService",
            "(Landroid/content/Intent;)Landroid/content/ComponentName;",
            &[JValue::Object(&intent)],
        )?;
        Ok(())
    })
}

fn clipboard_manager<'a>(
    env: &mut JNIEnv<'a>,
    activity: &JObject,
) -> jni::errors::Result<JObject<'a>> {
    let name = env.new_string("clipboard")?;
    env.call_method(
        activity,
        "getSystemService",
        "(Ljava/lang/String;)Ljava/lang/Object;",
        &[JValue::Object(&name)],
    )?
    .l()
}

/// 读取系统剪贴板里的第一段文本，剪贴板为空时返回空串
pub fn clipboard_get(app: &AndroidApp) -> Result<String, String> {
    with_env(app, |env, activity| {
        let manager = clipboard_manager(env, activity)?;
        let clip = env
            .call_method(&manager, "getPrimaryClip", "()Landroid/content/ClipData;", &[])?
            .l()?;
        if clip.is_null() {
            return Ok(String::new());
        }
        let count = env.call_method(&clip, "getItemCount", "()I", &[])?.i()?;
        if count < 1 {
            return Ok(String::new());
        }
        let item = env
            .call_method(
                &clip,
                "getItemAt",
                "(I)Landroid/content/ClipData$Item;",
                &[JValue::Int(0)],
            )?
            .l()?;
        let text = env
            .call_method(
                &item,
                "coerceToText",
                "(Landroid/content/Context;)Ljava/lang/CharSequence;",
                &[JValue::Object(activity)],
            )?
            .l()?;
        if text.is_null() {
            return Ok(String::new());
        }
        let text = env
            .call_method(&text, "toString", "()Ljava/lang/String;", &[])?
            .l()?;
        let text: String = env.get_string(&JString::from(text))?.into();
        Ok(text)
    })
}

/// 把文本写入系统剪贴板
pub fn clipboard_set(app: &AndroidApp, text: &str) -> Result<(), String> {
    with_env(app, |env, activity| {
        let manager = clipboard_manager(env, activity)?;
        let label = env.new_string("etvpn")?;
        let content = env.new_string(text)?;
        let clip = env
            .call_static_method(
                "android/content/ClipData",
                "newPlainText",
                "(Ljava/lang/CharSequence;Ljava/lang/CharSequence;)Landroid/content/ClipData;",
                &[JValue::Object(&label), JValue::Object(&content)],
            )?
            .l()?;
        env.call_method(
            &manager,
            "setPrimaryClip",
            "(Landroid/content/ClipData;)V",
            &[JValue::Object(&clip)],
        )?;
        Ok(())
    })
}
