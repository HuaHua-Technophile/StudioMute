mod desktop;
mod host;
mod ipc;
mod midi;
mod remote;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    env,
    io::{self, BufRead},
    os::windows::process::CommandExt,
    path::PathBuf,
    process::Command,
};
type Answer = Result<String, String>;
#[derive(Clone, Serialize, Deserialize, Debug)]
#[serde(default, rename_all = "camelCase")]
struct Config {
    host: String,
    track: u8,
    label: String,
    toggle_key: String,
    mute_key: String,
    live_key: String,
    screen: String,
    position: String,
    mode: String,
    color: String,
    opacity: i32,
    size: i32,
    x: i32,
    y: i32,
}
impl Default for Config {
    fn default() -> Self {
        Self {
            host: "local".into(),
            track: 2,
            label: "AI".into(),
            toggle_key: "Ctrl+Alt+F8".into(),
            mute_key: String::new(),
            live_key: String::new(),
            screen: String::new(),
            position: "top-left".into(),
            mode: "muted".into(),
            color: "#BC3348".into(),
            opacity: 92,
            size: 18,
            x: 24,
            y: 24,
        }
    }
}
fn path() -> PathBuf {
    if let Ok(exe) = env::current_exe() {
        if exe.with_file_name("portable.flag").is_file() {
            return exe.with_file_name("data").join("config.json");
        }
    }
    PathBuf::from(env::var_os("APPDATA").unwrap()).join("StudioMute/config.json")
}
fn read_config() -> Result<Config, String> {
    serde_json::from_slice(&std::fs::read(path()).map_err(err)?).map_err(err)
}
fn err(e: impl ToString) -> String {
    e.to_string()
}
fn action(c: &Config, a: &str) -> Answer {
    if !(1..=8).contains(&c.track) || !matches!(a, "status" | "toggle" | "mute" | "live") {
        return Err("不支持的动作或通道".into());
    }
    if c.host == "local" {
        midi::control(c.track, a)
    } else {
        remote::control(&c.host, c.track, a)
    }
}
fn reply(r: Result<Value, String>) {
    println!(
        "{}",
        match r {
            Ok(v) => json!({"ok":true,"result":v}),
            Err(e) => json!({"ok":false,"result":e}),
        }
    )
}
fn agent(line: &str) -> Result<Value, String> {
    let v: Value = serde_json::from_str(line).map_err(err)?;
    let t = v["track"]
        .as_u64()
        .filter(|t| (1..=8).contains(t))
        .ok_or("invalid track")?;
    action(
        &Config {
            track: t as u8,
            ..Default::default()
        },
        v["action"].as_str().unwrap_or(""),
    )
    .map(Value::String)
}
fn run(cmd: &str) -> Result<Value, String> {
    match cmd {
        "hosts" => {
            let mut v = vec!["local".to_string()];
            v.extend(remote::hosts().into_iter().filter(|s| s != "local"));
            return Ok(json!(v));
        }
        "screens" => return Ok(json!(desktop::screens())),
        "stop" => return desktop::stop().map(Value::String),
        "setup" => return midi::setup().map(Value::String),
        "serve" => return desktop::serve(read_config()?, false).map(Value::String),
        "demo" => {
            return desktop::serve(
                serde_json::from_str(&env::var("SM_DEMO").map_err(err)?).map_err(err)?,
                true,
            )
            .map(Value::String);
        }
        _ => {}
    }
    let mut line = String::new();
    io::stdin().read_line(&mut line).map_err(err)?;
    let c: Config = serde_json::from_str(line.trim_start_matches('\u{feff}')).map_err(err)?;
    match cmd {
        "probe" => remote::probe(&c.host),
        "preview" => Command::new(env::current_exe().map_err(err)?)
            .arg("demo")
            .env("SM_DEMO", serde_json::to_string(&c).map_err(err)?)
            .creation_flags(0x08000000)
            .stdin(std::process::Stdio::null())
            .stdout(std::process::Stdio::null())
            .stderr(std::process::Stdio::null())
            .spawn()
            .map(|_| "浮窗预览".into())
            .map_err(err),
        "save" => desktop::save(&c),
        _ => {
            if let Some(pid) = desktop::resident(&c) {
                return ipc::call(pid, &c, cmd).map(Value::String);
            }
            let r = action(&c, cmd);
            if cmd != "status" {
                desktop::notify(&c, r.as_deref().unwrap_or("UNKNOWN"));
            }
            r
        }
    }
    .map(Value::String)
}
fn diagnostic(event: &str) {
    use std::io::Write;
    let file = env::temp_dir().join("StudioMute-core.log");
    let rotate = std::fs::metadata(&file).is_ok_and(|m| m.len() > 1_048_576);
    if let Ok(mut f) = std::fs::OpenOptions::new()
        .create(true)
        .write(true)
        .append(!rotate)
        .truncate(rotate)
        .open(file)
    {
        let ts = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap_or_default()
            .as_millis();
        let _ = writeln!(f, "utc_ms={ts} pid={} {event}", std::process::id());
    }
}
fn main() {
    let cmd = env::args().nth(1).unwrap_or_default();
    if cmd == "provision" {
        let result = host::provision();
        let code = match &result {
            Ok(v) if v == "READY" => 0,
            Ok(_) => 10,
            Err(_) => 20,
        };
        diagnostic(&format!("provision {:?}", result));
        reply(result.map(Value::String));
        std::process::exit(code);
    }
    if cmd == "agent" {
        for line in io::stdin().lock().lines().map_while(Result::ok) {
            reply(agent(&line))
        }
    } else if cmd == "serve" || cmd == "demo" {
        diagnostic(&format!("{cmd} start"));
        let res = run(&cmd);
        diagnostic(&format!(
            "{cmd} {}",
            if res.is_ok() { "exited" } else { "failed" }
        ));
        if res.is_err() {
            std::process::exit(1);
        }
        remote::disconnect();
    } else {
        reply(run(&cmd));
        remote::disconnect();
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reject_invalid() {
        assert!(agent(r#"{"track":257,"action":"toggle"}"#).is_err());
        assert!(agent(r#"{"track":1,"action":"launch"}"#).is_err());
        assert!(
            action(
                &Config {
                    track: 9,
                    ..Default::default()
                },
                "toggle"
            )
            .is_err()
        );
    }
}
