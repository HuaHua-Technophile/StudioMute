//! Preview requests cross the authenticated local pipe, never WM_COPYDATA.
//! No HWND or GDI ownership leaves the resident's message thread.
use super::*;
use windows_sys::Win32::System::Threading::{
    GetCurrentThreadId, OpenProcess, PROCESS_SYNCHRONIZE, WaitForSingleObject,
};

pub(super) const MESSAGE: u32 = WM_APP + 18;
const WAIT: Duration = Duration::from_millis(600);
const TTL: Duration = Duration::from_secs(5);

#[derive(Debug)]
pub(super) struct Request {
    operation: String,
    token: String,
    owner: Option<u32>,
    rules: Vec<Config>,
}

impl Request {
    pub(super) fn is_probe(&self) -> bool {
        self.operation == "preview-state"
    }
    fn parse(mut payload: Value, owner: Option<u32>) -> Result<Self, String> {
        let fields = payload.as_object_mut().ok_or("无效预览请求")?;
        let operation = fields
            .remove("op")
            .and_then(|v| v.as_str().map(String::from))
            .ok_or("缺少预览操作")?;
        let token = fields
            .remove("token")
            .and_then(|v| v.as_str().map(String::from))
            .ok_or("缺少预览标识")?;
        if token.len() != 32 || !token.bytes().all(|v| v.is_ascii_hexdigit()) {
            return Err("预览标识无效".into());
        }
        let rules = match operation.as_str() {
            "preview-stop" | "preview-state" => vec![],
            "preview" | "preview-update" => {
                let c = config_packet(fields.remove("rule").ok_or("缺少预览绑定")?, true)?;
                c.validate()?;
                c.bindings()
            }
            _ => return Err("预览操作无效".into()),
        };
        if !fields.is_empty() {
            return Err("无效预览参数".into());
        }
        Ok(Self {
            operation,
            token,
            owner,
            rules,
        })
    }
}

pub(crate) struct Sender {
    thread_id: u32,
    slot: Slot,
}
pub(super) struct Pending {
    request: Request,
    deadline: Instant,
    reply: mpsc::Sender<Answer>,
}

// A modal menu can consume a thread notification. The IPC server is
// single-threaded, so when a client times out it can safely withdraw the
// outstanding request rather than leaving a full channel forever.
type Slot = Arc<std::sync::Mutex<Option<Pending>>>;
pub(super) struct Receiver(Slot);
pub(super) fn channel() -> (Sender, Receiver) {
    let slot = Slot::default();
    (
        Sender {
            thread_id: unsafe { GetCurrentThreadId() },
            slot: slot.clone(),
        },
        Receiver(slot),
    )
}
impl Receiver {
    pub(super) fn take(&self) -> Option<Pending> {
        self.0.lock().ok()?.take()
    }
}

impl Sender {
    pub(crate) fn submit(&self, v: Value, owner: Option<u32>) -> Answer {
        let request = Request::parse(v, owner)?;
        let (reply, rx) = mpsc::channel();
        let deadline = Instant::now() + WAIT;
        *self.slot.lock().map_err(|_| "预览不可用")? = Some(Pending {
            request,
            deadline,
            reply,
        });
        let posted = unsafe { PostThreadMessageW(self.thread_id, MESSAGE, 0, 0) } != 0;
        if posted && let Ok(answer) = rx.recv_timeout(WAIT + Duration::from_millis(200)) {
            return answer;
        }
        self.slot.lock().map_err(|_| "预览不可用")?.take();
        Err("浮窗响应超时，请重试".into())
    }
}

impl Pending {
    pub(super) fn apply(self, view: &mut overlay::Overlays, rules: &[Config], now: Instant) {
        let answer = if now > self.deadline {
            Err("预览请求已过期".into())
        } else {
            view.preview(self.request, rules, now)
        };
        let _ = self.reply.send(answer);
    }
}

// The generation is attached only to this preview. A deferred repaint cannot
// apply a previous owner's drag to a new preview, even when HWNDs are reused.
type DroppedPosition = (Vec<usize>, String, i32, i32);

#[derive(Default)]
pub(super) struct DragSink {
    receipt: Option<PathBuf>,
    pending: std::cell::RefCell<Option<DroppedPosition>>,
}

impl DragSink {
    fn new(request: &Request) -> Self {
        let receipt = request.owner.and_then(|_| path().ok()).map(|p| {
            // Request::parse restricts tokens to 32 ASCII hex digits.
            p.with_file_name(format!("preview-{}.json", request.token))
        });
        Self {
            receipt,
            ..Self::default()
        }
    }

    pub(super) fn record(&self, ids: Vec<usize>, screen: String, x: i32, y: i32) {
        if ids.contains(&0)
            && let Some(file) = &self.receipt
        {
            let data = json!({"screen":screen,"position":"top-left","x":x,"y":y}).to_string();
            if file
                .parent()
                .is_none_or(|dir| fs::create_dir_all(dir).is_err())
                || replace_config(file, data.as_bytes()).is_err()
            {
                diagnostic("preview position write failed");
            }
        }
        *self.pending.borrow_mut() = Some((ids, screen, x, y));
    }
}
pub(super) struct Session {
    pub(super) drag: std::rc::Rc<DragSink>,
    token: String,
    owner: Option<u32>,
    process: HANDLE,
    expires: Instant,
    pub(super) rules: Vec<Config>,
}

impl Drop for Session {
    fn drop(&mut self) {
        if !self.process.is_null() {
            unsafe {
                // Leave a valid receipt for the settings process on normal
                // expiry and cancellation. A dead owner cannot consume it.
                if WaitForSingleObject(self.process, 0) == WAIT_OBJECT_0
                    && let Some(file) = &self.drag.receipt
                {
                    let _ = fs::remove_file(file);
                    let _ = fs::remove_file(file.with_extension("json.read"));
                }
                CloseHandle(self.process);
            }
        }
    }
}
impl Session {
    pub(super) fn apply_drag(&mut self) -> bool {
        let Some((ids, screen, x, y)) = self.drag.pending.borrow_mut().take() else {
            return false;
        };
        for i in ids {
            if let Some(rule) = self.rules.get_mut(i) {
                rule.position = "top-left".into();
                rule.screen = screen.clone();
                rule.x = x;
                rule.y = y;
            }
        }
        true
    }
    pub(super) fn expired(&self, now: Instant) -> bool {
        now >= self.expires
            || (!self.process.is_null()
                && unsafe { WaitForSingleObject(self.process, 0) } != WAIT_TIMEOUT)
    }
    pub(super) fn suppresses(&self, c: &Config) -> bool {
        !c.id.is_empty() && self.rules.iter().any(|r| r.id == c.id)
    }
    pub(super) fn probe(&self, request: &Request, now: Instant) -> bool {
        self.owner == request.owner && self.token == request.token && !self.expired(now)
    }
    pub(super) fn change(active: &mut Option<Self>, request: Request, now: Instant) -> Answer {
        let owns = active.as_ref().is_some_and(|p| p.probe(&request, now));
        if request.operation == "preview-state" {
            return Ok(if owns { "PREVIEW" } else { "STOPPED" }.into());
        }
        if request.operation == "preview-stop" {
            if owns {
                *active = None
            }
            return Ok("STOPPED".into());
        }
        if request.operation == "preview-update" && !owns {
            return Err("预览已结束".into());
        }
        let process = if let Some(pid) = request.owner {
            let h = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, 0, pid) };
            if h.is_null() {
                return Err("设置窗口已关闭".into());
            }
            h
        } else {
            null_mut()
        };
        let drag = if owns {
            active.as_ref().unwrap().drag.clone()
        } else {
            std::rc::Rc::new(DragSink::new(&request))
        };
        let next = Self {
            drag,
            token: request.token,
            owner: request.owner,
            process,
            expires: now + TTL,
            rules: request.rules,
        };
        if next.expired(now) {
            return Err("设置窗口已关闭".into());
        }
        *active = Some(next);
        Ok("PREVIEW".into())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn req(op: &str, n: u32) -> Request {
        let mut v = json!({"op":op,"token":format!("{n:032x}")});
        if matches!(op, "preview" | "preview-update") {
            v["rule"] = json!({"id":n.to_string(),"host":"local","track":2})
        }
        Request::parse(v, None).unwrap()
    }
    #[test]
    fn primary_drag_only_and_atomic_position_receipt() {
        let dir = std::env::temp_dir().join(format!(
            "studiomute-preview-test-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir(&dir).unwrap();
        let file = dir.join("preview-0123456789abcdef0123456789abcdef.json");
        let sink = DragSink {
            receipt: Some(file.clone()),
            ..Default::default()
        };
        sink.record(vec![1], "wrong".into(), 2, 3);
        assert!(!file.exists());
        sink.record(vec![0, 2], "mouse".into(), 40, 50);
        sink.record(vec![0], "all".into(), 0, 8192);
        assert_eq!(
            serde_json::from_slice::<Value>(&fs::read(&file).unwrap()).unwrap(),
            json!({"screen":"all","position":"top-left","x":0,"y":8192})
        );
        fs::remove_file(file).unwrap();
        fs::remove_dir(dir).unwrap();
    }
    #[test]
    fn drag_generation_is_private_and_survives_same_owner_updates() {
        let now = Instant::now();
        let mut active = None;
        Session::change(&mut active, req("preview", 1), now).unwrap();
        let sink = active.as_ref().unwrap().drag.clone();
        assert!(sink.receipt.is_none());
        sink.record(vec![0], "mouse".into(), 310, 59);
        Session::change(&mut active, req("preview-update", 1), now).unwrap();
        let p = active.as_mut().unwrap();
        assert!(p.apply_drag());
        assert!(!p.apply_drag());
        let c = &p.rules[0];
        assert_eq!(
            (c.screen.as_str(), c.position.as_str(), c.x, c.y),
            ("mouse", "top-left", 310, 59)
        );
        Session::change(&mut active, req("preview", 2), now).unwrap();
        sink.record(vec![0], "all".into(), 100, 200);
        assert!(!active.as_mut().unwrap().apply_drag());
    }
    #[test]
    fn replace_extend_cancel_and_expire() {
        let now = Instant::now();
        let mut active = None;
        Session::change(&mut active, req("preview", 1), now).unwrap();
        let rule = Config {
            id: "1".to_owned(),
            ..Config::default()
        };
        assert!(active.as_ref().unwrap().suppresses(&rule));
        assert!(!active.as_ref().unwrap().suppresses(&Config::default()));
        Session::change(&mut active, req("preview", 2), now).unwrap();
        assert!(!active.as_ref().unwrap().suppresses(&rule));
        assert!(Session::change(&mut active, req("preview-update", 1), now).is_err());
        Session::change(&mut active, req("preview-stop", 1), now).unwrap();
        assert!(active.is_some());
        Session::change(
            &mut active,
            req("preview-update", 2),
            now + Duration::from_secs(4),
        )
        .unwrap();
        assert!(!active.as_ref().unwrap().expired(now + TTL));
        assert!(
            Session::change(
                &mut active,
                req("preview-update", 2),
                now + Duration::from_secs(9)
            )
            .is_err()
        );
        Session::change(&mut active, req("preview-stop", 2), now + TTL).unwrap();
        assert!(active.is_none());
    }
    #[test]
    fn preview_state_is_scoped_and_cannot_extend_lease() {
        let now = Instant::now();
        let mut active = None;
        Session::change(&mut active, req("preview", 1), now).unwrap();
        for (n, at, want) in [(1, 4, "PREVIEW"), (2, 4, "STOPPED"), (1, 5, "STOPPED")] {
            assert_eq!(
                Session::change(
                    &mut active,
                    req("preview-state", n),
                    now + Duration::from_secs(at)
                )
                .unwrap(),
                want
            );
        }
        let mut different = req("preview-stop", 1);
        different.owner = Some(1234);
        Session::change(&mut active, different, now).unwrap();
        assert!(active.is_some());
    }
    #[test]
    fn invalid_payloads_cannot_take_over() {
        let token = "00000000000000000000000000000000";
        for v in [
            json!({"op":"preview","token":"short","rule":{"host":"local","track":2}}),
            json!({"op":"preview","token":token,"rule":{"host":"local","track":9}}),
            json!({"op":"preview","token":token,"rule":{"track":1}}),
            json!({"op":"preview-stop","token":token,"action":"mute"}),
        ] {
            assert!(Request::parse(v, None).is_err())
        }
    }
}
