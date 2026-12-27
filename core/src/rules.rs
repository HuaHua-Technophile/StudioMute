//! Rule evaluation. Only confirmed MIDI feedback authorizes an absolute change.
use super::*;
use std::{
    collections::HashMap,
    sync::{Arc, LazyLock, Mutex},
    time::{Duration, Instant},
};

type Gate = Arc<Mutex<()>>;
// Leave room for the SSH reply (7 seconds) within the IPC deadline (12 seconds).
const COMMAND_WAIT: Duration = Duration::from_secs(4);
pub(crate) const BUSY: &str = "设备正在处理另一条指令，请重试";
static GATES: LazyLock<Mutex<HashMap<String, Gate>>> = LazyLock::new(Default::default);
struct Feedback {
    host: String,
    mask: u16,
    value: String,
    when: Instant,
}
static STATES: LazyLock<Mutex<HashMap<String, Feedback>>> = LazyLock::new(Default::default);
struct Snapshot {
    host: String,
    targets: Vec<u8>,
    before: Vec<bool>,
    expected: Vec<bool>,
}
impl Snapshot {
    fn overlaps(&self, host: &str, targets: &[u8]) -> bool {
        self.host.eq_ignore_ascii_case(host) && targets.iter().any(|t| self.targets.contains(t))
    }
}
static HELD: LazyLock<Mutex<HashMap<String, Snapshot>>> = LazyLock::new(Default::default);
fn key(c: &Config) -> String {
    json!([
        c.host,
        c.id,
        c.song,
        c.track,
        c.tracks,
        c.group,
        c.track_id,
        c.track_ids
    ])
    .to_string()
}
fn channels(c: &Config) -> u16 {
    std::iter::once(&c.track)
        .chain(&c.tracks)
        .fold(0, |mask, &n| mask | (1u16 << n))
}
pub(crate) fn cache_state(c: &Config, s: &str) {
    remember(c, s, false);
}
fn contradicts(old: &Feedback, mask: u16, value: &str) -> bool {
    // Caller already checked that at least one physical channel overlaps.
    // MIXED says nothing about an individual member. It only contradicts
    // a uniform observation which covers the entire mixed group.
    match (old.value.as_str(), value) {
        ("LIVE", "MUTED") | ("MUTED", "LIVE") => true,
        ("MIXED", "LIVE" | "MUTED") => old.mask & mask == old.mask,
        ("LIVE" | "MUTED", "MIXED") => old.mask & mask == mask,
        _ => false,
    }
}
fn remember(c: &Config, s: &str, changed: bool) {
    let mut states = STATES.lock().unwrap_or_else(|e| e.into_inner());
    let mask = channels(c);
    if changed || matches!(s, "MUTED" | "LIVE" | "MIXED") {
        // A command invalidates all overlapping summaries. Polls can also
        // observe manual edits in Studio One: invalidate contradictions only,
        // not every other rule on every poll. Never infer a new group state.
        states.retain(|_, v| {
            v.mask & mask == 0
                || !v.host.eq_ignore_ascii_case(&c.host)
                || (!changed && !contradicts(v, mask, s))
        });
    }
    if states.len() > 128 {
        states.retain(|_, v| v.when.elapsed().as_secs() < 10)
    }
    states.insert(
        key(c),
        Feedback {
            host: c.host.clone(),
            mask,
            value: s.to_owned(),
            when: Instant::now(),
        },
    );
}
pub(crate) fn cached_state(c: &Config) -> String {
    if !c.enabled {
        return "DISABLED".into();
    }
    STATES
        .lock()
        .ok()
        .and_then(|m| {
            m.get(&key(c))
                .filter(|v| v.when.elapsed() < Duration::from_secs(3))
                .map(|v| v.value.clone())
        })
        .unwrap_or_else(|| "UNKNOWN".into())
}
fn request(c: &Config, t: u8, op: &str) -> Answer {
    remote::bound_control(c, t, op)
}
fn read_all(c: &Config, targets: &[u8]) -> Result<Vec<bool>, String> {
    targets
        .iter()
        .map(|&n| match request(c, n, "status")?.as_str() {
            "MUTED" => Ok(true),
            "LIVE" => Ok(false),
            _ => Err(format!(
                "通道 {n:02} 尚无实时反馈。请先在机架中确认该通道的静音状态。"
            )),
        })
        .collect()
}
fn summary(bits: &[bool]) -> String {
    if bits.iter().all(|&m| m) {
        "MUTED"
    } else if bits.iter().all(|&m| !m) {
        "LIVE"
    } else {
        "MIXED"
    }
    .into()
}
// true = muted. Muting the previous route must precede unmuting a new route.
fn plan(op: &str, exclusive: bool, before: &[bool]) -> Result<Vec<bool>, String> {
    let mut after = before.to_vec();
    match op {
        "mute" | "holdMute" => after.fill(true),
        "live" | "holdLive" => {
            after.fill(exclusive);
            after[0] = false
        }
        "toggle" if exclusive => {
            let next = before
                .iter()
                .position(|m| !*m)
                .map(|i| (i + 1) % before.len())
                .unwrap_or(0);
            after.fill(true);
            after[next] = false;
        }
        "toggle" => after.fill(!before.iter().all(|&m| m)),
        _ => return Err("无效动作".into()),
    }
    Ok(after)
}
fn change<F: FnMut(u8, &str) -> Answer>(
    tracks: &[u8],
    before: &[bool],
    after: &[bool],
    mut send: F,
) -> Answer {
    for desired in [true, false] {
        for ((&n, &current), &next) in tracks.iter().zip(before).zip(after) {
            if current == next || next != desired {
                continue;
            }
            let (op, expected) = if next {
                ("mute", "MUTED")
            } else {
                ("live", "LIVE")
            };
            if send(n, op)? != expected {
                return Err(format!("通道 {n:02} 未确认，后续操作已停止。请核对机架。"));
            }
        }
    }
    Ok(summary(after))
}
fn acquire(gate: &Mutex<()>, timeout: Duration) -> Result<std::sync::MutexGuard<'_, ()>, String> {
    let start = Instant::now();
    loop {
        if let Ok(guard) = gate.try_lock() {
            return Ok(guard);
        }
        if start.elapsed() >= timeout {
            return Err(BUSY.into());
        }
        std::thread::sleep(Duration::from_millis(3))
    }
}
// Never open another route on a failed hold. Compensate only channels which
// were muted before this gesture and are still positively confirmed live.
fn close_opened<F: FnMut(u8, &str) -> Answer>(
    tracks: &[u8],
    before: &[bool],
    expected: &[bool],
    mut send: F,
) {
    for ((&n, &was_muted), &wanted_mute) in tracks.iter().zip(before).zip(expected) {
        if was_muted && !wanted_mute && send(n, "status").as_deref() == Ok("LIVE") {
            let _ = send(n, "mute");
        }
    }
}
fn hold_change<F: FnMut(u8, &str) -> Answer>(
    tracks: &[u8],
    before: &[bool],
    expected: &[bool],
    still_held: &dyn Fn() -> bool,
    mut send: F,
) -> Answer {
    let mut touched = Vec::new();
    let result = change(tracks, before, expected, |n, op| {
        if op == "live" {
            if !still_held() {
                return Err("按键已释放，已取消开启".into());
            }
            touched.push(n)
        }
        send(n, op)
    });
    if result.is_err() {
        let wanted: Vec<_> = tracks.iter().map(|n| !touched.contains(n)).collect();
        close_opened(tracks, before, &wanted, send);
    }
    result
}
fn execute(c: &Config, op: &str, still_held: &dyn Fn() -> bool) -> Answer {
    c.validate_target()?;
    if !matches!(
        op,
        "mute"
            | "live"
            | "toggle"
            | "status"
            | "holdMute"
            | "holdLive"
            | "release"
            | "releaseMuted"
    ) {
        return Err("不支持的动作".into());
    }
    if !c.enabled {
        return Ok("DISABLED".into());
    }
    c.require_bound()?;
    let gate = GATES
        .lock()
        .map_err(err)?
        .entry(c.host.to_ascii_lowercase())
        .or_default()
        .clone();
    // A periodic feedback poll must not drop a concurrent user command. Bound
    // the wait before sending. A command already sent is never replayed.
    let _guard = if matches!(op, "release" | "releaseMuted") {
        gate.lock().map_err(err)?
    } else {
        let limit = if op == "status" {
            Duration::from_millis(650)
        } else {
            COMMAND_WAIT
        };
        acquire(&gate, limit)?
    };
    // Publish before unlocking: a slow poll must not overwrite the result
    // of a later user command once that command has acquired this gate.
    let result = execute_locked(c, op, still_held);
    remember(c, result.as_deref().unwrap_or("UNKNOWN"), op != "status");
    result
}
fn execute_locked(c: &Config, op: &str, still_held: &dyn Fn() -> bool) -> Answer {
    if matches!(op, "holdLive" | "holdMute") && !still_held() {
        return Err("按键已释放，已取消按住操作".into());
    }
    let targets: Vec<_> = std::iter::once(c.track)
        .chain(c.tracks.iter().copied())
        .collect();
    let id = key(c);
    // A dedicated mute key takes priority over restoring a hold snapshot.
    // Clear the snapshot under the same host lock as the absolute mute.
    let op = if op == "releaseMuted" {
        HELD.lock().map_err(err)?.remove(&id);
        "mute"
    } else {
        op
    };
    if op == "release" {
        let prior = HELD.lock().map_err(err)?.remove(&id);
        if let Some(prior) = prior {
            let now = read_all(c, &targets).inspect_err(|_| {
                close_opened(&targets, &prior.before, &prior.expected, |n, a| {
                    request(c, n, a)
                })
            })?;
            if now != prior.expected {
                close_opened(&targets, &prior.before, &prior.expected, |n, a| {
                    request(c, n, a)
                });
                return Err("按住期间通道已变化，已取消自动恢复".into());
            }
            return change(&targets, &now, &prior.before, |n, a| request(c, n, a)).inspect_err(
                |_| {
                    close_opened(&targets, &prior.before, &prior.expected, |n, a| {
                        request(c, n, a)
                    })
                },
            );
        }
    }
    // Reservations are for physical strips, not just rule IDs. Otherwise a
    // second rule could unmute a microphone while the mute key is held.
    // An explicit mute always remains possible. Cancel the old snapshot so
    // releasing a hold cannot undo a later explicit mute.
    if !matches!(op, "status" | "release") {
        let mut held = HELD.lock().map_err(err)?;
        if op == "mute" {
            for snapshot in held.values_mut().filter(|s| s.overlaps(&c.host, &targets)) {
                for (i, n) in snapshot.targets.iter().enumerate() {
                    if targets.contains(n) {
                        snapshot.before[i] = true;
                    }
                }
            }
        } else if held.values().any(|s| s.overlaps(&c.host, &targets)) {
            return Err("目标通道已有按住操作，请先松开原按键".into());
        }
    }
    let op = if op == "release" { "status" } else { op };
    if targets.len() == 1 && !matches!(op, "holdMute" | "holdLive") {
        return request(c, c.track, op);
    }
    let before = read_all(c, &targets)?;
    if op == "status" {
        return Ok(summary(&before));
    }
    let expected = plan(op, c.group == "exclusive", &before)?;
    if op == "holdMute" && !still_held() {
        return Err("按键已释放，已取消按住操作".into());
    }
    let r = if op == "holdLive" {
        hold_change(&targets, &before, &expected, still_held, |n, a| {
            request(c, n, a)
        })?
    } else {
        change(&targets, &before, &expected, |n, a| request(c, n, a))?
    };
    if matches!(op, "holdMute" | "holdLive") {
        HELD.lock().map_err(err)?.insert(
            id,
            Snapshot {
                host: c.host.clone(),
                targets,
                before,
                expected,
            },
        );
    }
    Ok(r)
}
pub(crate) fn action(c: &Config, op: &str) -> Answer {
    dispatch(c, op, &|| true)
}
pub(crate) fn action_while_held(c: &Config, op: &str, still_held: impl Fn() -> bool) -> Answer {
    dispatch(c, op, &still_held)
}
fn dispatch(c: &Config, op: &str, still_held: &dyn Fn() -> bool) -> Answer {
    let r = execute(c, op, still_held);
    if let Err(ref cause) = r
        && op != "status"
    {
        diagnostic(&format!(
            "{} failed: {}",
            op,
            if cause.contains("设备正在处理") {
                "device busy"
            } else if cause.contains("反馈") {
                "feedback missing"
            } else {
                "check binding or link"
            }
        ));
    }
    r
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn manual_feedback_invalidates_conflicts_not_consistent_polls() {
        let one = Config {
            host: "ManualEdit".into(),
            track: 4,
            ..Config::default()
        };
        let group = Config {
            host: "manualedit".into(),
            tracks: vec![5],
            ..one.clone()
        };
        let separate = Config {
            track: 6,
            ..one.clone()
        };
        let other = Config {
            host: "OtherManual".into(),
            ..one.clone()
        };
        for c in [&group, &separate, &other, &one] {
            cache_state(c, "MUTED");
        }
        assert_eq!(cached_state(&group), "MUTED");
        cache_state(&one, "LIVE");
        assert_eq!(cached_state(&group), "UNKNOWN");
        assert_eq!(cached_state(&separate), "MUTED");
        assert_eq!(cached_state(&other), "MUTED");
        cache_state(&group, "MIXED");
        assert_eq!(cached_state(&one), "LIVE");
        cache_state(&one, "MUTED");
        assert_eq!(cached_state(&group), "MIXED");
        cache_state(&group, "LIVE");
        assert_eq!(cached_state(&one), "UNKNOWN");
    }
    #[test]
    fn changed_secondary_cannot_inherit_feedback_or_hold_key() {
        let a = Config {
            host: "cache-uid-test".into(),
            track_id: "A".into(),
            song: "Mix".into(),
            tracks: vec![3],
            track_ids: vec!["B".into()],
            ..Config::default()
        };
        let mut b = a.clone();
        b.track_ids[0] = "C".into();
        cache_state(&a, "MUTED");
        assert!(!a.same_target(&b));
        assert_ne!(key(&a), key(&b));
        assert_eq!(cached_state(&b), "UNKNOWN");
    }
    #[test]
    fn mixed_conflicts_only_when_uniform_group_covers_all_members() {
        let pair = Config {
            host: "MixedPoll".into(),
            track: 1,
            tracks: vec![2],
            ..Config::default()
        };
        let larger = Config {
            tracks: vec![2, 3],
            ..pair.clone()
        };
        let partial = Config {
            tracks: vec![3],
            ..pair.clone()
        };
        cache_state(&pair, "MIXED");
        cache_state(&partial, "MUTED");
        assert_eq!(cached_state(&pair), "MIXED");
        cache_state(&larger, "MUTED");
        assert_eq!(cached_state(&pair), "UNKNOWN");
        cache_state(&pair, "MIXED");
        assert_eq!(cached_state(&larger), "UNKNOWN");
        assert_eq!(cached_state(&partial), "MUTED");
    }
    #[test]
    fn command_invalidates_overlapping_summaries_only_on_its_host() {
        let one = Config {
            host: "StudioCache".into(),
            track: 8,
            ..Config::default()
        };
        let group = Config {
            host: "studiocache".into(),
            track: 2,
            tracks: vec![8],
            ..one.clone()
        };
        let other = Config {
            host: "OtherCache".into(),
            ..group.clone()
        };
        let separate = Config {
            track: 2,
            ..one.clone()
        };
        for c in [&group, &other, &separate] {
            cache_state(c, "MUTED");
        }
        cache_state(&one, "MUTED");
        assert_eq!(cached_state(&group), "MUTED");
        remember(&one, "LIVE", true);
        assert_eq!(cached_state(&one), "LIVE");
        assert_eq!(cached_state(&group), "UNKNOWN");
        assert_eq!(cached_state(&other), "MUTED");
        assert_eq!(cached_state(&separate), "MUTED");
        remember(&group, "UNKNOWN", true);
        assert_eq!(cached_state(&one), "UNKNOWN");
        assert_eq!(cached_state(&separate), "UNKNOWN");
    }
    #[test]
    fn overlapping_rules_share_the_hold_reservation() {
        let guard = Snapshot {
            host: "studio".into(),
            targets: vec![1, 4],
            before: vec![false, true],
            expected: vec![true, true],
        };
        assert!(guard.overlaps("Studio", &[4, 5]));
        assert!(!guard.overlaps("Studio", &[5, 6]));
        assert!(!guard.overlaps("other", &[1, 4]));
    }
    #[test]
    fn concurrent_input_waits_for_poll_without_replay() {
        let gate = Arc::new(Mutex::new(()));
        let lock = gate.lock().unwrap();
        assert!(acquire(&gate, Duration::from_millis(8)).is_err());
        let clone = gate.clone();
        let f = std::thread::spawn(move || acquire(&clone, COMMAND_WAIT).is_ok());
        std::thread::sleep(Duration::from_millis(500));
        drop(lock);
        assert!(f.join().unwrap())
    }
    #[test]
    fn released_before_open_sends_nothing() {
        assert!(
            hold_change(&[2], &[true], &[false], &|| false, |_, _| panic!(
                "delayed command"
            ))
            .is_err()
        );
    }
    #[test]
    fn interrupted_talk_closes_only_confirmed_new_routes() {
        let mut closed = vec![];
        let result = hold_change(
            &[1, 2, 3, 4],
            &[false, true, true, true],
            &[false, false, false, false],
            &|| true,
            |t, op| match (t, op) {
                (2, "live" | "status") => Ok("LIVE".into()),
                (3, "live") => Err("disconnected".into()),
                (3, "status") => Ok("UNKNOWN".into()),
                (_, "mute") => {
                    closed.push(t);
                    Ok("MUTED".into())
                }
                _ => panic!("unexpected command"),
            },
        );
        assert!(result.is_err());
        assert_eq!(closed, [2]);
    }
    #[test]
    fn exclusive_mutes_first() {
        let before = [true, false];
        let after = plan("toggle", true, &before).unwrap();
        assert_eq!(after, [false, true]);
        let mut trace = vec![];
        assert_eq!(
            change(&[1, 2], &before, &after, |n, a| {
                trace.push(n);
                Ok(if a == "mute" { "MUTED" } else { "LIVE" }.into())
            })
            .unwrap(),
            "MIXED"
        );
        assert_eq!(trace, [2, 1]);
    }
    #[test]
    fn fail_closed() {
        let mut sent = vec![];
        let r = change(&[1, 2], &[true, false], &[false, true], |n, _| {
            sent.push(n);
            Ok("UNKNOWN".into())
        });
        assert!(r.is_err());
        assert_eq!(sent, [2]);
    }
    #[test]
    fn linked_toggle() {
        assert_eq!(plan("toggle", false, &[true, false]).unwrap(), [true, true]);
        assert_eq!(
            plan("toggle", false, &[true, true]).unwrap(),
            [false, false]
        );
    }
    #[test]
    fn preserved_defaults() {
        let c: Config = serde_json::from_str(r#"{"track":2,"toggleKey":"Ctrl+Alt+F9"}"#).unwrap();
        assert!(c.enabled);
        assert_eq!(c.bindings().len(), 1);
        assert!(c.validate().is_ok());
        let c = Config {
            tracks: vec![1, 2],
            ..c
        };
        assert!(c.validate().is_err());
    }
    #[test]
    fn reject_nested() {
        let mut c = Config::default();
        c.rules.push(c.clone());
        c.rules.push(c.clone());
        assert!(c.validate().is_err())
    }
}
