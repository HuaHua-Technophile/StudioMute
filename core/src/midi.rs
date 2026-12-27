//! Native paired Windows MIDI Services endpoints. A belongs to this process,
//! B is both the "Receive From" and "Send To" port in Studio One.
mod native;
use std::{
    mem::size_of,
    ptr::null_mut,
    sync::{
        Mutex,
        atomic::{AtomicU64, Ordering::SeqCst},
    },
    thread::sleep,
    time::{Duration, Instant},
};
use windows_sys::Win32::Media::Audio::*;
const A: &str = "StudioMute A";
const B: &str = "StudioMute B";
type Answer = Result<String, String>;
type Pair = ((u32, u32), (u32, u32));
#[derive(Default)]
struct Direction {
    a: Option<u32>,
    b: Option<u32>,
}
impl Direction {
    fn add(&mut self, id: u32, name: [u16; 32]) -> Result<(), ()> {
        let actual = &name[..name.iter().position(|&ch| ch == 0).unwrap_or(name.len())];
        let slot = if actual.iter().copied().eq(A.encode_utf16()) {
            &mut self.a
        } else if actual.iter().copied().eq(B.encode_utf16()) {
            &mut self.b
        } else {
            return Ok(());
        };
        if slot.replace(id).is_some() {
            Err(())
        } else {
            Ok(())
        }
    }
    fn pair(self, out: Self) -> Result<Option<Pair>, ()> {
        match (self.a, out.a, self.b, out.b) {
            (None, None, None, None) => Ok(None),
            (Some(i), Some(o), Some(j), Some(p)) => Ok(Some(((i, o), (j, p)))),
            _ => Err(()),
        }
    }
}

// Use one enumeration of each direction per check. Never retain device
// indices across checks: a hot-plug may have changed their meaning.
fn scan() -> Result<Option<Pair>, ()> {
    let mut ins = Direction::default();
    let mut outs = Direction::default();
    unsafe {
        for i in 0..midiInGetNumDevs() {
            let mut caps = MIDIINCAPSW::default();
            if midiInGetDevCapsW(i as usize, &mut caps, size_of::<MIDIINCAPSW>() as _) == 0 {
                ins.add(i, caps.szPname)?;
            }
        }
        for i in 0..midiOutGetNumDevs() {
            let mut caps = MIDIOUTCAPSW::default();
            if midiOutGetDevCapsW(i as usize, &mut caps, size_of::<MIDIOUTCAPSW>() as _) == 0 {
                outs.add(i, caps.szPname)?;
            }
        }
    }
    ins.pair(outs)
}
fn ready() -> bool {
    matches!(scan(), Ok(Some(_)))
}
pub fn setup() -> Answer {
    if ready() {
        Ok("READY".into())
    } else {
        Err("StudioMute A/B 端口尚未就绪，请在机架电脑上配置持久 MIDI 端口。".into())
    }
}

// Serialize the read/save sequence across setup processes and user sessions.
// Windows MIDI Services manages the durable pair independently of the app.
pub fn provision() -> Answer {
    use windows_sys::Win32::{Foundation::*, System::Threading::*};
    struct Lock(HANDLE);
    impl Drop for Lock {
        fn drop(&mut self) {
            unsafe {
                ReleaseMutex(self.0);
                CloseHandle(self.0);
            }
        }
    }
    let name: Vec<_> = r"Global\StudioMute.Midi.Provision.v1"
        .encode_utf16()
        .chain([0])
        .collect();
    let _lock = unsafe {
        let h = CreateMutexW(std::ptr::null(), 0, name.as_ptr());
        if h.is_null() {
            return Err(std::io::Error::last_os_error().to_string());
        }
        if !matches!(
            WaitForSingleObject(h, 10000),
            WAIT_OBJECT_0 | WAIT_ABANDONED
        ) {
            CloseHandle(h);
            return Err("其他进程正在配置 MIDI 端口，请稍后再试。".into());
        }
        Lock(h)
    };
    native::provision()?;
    for _ in 0..60 {
        if ready() {
            return Ok("READY".into());
        }
        sleep(Duration::from_millis(50));
    }
    Ok("RESTART_REQUIRED".into())
}

// The low bit is mute; higher bits carry a revision. A zero word means
// unknown. Do not infer an initial state from successful port creation.
static FEEDBACK: [AtomicU64; 8] = [const { AtomicU64::new(0) }; 8];
pub(crate) fn invalidate() {
    for f in &FEEDBACK {
        f.store(0, SeqCst);
    }
}
fn decode(data: usize) -> Option<(usize, u64)> {
    if data & !0x7f7fff != 0 {
        return None;
    }
    let note = (data >> 8) & 127;
    if !(16..=23).contains(&note) {
        return None;
    }
    match data & 255 {
        0x90 => Some((note - 16, u64::from((data >> 16) & 127 != 0))),
        0x80 => Some((note - 16, 0)),
        _ => None,
    }
}
unsafe extern "system" fn on_midi(_: HMIDIIN, msg: u32, _: usize, data: usize, _: usize) {
    // MIM_CLOSE / MIM_ERROR. A dropped update invalidates absolute actions.
    if matches!(msg, 0x3c2 | 0x3c5) {
        invalidate();
        return;
    }
    if msg == 0x3c3
        && let Some((index, bit)) = decode(data)
    {
        let _ =
            FEEDBACK[index].try_update(SeqCst, SeqCst, |v| Some((v & !1).wrapping_add(2) | bit));
    }
}
struct Input {
    handle: usize,
    ports: Pair,
    owner: (u32, String),
}
impl Drop for Input {
    fn drop(&mut self) {
        unsafe {
            midiInStop(self.handle as _);
            midiInClose(self.handle as _);
            invalidate();
        }
    }
}
static INPUT: Mutex<Option<Input>> = Mutex::new(None);
fn check(code: u32) -> Result<(), String> {
    if code == 0 {
        Ok(())
    } else {
        Err(format!("WinMM 错误 {code}，请检查 MIDI 端口"))
    }
}
fn state(value: u64) -> String {
    if value == 0 {
        "UNKNOWN"
    } else if value & 1 == 1 {
        "MUTED"
    } else {
        "LIVE"
    }
    .into()
}
fn needs_send(action: &str, old: u64) -> Result<bool, String> {
    match action {
        "status" => Ok(false),
        "toggle" => Ok(true),
        "mute" | "live" if old == 0 => Err("尚未收到通道静音反馈，已取消操作".into()),
        "mute" => Ok(old & 1 == 0),
        "live" => Ok(old & 1 != 0),
        _ => Err("无效 MIDI 操作".into()),
    }
}
// A controller refresh can repeat the previous lamp state while Studio One
// processes a press. A newer revision alone does not confirm a toggle.
fn feedback_after_press(previous: u64, current: u64) -> Option<String> {
    if previous == current || (current != 0 && previous != 0 && previous & 1 == current & 1) {
        None
    } else {
        Some(state(current))
    }
}
// Process32NextW supplies a fixed, NUL-terminated UTF-16 file name.
// Reject other executables without allocating a String per process.
fn is_studio_exe(name: &[u16]) -> bool {
    const EXE: &[u8] = b"Studio One.exe";
    name.get(EXE.len()) == Some(&0)
        && name
            .iter()
            .zip(EXE)
            .all(|(&ch, expected)| ch <= 127 && (ch as u8).eq_ignore_ascii_case(expected))
}
// CLI agents over SSH run in a different Windows session. A process ID is
// always required; the song title is additionally checked when accessible.
pub(crate) fn studio() -> Result<(u32, String), String> {
    use windows_sys::Win32::{
        Foundation::*, System::Diagnostics::ToolHelp::*, UI::WindowsAndMessaging::*,
    };
    unsafe extern "system" fn title(hwnd: HWND, param: LPARAM) -> i32 {
        unsafe {
            let data = &mut *(param as *mut (u32, String));
            let mut pid = 0;
            GetWindowThreadProcessId(hwnd, &mut pid);
            if pid == data.0 && IsWindowVisible(hwnd) != 0 {
                let mut buf = [0u16; 1024];
                let n = GetWindowTextW(hwnd, buf.as_mut_ptr(), 1024);
                let s = String::from_utf16_lossy(&buf[..n as usize]);
                if s.starts_with("Studio One - ") {
                    data.1 = s.trim_end_matches(['*', ' ']).to_owned();
                    return 0;
                }
            }
            1
        }
    }
    unsafe {
        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == INVALID_HANDLE_VALUE {
            return Err("无法检查 Studio One 进程".into());
        }
        let mut entry = PROCESSENTRY32W {
            dwSize: size_of::<PROCESSENTRY32W>() as u32,
            ..Default::default()
        };
        let mut valid = Process32FirstW(snap, &mut entry);
        let mut ids = Vec::new();
        while valid != 0 {
            if is_studio_exe(&entry.szExeFile) {
                ids.push(entry.th32ProcessID)
            }
            valid = Process32NextW(snap, &mut entry);
        }
        let complete = GetLastError() == ERROR_NO_MORE_FILES;
        CloseHandle(snap);
        if !complete {
            return Err("无法完整检查 Studio One 进程".into());
        }
        #[cfg(test)]
        {
            if !ids.is_empty() || valid != 0 {
                return Err("集成测试需要先关闭 Studio One".into());
            }
            ids.push(0);
        }
        if ids.is_empty() {
            return Err("Studio One 未运行，未发送控制指令".into());
        }
        if ids.len() != 1 {
            return Err("请只运行一个 Studio One 实例".into());
        }
        let mut data = (ids[0], String::new());
        EnumWindows(Some(title), (&mut data as *mut (u32, String)) as isize);
        Ok(data)
    }
}
pub fn control(track: u8, action: &str) -> Answer {
    if !(1..=8).contains(&track) {
        return Err("混音器通道必须在 1 到 8 之间".into());
    }
    let mut input = INPUT.lock().map_err(|e| e.to_string())?;
    let owner = studio().inspect_err(|_| *input = None)?;
    if input.as_ref().is_some_and(|p| p.owner != owner) {
        *input = None;
        return Err("机架已切换，状态已清除，请重新确认通道".into());
    }
    let Ok(Some(pair @ ((i, o), _))) = scan() else {
        *input = None;
        return Err("StudioMute A/B 端口不完整，请重新建立原生 MIDI 端口".into());
    };
    if input.as_ref().is_none_or(|p| p.ports != pair) {
        *input = None;
        unsafe {
            let mut h = null_mut();
            check(midiInOpen(
                &mut h,
                i,
                on_midi as *const () as usize,
                0,
                0x30000,
            ))?;
            let opened = Input {
                handle: h as usize,
                ports: pair,
                owner,
            };
            check(midiInStart(h))?;
            *input = Some(opened);
        }
    }
    let f = &FEEDBACK[track as usize - 1];
    let old = f.load(SeqCst);
    if !needs_send(action, old)? {
        return Ok(state(old));
    }
    let press = 0x90 | ((track as u32 + 15) << 8);
    unsafe {
        let mut out = null_mut();
        check(midiOutOpen(&mut out, o, 0, 0, 0)).inspect_err(|_| *input = None)?;
        // Opening the port can block while the host changes the channel.
        // Never turn a now-satisfied absolute request into a second toggle.
        if f.load(SeqCst) != old {
            midiOutClose(out);
            return Err("通道反馈已更新，请确认状态后重试".into());
        }
        let result = check(midiOutShortMsg(out, press | 0x7f0000));
        sleep(Duration::from_millis(45));
        let release = check(midiOutShortMsg(out, press));
        midiOutClose(out);
        if let Err(e) = result.and(release) {
            *input = None;
            return Err(e);
        }
    }
    let deadline = Instant::now() + Duration::from_millis(650);
    loop {
        let now = f.load(SeqCst);
        if let Some(confirmed) = feedback_after_press(old, now) {
            return Ok(confirmed);
        }
        if Instant::now() >= deadline {
            // Clear also an unconfirmed repeated lamp, but not a later update.
            let _ = f.compare_exchange(now, 0, SeqCst, SeqCst);
            return Ok("UNKNOWN".into());
        }
        sleep(Duration::from_millis(5));
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn repeated_lamp_does_not_confirm_a_press() {
        assert_eq!(feedback_after_press(0, 0), None);
        assert_eq!(feedback_after_press(2, 4), None);
        assert_eq!(feedback_after_press(3, 5), None);
        for (old, new, expected) in [
            (0, 2, "LIVE"),
            (0, 3, "MUTED"),
            (2, 7, "MUTED"),
            (3, 6, "LIVE"),
            (3, 0, "UNKNOWN"),
        ] {
            assert_eq!(feedback_after_press(old, new).as_deref(), Some(expected));
        }
    }
    #[test]
    fn exact_process_name_without_allocating() {
        for (n, expected) in [
            ("studio ONE.EXE\0after", true),
            ("Studio One.exe2\0", false),
            ("Studio One\0", false),
            ("Studio One.exe", false),
            ("œtudio One.exe\0", false),
        ] {
            assert_eq!(
                is_studio_exe(&n.encode_utf16().collect::<Vec<_>>()),
                expected
            );
        }
    }
    #[test]
    fn single_pass_pair_requires_unique_complete_directions() {
        fn name(text: &str) -> [u16; 32] {
            let mut result = [0; 32];
            for (slot, ch) in result.iter_mut().zip(text.encode_utf16()) {
                *slot = ch;
            }
            result
        }
        let mut input = Direction::default();
        input.add(0, name("StudioMute A (2)")).unwrap();
        assert_eq!(input.pair(Direction::default()), Ok(None));
        let mut input = Direction::default();
        input.add(3, name(B)).unwrap();
        assert_eq!(input.pair(Direction::default()), Err(()));
        let mut output = Direction::default();
        output.add(0, name(A)).unwrap();
        assert_eq!(output.add(5, name(A)), Err(()));
        let mut input = Direction::default();
        let mut output = Direction::default();
        input.add(5, name(B)).unwrap();
        input.add(3, name(A)).unwrap();
        output.add(9, name(A)).unwrap();
        output.add(2, name(B)).unwrap();
        assert_eq!(input.pair(output), Ok(Some(((3, 9), (5, 2)))));
    }
    #[test]
    fn match_feedback() {
        assert_eq!(decode(0x7f1190), Some((1, 1)));
        assert_eq!(decode(0x001790), Some((7, 0)));
        assert_eq!(decode(0x7f1890), None);
        assert_eq!(decode(0x7f1191), None);
        assert_eq!(decode(0x7f9190), None);
        assert_eq!(decode(0xff1190), None);
    }
    #[test]
    fn absolute_actions_are_guarded() {
        for action in ["mute", "live"] {
            assert!(needs_send(action, 0).is_err());
        }
        assert!(!needs_send("mute", 3).unwrap());
        assert!(!needs_send("live", 2).unwrap());
    }
}

#[cfg(test)]
mod integration {
    use super::*;
    static SENT: AtomicU64 = AtomicU64::new(0);
    unsafe extern "system" fn emulate(_: HMIDIIN, msg: u32, _: usize, data: usize, _: usize) {
        if msg == 0x3c3 && data == 0x7f1190 {
            SENT.fetch_add(1, SeqCst);
        }
    }
    /// Run only on a test machine with Studio One closed.
    #[test]
    #[ignore = "requires provisioned Windows MIDI Services ports and sends channel 2 control messages"]
    fn native_round_trip() {
        studio().expect("run only with Studio One closed");
        assert_eq!(setup().unwrap(), "READY");
        let (_, (i, o)) = scan().unwrap().unwrap();
        unsafe {
            let mut h = null_mut();
            check(midiInOpen(
                &mut h,
                i,
                emulate as *const () as usize,
                0,
                0x30000,
            ))
            .unwrap();
            check(midiInStart(h)).unwrap();
            let worker = std::thread::spawn(move || {
                let mut out = null_mut();
                check(midiOutOpen(&mut out, o, 0, 0, 0)).unwrap();
                for (n, value) in [(1, 0x7f1190), (2, 0x001190)] {
                    let end = Instant::now() + Duration::from_secs(2);
                    while SENT.load(SeqCst) < n {
                        assert!(Instant::now() < end);
                        sleep(Duration::from_millis(2));
                    }
                    check(midiOutShortMsg(out, value)).unwrap();
                }
                midiOutClose(out);
            });
            assert_eq!(control(2, "toggle").unwrap(), "MUTED");
            assert_eq!(control(2, "mute").unwrap(), "MUTED");
            assert_eq!(control(2, "live").unwrap(), "LIVE");
            worker.join().unwrap();
            midiInStop(h);
            midiInClose(h);
            assert_eq!(SENT.load(SeqCst), 2);
        }
    }
}
