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
    id: String,
    enabled: bool,
    hold_mute_key: String,
    hold_live_key: String,
    apps: String,
    tracks: Vec<u8>,
    group: String,
    song: String,
    track_id: String,
    advertise: bool,
    style: String,
    live_color: String,
    warn_color: String,
    radius: i32,
    duration: i32,
    through: bool,
    draggable: bool,
    exclude_capture: bool,
    topmost: bool,
    animate: bool,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    rules: Vec<Config>,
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
            id: String::new(),
            enabled: true,
            hold_mute_key: String::new(),
            hold_live_key: String::new(),
            apps: String::new(),
            tracks: vec![],
            group: "all".into(),
            song: String::new(),
            track_id: String::new(),
            advertise: false,
            style: "pill".into(),
            live_color: "#117D60".into(),
            warn_color: "#A1560B".into(),
            radius: 18,
            duration: 2000,
            through: true,
            draggable: false,
            exclude_capture: false,
            topmost: true,
            animate: false,
            rules: vec![],
        }
    }
}
impl Config {
    fn bindings(&self) -> Vec<Self> {
        let mut first = self.clone();
        let rest = std::mem::take(&mut first.rules);
        std::iter::once(first).chain(rest).collect()
    }
    fn same_target(&self, b: &Self) -> bool {
        self.host.eq_ignore_ascii_case(&b.host)
            && self.track == b.track
            && self.tracks == b.tracks
            && self.song == b.song
            && self.track_id == b.track_id
            && self.group == b.group
            && (self.id == b.id || self.id.is_empty() || b.id.is_empty())
    }
    fn validate(&self) -> Result<(), String> {
        if self.rules.len() >= 32 || self.rules.iter().any(|r| !r.rules.is_empty()) {
            return Err("最多 32 条规则，不能嵌套".into());
        }
        let mut ids = std::collections::HashSet::new();
        for c in self.bindings() {
            if !c.id.is_empty() && !ids.insert(c.id.clone()) {
                return Err("重复的规则标识".into());
            }
            c.validate_target()?;
            if c.label.trim().is_empty() || c.label.chars().count() > 64 || c.label.contains('\0') {
                return Err("请填写有效的规则名称".into());
            }
            if !(12..=64).contains(&c.size)
                || !(20..=100).contains(&c.opacity)
                || !(0..=8192).contains(&c.x)
                || !(0..=8192).contains(&c.y)
            {
                return Err("浮窗参数超出范围".into());
            }
        }
        Ok(())
    }
    fn validate_target(&self) -> Result<(), String> {
        if self.host.trim().is_empty()
            || self.host.len() > 255
            || self.id.len() > 128
            || self.song.len() > 2048
            || self.track_id.len() > 256
        {
            return Err("目标设备或绑定无效".into());
        }
        if !matches!(self.group.as_str(), "all" | "exclusive")
            || self.group == "exclusive" && self.tracks.is_empty()
        {
            return Err("互斥控制至少需要两条通道".into());
        }
        let mut seen = [false; 9];
        for t in std::iter::once(&self.track).chain(&self.tracks) {
            if !(1..=8).contains(t) || std::mem::replace(&mut seen[*t as usize], true) {
                return Err("请选择 1–8 中不重复的通道".into());
            }
        }
        if !self.track_id.is_empty() && (self.song.is_empty() || !self.tracks.is_empty()) {
            return Err("工程标识绑定需要单独的音轨和工程".into());
        }
        Ok(())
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
mod rules;
use rules::{action, cache_state, cached_state};
fn interactive_title() -> Result<String, String> {
    let (_, title) = midi::studio()?;
    if !title.is_empty() {
        return Ok(title);
    }
    ipc::remote_title()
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
    if let Some(r) = remote::agent_query(&v) {
        return r;
    }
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
        "discover" => return Ok(json!(remote::discover())),
        "states" => return ipc::states(),
        "screens" => return Ok(json!(desktop::screens())),
        "stop" => return desktop::stop().map(Value::String),
        "setup" => return midi::setup().map(Value::String),
        "serve" => {
            let c = read_config()?;
            c.validate()?;
            if c.advertise {
                remote::advertise();
            }
            return desktop::serve(c, false).map(Value::String);
        }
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
        "tracks" => return remote::tracks(&c.host),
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
        "save" => {
            c.validate()?;
            desktop::save(&c)
        }
        _ => {
            if !matches!(cmd, "status" | "mute" | "live" | "toggle") {
                return Err("无效命令".into());
            }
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
