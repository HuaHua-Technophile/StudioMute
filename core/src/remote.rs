//! SSH configuration discovery is offline. Only an explicit probe or control
//! request connects, using the user's OpenSSH host keys and key configuration.
use base64::{Engine, engine::general_purpose::STANDARD};
mod discovery;
mod tracks;
use serde_json::{Value, json};
use std::{
    collections::HashMap,
    sync::{Arc, LazyLock},
};
use std::{
    env, fs,
    io::{BufRead, BufReader, Read, Write},
    os::windows::process::CommandExt,
    path::PathBuf,
    process::{Child, ChildStdin, Command, Stdio},
    sync::{
        Mutex,
        mpsc::{self, Receiver},
    },
    thread,
    time::{Duration, Instant},
};

const NO_WINDOW: u32 = 0x08000000;
const PROBE: &str = include_str!("probe.ps1");
const AGENT: &str = r".\AppData\Local\Programs\StudioMute\studiomute-core.exe agent";
const MAX_LINE: u64 = 1048576;
const TIMEOUT: Duration = Duration::from_secs(7);

pub(crate) fn valid_host(host: &str) -> bool {
    !host.is_empty()
        && host.len() <= 255
        && !host.starts_with('-')
        && host.bytes().any(|c| c.is_ascii_alphanumeric())
        && host
            .bytes()
            .all(|c| c.is_ascii_alphanumeric() || b"-_.:".contains(&c))
}

fn parse_hosts(config: &str) -> Vec<String> {
    let mut result = vec![];
    for line in config.trim_start_matches('\u{feff}').lines() {
        let line = line.split('#').next().unwrap_or("").trim_start();
        if let Some((key, aliases)) = line.split_once([' ', '\t', '='])
            && key.eq_ignore_ascii_case("Host")
        {
            for token in aliases
                .trim_start()
                .trim_start_matches('=')
                .split_whitespace()
            {
                let name = token.trim_matches('"');
                if valid_host(name) && !name.eq_ignore_ascii_case("local") {
                    result.push(name.to_owned());
                }
            }
        }
    }
    result.sort_by_key(|s| s.to_ascii_lowercase());
    result.dedup_by(|a, b| a.eq_ignore_ascii_case(b));
    result
}

pub fn hosts() -> Vec<String> {
    env::var_os("USERPROFILE")
        .and_then(|p| fs::read_to_string(PathBuf::from(p).join(".ssh").join("config")).ok())
        .map(|config| parse_hosts(&config))
        .unwrap_or_default()
}

fn system_tool(file: &str) -> Result<Command, String> {
    let windows = env::var_os("SystemRoot").ok_or("缺少系统路径")?;
    let mut cmd = Command::new(PathBuf::from(windows).join("System32").join(file));
    cmd.creation_flags(NO_WINDOW);
    Ok(cmd)
}

fn ssh(host: &str) -> Result<Command, String> {
    if !valid_host(host) || host.eq_ignore_ascii_case("local") {
        return Err("请使用具体的 SSH 别名或主机地址".into());
    }
    let mut cmd = system_tool(r"OpenSSH\ssh.exe")?;
    if !std::path::Path::new(cmd.get_program()).is_file() {
        return Err("本机缺少 SSH 客户端。请在 Windows「可选功能」中安装 OpenSSH 客户端。".into());
    }
    cmd.args([
        "-T",
        "-oBatchMode=yes",
        "-oStrictHostKeyChecking=yes",
        "-oConnectTimeout=3",
        "-oConnectionAttempts=1",
        "-oServerAliveInterval=10",
        "-oServerAliveCountMax=2",
        "-oClearAllForwardings=yes",
        "-oForwardAgent=no",
        host,
    ]);
    Ok(cmd)
}

fn script(cmd: &mut Command, src: &str) {
    let bytes = src
        .encode_utf16()
        .flat_map(u16::to_le_bytes)
        .collect::<Vec<_>>();
    cmd.args([
        "-NoLogo",
        "-NoProfile",
        "-NonInteractive",
        "-EncodedCommand",
    ])
    .arg(STANDARD.encode(bytes));
}

// SSH diagnostics may contain account names, local paths and remote output.
// Map only recognized failures to fixed text; never echo the original bytes.
fn ssh_hint(text: &[u8]) -> Option<&'static str> {
    let s = String::from_utf8_lossy(text).to_ascii_lowercase();
    if s.contains("remote host identification has changed") || s.contains("offending ") {
        Some("SSH 主机密钥已变化。请先向机架电脑管理员核对指纹，确认设备身份后再更新主机记录。")
    } else if s.contains("host key verification failed") {
        Some(
            "SSH 主机身份尚未验证。请在本机终端用 ssh 连接该地址或别名，核对并信任正确的指纹后重试。",
        )
    } else if s.contains("permission denied") || s.contains("no more authentication methods") {
        Some("SSH 登录被拒绝。请核对机架电脑的用户名和公钥授权，确保本机无需输入密码即可登录。")
    } else if s.contains("could not resolve hostname") {
        Some("SSH 找不到机架电脑。请核对主机名或 SSH 别名，也可手动添加 IP 地址。")
    } else if s.contains("connection refused") {
        Some("SSH 连接被拒绝。请确认机架电脑已安装并启动 OpenSSH 服务器，检查 SSH 端口。")
    } else if s.contains("timed out") || s.contains("no route to host") {
        Some("SSH 未能连通。请确认机架电脑在线，检查地址、端口及防火墙放行设置。")
    } else if s.contains("the system cannot find the path specified")
        || (s.contains("studiomute-core.exe")
            && (s.contains("not recognized") || s.contains("not found")))
    {
        Some(
            "SSH 已连接，但找不到远端核心。请用 SSH 登录的 Windows 账户在机架电脑安装 StudioMute 安装版。",
        )
    } else {
        None
    }
}

struct Link {
    diagnostics: Option<Receiver<Option<&'static str>>>,
    child: Child,
    input: ChildStdin,
    lines: Receiver<String>,
}
impl Drop for Link {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}
impl Link {
    fn start(mut cmd: Command) -> Result<Self, String> {
        let remote = std::path::Path::new(cmd.get_program())
            .file_name()
            .is_some_and(|n| n.eq_ignore_ascii_case("ssh.exe"));
        let mut child = cmd
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(if remote {
                Stdio::piped()
            } else {
                Stdio::null()
            })
            .spawn()
            .map_err(|e| format!("无法启动 OpenSSH 或 PowerShell：{e}"))?;
        let diagnostics = child.stderr.take().map(|mut err| {
            let (tx, rx) = mpsc::sync_channel(1);
            thread::spawn(move || {
                let mut bytes = Vec::new();
                let _ = err.by_ref().take(16384).read_to_end(&mut bytes);
                let _ = tx.send(ssh_hint(&bytes));
                // Continue draining a verbose process without growing the buffer.
                let _ = std::io::copy(&mut err, &mut std::io::sink());
            });
            rx
        });
        let input = child.stdin.take().unwrap();
        let mut out = BufReader::new(child.stdout.take().unwrap());
        let (tx, lines) = mpsc::sync_channel(2);
        thread::spawn(move || {
            loop {
                let mut line = String::new();
                if out.by_ref().take(MAX_LINE).read_line(&mut line).is_err()
                    || !line.ends_with('\n')
                    || tx.send(line).is_err()
                {
                    break;
                }
            }
        });
        Ok(Self {
            diagnostics,
            child,
            input,
            lines,
        })
    }
    fn line(&self) -> Result<String, String> {
        self.lines
            .recv_timeout(TIMEOUT)
            .map(|s| s.trim().trim_start_matches('\u{feff}').to_owned())
            .map_err(|e| match e {
                mpsc::RecvTimeoutError::Timeout => {
                    "连接超时，状态未确认。请检查主机和控制端。".into()
                }
                _ => self
                    .diagnostics
                    .as_ref()
                    .and_then(|rx| rx.recv_timeout(Duration::from_millis(120)).ok().flatten())
                    .unwrap_or("连接中断，状态未确认。请检查 SSH 主机密钥、登录权限和远端核心。")
                    .into(),
            })
    }
}

pub fn probe(host: &str) -> Result<String, String> {
    let local = host.eq_ignore_ascii_case("local");
    let mut cmd = if local {
        system_tool(r"WindowsPowerShell\v1.0\powershell.exe")?
    } else {
        let mut cmd = ssh(host)?;
        cmd.arg("powershell.exe");
        cmd
    };
    script(&mut cmd, PROBE);
    let line = Link::start(cmd)?.line()?;
    let text = line
        .strip_prefix("SM1 ")
        .ok_or("未收到 StudioMute 设备信息")?;
    Ok(text.to_owned())
}
// The resident can poll many rules on one offline host. Keep failed initial
// handshakes from turning into one new SSH login per rule per second.
#[derive(Default)]
struct Session {
    link: Option<Link>,
    failures: u8,
    retry_at: Option<Instant>,
}
impl Session {
    fn record(&mut self, now: Instant, fresh: bool, success: bool) {
        if success || !fresh {
            // A previously working connection can break at any time. Permit
            // the next request to reconnect immediately; don't replay this one.
            self.failures = 0;
            self.retry_at = None;
        } else {
            let delay = (1u64 << self.failures).min(30);
            self.failures = (self.failures + 1).min(5);
            self.retry_at = Some(now + Duration::from_secs(delay));
        }
    }
    fn check(&self, now: Instant) -> Result<(), String> {
        if let Some(deadline) = self.retry_at
            && now < deadline
        {
            let wait = (deadline - now).as_millis().div_ceil(1000);
            return Err(format!("SSH 连接失败，{wait} 秒后可重试。本次操作未发送。"));
        }
        Ok(())
    }
}
type SharedSession = Arc<Mutex<Session>>;
static SESSIONS: LazyLock<Mutex<HashMap<String, SharedSession>>> =
    LazyLock::new(|| Mutex::new(HashMap::new()));

fn validate(track: u8, action: &str) -> Result<(), String> {
    if !(1..=8).contains(&track) || !matches!(action, "toggle" | "mute" | "live" | "status") {
        return Err("无效通道或操作".into());
    }
    Ok(())
}
fn decode(reply: Value) -> Result<String, String> {
    let text = reply["result"].as_str().ok_or("缺少控制结果")?;
    match (reply["ok"].as_bool(), text) {
        (Some(true), "MUTED" | "LIVE" | "UNKNOWN") => Ok(text.to_owned()),
        (Some(false), _) => Err(text.to_owned()),
        _ => Err("无法确认控制端状态".into()),
    }
}
/// Keep one connection per explicit target, serializing requests to that host
/// only. On transport failure drop the connection; never replay a toggle.
fn exchange(host: &str, payload: Value) -> Result<Value, String> {
    if !valid_host(host) || host.eq_ignore_ascii_case("local") {
        return Err("无效 SSH 地址".into());
    }
    let key = host.to_ascii_lowercase();
    let connection = {
        let mut sessions = SESSIONS.lock().map_err(|_| "连接状态异常")?;
        if !sessions.contains_key(&key) && sessions.len() >= 64 {
            return Err("已达 SSH 会话上限，请重新启动后台".into());
        }
        sessions.entry(key).or_default().clone()
    };
    let mut slot = connection.lock().map_err(|_| "请重启远程控制器")?;
    slot.check(Instant::now())?;
    let mut link = slot.link.take();
    let fresh = link
        .as_mut()
        .is_none_or(|l| !matches!(l.child.try_wait(), Ok(None)));
    let response = (|| {
        if fresh {
            link = Some(new_agent(host)?);
        }
        transact(link.as_mut().ok_or("连接未建立")?, payload)
    })();
    slot.record(Instant::now(), fresh, response.is_ok());
    if response.is_ok() {
        slot.link = link;
    }
    response
}
fn transact(link: &mut Link, payload: Value) -> Result<Value, String> {
    link.input
        .write_all(format!("{payload}\n").as_bytes())
        .map_err(|_| "连接中断，未重发控制指令")?;
    let line = link.line()?;
    let packet = crate::packet(line.as_bytes()).map_err(|_| "机架端响应无效")?;
    if !packet["ok"].is_boolean() || packet.get("result").is_none() {
        return Err("机架端响应不完整".into());
    }
    Ok(packet)
}
fn new_agent(host: &str) -> Result<Link, String> {
    let mut cmd = ssh(host)?;
    cmd.arg(AGENT);
    Link::start(cmd)
}
pub fn control(host: &str, track: u8, action: &str) -> Result<String, String> {
    validate(track, action)?;
    decode(exchange(host, json!({"track":track,"action":action}))?)
}
fn query(host: &str, payload: Value) -> Result<Value, String> {
    let reply = exchange(host, payload)?;
    if reply["ok"] != true {
        return Err(reply["result"]
            .as_str()
            .unwrap_or("机架端无法解析，请升级 StudioMute")
            .to_owned());
    }
    Ok(reply["result"].clone())
}
/// A v0.3 agent treats payloads containing track/action as raw commands. Never
/// include an "action" property in a guarded request, even for compatibility.
pub fn bound_control(
    host: &str,
    song: &str,
    track_id: &str,
    track: u8,
    action: &str,
) -> Result<String, String> {
    validate(track, action)?;
    if host.eq_ignore_ascii_case("local") {
        let slot = tracks::resolve(song, track_id, track)?;
        return crate::midi::control(slot, action);
    }
    decode(exchange(
        host,
        json!({"op":"bound","song":song,"id":track_id,"track":track,"intent":action}),
    )?)
}

pub fn tracks(host: &str) -> Result<Value, String> {
    if host.eq_ignore_ascii_case("local") {
        tracks::snapshot()
    } else {
        query(host, json!({"op":"tracks"}))
    }
}
/// No caller-supplied paths or commands are accepted.
pub fn agent_query(v: &Value) -> Option<Result<Value, String>> {
    if v.get("op").is_none() {
        // A raw MIDI request does not require a listener. If a title is available,
        // use it to invalidate stale feedback without guessing from the recent list.
        tracks::observe(v["action"] == "status");
        return None;
    }
    match v.get("op")?.as_str() {
        Some("tracks") => Some(tracks::snapshot()),
        Some("bound") => Some((|| {
            let song = v["song"].as_str().ok_or("缺少工程名称")?;
            let id = v["id"].as_str().ok_or("缺少通道标识")?;
            let n = v["track"]
                .as_u64()
                .filter(|n| (1..=8).contains(n))
                .ok_or("无效通道")?;
            let action = v["intent"].as_str().ok_or("缺少动作")?;
            if song.is_empty() || id.is_empty() {
                return Err("缺少工程名称".into());
            }
            bound_control("local", song, id, n as u8, action).map(Value::String)
        })()),

        _ => Some(Err("未知查询".into())),
    }
}
pub fn advertise() {
    discovery::advertise()
}
pub fn discover() -> Vec<String> {
    discovery::discover()
}
pub fn disconnect() {
    if let Ok(mut map) = SESSIONS.lock() {
        map.clear()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_failed_new_sessions_back_off() {
        let mut s = Session::default();
        let mut now = Instant::now();
        s.record(now, false, false);
        assert!(s.check(now).is_ok());
        for seconds in [1, 2, 4, 8, 16, 30, 30] {
            s.record(now, true, false);
            assert!(s.check(now).is_err());
            now += Duration::from_secs(seconds);
            assert!(s.check(now - Duration::from_millis(1)).is_err());
            assert!(s.check(now).is_ok());
        }
        s.record(now, true, true);
        s.record(now, true, false);
        assert!(s.check(now + Duration::from_secs(1)).is_ok());
    }
    #[test]
    fn aliases_ignore_patterns_and_comments() {
        assert_eq!(
            parse_hosts(
                "\u{feff}Host FIRST second # other\n Host = first *.home !old\nHost=\"third\"\nHostName ignore"
            ),
            ["FIRST", "second", "third"]
        );
    }
    #[test]
    fn connection_errors_are_specific_and_private() {
        for (error, hint) in [
            (
                "REMOTE HOST IDENTIFICATION HAS CHANGED!\nHost key verification failed.",
                "密钥已变化",
            ),
            ("Host key verification failed.", "尚未验证"),
            ("Permission denied (publickey,password).", "公钥授权"),
            ("connect to host: Connection refused", "服务器"),
            ("Could not resolve hostname", "别名"),
            ("Connection timed out", "防火墙"),
            ("The system cannot find the path specified.", "安装版"),
        ] {
            let message =
                ssh_hint(format!("private-user@private-host: {error}").as_bytes()).unwrap();
            assert!(message.contains(hint));
            assert!(!message.contains("private"));
        }
        assert_eq!(ssh_hint(b"unrecognized remote banner"), None);
    }
    #[test]
    fn reject_ssh_flags_and_shell_characters() {
        for h in [
            "",
            "-F",
            "host|more",
            "my host",
            "evil\nhost",
            "*",
            "a@host",
        ] {
            assert!(!valid_host(h));
        }
        for h in ["studio-lan", "192.168.0.2", "fd00::1"] {
            assert!(valid_host(h));
        }
    }
    #[test]
    fn connection_check_is_not_a_mute_readback() {
        assert!(validate(2, "status").is_ok());
        assert!(validate(0, "toggle").is_err());
        assert!(decode(json!({"ok":true,"result":"ok"})).is_err());
        assert!(decode(json!({"ok":true,"result":"READY"})).is_err());
        assert_eq!(
            decode(json!({"ok":true,"result":"MUTED"})).unwrap(),
            "MUTED"
        );
    }
}
