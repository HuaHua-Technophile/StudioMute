//! Only inspect the saved, local .song archive. The XML order of channels
//! is *not* the remote mixer order. RemoteBank contains the ordered UID list.
use roxmltree::{Document, Node};
use serde::Serialize;
use serde_json::{Value, json};
use std::{
    collections::{HashMap, HashSet},
    env,
    fs::{self, File},
    io::Read,
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
    time::{Duration, Instant, SystemTime},
};
type R<T> = Result<T, String>;
const MAX_CHANNELS: usize = 512;
const TITLE_PREFIX: &str = "Studio One - ";
#[derive(Clone, Debug, Serialize)]
struct Strip {
    index: usize,
    id: String,
    name: String,
    input: String,
    output: String,
    muted: bool,
}
#[derive(Debug)]
struct Snapshot {
    tracks: Vec<Strip>,
    bank_size: usize,
}
struct Cache {
    path: PathBuf,
    modified: SystemTime,
    length: u64,
    snapshot: Arc<Snapshot>,
}
static CACHE: Mutex<Option<Cache>> = Mutex::new(None);

fn clean(s: &str) -> String {
    s.chars().filter(|c| !c.is_control()).take(128).collect()
}
fn uid(s: &str) -> Option<String> {
    let raw = if let Some(rest) = s.strip_prefix('{') {
        rest.strip_suffix('}')?
    } else {
        s
    };
    if raw.len() != 32
        && !(raw.len() == 36 && [8, 13, 18, 23].iter().all(|i| raw.as_bytes()[*i] == b'-'))
    {
        return None;
    }
    let hex = raw.replace('-', "");
    (hex.len() == 32 && hex.bytes().all(|c| c.is_ascii_hexdigit()))
        .then(|| hex.to_ascii_uppercase())
}
fn role(n: Node, v: &str) -> bool {
    n.attribute("sm_id") == Some(v) || n.attribute(("https://ccl.dev/xml", "id")) == Some(v)
}
fn xml(s: &str) -> R<Document<'_>> {
    Document::parse_with_options(
        s,
        roxmltree::ParsingOptions {
            nodes_limit: 200_000,
            ..Default::default()
        },
    )
    .map_err(|_| "工程 XML 格式不受支持".to_string())
}
fn route(n: Node, id: &str) -> String {
    n.descendants()
        .find(|c| c.has_tag_name("Connection") && role(*c, id))
        .and_then(|c| c.attribute("friendlyName"))
        .map(clean)
        .unwrap_or_default()
}
fn parse(mixer: &str, console: &str) -> R<Snapshot> {
    // Studio One emits x:id without declaring x in several archive members.
    let mix = mixer
        .replace(" x:id=", " sm_id=")
        .replace("\tx:id=", "\tsm_id=");
    let con = console
        .replace(" x:id=", " sm_id=")
        .replace("\tx:id=", "\tsm_id=");
    let mix = xml(&mix)?;
    let con = xml(&con)?;
    let mut banks = con
        .descendants()
        .filter(|n| n.has_tag_name("ChannelShowHidePreset") && role(*n, "RemoteBank"));
    let bank = banks
        .next()
        .ok_or("工程没有可验证的远程控制分组，请使用手动通道")?;
    if banks.next().is_some() {
        return Err("工程存在多个远程控制分组".into());
    }
    let mut lists = bank
        .children()
        .filter(|n| n.has_tag_name("List") && role(*n, "visible"));
    let visible = lists.next().ok_or("工程缺少远程控制顺序")?;
    if lists.next().is_some() {
        return Err("远程控制顺序不唯一".into());
    }
    let mut slots = HashMap::new();
    for (pos, n) in visible.children().filter(|n| n.is_element()).enumerate() {
        let id = uid(n.attribute("uid").unwrap_or_default()).ok_or("远程控制顺序不完整")?;
        if slots.insert(id, pos + 1).is_some() {
            return Err("同一通道在远程分组中重复出现".into());
        }
    }
    let mut tracks = Vec::new();
    let mut seen = HashSet::new();
    for channel in mix
        .descendants()
        .filter(|n| n.is_element() && n.tag_name().name().ends_with("Channel"))
    {
        let mut ids = channel
            .children()
            .filter(|n| n.has_tag_name("UID") && role(*n, "uniqueID"));
        let first = ids.next();
        if ids.next().is_some() {
            return Err("同一通道有多个标识，无法安全绑定".into());
        }
        let Some(id) = first.and_then(|n| n.attribute("uid")).and_then(uid) else {
            continue;
        };
        let index = slots.get(&id).copied().unwrap_or(0);
        if index == 0 && !channel.has_tag_name("AudioTrackChannel") {
            continue;
        }
        if !seen.insert(id.clone()) {
            return Err("通道标识重复，无法安全绑定".into());
        }
        let name = clean(
            channel
                .attribute("label")
                .or_else(|| channel.attribute("name"))
                .unwrap_or("未命名"),
        );
        tracks.push(Strip {
            index,
            id,
            name,
            input: route(channel, "recordPort"),
            output: route(channel, "destination"),
            muted: channel.attribute("mute") == Some("1"),
        });
        if tracks.len() > MAX_CHANNELS {
            return Err("工程通道数超出读取上限".into());
        }
    }
    if tracks.is_empty() {
        return Err("工程没有可识别的混音器通道".into());
    }
    tracks.sort_by_key(|t| if t.index == 0 { usize::MAX } else { t.index });
    Ok(Snapshot {
        tracks,
        bank_size: slots.len(),
    })
}

fn archive(path: &Path) -> R<Snapshot> {
    let mut zip = zip::ZipArchive::new(File::open(path).map_err(|_| "无法打开最近工程")?)
        .map_err(|_| "不支持该工程格式")?;
    if zip.len() > 65536 {
        return Err("工程文件项过多".into());
    }
    let mut entry = |name: &str| -> R<String> {
        let file = zip.by_name(name).map_err(|_| "工程缺少混音器信息")?;
        let mut text = String::new();
        let cap = 12 * 1024 * 1024;
        file.take(cap + 1)
            .read_to_string(&mut text)
            .map_err(|_| "混音器信息读取失败")?;
        if text.len() as u64 > cap {
            return Err("混音器信息超过读取上限".into());
        }
        Ok(text)
    };
    parse(
        &entry("Devices/audiomixer.xml")?,
        &entry("Devices/mixerconsole.xml")?,
    )
}
fn cached(path: &Path) -> R<Arc<Snapshot>> {
    use std::os::windows::ffi::OsStrExt;
    let root = path
        .ancestors()
        .last()
        .ok_or("缺少盘符")?
        .as_os_str()
        .encode_wide()
        .chain([0])
        .collect::<Vec<_>>();
    if !matches!(
        unsafe { windows_sys::Win32::Storage::FileSystem::GetDriveTypeW(root.as_ptr()) },
        2 | 3 | 6
    ) {
        return Err("请选择本地工程".into());
    }
    let meta = fs::metadata(path).map_err(|_| "工程文件不可用")?;
    let modified = meta.modified().map_err(|_| "无法确认工程保存时间")?;
    let length = meta.len();
    let mut cache = CACHE.lock().map_err(|_| "工程缓存不可用")?;
    if let Some(c) = cache.as_ref()
        && c.path == path
        && c.modified == modified
        && c.length == length
    {
        return Ok(c.snapshot.clone());
    }
    let snapshot = Arc::new(archive(path)?);
    let after = fs::metadata(path).map_err(|_| "工程正在保存，请稍后重试")?;
    if after.modified().ok() != Some(modified) || after.len() != length {
        return Err("工程正在保存，请稍后重试".into());
    }
    *cache = Some(Cache {
        path: path.to_owned(),
        modified,
        length,
        snapshot: snapshot.clone(),
    });
    Ok(snapshot)
}
fn decode_file(url: &str) -> Option<PathBuf> {
    let raw = url.strip_prefix("file:///")?;
    let mut bytes = Vec::new();
    let mut it = raw.bytes();
    while let Some(c) = it.next() {
        if c == b'%' {
            let hi = (it.next()? as char).to_digit(16)?;
            let lo = (it.next()? as char).to_digit(16)?;
            bytes.push((hi * 16 + lo) as u8);
        } else {
            bytes.push(c)
        }
    }
    let path = String::from_utf8(bytes).ok()?;
    let s = path.as_bytes();
    if s.len() < 4
        || !s[0].is_ascii_alphabetic()
        || s[1] != b':'
        || s[2] != b'/'
        || path[2..].contains([':', '\0'])
        || !path.to_ascii_lowercase().ends_with(".song")
    {
        return None;
    }
    if path[3..]
        .split(['/', '\\'])
        .any(|part| part.is_empty() || part.ends_with(['.', ' ']))
    {
        return None;
    }
    Some(PathBuf::from(path))
}
#[derive(Default)]
struct Recent {
    sources: Vec<(Option<SystemTime>, PathBuf)>,
    index: Option<Arc<ProjectIndex>>,
    checked: Option<Instant>,
}
// Build once per recent-file change. None marks an ambiguous title, even
// if the colliding files differ only in the ASCII case of the song name.
struct ProjectIndex {
    first: PathBuf,
    by_title: HashMap<String, Option<PathBuf>>,
}
impl ProjectIndex {
    fn new(paths: Vec<PathBuf>) -> R<Self> {
        let first = paths
            .first()
            .ok_or("请先在 Studio One 打开并保存一个本地 .song 工程")?
            .clone();
        let mut by_title = HashMap::with_capacity(paths.len());
        for path in paths {
            by_title
                .entry(song_name(&path).to_ascii_lowercase())
                .and_modify(|entry| *entry = None)
                .or_insert(Some(path));
        }
        Ok(Self { first, by_title })
    }

    fn choose(&self, title: Option<&str>) -> R<(&Path, bool)> {
        let Some(song) = title
            .and_then(|t| t.strip_prefix(TITLE_PREFIX))
            .map(|s| s.trim_end_matches(['*', ' ']))
            .filter(|s| !s.is_empty())
        else {
            return Ok((&self.first, false));
        };
        match self.by_title.get(&song.to_ascii_lowercase()) {
            Some(Some(path)) => Ok((path, true)),
            Some(None) => Err("最近列表中有多个同名工程，无法安全定位".into()),
            None => Err("当前工程未在最近列表中，保存工程后重新打开".into()),
        }
    }
}
fn recent(force: bool) -> R<Arc<ProjectIndex>> {
    static RECENT: std::sync::LazyLock<Mutex<Recent>> = std::sync::LazyLock::new(Default::default);
    let mut recent = RECENT.lock().map_err(|_| "最近工程缓存不可用")?;
    if !force
        && recent
            .checked
            .is_some_and(|t| t.elapsed() < Duration::from_secs(1))
        && let Some(index) = &recent.index
    {
        return Ok(Arc::clone(index));
    }
    recent.checked = None;
    let base =
        PathBuf::from(env::var_os("APPDATA").ok_or("当前用户配置目录不可用")?).join("PreSonus");
    let mut files = Vec::new();
    for ent in fs::read_dir(base)
        .map_err(|_| "未找到 Studio One 最近工程")?
        .flatten()
        .take(96)
    {
        if ent.file_name().to_string_lossy().starts_with("Studio One") {
            let path = ent.path().join("RecentDocuments.settings");
            if let Ok(info) = fs::metadata(&path)
                && info.len() < 1024 * 1024
            {
                files.push((info.modified().ok(), path));
            }
        }
    }
    files.sort_by_key(|entry| std::cmp::Reverse(entry.0));
    if files == recent.sources
        && let Some(index) = recent.index.clone()
    {
        recent.checked = Some(Instant::now());
        return Ok(index);
    }
    recent.index = None;
    let mut paths = Vec::new();
    let mut seen = HashSet::new();
    'files: for (_, path) in &files {
        let Ok(src) = fs::read_to_string(path) else {
            continue;
        };
        let Ok(doc) = xml(&src) else { continue };
        for n in doc.descendants().filter(|n| n.has_tag_name("Url")) {
            if let Some(p) = n.attribute("url").and_then(decode_file)
                && seen.insert(p.to_string_lossy().to_lowercase())
            {
                paths.push(p)
            }
            if paths.len() >= 100 {
                break 'files;
            }
        }
    }
    let index = Arc::new(ProjectIndex::new(paths)?);
    recent.sources = files;
    recent.index = Some(Arc::clone(&index));
    recent.checked = Some(Instant::now());
    Ok(index)
}
fn song_name(path: &Path) -> std::borrow::Cow<'_, str> {
    path.file_stem().unwrap_or_default().to_string_lossy()
}
// In an SSH process the DAW PID may stay identical when the user changes songs.
// Hold on to the last confirmed title across temporary IPC failures.
static WINDOW: Mutex<Option<String>> = Mutex::new(None);
fn title() -> R<String> {
    let name = crate::interactive_title()?;
    if name.starts_with(TITLE_PREFIX) {
        let mut previous = WINDOW.lock().map_err(|_| "窗口状态不可用")?;
        if previous.as_ref().is_some_and(|p| p != &name) {
            crate::midi::invalidate();
        }
        *previous = Some(name.clone());
    }
    Ok(name)
}
pub(super) fn snapshot() -> R<Value> {
    let title = title().ok();
    let index = recent(true)?;
    let (p, verified) = index.choose(title.as_deref())?;
    let saved = cached(p)?;
    let mut note = if verified {
        "已核对窗口标题。"
    } else {
        "仅显示最近工程，未核实当前窗口。请在机架电脑开启 StudioMute 后台。"
    }
    .to_owned();
    note.push_str("通道、路由及静音为已保存快照。更改顺序或隐藏通道后请保存并重新核对。");
    if saved.bank_size > 8 {
        note.push_str("超过八路，无法确认当前控制器分组，暂停按标识控制。")
    }
    Ok(
        json!({"song":song_name(p),"tracks":saved.tracks,"verified":verified,"bankSize":saved.bank_size,"note":note}),
    )
}
fn target(saved: &Snapshot, track_id: &str, track: u8) -> R<u8> {
    if !(1..=8).contains(&track) {
        return Err("无效通道".into());
    }
    if saved.bank_size > 8 {
        return Err("远程分组超过八路，请先确认控制器分组".into());
    }
    let strip = saved
        .tracks
        .iter()
        .find(|t| t.index == track as usize)
        .ok_or("通道已隐藏或移除，请保存工程并重新选择通道")?;
    if strip.id != track_id {
        return Err("原位置上的通道已变化，请保存工程并重新选择通道".into());
    }
    Ok(track)
}
// Require all selected slots to still match one snapshot, even when only
// one lamp is about to change. The whole check is repeated before each send.
fn group_target(saved: &Snapshot, c: &crate::Config, track: u8) -> R<u8> {
    let mut matched = false;
    for (slot, id) in c.members() {
        target(saved, id, slot)?;
        matched |= slot == track;
    }
    if matched {
        Ok(track)
    } else {
        Err("通道未包含在所选分组中".into())
    }
}
pub(super) fn resolve(c: &crate::Config, track: u8) -> R<u8> {
    let title = title()?;
    let index = recent(false)?;
    let (p, verified) = index.choose(Some(&title))?;
    if !verified || song_name(p) != c.song {
        return Err("当前打开的工程与所选工程不同，请切回原工程后再操作".into());
    }
    group_target(cached(p)?.as_ref(), c, track)
}

#[cfg(test)]
mod tests {
    use super::*;
    const A: &str = "00000000000000000000000000000001";
    const B: &str = "00000000000000000000000000000002";
    fn fixture(order: &[&str]) -> R<Snapshot> {
        let mix = format!(
            r#"<AudioMixer>
         <AudioTrackChannel label="AI" mute="1">
           <UID x:id="uniqueID" uid="{{{B}}}"/>
           <Connection x:id="destination" friendlyName="Main"/>
           <Connection x:id="recordPort" friendlyName="AI"/>
         </AudioTrackChannel>
         <AudioTrackChannel label="AI" mute="0">
           <UID x:id="uniqueID" uid="{{{A}}}"/>
           <Connection x:id="destination" friendlyName="AI"/>
           <Connection x:id="recordPort" friendlyName="Mic"/>
         </AudioTrackChannel>
        </AudioMixer>"#
        );
        let ids = order
            .iter()
            .map(|s| format!(r#"<UID uid="{{{s}}}"/>"#))
            .collect::<String>();
        let console = format!(
            r#"<MixerConsole><ChannelShowHidePreset x:id="RemoteBank"><List x:id="visible">{ids}</List></ChannelShowHidePreset></MixerConsole>"#
        );
        parse(&mix, &console)
    }
    #[test]
    fn stale_secondary_prevents_acting_on_even_the_primary() {
        let s = fixture(&[A, B]).unwrap();
        let mut c = crate::Config {
            track: 2,
            track_id: B.into(),
            song: "Mix".into(),
            tracks: vec![1],
            track_ids: vec![A.into()],
            ..Default::default()
        };
        assert_eq!(group_target(&s, &c, 1), Ok(1));
        assert_eq!(group_target(&s, &c, 2), Ok(2));
        assert!(group_target(&s, &c, 3).is_err());
        assert!(group_target(&fixture(&[B, A]).unwrap(), &c, 1).is_err());
        c.track_ids[0] = "stale".into();
        assert!(group_target(&s, &c, 2).is_err());
    }
    #[test]
    fn reject_ambiguous_channel_ids() {
        assert_eq!(
            uid("{00000000-0000-0000-0000-000000000001}").as_deref(),
            Some(A)
        );
        assert!(uid(&format!("{{{A}")).is_none());
        assert!(uid(&format!("{A}-")).is_none());
        let mix = format!(
            r#"<AudioTrackChannel><UID x:id="uniqueID" uid="{A}"/><UID x:id="uniqueID" uid="{B}"/></AudioTrackChannel>"#
        );
        let bank = format!(
            r#"<ChannelShowHidePreset x:id="RemoteBank"><List x:id="visible"><UID uid="{A}"/></List></ChannelShowHidePreset>"#
        );
        assert!(parse(&mix, &bank).is_err());
    }
    #[test]
    fn remote_bank_controls_order_even_with_duplicate_names() {
        let s = fixture(&[A, B]).unwrap();
        assert!(target(&s, "", 1).is_err());
        assert_eq!(s.tracks[0].id, A);
        assert_eq!(s.tracks[1].id, B);
        assert_eq!(s.tracks[0].name, s.tracks[1].name);
        assert_eq!(s.tracks[0].input, "Mic");
        assert_eq!(s.tracks[1].output, "Main");
        assert!(!s.tracks[0].muted && s.tracks[1].muted);
        assert_eq!(target(&s, B, 2).unwrap(), 2);
    }
    #[test]
    fn guards_for_reorder_hidden_corrupt_and_multiple_banks() {
        assert!(target(&fixture(&[B, A]).unwrap(), B, 2).is_err());
        let s = fixture(&[B]).unwrap();
        assert_eq!(s.tracks[1].index, 0);
        assert!(target(&s, A, 1).is_err());
        assert!(fixture(&[A, A]).is_err());
        assert!(fixture(&["malformed"]).is_err());
        let mut s = fixture(&[A, B]).unwrap();
        s.bank_size = 9;
        assert!(target(&s, B, 2).is_err());
    }
    #[test]
    fn only_local_files_and_unambiguous_window() {
        let p = decode_file("file:///C:/test/%E9%9F%B3%20A.song").unwrap();
        assert_eq!(song_name(&p), "音 A");
        for path in [
            "file:///C:/folder/%2e%2e/song.song",
            "file://host/share/song.song",
            "file:////server/song.song",
            "file:///C:/a.song:etc.song",
            "file:///C:/bad%ff.song",
            "file:///C:/bad.exe",
        ] {
            assert!(decode_file(path).is_none());
        }
        assert!(ProjectIndex::new(vec![]).is_err());
        let index = ProjectIndex::new(vec![p.clone(), "D:/Other.song".into()]).unwrap();
        assert_eq!(index.choose(None).unwrap(), (p.as_path(), false));
        assert_eq!(
            index.choose(Some("Studio One - 音 a*")).unwrap(),
            (p.as_path(), true)
        );
        assert!(index.choose(Some("Studio One - Another")).is_err());
        let index =
            ProjectIndex::new(vec![p, "D:/音 a.song".into(), "E:/音 A.song".into()]).unwrap();
        assert!(index.choose(Some("Studio One - 音 A")).is_err());
    }
}
