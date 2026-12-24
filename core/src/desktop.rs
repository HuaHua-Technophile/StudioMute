mod input;
mod overlay;
use super::*;
use input::{Binding, Keys};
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
fn host_class() -> String {
    let exe = env::current_exe().expect("program path");
    if exe.with_file_name("portable.flag").is_file() {
        use std::hash::{Hash, Hasher};
        let mut h = std::hash::DefaultHasher::new();
        exe.to_string_lossy().to_lowercase().hash(&mut h);
        format!("StudioMute.Portable.{:016x}", h.finish())
    } else {
        "StudioMute.Host.v1".into()
    }
}
const CHANGE: u32 = WM_APP + 12;
fn hwnd() -> HWND {
    unsafe { FindWindowW(wide(&host_class()).as_ptr(), null()) }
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
    let h = hwnd();
    if !h.is_null() {
        unsafe {
            PostMessageW(h, WM_CLOSE, 0, 0);
        }
        for _ in 0..220 {
            thread::sleep(Duration::from_millis(40));
            if hwnd().is_null() {
                return Ok("后台已停止".into());
            }
        }
        return Err("后台未及时退出".into());
    }
    Ok("后台未运行".into())
}
fn start() -> Answer {
    use windows_sys::Win32::System::Threading::*;
    let exe = env::current_exe().map_err(err)?;
    let mut line = wide(&format!("\"{}\" serve", exe.display()));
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
            if !hwnd().is_null() {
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
            uFlags: NIF_ICON | NIF_TIP | NIF_MESSAGE,
            uCallbackMessage: TRAY,
            hIcon: LoadIconW(GetModuleHandleW(null()), 1usize as *const u16),
            ..Default::default()
        };
        let tip = wide("StudioMute · 双击设置，右键退出");
        icon.szTip[..tip.len()].copy_from_slice(&tip);
        Shell_NotifyIconW(if add { NIM_ADD } else { NIM_DELETE }, &icon);
    }
}
fn tray_action(h: HWND, event: u32) {
    unsafe {
        let mut action = 0;
        if event == WM_RBUTTONUP {
            let menu = CreatePopupMenu();
            let mut pt = POINT::default();
            GetCursorPos(&mut pt);
            AppendMenuW(menu, MF_STRING, 1, wide("打开 StudioMute 设置").as_ptr());
            AppendMenuW(menu, MF_STRING, 2, wide("退出后台").as_ptr());
            SetForegroundWindow(h);
            action = TrackPopupMenu(
                menu,
                TPM_RETURNCMD | TPM_RIGHTBUTTON,
                pt.x,
                pt.y,
                0,
                h,
                null(),
            );
            DestroyMenu(menu);
        }
        if event == WM_LBUTTONDBLCLK || action == 1 {
            if let Ok(exe) = env::current_exe() {
                let _ = Command::new(exe.with_file_name("StudioMute.Settings.exe")).spawn();
            }
        } else if action == 2 {
            PostMessageW(h, WM_CLOSE, 0, 0);
        }
    }
}
fn replace_config(p: &std::path::Path, data: &[u8]) -> Answer {
    let tmp = p.with_extension(format!("{}.tmp", std::process::id()));
    fs::write(&tmp, data).map_err(err)?;
    if let Err(e) = fs::rename(&tmp, p) {
        let _ = fs::remove_file(tmp);
        return Err(e.to_string());
    }
    Ok("".into())
}
pub fn save(c: &Config) -> Answer {
    c.validate()?;
    let rules = c.bindings();
    let p = path();
    fs::create_dir_all(p.parent().unwrap()).map_err(err)?;
    let bytes = serde_json::to_vec_pretty(c).map_err(err)?;
    let old = match fs::read(&p) {
        Ok(v) => Some(v),
        Err(e) if e.kind() == io::ErrorKind::NotFound => None,
        Err(e) => return Err(e.to_string()),
    };
    let running = !hwnd().is_null();
    stop()?;
    let check = Keys::bind(&rules).map(drop);
    let r = check
        .and_then(|_| replace_config(&p, &bytes))
        .and_then(|_| start());
    if r.is_err() {
        if let Some(data) = old {
            replace_config(&p, &data)?;
            if running {
                start()?;
            }
        } else {
            let _ = fs::remove_file(p);
        }
    }
    r
}

pub fn resident_pid() -> Option<u32> {
    let h = hwnd();
    if h.is_null() {
        return None;
    }
    let mut pid = 0;
    unsafe {
        GetWindowThreadProcessId(h, &mut pid);
    }
    (pid != 0).then_some(pid)
}
pub fn resident(c: &Config) -> Option<u32> {
    let old = read_config().ok()?;
    if !old.bindings().iter().any(|r| r.enabled && r.same_target(c)) {
        return None;
    }
    resident_pid()
}
pub fn notify(c: &Config, s: &str) {
    let h = hwnd();
    if h.is_null() {
        return;
    }
    if let Ok(old) = read_config() {
        for (i, r) in old.bindings().iter().enumerate() {
            if r.enabled && r.same_target(c) {
                let code = match s {
                    "MUTED" => 1,
                    "LIVE" => 2,
                    "MIXED" => 3,
                    "DISABLED" => 4,
                    _ => 0,
                };
                unsafe {
                    PostMessageW(h, CHANGE, code, i as isize);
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
                PostMessageW(h, QUIT, 0, 0);
                0
            }
            TRAY => {
                tray_action(h, l as u32);
                0
            }
            WM_EXITSIZEMOVE => {
                PostMessageW(h, DRAG, 0, 0);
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
    state: String,
    manual: bool,
    done: bool,
}
struct Worker {
    requests: mpsc::Sender<Option<Binding>>,
    pending: Option<(Instant, Binding)>,
    busy: Option<Instant>,
    holding: bool,
    timed_out: bool,
    poll: Instant,
}
fn send_result(tx: &mpsc::Sender<Reply>, i: usize, r: Answer, manual: bool, done: bool) {
    let state = r.unwrap_or_else(|_| "UNKNOWN".into());
    let _ = tx.send(Reply {
        i,
        state,
        manual,
        done,
    });
}
impl Worker {
    fn new(i: usize, c: Config, out: mpsc::Sender<Reply>, quit: Arc<AtomicBool>) -> Self {
        let (tx, rx) = mpsc::channel::<Option<Binding>>();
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
                        let r = action(&c, key.op);
                        let success = r.is_ok();
                        send_result(&out, i, r, true, false);
                        let ended = Arc::new(AtomicBool::new(false));
                        if success {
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
                        while success && !quit.load(Ordering::Acquire) && key.held() {
                            thread::sleep(Duration::from_millis(12))
                        }
                        ended.store(true, Ordering::Release);
                        send_result(&out, i, action(&c, "release"), true, true);
                    }
                }
            }
        });
        Self {
            requests: tx,
            pending: None,
            busy: None,
            holding: false,
            timed_out: false,
            poll: Instant::now(),
        }
    }
    fn queue(&mut self, b: Binding) {
        if !self.holding {
            self.pending = Some((Instant::now(), b));
        }
    }
    fn tick(&mut self, now: Instant) -> bool {
        let mut stale = false;
        if self
            .pending
            .as_ref()
            .is_some_and(|(at, _)| now.saturating_duration_since(*at) > Duration::from_millis(450))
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
            self.holding = next.as_ref().is_some_and(|b| b.is_hold());
            if self.requests.send(next).is_err() {
                self.holding = false;
                return true;
            }
            self.busy = Some(now);
            self.timed_out = false;
        }
        stale
    }
}
pub fn serve(c: Config, demo: bool) -> Answer {
    let mut rules = c.bindings();
    let mut keys = if demo {
        Keys::default()
    } else {
        Keys::bind(&rules)?
    };
    unsafe {
        SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let class = if demo {
            "StudioMute.Preview".to_string()
        } else {
            host_class()
        };
        let h = make_window(&class)?;
        let mut view = overlay::Overlays::new(h, &rules, demo);
        let (out, rx) = mpsc::channel();
        let quit = Arc::new(AtomicBool::new(false));
        let mut workers = Vec::new();
        if !demo {
            tray(h, true);
            ipc::listen(c);
            for (i, rule) in rules.iter().enumerate() {
                workers.push(
                    rule.enabled
                        .then(|| Worker::new(i, rule.clone(), out.clone(), quit.clone())),
                );
            }
        }
        let mut msg = MSG::default();
        let started = Instant::now();
        let mut closing = None;
        let explorer = RegisterWindowMessageW(wide("TaskbarCreated").as_ptr());
        SetTimer(h, 1, 16, None);
        if demo {
            view.paint_all(&rules)?;
        }
        while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
            let now = Instant::now();
            match msg.message {
                QUIT if msg.hwnd == h => {
                    quit.store(true, Ordering::Release);
                    closing.get_or_insert(now);
                }
                WM_HOTKEY => {
                    if let Some(key) = keys.hotkey(msg.wParam)
                        && let Some(worker) = workers[key.rule].as_mut()
                    {
                        worker.queue(key)
                    }
                }
                CHANGE if !demo => {
                    let s = match msg.wParam {
                        1 => "MUTED",
                        2 => "LIVE",
                        3 => "MIXED",
                        4 => "DISABLED",
                        _ => "UNKNOWN",
                    };
                    if let Some(rule) = rules.get(msg.lParam as usize) {
                        view.update(msg.lParam as usize, rule, s, true, now);
                    }
                }
                DRAG => view.moved(msg.hwnd, &mut rules),
                REFLOW => view.invalidate(),
                WM_TIMER => {
                    if demo && started.elapsed() > Duration::from_secs(5) {
                        break;
                    }
                    if closing.is_none() {
                        keys.sample(|b| {
                            if let Some(worker) = workers[b.rule].as_mut() {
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
                            worker.busy = if r.done { None } else { Some(now) };
                            worker.timed_out = false;
                            worker.holding = !r.done;
                            worker.poll = now + Duration::from_millis(900);
                            view.update(r.i, &rules[r.i], &r.state, r.manual, now);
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
                    view.tick(&rules, now)?;
                }
                _ if !demo && msg.message == explorer => tray(h, true),
                _ => {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
        }
        quit.store(true, Ordering::Release);
        if !demo {
            tray(h, false)
        }
        drop(view);
        DestroyWindow(h);
    }
    Ok("已退出".into())
}
