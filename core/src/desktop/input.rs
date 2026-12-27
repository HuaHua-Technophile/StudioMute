//! Register system-wide keys without repeat. For mouse buttons and application-scoped
//! bindings only, sample the configured controls. No global hook captures other input.
use super::*;
use windows_sys::Win32::System::Threading::{
    OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, QueryFullProcessImageNameW,
};

pub(super) fn key(s: &str) -> Result<(u32, u32), String> {
    let mut m = MOD_NOREPEAT;
    let mut k = 0;
    for part in s.split('+') {
        let p = part.trim().to_ascii_uppercase();
        let flag = match p.as_str() {
            "CTRL" | "CONTROL" => MOD_CONTROL,
            "ALT" => MOD_ALT,
            "SHIFT" => MOD_SHIFT,
            "WIN" | "WINDOWS" => MOD_WIN,
            _ => 0,
        };
        if flag != 0 {
            if m & flag != 0 {
                return Err("重复修饰键".into());
            }
            m |= flag;
            continue;
        }
        if k != 0 {
            return Err("每个组合只能有一个主键".into());
        }
        k = match p.as_str() {
            "SPACE" => 32,
            "TAB" => 9,
            "CAPSLOCK" => 20,
            "DELETE" => 46,
            "XBUTTON1" | "MOUSE4" => 5,
            "XBUTTON2" | "MOUSE5" => 6,
            "PAUSE" => 19,
            "INSERT" => 45,
            "HOME" => 36,
            "END" => 35,
            "PAGEUP" => 33,
            "PAGEDOWN" => 34,
            "SCROLLLOCK" => 145,
            "F12" => return Err("系统保留 F12".into()),
            _ if p.len() == 1 && p.as_bytes()[0].is_ascii_alphanumeric() => p.as_bytes()[0] as u32,
            _ if p.starts_with('F') => p[1..]
                .parse::<u32>()
                .ok()
                .filter(|n| (1..=24).contains(n) && *n != 12)
                .map_or(0, |n| 111 + n),
            _ if p.starts_with("NUMPAD") => p[6..]
                .parse::<u32>()
                .ok()
                .filter(|n| *n < 10)
                .map_or(0, |n| 96 + n),
            _ => 0,
        };
        if k == 0 {
            return Err(format!("无效按键 {s}"));
        }
    }
    if k == 0 {
        return Err("缺少主键".into());
    }
    Ok((m, k))
}

fn down(key: u32) -> bool {
    unsafe { GetAsyncKeyState(key as i32) < 0 }
}
fn modifiers() -> u32 {
    let mut bits = 0;
    for (k, m) in [
        (16, MOD_SHIFT),
        (17, MOD_CONTROL),
        (18, MOD_ALT),
        (91, MOD_WIN),
        (92, MOD_WIN),
    ] {
        if down(k) {
            bits |= m
        }
    }
    bits
}
fn foreground() -> String {
    unsafe {
        let mut pid = 0;
        GetWindowThreadProcessId(GetForegroundWindow(), &mut pid);
        let proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if proc.is_null() {
            return String::new();
        }
        let mut buf = [0u16; 1024];
        let mut len = buf.len() as u32;
        let ok = QueryFullProcessImageNameW(proc, 0, buf.as_mut_ptr(), &mut len);
        CloseHandle(proc);
        if ok == 0 {
            return String::new();
        }
        String::from_utf16_lossy(&buf[..len as usize])
            .rsplit('\\')
            .next()
            .unwrap_or_default()
            .to_lowercase()
    }
}
#[derive(Clone, Debug)]
pub(super) struct Binding {
    pub(super) rule: usize,
    pub(super) op: &'static str,
    key: u32,
    mods: u32,
    apps: Vec<String>,
    pressed: bool,
    registered: bool,
}
impl Binding {
    fn matches(&self, mods: u32, app: &str) -> bool {
        self.mods == mods && (self.apps.is_empty() || self.apps.iter().any(|s| s == app))
    }
    pub(super) fn held(&self) -> bool {
        down(self.key)
            && self.matches(
                modifiers() & self.mods,
                &if self.apps.is_empty() {
                    String::new()
                } else {
                    foreground()
                },
            )
    }
    pub(super) fn is_hold(&self) -> bool {
        matches!(self.op, "holdMute" | "holdLive")
    }
    fn conflict(&self, next: &Self) -> bool {
        self.mods == next.mods
            && self.key == next.key
            && (self.apps.is_empty()
                || next.apps.is_empty()
                || self.apps.iter().any(|s| next.apps.contains(s)))
    }
}

#[derive(Default)]
pub(super) struct Keys(Vec<Binding>);
const FIRST: i32 = 100;
impl Drop for Keys {
    fn drop(&mut self) {
        for (id, b) in self.0.iter().enumerate() {
            if b.registered {
                unsafe {
                    UnregisterHotKey(null_mut(), FIRST + id as i32);
                }
            }
        }
    }
}
impl Keys {
    fn parse(rules: &[Config]) -> Result<Self, String> {
        let mut keys = Self::default();
        for (rule, c) in rules.iter().enumerate().filter(|(_, c)| c.enabled) {
            let apps: Vec<String> = c
                .apps
                .split([',', '，', ';', '；', '\n'])
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .map(|s| {
                    let name = s.to_lowercase();
                    if name.ends_with(".exe") {
                        name
                    } else {
                        format!("{name}.exe")
                    }
                })
                .collect();
            if (apps.is_empty() && !c.apps.trim().is_empty())
                || apps.iter().any(|name| {
                    name.trim_end_matches(".exe")
                        .trim_matches([' ', '.'])
                        .is_empty()
                        || name.contains(['/', '\\', ':', '*', '?', '"', '<', '>', '|'])
                        || name.chars().any(char::is_control)
                })
            {
                return Err("请输入有效的前台程序名称".into());
            }
            for (spec, op) in [
                (&c.toggle_key, "toggle"),
                (&c.mute_key, "mute"),
                (&c.live_key, "live"),
                (&c.hold_mute_key, "holdMute"),
                (&c.hold_live_key, "holdLive"),
            ] {
                if spec.trim().is_empty() {
                    continue;
                }
                let (mods, key) = key(spec)?;
                let next = Binding {
                    rule,
                    op,
                    key,
                    mods: mods & !MOD_NOREPEAT,
                    apps: apps.clone(),
                    pressed: down(key),
                    registered: false,
                };
                if let Some(prev) = keys.0.iter().find(|k| k.conflict(&next)) {
                    return Err(format!(
                        "快捷键冲突 {spec}：规则 {} 和 {}",
                        prev.rule + 1,
                        rule + 1
                    ));
                }
                keys.0.push(next);
            }
        }
        Ok(keys)
    }
    pub(super) fn bind(rules: &[Config]) -> Result<Self, String> {
        let mut keys = Self::parse(rules)?;
        for (i, k) in keys.0.iter_mut().enumerate() {
            if matches!(k.key, 5 | 6) || !k.apps.is_empty() {
                continue;
            }
            let ok = unsafe {
                RegisterHotKey(null_mut(), FIRST + i as i32, k.mods | MOD_NOREPEAT, k.key)
            };
            if ok == 0 {
                let c = &rules[k.rule];
                let spec = match k.op {
                    "toggle" => &c.toggle_key,
                    "mute" => &c.mute_key,
                    "live" => &c.live_key,
                    "holdMute" => &c.hold_mute_key,
                    _ => &c.hold_live_key,
                };
                return Err(format!("快捷键冲突 {spec}（规则 {}）", k.rule + 1));
            }
            k.registered = true;
        }
        Ok(keys)
    }
    pub(super) fn hotkey(&self, id: usize) -> Option<Binding> {
        self.0
            .get(id.checked_sub(FIRST as usize)?)
            .filter(|k| k.registered)
            .cloned()
    }
    pub(super) fn needs_sampling(&self) -> bool {
        self.0.iter().any(|k| !k.registered)
    }
    pub(super) fn sample(&mut self, mut apply: impl FnMut(Binding)) {
        let mut suppress = None;
        for k in self.0.iter_mut().filter(|b| !b.registered) {
            let pressed = down(k.key);
            let rising = pressed && !k.pressed;
            k.pressed = pressed;
            if rising
                && modifiers() == k.mods
                && k.held()
                && !*suppress.get_or_insert_with(recording)
            {
                apply(k.clone());
            }
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn parse_keys() {
        assert_eq!(key("Ctrl+Alt+F8").unwrap(), (0x4003, 119));
        assert_eq!(key("Mouse4").unwrap(), (MOD_NOREPEAT, 5));
        assert_eq!(
            key("Ctrl+XButton2").unwrap(),
            (MOD_NOREPEAT | MOD_CONTROL, 6)
        );
        for bad in ["F12", "Ctrl+", "A+B", "Ctrl+Ctrl+A", "F25", "NumPad10"] {
            assert!(key(bad).is_err())
        }
    }
    #[test]
    fn missing_or_empty_shortcuts_do_not_register_or_poll() {
        let saved: Config = serde_json::from_str(
            r#"{"host":"local","track":1,"rules":[{"host":"local","track":2,"toggleKey":""}]}"#,
        )
        .unwrap();
        let mut rules = saved.bindings();
        rules.push(Config::default());
        let keys = Keys::bind(&rules).unwrap();
        assert!(keys.0.is_empty());
        assert!(!keys.needs_sampling());
        assert!(keys.hotkey(FIRST as usize).is_none());
    }
    #[test]
    fn explicit_shortcuts_survive_round_trip() {
        let saved: Config = serde_json::from_str(
            r#"{"host":"local","track":2,"toggleKey":"Ctrl+Alt+F8","muteKey":"F9","liveKey":"F10","holdMuteKey":"Mouse4","holdLiveKey":"Mouse5"}"#,
        )
        .unwrap();
        let restored = serde_json::from_str(&serde_json::to_string(&saved).unwrap()).unwrap();
        let keys = Keys::parse(&[restored]).unwrap();
        assert_eq!(keys.0.len(), 5);
        assert_eq!(keys.0[0].key, 119);
        assert_eq!(keys.0[0].mods, MOD_CONTROL | MOD_ALT);
    }
    #[test]
    fn a_slow_poll_releases_pending_input_only_on_success() {
        let config = Config {
            toggle_key: "Ctrl+Alt+F8".into(),
            ..Config::default()
        };
        let key = Keys::parse(std::slice::from_ref(&config)).unwrap().0[0].clone();
        let (tx, _) = mpsc::channel();
        let mut worker = Worker::new(0, config, tx, Arc::new(AtomicBool::new(false)));
        let (sender, receiver) = mpsc::channel();
        worker.requests = sender;
        for success in [false, true] {
            worker.busy = Some(Instant::now());
            worker.polling = true;
            worker.queue(key.clone());
            let later = Instant::now() + Duration::from_secs(2);
            worker.tick(later);
            assert!(worker.pending.is_some());
            assert!(receiver.try_recv().is_err());
            worker.finish_poll(later, success);
            worker.busy = None;
            worker.poll = later + Duration::from_secs(1);
            worker.tick(later);
            assert_eq!(matches!(receiver.try_recv(), Ok(Some(_))), success);
            assert!(worker.pending.is_none());
        }
    }
    #[test]
    fn force_mute_interrupts_hold_without_duplicate_dispatch() {
        let config = Config {
            mute_key: "F9".into(),
            ..Config::default()
        };
        let key = Keys::parse(std::slice::from_ref(&config)).unwrap().0[0].clone();
        let (tx, _) = mpsc::channel();
        let mut worker = Worker::new(0, config, tx, Arc::new(AtomicBool::new(false)));
        worker.holding = true;
        worker.queue(key.clone());
        assert!(worker.force_mute.swap(false, Ordering::AcqRel));
        worker.finish_hold(Instant::now());
        assert!(worker.pending.is_none());
        worker.holding = true;
        worker.queue(key);
        worker.finish_hold(Instant::now());
        assert_eq!(worker.pending.unwrap().1.op, "mute");
    }
    #[test]
    fn reject_unmatchable_application_scopes() {
        for invalid in ["C:\\studio.exe", "*.exe", ".exe", "a\0b", "///"] {
            let c = Config {
                apps: invalid.into(),
                ..Config::default()
            };
            assert!(Keys::parse(&[c]).is_err());
        }
    }
    #[test]
    fn scoped_dupes() {
        let a = Config {
            toggle_key: "F9".into(),
            apps: "game.exe, Editor".into(),
            ..Default::default()
        };
        let mut b = Config {
            toggle_key: "F9".into(),
            apps: "other.exe".into(),
            ..Default::default()
        };
        assert!(Keys::parse(&[a.clone(), b.clone()]).is_ok());
        b.apps = "EDITOR.exe".into();
        assert!(Keys::parse(&[a.clone(), b.clone()]).is_err());
        b.apps.clear();
        assert!(Keys::parse(&[a.clone(), b.clone()]).is_err());
        b.enabled = false;
        assert!(Keys::parse(&[a, b]).is_ok())
    }
}
