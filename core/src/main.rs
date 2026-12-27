mod desktop;
mod error_marker;
mod host;
mod ipc;
mod midi;
mod remote;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    env,
    io::{self, BufRead},
    path::PathBuf,
};
type Answer = Result<String, String>;
#[derive(Clone, Serialize, Deserialize, Debug)]
#[serde(default, deny_unknown_fields, rename_all = "camelCase")]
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
    track_ids: Vec<String>,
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
            toggle_key: String::new(),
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
            track_ids: Vec::new(),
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
    fn bindings_ref(&self) -> impl Iterator<Item = &Self> {
        std::iter::once(self).chain(&self.rules)
    }
    fn bindings(&self) -> Vec<Self> {
        let mut first = self.clone();
        // The root owns the indicator. Older files may still carry per-rule
        // copies: project only the display fields, never the input or target.
        let mut rest = std::mem::take(&mut first.rules);
        if !rest.is_empty() {
            first.style = "list".into();
        }
        for child in &mut rest {
            child.screen.clone_from(&first.screen);
            child.position.clone_from(&first.position);
            child.mode.clone_from(&first.mode);
            child.style.clone_from(&first.style);
            child.color.clone_from(&first.color);
            child.live_color.clone_from(&first.live_color);
            child.warn_color.clone_from(&first.warn_color);
            child.opacity = first.opacity;
            child.size = first.size;
            child.radius = first.radius;
            child.duration = first.duration;
            child.x = first.x;
            child.y = first.y;
            child.through = first.through;
            child.draggable = first.draggable;
            child.exclude_capture = first.exclude_capture;
            child.topmost = first.topmost;
            child.animate = first.animate;
        }
        std::iter::once(first).chain(rest).collect()
    }
    fn same_target(&self, b: &Self) -> bool {
        self.host.eq_ignore_ascii_case(&b.host)
            && self.track == b.track
            && self.tracks == b.tracks
            && self.song == b.song
            && self.track_id == b.track_id
            && self.track_ids == b.track_ids
            && self.group == b.group
            && (self.id == b.id || self.id.is_empty())
    }
    fn validate(&self) -> Result<(), String> {
        if self.rules.len() >= 32 || self.rules.iter().any(|r| !r.rules.is_empty()) {
            return Err("最多可添加 32 个通道绑定，不能嵌套".into());
        }
        let mut ids = std::collections::HashSet::new();
        for c in self.bindings_ref() {
            if !ids.insert(&c.id) {
                return Err("重复的绑定标识".into());
            }
            c.validate_target()?;
            if c.label.trim().is_empty()
                || c.label.chars().count() > 64
                || c.label.chars().any(char::is_control)
            {
                return Err("请填写有效的显示名称".into());
            }
            if !matches!(
                c.style.as_str(),
                "pill" | "icon" | "detail" | "list" | "edge"
            ) || !matches!(
                c.mode.as_str(),
                "muted" | "live" | "always" | "brief" | "error" | "off"
            ) || !matches!(
                c.position.as_str(),
                "top-left"
                    | "top-center"
                    | "top-right"
                    | "center-left"
                    | "center"
                    | "center-right"
                    | "bottom-left"
                    | "bottom-center"
                    | "bottom-right"
            ) || ![&c.color, &c.warn_color, &c.live_color]
                .iter()
                .all(|s| valid_color(s))
                || !safe_string(&c.screen, 255)
                || !safe_string(&c.apps, 2048)
                || !(0..=128).contains(&c.radius)
                || !(300..=60000).contains(&c.duration)
                || !(12..=64).contains(&c.size)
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
        if !remote::valid_host(&self.host)
            || !safe_string(&self.id, 128)
            || !safe_string(&self.song, 2048)
            || !safe_string(&self.track_id, 256)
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
        if self.song.is_empty() && self.track_id.is_empty() && self.track_ids.is_empty() {
            // Pre-UID rows are readable (and can still be previewed), never actionable.
            return Ok(());
        }
        if self.song.trim().is_empty() || self.track_ids.len() != self.tracks.len() {
            return Err("每个通道都需要对应的工程通道标识，请重新选择。".into());
        }
        let mut ids = std::collections::HashSet::new();
        for (_, id) in self.members() {
            if id.trim().is_empty() || !safe_string(id, 256) || !ids.insert(id.to_ascii_uppercase())
            {
                return Err("通道标识为空、重复或无效，请重新选择。".into());
            }
        }
        Ok(())
    }
    fn members(&self) -> impl Iterator<Item = (u8, &str)> {
        std::iter::once((self.track, self.track_id.as_str())).chain(
            self.tracks
                .iter()
                .copied()
                .zip(self.track_ids.iter().map(String::as_str)),
        )
    }
    fn disable_legacy(&mut self) {
        if self.track_id.is_empty() {
            self.enabled = false;
        }
        for row in &mut self.rules {
            if row.track_id.is_empty() {
                row.enabled = false;
            }
        }
    }
    fn require_bound(&self) -> Result<(), String> {
        if self.song.is_empty() || self.track_id.is_empty() {
            return Err("请从 Studio One 当前工程重新选择通道，按编号控制已停用。".into());
        }
        Ok(())
    }
}

fn safe_string(s: &str, max: usize) -> bool {
    s.len() <= max && !s.chars().any(char::is_control)
}
fn valid_color(s: &str) -> bool {
    s.len() == 7 && s.starts_with('#') && s.as_bytes()[1..].iter().all(|b| b.is_ascii_hexdigit())
}
const MAX_FRAME: u64 = 256 * 1024;
fn frame(input: &mut impl BufRead) -> Result<Option<String>, String> {
    use std::io::Read;
    let mut line = String::new();
    let n = input
        .take(MAX_FRAME + 1)
        .read_line(&mut line)
        .map_err(err)?;
    if n == 0 {
        return Ok(None);
    }
    if n as u64 > MAX_FRAME {
        return Err("请求过长".into());
    }
    Ok(Some(line))
}
// serde_json::Value normally keeps only the last occurrence of each field.
// Reject ambiguous messages before interpreting a target or resident policy.
fn packet(bytes: &[u8]) -> Result<Value, String> {
    use serde::de::{Error, MapAccess, SeqAccess, Visitor};
    struct Unique(Value);
    impl<'de> Deserialize<'de> for Unique {
        fn deserialize<D: serde::Deserializer<'de>>(d: D) -> Result<Self, D::Error> {
            d.deserialize_any(Json).map(Unique)
        }
    }
    struct Json;
    impl<'de> Visitor<'de> for Json {
        type Value = Value;
        fn expecting(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
            f.write_str("StudioMute JSON")
        }
        fn visit_map<A: MapAccess<'de>>(self, mut map: A) -> Result<Value, A::Error> {
            let mut obj = serde_json::Map::new();
            while let Some(key) = map.next_key::<String>()? {
                if obj.contains_key(&key) {
                    return Err(A::Error::custom("JSON 字段重复，已取消操作"));
                }
                obj.insert(key, map.next_value::<Unique>()?.0);
            }
            Ok(Value::Object(obj))
        }
        fn visit_seq<A: SeqAccess<'de>>(self, mut seq: A) -> Result<Value, A::Error> {
            let mut items = Vec::new();
            while let Some(Unique(v)) = seq.next_element()? {
                items.push(v);
            }
            Ok(Value::Array(items))
        }
        fn visit_bool<E>(self, v: bool) -> Result<Value, E> {
            Ok(v.into())
        }
        fn visit_str<E>(self, v: &str) -> Result<Value, E> {
            Ok(v.into())
        }
        fn visit_u64<E>(self, v: u64) -> Result<Value, E> {
            Ok(v.into())
        }
        fn visit_i64<E>(self, v: i64) -> Result<Value, E> {
            Ok(v.into())
        }
    }
    serde_json::from_slice::<Unique>(bytes.strip_prefix(b"\xef\xbb\xbf").unwrap_or(bytes))
        .map(|v| v.0)
        .map_err(err)
}
fn config_packet(value: Value, explicit_targets: bool) -> Result<Config, String> {
    if explicit_targets {
        let children = value.get("rules").and_then(Value::as_array);
        for row in std::iter::once(&value).chain(children.into_iter().flatten()) {
            if row.get("host").is_none() || row.get("track").is_none() {
                return Err("缺少设备或通道，已取消".into());
            }
        }
    }
    serde_json::from_value(value).map_err(err)
}
fn decode_request(cmd: &str, line: &str) -> Result<(Config, bool), String> {
    let mut value = packet(line.as_bytes())?;
    let obj = value.as_object_mut().ok_or("请求需要对象")?;
    let resident = match obj.remove("requireResident") {
        Some(Value::Bool(b)) => b,
        None => false,
        _ => return Err("无效后台参数".into()),
    };
    let c = config_packet(
        value,
        matches!(cmd, "status" | "toggle" | "mute" | "live" | "save"),
    )?;
    if matches!(cmd, "preview" | "save") {
        c.validate()?
    } else if matches!(cmd, "status" | "toggle" | "mute" | "live") {
        c.validate_target()?
    }
    Ok((c, resident))
}

fn path() -> Result<PathBuf, String> {
    let exe = env::current_exe().map_err(err)?;
    if exe.with_file_name("portable.flag").is_file() {
        return Ok(exe.with_file_name("data").join("config.json"));
    }
    let base = env::var_os("APPDATA")
        .filter(|s| !s.is_empty())
        .ok_or("当前账户缺少 APPDATA")?;
    Ok(PathBuf::from(base).join("StudioMute/config.json"))
}
fn sha256(data: &[u8]) -> Answer {
    use windows_sys::Win32::Security::Cryptography::{BCRYPT_SHA256_ALG_HANDLE, BCryptHash};
    let mut digest = [0u8; 32];
    let len = data.len().try_into().map_err(|_| "校验数据过大")?;
    let status = unsafe {
        BCryptHash(
            BCRYPT_SHA256_ALG_HANDLE,
            std::ptr::null(),
            0,
            data.as_ptr(),
            len,
            digest.as_mut_ptr(),
            32,
        )
    };
    if status < 0 {
        return Err(format!("校验失败 (0x{status:08X})"));
    }
    Ok(digest.iter().map(|b| format!("{b:02X}")).collect())
}
fn config_bytes(p: &std::path::Path) -> Result<Option<Vec<u8>>, String> {
    let mut bytes = Vec::new();
    use std::io::Read;
    let file = match std::fs::File::open(p) {
        Ok(file) => file,
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(None),
        Err(e) => return Err(err(e)),
    };
    file.take(MAX_FRAME + 1)
        .read_to_end(&mut bytes)
        .map_err(err)?;
    if bytes.len() as u64 > MAX_FRAME {
        return Err("配置文件过大".into());
    }
    Ok(Some(bytes))
}
fn read_config() -> Result<Config, String> {
    let bytes = config_bytes(&path()?)?.ok_or("尚未保存通道绑定")?;
    let mut c = config_packet(packet(&bytes)?, true)?;
    c.disable_legacy();
    Ok(c)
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

fn reply(r: Result<Value, String>, report_resident: bool) {
    println!(
        "{}",
        match r {
            Ok(v) if report_resident =>
                json!({"ok":true,"result":v,"residentPid":desktop::resident_pid()}),
            Ok(v) => json!({"ok":true,"result":v}),
            Err(e) => json!({"ok":false,"result":e}),
        }
    )
}
fn agent(line: &str) -> Result<Value, String> {
    let v = packet(line.as_bytes())?;
    let map = v.as_object().ok_or("invalid request")?;
    let allowed: &[&str] = match v["op"].as_str() {
        Some("tracks") => &["op"],
        Some("bound") => &["op", "song", "id", "track", "intent", "members"],
        _ => return Err("仅支持按工程通道标识控制，请更新 StudioMute。".into()),
    };
    if map.keys().any(|k| !allowed.contains(&k.as_str())) {
        return Err("ambiguous request".into());
    }
    remote::agent_query(&v)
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
        "preview-stop" => return ipc::preview(None).map(Value::String),
        "screens" => return Ok(json!(desktop::screens())),
        "stop" => return desktop::stop().map(Value::String),
        "ensure" => return desktop::ensure().map(Value::String),
        "idle" => return desktop::serve(None).map(Value::String),
        "setup" => return midi::setup().map(Value::String),
        "serve" => {
            let c = read_config()?;
            c.validate()?;
            if c.advertise {
                remote::advertise();
            }
            return desktop::serve(Some(c)).map(Value::String);
        }
        _ => {}
    }
    let line = frame(&mut io::stdin().lock())?.ok_or("缺少请求")?;
    let (c, require_resident) = decode_request(cmd, &line)?;
    match cmd {
        "tracks" => return remote::tracks(&c.host),
        "probe" => remote::probe(&c.host),
        "preview" => ipc::preview(Some(&c)),
        "save" => {
            c.validate()?;
            desktop::save(&c, env::args().nth(2).as_deref())
        }
        _ => {
            if !matches!(cmd, "status" | "mute" | "live" | "toggle") {
                return Err("无效命令".into());
            }
            if let Some(pid) = desktop::resident(&c) {
                return ipc::call(pid, &c, cmd).map(Value::String);
            }
            if require_resident || (cmd != "status" && desktop::resident_present()) {
                return Err("未找到相符的后台绑定，请重新保存并启用".into());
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
        diagnostic(match code {
            0 => "provision ready",
            10 => "provision restart",
            _ => "provision failed",
        });
        reply(result.map(Value::String), false);
        std::process::exit(code);
    }
    if cmd == "agent" {
        let mut input = io::stdin().lock();
        while let Ok(Some(line)) = frame(&mut input) {
            reply(agent(&line), false)
        }
    } else if matches!(cmd.as_str(), "serve" | "idle") {
        diagnostic(&format!("{cmd} start"));
        let res = error_marker::resident(|| run(&cmd));
        diagnostic(&format!(
            "{cmd} {}",
            if res.is_ok() { "exited" } else { "failed" }
        ));
        if res.is_err() {
            std::process::exit(1);
        }
        remote::disconnect();
    } else {
        let result = run(&cmd);
        let failed = result.is_err();
        reply(result, matches!(cmd.as_str(), "ensure" | "save" | "states"));
        remote::disconnect();
        if failed && matches!(cmd.as_str(), "stop" | "ensure") {
            std::process::exit(1)
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_shadowing_of_json_fields() {
        for line in [
            r#"{"host":"local","track":1,"tr\u0061ck":2}"#,
            r#"{"host":"local","track":1,"requireResident":true,"requireResident":false}"#,
            r#"{"host":"local","track":1,"rules":[{"host":"studio","host":"local","track":2}]}"#,
            r#"{"op":"bound","intent":"mute","intent":"live"}"#,
            r#"{"ok":true,"result":"UNKNOWN","result":"MUTED"}"#,
        ] {
            assert!(packet(line.as_bytes()).is_err());
        }
        assert!(agent(r#"{"op":"bound","intent":"mute","allow":false}"#).is_err());
    }
    #[test]
    fn stored_rules_must_name_their_own_targets() {
        for line in [
            r#"{}"#,
            r#"{"host":"studio"}"#,
            r#"{"track":3}"#,
            r#"{"host":"studio","track":1,"rules":[{"track":1}]}"#,
        ] {
            assert!(config_packet(packet(line.as_bytes()).unwrap(), true).is_err());
        }
        let old = "\u{feff}{\"host\":\"studio\",\"track\":3,\"toggleKey\":\"Ctrl+Alt+F9\"}";
        let c = config_packet(packet(old.as_bytes()).unwrap(), true).unwrap();
        assert!(c.validate().is_ok());
        assert_eq!(c.track, 3);
        assert_eq!(c.host, "studio");
        assert_eq!(
            decode_request("probe", r#"{"host":"studio"}"#)
                .unwrap()
                .0
                .host,
            "studio"
        );
    }
    #[test]
    fn reject_implicit_and_invalid_targets() {
        assert!(decode_request("save", r#"{"host":"local","track":1,"Track":3}"#).is_err());
        assert!(
            decode_request(
                "save",
                r#"{"host":"local","track":1,"rules":[{"id":"second"}]}"#
            )
            .is_err()
        );
        assert!(decode_request("toggle", "{}").is_err());
        assert!(decode_request("save", r#"{"host":"local","track":1,"style":"bad"}"#).is_err());
        assert!(decode_request("live", r#"{"host":"-F","track":2}"#).is_err());
        assert!(
            decode_request(
                "mute",
                r#"{"host":"local","track":1,"requireResident":"yes"}"#
            )
            .is_err()
        );
        assert!(
            decode_request(
                "toggle",
                r#"{"host":"local","track":1,"requireResident":true}"#
            )
            .unwrap()
            .1
        );
        assert!(agent(r#"{"track":1,"action":"release"}"#).is_err());
        assert!(agent(r#"{"track":1,"op":"tracks","action":"live"}"#).is_err());
        assert!(agent(r#"{"track":1,"action":"toggle","song":"unchecked"}"#).is_err());
    }
    #[test]
    fn bound_frames_and_presentation() {
        assert!(frame(&mut vec![b'a'; MAX_FRAME as usize + 1].as_slice()).is_err());
        assert!(frame(&mut b"".as_slice()).unwrap().is_none());
        for color in ["#ZZ0000", "#００１１２２", "00ff03", "#a1bc24a"] {
            assert!(!valid_color(color))
        }
        assert!(Config::default().validate().is_ok());
        let c = Config {
            duration: -1,
            ..Config::default()
        };
        assert!(c.validate().is_err());
    }

    #[test]
    fn grouped_identity_cannot_fall_back_to_numbers() {
        let valid = json!({"host":"local","track":3,"trackId":"C","tracks":[1,2],
            "trackIds":["A","B"],"song":"Mixer","group":"exclusive"});
        let c = decode_request("save", &valid.to_string()).unwrap().0;
        assert_eq!(
            c.members().collect::<Vec<_>>(),
            [(3, "C"), (1, "A"), (2, "B")]
        );
        assert_eq!(
            serde_json::to_value(&c).unwrap()["trackIds"],
            valid["trackIds"]
        );
        for ids in [
            json!([]),
            json!(["A"]),
            json!(["A", "A"]),
            json!(["A", "C"]),
            json!(["A", ""]),
            json!(["A", " "]),
            json!(["a", "A"]),
            json!(["A", "B", "C"]),
        ] {
            let mut wrong = valid.clone();
            wrong["trackIds"] = ids;
            assert!(decode_request("save", &wrong.to_string()).is_err());
        }
    }
    #[test]
    fn legacy_position_only_profile_loads_disabled_and_rejects_actions() {
        let mut c: Config = serde_json::from_value(json!({"host":"local","track":1,"tracks":[2],
            "rules":[{"id":"old","host":"local","track":3},
                     {"id":"good","host":"local","track":4,"song":"Mixer","trackId":"D"}]}))
        .unwrap();
        assert!(c.validate().is_ok());
        assert!(action(&c, "mute").is_err());
        assert!(agent(r#"{"track":2,"action":"toggle"}"#).is_err());
        c.disable_legacy();
        assert_eq!(
            c.bindings_ref().map(|r| r.enabled).collect::<Vec<_>>(),
            [false, false, true]
        );
        assert_eq!(action(&c, "toggle").as_deref(), Ok("DISABLED"));
    }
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
