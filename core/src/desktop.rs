mod input;
mod overlay;
pub(crate) mod preview;
mod tray_menu;
use super::*;
use input::{Binding, Keys};
use std::process::Command;
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
    mpsc,
};
use std::{
    fs,
    ptr::{null, null_mut},
    thread,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::Gdi::*,
    System::LibraryLoader::GetModuleHandleW,
    UI::{HiDpi::*, Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
fn host_class() -> Answer {
    let exe = env::current_exe().map_err(err)?;
    Ok(if exe.with_file_name("portable.flag").is_file() {
        use std::hash::{Hash, Hasher};
        let mut h = std::hash::DefaultHasher::new();
        exe.to_string_lossy().to_lowercase().hash(&mut h);
        format!("StudioMute.Portable.{:016x}", h.finish())
    } else {
        "StudioMute.Host.v1".into()
    })
}
const CHANGE: u32 = WM_APP + 12;
// Serialize saves (including overlay drags) separately from the resident
// instance. A save waits for the old resident and starts its replacement.
struct Claim(HANDLE);
impl Claim {
    fn take(role: &str) -> Result<Self, String> {
        use windows_sys::Win32::System::Threading::CreateMutexW;
        // A profile can be edited from a second Windows session (e.g. SSH).
        // Only the writer gate is shared. Listeners remain session-local.
        let name = if role == "Save" {
            let identity = path()?.to_string_lossy().to_uppercase();
            wide(&format!(
                r"Global\StudioMute.Save.{}",
                sha256(identity.as_bytes())?
            ))
        } else {
            wide(&format!(r"Local\{}.{}", host_class()?, role))
        };
        unsafe {
            let handle = CreateMutexW(null(), 0, name.as_ptr());
            if handle.is_null() {
                return Err(io::Error::last_os_error().to_string());
            }
            let guard = Self(handle);
            if GetLastError() == ERROR_ALREADY_EXISTS {
                return Err("后台已在运行或配置正在保存".into());
            }
            Ok(guard)
        }
    }
}
impl Drop for Claim {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}
fn resident_window() -> Option<(HWND, u32)> {
    let name = wide(&host_class().ok()?);
    let mut h = null_mut();
    unsafe {
        loop {
            h = FindWindowExW(null_mut(), h, name.as_ptr(), null());
            if h.is_null() {
                return None;
            }
            let mut pid = 0;
            GetWindowThreadProcessId(h, &mut pid);
            if pid != 0 && ipc::peer(pid) == Ok(true) {
                return Some((h, pid));
            }
        }
    }
}
fn hwnd() -> HWND {
    resident_window().map_or(null_mut(), |(h, _)| h)
}
pub fn resident_present() -> bool {
    let Ok(name) = host_class() else { return true };
    unsafe { !FindWindowW(wide(&name).as_ptr(), null()).is_null() }
}
unsafe extern "system" fn monitor(m: HMONITOR, _: HDC, _: *mut RECT, l: LPARAM) -> i32 {
    unsafe {
        let v = &mut *(l as *mut Vec<(String, RECT)>);
        let mut info: MONITORINFOEXW = std::mem::zeroed();
        info.monitorInfo.cbSize = std::mem::size_of_val(&info) as u32;
        if GetMonitorInfoW(m, &mut info.monitorInfo) != 0 {
            let name = String::from_utf16_lossy(&info.szDevice)
                .trim_end_matches('\0')
                .to_string();
            let i = if info.monitorInfo.dwFlags & 1 != 0 {
                0
            } else {
                v.len()
            };
            v.insert(i, (name, info.monitorInfo.rcWork));
        }
        1
    }
}
fn displays() -> Vec<(String, RECT)> {
    unsafe {
        SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let mut v = Vec::new();
        EnumDisplayMonitors(null_mut(), null(), Some(monitor), &mut v as *mut _ as isize);
        v
    }
}
pub fn screens() -> Vec<String> {
    displays().into_iter().map(|p| p.0).collect()
}
pub fn stop() -> Answer {
    host_class()?;
    let h = hwnd();
    if !h.is_null() {
        unsafe {
            if PostMessageW(h, WM_CLOSE, 0, 0) == 0 && IsWindow(h) != 0 {
                return Err(io::Error::last_os_error().to_string());
            }
        }
        for _ in 0..220 {
            thread::sleep(Duration::from_millis(40));
            if unsafe { IsWindow(h) } == 0 {
                return Ok("后台已停止".into());
            }
        }
        return Err("后台未及时退出".into());
    }
    Ok("后台未运行".into())
}
fn start() -> Answer {
    launch(false)
}
fn launch(idle: bool) -> Answer {
    let cmd = if idle { "idle" } else { "serve" };
    use windows_sys::Win32::System::Threading::*;
    let exe = env::current_exe().map_err(err)?;
    let mut line = wide(&format!("\"{}\" {cmd}", exe.display()));
    let mut pi = PROCESS_INFORMATION::default();
    let info = STARTUPINFOW {
        cb: std::mem::size_of::<STARTUPINFOW>() as u32,
        ..Default::default()
    };
    unsafe {
        if CreateProcessW(
            null(),
            line.as_mut_ptr(),
            null(),
            null(),
            0,
            CREATE_NO_WINDOW,
            null(),
            null(),
            &info,
            &mut pi,
        ) == 0
        {
            return Err(io::Error::last_os_error().to_string());
        }
        CloseHandle(pi.hThread);
        for _ in 0..80 {
            if WaitForSingleObject(pi.hProcess, 40) != WAIT_TIMEOUT {
                break;
            }
            if resident_pid() == Some(pi.dwProcessId) {
                CloseHandle(pi.hProcess);
                return Ok("已保存并启用快捷键".into());
            }
        }
        TerminateProcess(pi.hProcess, 1);
        CloseHandle(pi.hProcess);
    }
    Err("后台启动失败，检查快捷键冲突".into())
}
const TRAY: u32 = WM_APP + 14;
fn tray(h: HWND, add: bool) {
    use windows_sys::Win32::UI::Shell::*;
    unsafe {
        let mut icon = NOTIFYICONDATAW {
            cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: h,
            uID: 1,
            uFlags: NIF_ICON | NIF_TIP | NIF_MESSAGE | NIF_SHOWTIP,
            uCallbackMessage: TRAY,
            // MAKEINTRESOURCEW(1): integer ID from build.rs, not a string pointer.
            hIcon: LoadIconW(GetModuleHandleW(null()), std::ptr::without_provenance(1)),
            ..Default::default()
        };
        let tip = wide("StudioMute · 双击打开设置，右键查看菜单");
        icon.szTip[..tip.len()].copy_from_slice(&tip);
        if add {
            if Shell_NotifyIconW(NIM_ADD, &icon) != 0 {
                icon.Anonymous.uVersion = NOTIFYICON_VERSION_4;
                Shell_NotifyIconW(NIM_SETVERSION, &icon);
            }
        } else {
            Shell_NotifyIconW(NIM_DELETE, &icon);
        }
    }
}
unsafe extern "system" fn close_settings(h: HWND, _: LPARAM) -> i32 {
    unsafe {
        let mut title = [0u16; 32];
        let n = GetWindowTextW(h, title.as_mut_ptr(), title.len() as i32);
        if n > 0
            && title[..n as usize]
                .iter()
                .copied()
                .eq("StudioMute".encode_utf16())
        {
            let mut pid = 0;
            GetWindowThreadProcessId(h, &mut pid);
            if pid != 0 && ipc::same_user_image(pid, "StudioMute.Settings.exe") == Ok(true) {
                PostMessageW(h, WM_CLOSE, 0, 0);
            }
        }
    }
    1
}
fn recording() -> bool {
    unsafe {
        let h = GetForegroundWindow();
        !h.is_null() && !GetPropW(h, windows_sys::w!("StudioMute.Recording.v1")).is_null()
    }
}
fn activate_editor(feedback: bool) -> bool {
    unsafe extern "system" fn visit(hwnd: HWND, param: LPARAM) -> i32 {
        unsafe {
            let key = windows_sys::w!("StudioMute.ActivateSettings.v1");
            let message = GetPropW(hwnd, key) as usize;
            if message == 0 || message != RegisterWindowMessageW(key) as usize {
                return 1;
            }
            let mut pid = 0;
            GetWindowThreadProcessId(hwnd, &mut pid);
            if ipc::same_user_image(pid, "StudioMute.Settings.exe") != Ok(true) {
                return 1;
            }
            let action = &mut *(param as *mut usize);
            if PostMessageW(hwnd, message as u32, *action, 0) == 0 {
                return 1;
            }
            SetForegroundWindow(hwnd);
            *action = 2;
            0
        }
    }
    let mut action = usize::from(feedback);
    unsafe { EnumWindows(Some(visit), (&mut action as *mut usize) as LPARAM) };
    action == 2
}
fn tray_action(h: HWND, w: WPARAM, l: LPARAM) {
    use windows_sys::Win32::UI::Shell::{NIN_SELECT, NINF_KEY};
    const NIN_KEYSELECT: u32 = NIN_SELECT | NINF_KEY;
    unsafe {
        let event = l as u32 & 0xffff;
        // v4 reports both WM_RBUTTONUP and WM_CONTEXTMENU. Only legacy
        // icons (no icon id in the high word) use the former to open a menu.
        let legacy = (l as u32 >> 16) == 0;
        let mut action = 0;
        if event == WM_CONTEXTMENU || (legacy && event == WM_RBUTTONUP) {
            let mut pt = POINT {
                x: w as i16 as i32,
                y: (w >> 16) as i16 as i32,
            };
            if legacy || (pt.x == -1 && pt.y == -1) {
                GetCursorPos(&mut pt);
            }
            action = tray_menu::show(h, pt);
        }
        if matches!(event, WM_LBUTTONDBLCLK | NIN_KEYSELECT) || matches!(action, 1 | 2) {
            if activate_editor(action == 2) {
                return;
            }
            if let Ok(exe) = env::current_exe() {
                let mut settings = Command::new(exe.with_file_name("StudioMute.Settings.exe"));
                if action == 2 {
                    settings.arg("--feedback");
                }
                let _ = settings.spawn();
            }
        } else if action == 3 {
            EnumWindows(Some(close_settings), 0);
            PostMessageW(h, WM_CLOSE, 0, 0);
        }
    }
}
fn encode_config(config: &Config) -> Result<Vec<u8>, String> {
    let bytes = serde_json::to_vec_pretty(config).map_err(err)?;
    if bytes.len() as u64 > MAX_FRAME {
        return Err("保存后的配置过大，请精简规则".into());
    }
    Ok(bytes)
}
#[test]
fn drag_and_save_respect_read_limit() {
    let mut c = Config::default();
    assert!(encode_config(&c).is_ok());
    c.toggle_key = "A".repeat(MAX_FRAME as usize);
    assert!(encode_config(&c).is_err());
}
fn replace_config(p: &std::path::Path, data: &[u8]) -> Answer {
    use std::io::Write;
    let tmp = p.with_extension(format!("{}.tmp", std::process::id()));
    let mut file = fs::File::create_new(&tmp).map_err(err)?;
    let saved = file.write_all(data).and_then(|_| file.sync_all());
    drop(file);
    if let Err(e) = saved.and_then(|_| fs::rename(&tmp, p)) {
        let _ = fs::remove_file(tmp);
        return Err(e.to_string());
    }
    Ok("".into())
}
fn mode() -> Answer {
    Ok(if ipc::states()? == json!([]) {
        "IDLE"
    } else {
        "RUNNING"
    }
    .into())
}
// A fresh editor has no rule yet. Never synthesize a default audio target.
// The Save gate serializes concurrent launches with configuration replacement.
pub fn ensure() -> Answer {
    host_class()?;
    for _ in 0..110 {
        if resident_pid().is_some() {
            return mode();
        }
        if let Ok(_gate) = Claim::take("Save") {
            if resident_pid().is_some() {
                return mode();
            }
            if resident_present() {
                return Err("当前后台属于另一安装".into());
            }
            if read_config().and_then(|c| c.validate()).is_ok() && start().is_ok() {
                return Ok("RUNNING".into());
            }
            if resident_pid().is_some() {
                return mode();
            }
            launch(true)?;
            return Ok("IDLE".into());
        }
        thread::sleep(Duration::from_millis(40));
    }
    Err("后台正在切换，请稍后重试".into())
}
// WinUI passes the revision it edited. Compare under the same writer lock
// used by overlay drags, before stopping any running listener.
fn check_revision(previous: Option<&[u8]>, expected: Option<&str>) -> Result<(), String> {
    let Some(expected) = expected else {
        return Ok(());
    };
    let matches = match previous {
        None => expected == "missing",
        Some(bytes) => sha256(bytes.strip_prefix(b"\xef\xbb\xbf").unwrap_or(bytes))? == expected,
    };
    if !matches {
        return Err("规则已在其他窗口更改，未覆盖。请撤销更改或重新打开设置后再编辑。".into());
    }
    Ok(())
}

#[test]
fn stale_write_is_rejected_before_listener_shutdown() {
    let rev = sha256(b"{}").unwrap();
    assert!(check_revision(None, Some("missing")).is_ok());
    assert!(check_revision(Some(b"{}"), Some("missing")).is_err());
    assert!(check_revision(None, Some(&rev)).is_err());
    assert!(check_revision(Some(b"\xef\xbb\xbf{}"), Some(&rev)).is_ok());
    assert!(check_revision(Some(b"{ }"), Some(&rev)).is_err());
    assert!(check_revision(Some(b"{}"), None).is_ok());
}

pub fn save(c: &Config, expected: Option<&str>) -> Answer {
    c.validate()?;
    let _save = Claim::take("Save")?;
    let rules = c.bindings();
    let p = path()?;
    fs::create_dir_all(p.parent().unwrap()).map_err(err)?;
    let bytes = encode_config(c)?;
    let old = config_bytes(&p)?;
    check_revision(old.as_deref(), expected)?;
    let running = !hwnd().is_null();
    let idle = running && mode().as_deref() == Ok("IDLE");
    if !running && resident_present() {
        return Err("当前后台属于另一安装，请先退出该后台".into());
    }
    stop()?;
    let check = Keys::bind(&rules).map(drop);
    if let Err(e) = check.and_then(|_| replace_config(&p, &bytes)) {
        if running {
            launch(idle)?;
        }
        return Err(e);
    }
    let r = start();
    if r.is_err() {
        if let Some(data) = old {
            replace_config(&p, &data)?;
            if running {
                launch(idle)?;
            }
        } else {
            fs::remove_file(p).map_err(err)?;
            if running {
                launch(true)?;
            }
        }
    }
    r
}

pub fn resident_pid() -> Option<u32> {
    resident_window().map(|(_, pid)| pid)
}
pub fn resident(c: &Config) -> Option<u32> {
    let old = read_config().ok()?;
    if !old.bindings_ref().any(|r| r.enabled && r.same_target(c)) {
        return None;
    }
    resident_pid()
}
pub fn notify(c: &Config, _s: &str) {
    let h = hwnd();
    if h.is_null() {
        return;
    }
    if let Ok(old) = read_config() {
        for (i, r) in old.bindings_ref().enumerate() {
            if r.enabled && r.same_target(c) {
                unsafe {
                    PostMessageW(h, CHANGE, 0, i as isize);
                }
            }
        }
    }
}

const DRAG: u32 = WM_APP + 15;
const REFLOW: u32 = WM_APP + 16;
const QUIT: u32 = WM_APP + 17;
unsafe extern "system" fn proc(h: HWND, m: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    unsafe {
        match m {
            WM_CLOSE => {
                // Do not let the modal tray loop consume our private QUIT message.
                EndMenu();
                PostMessageW(h, QUIT, 0, 0);
                0
            }
            TRAY => {
                tray_action(h, w, l);
                0
            }
            WM_MEASUREITEM | WM_DRAWITEM if w == 0 && tray_menu::render(h, m, l) => 1,
            WM_EXITSIZEMOVE => {
                if !overlay::preview_drop(h) {
                    PostMessageW(h, DRAG, 0, 0);
                }
                0
            }
            WM_DISPLAYCHANGE | WM_DPICHANGED | WM_SETTINGCHANGE => {
                PostMessageW(h, REFLOW, 0, 0);
                0
            }
            WM_NCHITTEST => overlay::hit(h),
            WM_MOUSEACTIVATE => MA_NOACTIVATE as isize,
            WM_PAINT => {
                overlay::paint(h);
                0
            }
            _ => DefWindowProcW(h, m, w, l),
        }
    }
}
fn make_window(class: &str) -> Result<HWND, String> {
    unsafe {
        let name = wide(class);
        let wc = WNDCLASSW {
            lpfnWndProc: Some(proc),
            hInstance: GetModuleHandleW(null()),
            lpszClassName: name.as_ptr(),
            ..Default::default()
        };
        RegisterClassW(&wc);
        let h = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOPMOST,
            name.as_ptr(),
            null(),
            WS_POPUP,
            0,
            0,
            0,
            0,
            null_mut(),
            null_mut(),
            wc.hInstance,
            null(),
        );
        if h.is_null() {
            return Err("创建浮窗失败".into());
        }
        Ok(h)
    }
}

struct Reply {
    i: usize,
    received: bool,
    skipped_busy: bool,
    manual: bool,
    done: bool,
}
impl Reply {
    fn feedback(&self, rule: &Config) -> String {
        if self.received {
            cached_state(rule)
        } else {
            "UNKNOWN".into()
        }
    }
}
#[test]
fn delayed_feedback_uses_latest_state_and_rejects_errors() {
    let c = Config {
        id: "desktop-queued-feedback".into(),
        ..Config::default()
    };
    let (tx, rx) = mpsc::channel();
    cache_state(&c, "MUTED");
    send_result(&tx, 0, Ok("MUTED".into()), false, true);
    cache_state(&c, "LIVE");
    assert_eq!(rx.recv().unwrap().feedback(&c), "LIVE");
    send_result(&tx, 0, Err("link".into()), false, true);
    assert_eq!(rx.recv().unwrap().feedback(&c), "UNKNOWN");
}
struct Worker {
    requests: mpsc::Sender<Option<Binding>>,
    pending: Option<(Instant, Binding)>,
    busy: Option<Instant>,
    polling: bool,
    holding: bool,
    force_mute: Arc<AtomicBool>,
    timed_out: bool,
    poll: Instant,
}
fn send_result(tx: &mpsc::Sender<Reply>, i: usize, r: Answer, manual: bool, done: bool) {
    let received = r.is_ok();
    // A skipped local poll has not touched the connection.
    let skipped_busy = r.as_ref().is_err_and(|e| e == rules::BUSY);
    let _ = tx.send(Reply {
        i,
        received,
        skipped_busy,
        manual,
        done,
    });
}
impl Worker {
    fn new(i: usize, c: Config, out: mpsc::Sender<Reply>, quit: Arc<AtomicBool>) -> Self {
        let (tx, rx) = mpsc::channel::<Option<Binding>>();
        let force_mute = Arc::new(AtomicBool::new(false));
        let mute = force_mute.clone();
        // One worker per rule keeps unrelated hosts responsive. The main loop
        // dispatches no more than one operation at a time to a given worker.
        thread::spawn(move || {
            while let Ok(work) = rx.recv() {
                if quit.load(Ordering::Acquire) {
                    send_result(&out, i, Err("closing".into()), false, true);
                    break;
                }
                match work {
                    None => send_result(&out, i, action(&c, "status"), false, true),
                    Some(key) if !key.is_hold() => {
                        send_result(&out, i, action(&c, key.op), true, true)
                    }
                    Some(key) => {
                        if !key.held() {
                            send_result(&out, i, action(&c, "status"), false, true);
                            continue;
                        }
                        let r = crate::rules::action_while_held(&c, key.op, || {
                            !quit.load(Ordering::Acquire)
                                && !mute.load(Ordering::Acquire)
                                && key.held()
                        });
                        if r.is_err() {
                            send_result(&out, i, r, true, true);
                            continue;
                        }
                        send_result(&out, i, r, true, false);
                        let ended = Arc::new(AtomicBool::new(false));
                        {
                            let target = c.clone();
                            let response = out.clone();
                            let idle = ended.clone();
                            thread::spawn(move || {
                                while !idle.load(Ordering::Acquire) {
                                    thread::sleep(Duration::from_millis(800));
                                    if idle.load(Ordering::Acquire) {
                                        break;
                                    }
                                    let feedback = action(&target, "status");
                                    if idle.load(Ordering::Acquire) {
                                        break;
                                    }
                                    send_result(&response, i, feedback, false, false);
                                }
                            });
                        }
                        // Watch key-up independently of the UI (tray menus and
                        // dragging enter nested Windows message loops).
                        while !quit.load(Ordering::Acquire)
                            && !mute.load(Ordering::Acquire)
                            && key.held()
                        {
                            thread::sleep(Duration::from_millis(12))
                        }
                        ended.store(true, Ordering::Release);
                        let op = if mute.swap(false, Ordering::AcqRel) {
                            "releaseMuted"
                        } else {
                            "release"
                        };
                        send_result(&out, i, action(&c, op), true, true);
                    }
                }
            }
        });
        Self {
            requests: tx,
            pending: None,
            busy: None,
            polling: false,
            holding: false,
            force_mute,
            timed_out: false,
            poll: Instant::now(),
        }
    }
    fn queue(&mut self, b: Binding) {
        if self.holding && b.op == "mute" {
            self.force_mute.store(true, Ordering::Release);
            self.pending = Some((Instant::now(), b));
        } else if !self.holding {
            self.pending = Some((Instant::now(), b));
        }
    }
    fn finish_hold(&mut self, now: Instant) {
        if let Some((since, key)) = &mut self.pending
            && key.op == "mute"
        {
            // If key-up won the race, the worker did not consume the mute.
            // Dispatch it once after the hold ends.
            if self.force_mute.swap(false, Ordering::AcqRel) {
                *since = now;
            } else {
                self.pending = None;
            }
        }
        self.holding = false;
    }
    fn finish_poll(&mut self, now: Instant, received: bool) {
        if !self.polling {
            return;
        }
        self.polling = false;
        if !received
            || self.pending.as_ref().is_some_and(|(since, _)| {
                now.saturating_duration_since(*since) > Duration::from_secs(8)
            })
        {
            // Never carry input across a failed poll, reconnect or suspend.
            self.pending = None;
        } else if let Some((since, _)) = &mut self.pending {
            // The key was waiting on feedback, not on another user command.
            *since = now;
        }
    }
    fn tick(&mut self, now: Instant) -> bool {
        let mut stale = false;
        if !self.holding
            && !self.polling
            && self.pending.as_ref().is_some_and(|(at, _)| {
                now.saturating_duration_since(*at) > Duration::from_millis(450)
            })
        {
            self.pending = None;
            stale = true;
        }
        if let Some(when) = self.busy {
            if !self.timed_out && now.saturating_duration_since(when) > Duration::from_millis(1200)
            {
                self.timed_out = true;
                return true;
            }
            return stale;
        }
        if self.holding {
            return stale;
        }
        if self.pending.is_some() || now >= self.poll {
            let next = self.pending.take().map(|(_, b)| b);
            self.polling = next.is_none();
            self.holding = next.as_ref().is_some_and(|b| b.is_hold());
            if self.requests.send(next).is_err() {
                self.holding = false;
                self.polling = false;
                return true;
            }
            self.busy = Some(now);
            self.timed_out = false;
        }
        stale
    }
}
fn active_rules(c: Option<&Config>) -> Vec<Config> {
    c.map(Config::bindings).unwrap_or_default()
}
const FAST_MS: u32 = 16;
const MAINTENANCE_MS: u32 = 250;
fn requires_timer(preview: bool, rules: &[Config]) -> bool {
    preview || rules.iter().any(|c| c.enabled)
}
fn delay_ms(until: Instant, now: Instant) -> u32 {
    until
        .saturating_duration_since(now)
        .as_nanos()
        .div_ceil(1_000_000)
        .clamp(FAST_MS as u128, MAINTENANCE_MS as u128) as u32
}

// Registered keys arrive through WM_HOTKEY. Only mouse/scoped bindings
// require continuous input sampling. Bound slower maintenance by the next
// feedback poll so quiet periods don't lengthen the 900 ms polling interval.
fn timer_ms(sample: bool, animating: bool, workers: &[Option<Worker>], now: Instant) -> u32 {
    if sample || animating {
        return FAST_MS;
    }
    let mut ms = MAINTENANCE_MS;
    for worker in workers.iter().flatten() {
        if worker.busy.is_some() {
            if !worker.timed_out || worker.holding || worker.pending.is_some() {
                return FAST_MS;
            }
        } else {
            ms = ms.min(delay_ms(worker.poll, now));
        }
    }
    ms
}
#[test]
fn idle_disabled_and_active_cadence() {
    let disabled = Config {
        enabled: false,
        ..Config::default()
    };
    assert!(!requires_timer(false, &[]));
    assert!(!requires_timer(false, std::slice::from_ref(&disabled)));
    assert!(requires_timer(true, &[disabled]));
    let now = Instant::now();
    assert_eq!(delay_ms(now, now), FAST_MS);
    assert_eq!(delay_ms(now + Duration::from_micros(42_001), now), 43);
    let (tx, _) = mpsc::channel();
    let mut w = Worker::new(0, Config::default(), tx, Arc::new(AtomicBool::new(false)));
    w.poll = now + Duration::from_millis(900);
    let mut workers = [Some(w)];
    assert_eq!(timer_ms(false, false, &workers, now), 250);
    assert_eq!(timer_ms(true, false, &workers, now), 16);
    assert_eq!(timer_ms(false, true, &workers, now), 16);
    assert_eq!(
        timer_ms(false, false, &workers, now + Duration::from_millis(750)),
        150
    );
    workers[0].as_mut().unwrap().busy = Some(now);
    assert_eq!(timer_ms(false, false, &workers, now), 16);
}
#[test]
fn idle_tray_has_no_implicit_mixer_binding() {
    let rules = active_rules(None);
    assert!(rules.is_empty());
    assert_eq!(active_rules(Some(&Config::default())).len(), 1);
}
// The preview command may be used on a new installation. It must not
// start a saved audio profile, even when a config file already exists.
pub fn ensure_preview_host() -> Answer {
    let _gate = Claim::take("Save")?;
    if resident_pid().is_some() {
        return Ok("RUNNING".into());
    }
    if resident_present() {
        return Err("当前后台属于另一安装".into());
    }
    launch(true)
}
pub fn serve(c: Option<Config>) -> Answer {
    let instance = Claim::take("Resident")?;
    if resident_present() {
        return Err("后台已在运行".into());
    }
    let mut rules = active_rules(c.as_ref());
    let mut keys = Keys::bind(&rules)?;
    unsafe {
        SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let class = host_class()?;
        let (sender, previews) = preview::channel();
        // Publish the host window only after its IPC thread is ready.
        ipc::listen(c, sender)?;
        let h = make_window(&class)?;
        let sample = keys.needs_sampling();
        let mut timed = requires_timer(false, &rules);
        let mut cadence = FAST_MS;
        if timed && SetTimer(h, 1, cadence, None) == 0 {
            DestroyWindow(h);
            return Err("启动浮窗计时器失败".into());
        }
        let mut view = overlay::Overlays::new(h, &rules);
        let (out, rx) = mpsc::channel();
        let quit = Arc::new(AtomicBool::new(false));
        let mut workers = Vec::new();
        tray(h, true);

        for (i, rule) in rules.iter().enumerate() {
            workers.push(
                rule.enabled
                    .then(|| Worker::new(i, rule.clone(), out.clone(), quit.clone())),
            );
        }
        let mut msg = MSG::default();
        let mut closing = None;
        let explorer = RegisterWindowMessageW(wide("TaskbarCreated").as_ptr());
        let mut failure = None;

        while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
            let now = Instant::now();
            match msg.message {
                preview::MESSAGE if msg.hwnd.is_null() && closing.is_none() => {
                    if let Some(pending) = previews.take() {
                        pending.apply(&mut view, &rules, now);
                    }
                }
                QUIT if view.is_preview_window(msg.hwnd) => {
                    view.clear_preview();
                    if let Err(e) = view.tick(&rules, now) {
                        diagnostic("preview restoration failed");
                        failure = Some(e);
                        break;
                    }
                }
                QUIT if msg.hwnd == h => {
                    view.clear_preview();
                    quit.store(true, Ordering::Release);
                    closing.get_or_insert(now);
                    if !workers.iter().flatten().any(|w| w.holding) {
                        break;
                    }
                }
                WM_HOTKEY if msg.hwnd.is_null() && closing.is_none() => {
                    if !recording()
                        && let Some(key) = keys.hotkey(msg.wParam)
                        && let Some(worker) = workers[key.rule].as_mut()
                    {
                        view.clear_preview();
                        let i = key.rule;
                        worker.queue(key);
                        if worker.tick(now) {
                            let rule = &rules[i];
                            cache_state(rule, "UNKNOWN");
                            view.update(i, rule, "UNKNOWN", false, now);
                        }
                    }
                }
                CHANGE => {
                    if let Some(rule) = rules.get(msg.lParam as usize) {
                        // Window messages may arrive out of order. The state
                        // is authoritative only inside this resident.
                        view.update(msg.lParam as usize, rule, &cached_state(rule), true, now);
                    }
                }
                DRAG => view.moved(msg.hwnd, &mut rules),
                REFLOW => view.invalidate(),
                WM_TIMER if msg.hwnd == h && msg.wParam == 1 => {
                    if sample && closing.is_none() {
                        keys.sample(|b| {
                            if let Some(worker) = workers[b.rule].as_mut() {
                                view.clear_preview();
                                worker.queue(b)
                            }
                        });
                    }
                    while let Ok(r) = rx.try_recv() {
                        if let Some(worker) = workers[r.i].as_mut() {
                            // A heartbeat queued concurrently with key-up must
                            // never put a released key back into hold mode.
                            if !r.manual && !r.done && !worker.holding {
                                continue;
                            }
                            if r.done {
                                worker.finish_poll(now, r.received || r.skipped_busy);
                            }
                            worker.busy = if r.done { None } else { Some(now) };
                            worker.timed_out = false;
                            if worker.holding && r.done {
                                worker.finish_hold(now);
                            }
                            worker.holding = !r.done;
                            worker.poll = now + Duration::from_millis(900);
                            // A tray or drag loop can delay the UI beyond the cache lifetime.
                            // A newer IPC action may also have superseded this reply.
                            let state = r.feedback(&rules[r.i]);
                            view.update(r.i, &rules[r.i], &state, r.manual, now);
                        }
                    }
                    if let Some(stop) = closing {
                        if !workers.iter().flatten().any(|w| w.holding)
                            || now.saturating_duration_since(stop) > Duration::from_secs(8)
                        {
                            break;
                        }
                        continue;
                    }
                    for (i, worker) in workers.iter_mut().enumerate() {
                        if let Some(worker) = worker
                            && worker.tick(now)
                        {
                            cache_state(&rules[i], "UNKNOWN");
                            view.update(i, &rules[i], "UNKNOWN", false, now);
                        }
                    }
                    if let Err(e) = view.tick(&rules, now) {
                        failure = Some(e);
                        quit.store(true, Ordering::Release);
                        closing.get_or_insert(now);
                    }
                }
                _ if msg.message == explorer => tray(h, true),
                _ => {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                    continue;
                }
            }
            let needed = requires_timer(view.previewing(), &rules);
            if needed {
                let next = timer_ms(
                    sample,
                    closing.is_some() || view.needs_frame(now),
                    &workers,
                    now,
                )
                .min(delay_ms(view.next_check(), now))
                .min(if view.previewing() {
                    100
                } else {
                    MAINTENANCE_MS
                });
                // Resetting an unchanged timer on every message could starve
                // it under sustained input. Let the original deadline stand.
                if !timed || cadence != next {
                    if SetTimer(h, 1, next, None) == 0 {
                        failure = Some("无法更新浮窗计时器".into());
                        break;
                    }
                    cadence = next;
                }
            } else if timed {
                KillTimer(h, 1);
            }
            timed = needed;
        }
        quit.store(true, Ordering::Release);
        tray(h, false);
        drop(view);
        drop(keys);
        drop(instance);
        DestroyWindow(h);
        if let Some(e) = failure {
            // Only an established resident whose message loop failed.
            // Normal quit, preview and validation failures are not reports.
            crate::error_marker::loop_failure();
            return Err(e);
        }
    }
    Ok("已退出".into())
}
