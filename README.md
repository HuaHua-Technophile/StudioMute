<p align="center"><img src="https://cdn.jsdelivr.net/gh/HuaHua-Technophile/StudioMute@main/assets/StudioMute.png" width="120" alt="StudioMute"></p>

<a name="studiomute-062"></a>
<div align="center">

# StudioMute 0.9.40

</div>

<div align="center">
  <a href="#guide-1"><img alt="Windows x64" src="https://img.shields.io/badge/Windows%20x64-6252ac?style=flat-square"></a>
  <a href="#guide-4"><img alt="Studio One" src="https://img.shields.io/badge/Studio%20One-087c90?style=flat-square"></a>
  <a href="#guide-3"><img alt="MIDI" src="https://img.shields.io/badge/MIDI-7250bd?style=flat-square"></a>
  <a href="#guide-6"><img alt="SSH" src="https://img.shields.io/badge/SSH-4263a9?style=flat-square"></a>
</div>

<div align="center">

Windows x64 utility for muting Studio One mixer channels from a local or remote keyboard. The WinUI 3 settings application uses a Rust background process for hotkeys, MIDI, SSH and the click-through desktop indicator. It sends control messages only. No microphone samples pass through StudioMute.

</div>

<a name="run"></a>

<a name="guide-1"></a>

## 🚀 Run

Run Setup for a per-user installation with Start menu entry, desktop shortcut and uninstaller. The desktop shortcut is selected by default, including silent upgrades from 0.2.1. Clear that task in the wizard or use /MERGETASKS="!desktopicon" for a clean install without it. Alternatively extract the portable zip to a writable directory. Keep portable.flag in place to store settings in data/config.json next to the executable. Remote DAW hosts require the installed layout. Neither package bundles the .NET or Windows App runtimes. Build both with PowerShell 7, Inno Setup 6 and ./Package.ps1.

Use a Windows system with .NET 10 x64 and Windows App Runtime 1.8 x64 for the settings application. The machine running Studio One needs Windows MIDI Services with loopback and WinMM support. The app ships the pinned x64 Windows MIDI Services SDK DLL, which does not install the OS service.

### First setup on two PCs

| Computer | First steps |
| --- | --- |
| Studio One host | Install StudioMute under the account used for SSH. Select the Studio One host task. Open a saved song and check the MIDI ports and external device below. Select **本机** after Studio One is detected to see **设备设置** and optionally enable **允许局域网内的 StudioMute 发现本机**. Save to apply. |
| Keyboard controller | Install the same package without the host task. No MIDI setup is needed here. Select a computer, or type its SSH alias, host name or IP address and press Enter. StudioMute reads the saved mixer channels automatically. |

For remote use, configure the OpenSSH server on the host and the OpenSSH client on the controller. Verify the host fingerprint and test public-key sign-in from the controller first. Discovery alone does not authorize control. No SSH setup is needed if both roles are on one PC.

A channel binding links a computer and one or more mixer channels to optional shortcuts and an indicator. **显示名称** is the label in StudioMute and does not rename a Studio One channel. **启用控制** lets the panel and assigned keys control that binding. Choose a verified channel by its input and output. The first binding is an inactive draft. Review its shortcut, then choose **启用并保存**. Test mute and restore on a non-live session. Reopening Settings from the tray or a shortcut brings the existing window forward and retains unsaved changes.

### Detailed setup

1. Open StudioMute from the Start menu or run the portable `StudioMute.Settings.exe`. The first launch leaves the computer unselected. Saved rules on a single host preselect that computer. **Studio One 当前工程** identifies the song open at the last verified read. Check one or more mixer channels, select **联动静音** or **互斥切换** for a group, then choose **创建控制**. Choose **编辑** to rename a control in place. **收起** keeps the draft until you save or discard it. Use **编辑 → 更改通道** to open the channel list. Choose **确认选择** to update the draft, then save your changes. Open and save the desired song in Studio One, then refresh. Choose another computer in the top picker to create a separate binding. Existing bindings stay with their original computer. Create separate controls for different songs. Give songs distinct filenames to avoid ambiguous matches in the recent list. In **控制面板**, select **本机** or a configured SSH host under **机架电脑**. Open the picker to discover LAN devices. Browsing and filtering do not initiate SSH. Selecting a remote host or submitting an address starts a read-only SSH request. Use **读取工程通道** or **检查机架环境** directly beside the picker. Local detection runs on startup. **刷新静音状态** reads feedback for enabled rules. **刷新电脑列表** reads explicit Host entries in your .ssh/config. Wildcard entries and Include files are not enumerated.
2. Select **Studio One host** during installation on the DAW machine (or use **配置持久端口** in the local UI). Existing bindings in the current account under PreSonus/Studio One*/MusicDevices.settings trigger the migration step. This requires administrator approval. Verify the persistent ports before binding any controller.
3. In Studio One, add **KORG nanoKONTROL 2** under External Devices. Select **StudioMute B** for both Receive From and Send To. The controller owns A. If another control surface already drives this bank, check its placement before making changes. Never change a working performance setup mid-show.
4. Choose the desired channels in the active remote bank (up to eight). Verify the actual M button in a test song. Display labels have no effect on routing. Recheck after reordering, hiding tracks, changing banks or songs. Select the host to read the saved song, inspect its routing and bind one channel by its UID.
5. For a separate cue output, check **Cue mix mute follows channel** in Studio One. This setting affects other cue mixes as well. Independent routing, hardware monitoring and other inputs may still carry sound. Confirm each destination separately.
6. In **控制面板**, connect to Studio One and choose **编辑** on a rule to see its channels and shortcuts. All five key slots start empty. Choose channels from the verified project first. Opening the shortcut editor checks the running Studio One host. Channel IDs must still match the active saved song. Saving new bindings checks the connection again. Existing shortcuts are retained. F12 is reserved. Shortcut dispatch is suppressed while a recording field has focus. Configure monitor, position, margin, opacity, size, background and visibility in **状态浮窗**. Preview does not send MIDI.
7. Enable the desired rules and choose **保存更改** or press Ctrl+S. Use **撤销更改** to reload saved rules. Appearance and startup preferences are independent. Close the settings window while keeping the tray process running. Double-click the tray icon for settings or right-click to quit. Settings persist in %APPDATA%/StudioMute/config.json. Opening Settings starts the saved listener or reuses the existing one. With no valid configuration the tray stays idle. Closing Settings leaves the listener running. Use the tray exit command to close both. No startup entry is added automatically.

## Editing and troubleshooting

- To remove a binding, including the last one, select **编辑 → 移除 → 确认移除** and then **保存更改**. Use **撤销更改** before saving to restore the saved list. The Studio One song and mixer channels are untouched.

- **采用建议** fills a shortcut that is unused in your rules. Saving checks Windows registration. If registration fails, Settings takes you to the conflicting field. Leave **生效范围** empty for global shortcuts or enter comma-separated executable names. **选取应用** lists applications with windows in your session.
- **状态浮窗** applies to every rule on this computer. Existing configurations use the overlay settings of the first rule. Multiple controls share a list with separate name and status columns. Choose when and where to display the indicator, its style and its size. Use **预览** to check your changes before saving.
- If another settings window changed the rules, use **重新读取绑定** to reload them. Unsaved edits require explicit discard. Returning all rule values to their original settings removes the save prompt.
- Use **检查状态** on a saved, enabled rule for a read-only check. The suggested step depends on the host, project and MIDI feedback. **反馈此问题** opens a local draft for review. It preserves existing text and does not send an issue.

## Feedback and diagnostics

Open **反馈与日志** in Settings or right-click the tray icon and choose the same item. Version, edition and the GitHub link are under **关于 StudioMute** below the logs. Describe the problem and review **反馈预览**. The optional summary classifies up to 50 recent entries per log into event counts and a short sequence of events. It omits raw log text. Your description is included as typed, so remove private details before sharing.

Choose **发送给作者** to send the preview directly to the author's private project inbox. The request contains the project identifier `studiomute`, the app version and the preview text. The log summary is off by default. The complete text may contain up to 2,000 Unicode code points and three links. If delivery fails, keep the window open to retry or use **另存为文本…**. **仅复制** also works offline. No GitHub account or browser is required.

**自动上报脱敏错误** is on by default. Disable it on **反馈与日志** to stop automatic reports and clear pending markers. The setting is shared by the current user's installed app and core. Portable copies use their own data folder. Changing it does not retract previously sent reports.

An unhandled Settings error, a panic escaping the resident core or a fatal resident render-loop failure may leave a local version and category marker. The next Settings launch checks the markers and can send a combined summary to the same endpoint. It includes only predefined categories, version numbers, Windows build and installation type. The server sees the connection's network address. No exception text, feedback draft, raw logs, hostnames, file paths, screenshots or audio are included in automatic reports. Each component has one pending slot. Settings discards markers older than seven days on the next check and limits attempts to one per hour. A hard kill, power loss or crash before initialization may not leave a marker.

<a name="appearance"></a>

## 🎨 Appearance

Open **外观设置** to select **跟随系统**, **浅色** or **深色**. Each theme remembers its own background after the first switch. A new theme starts with the current settings.

**桌面透视** starts with 50% transparency and medium blur. Change **背景透明度** to reveal more or less of the desktop and windows behind StudioMute. **背景模糊** changes the blur independently. Choose **关闭** for a sharp view. Windows composition handles this without screen capture.

**自定义图片** displays a local JPEG, PNG or BMP (up to 32 MiB, 48 megapixels and 16,384 pixels per side). **图片透明度** reveals the solid background color. **图片模糊** adjusts the image independently from 0 (sharp) to 100. Desktop blur is suspended while the picture is shown. **清除图片** returns to desktop mode and leaves the original file intact.

### Overlay preview

In **状态浮窗**, click **预览** to display one temporary preview. Edits update the preview and restart its five-second timeout. Click **停止** or leave the page to end it. Preview does not send MIDI. With dragging enabled, moving a preview updates the monitor and offsets. When only the position and drag options changed, ending the preview saves them automatically. If there are other pending edits, use **保存更改** to save them together. The overlay's optional capture exclusion is independent of the settings window.

Use `pwsh -NoProfile -File tests/OverlayPreview/verify.ps1 -Exe dist/studiomute-core.exe` on an interactive Windows desktop to check replacement, cancellation and expiry with an isolated local profile.

<a name="rules-and-feedback"></a>

<a name="guide-3"></a>

## 🎛️ Rules and feedback

Use **控制面板** to discover devices, expand each device to read its saved project and create, copy or edit up to 32 rules. Existing single-rule files still load. Configure a separate shortcut and destination for each rule. Overlay settings are shared. Saved rule settings stay on the controller. Manual hosts and the selected theme are stored in preferences.json.

- **Saved song binding** reads the local .song mixer's RemoteBank order, names, routing, UIDs and saved mute flags. The saved flag is a snapshot. Only MIDI feedback drives live badges. A guarded action checks the current song title and the last saved strip identity. Hidden or reordered strips, ambiguous song names and banks larger than eight require verification. Save and rebind after editing. Unsaved changes and manual bank paging cannot be reliably identified.
- **Remote binding** requires StudioMute 0.9.25 or later on both ends for groups. Enable the background listener on the DAW desktop to confirm the active window. A rule with no hotkeys is sufficient. Without a confirmed title, the recent snapshot is for inspection only. Legacy position-only controls are inactive until you reselect actual channels and explicitly enable them. The host can always open Studio One independently.
- **Groups** store every selected channel ID in one verified bank. The first selection is the primary channel unless you change it. Each command checks the project and all members before sending MIDI. Linked toggle mutes all if any are live. Exclusive mode mutes the outgoing route before opening the next one. Check each strip and establish its LED feedback before using a group. If a step fails, inspect the mixer before retrying. Operations are sequential, not atomic.
- **Hold to mute / talk** restores the previously confirmed state on release. The listener refuses to guess when feedback is missing or has changed. A disconnection, shutdown or routing change may prevent restoration. Always check the mixer after an interruption. Use a hardware mute for private conversations.
- **Hotkeys** support modifier combinations, optional foreground executable names and mouse buttons 4/5. Mouse and app-scoped inputs still reach the foreground program. Windows may reserve already registered combinations.
- **Overlay** options include six visibility modes, five styles, nine anchors, per-display positioning, active window or cursor tracking, all screens, drag, click-through, opacity, colors, radius and fade. Capture exclusion is best effort and must be checked in your recorder.
- **Discovery** is opt-in on 控制面板. It announces the computer name on eligible networks. Discovering an address neither authorizes access nor bypasses SSH host-key checks. Use a configured alias if multicast is unavailable. StudioMute never needs the DAW or its controller to be running for normal host startup.

<a name="independent-studio-one-startup"></a>

<a name="guide-4"></a>

## 🎹 Independent Studio One startup

- A controller-only PC needs no MIDI setup. The installer option for a new DAW host is off unless selected. For unattended host setup use /MERGETASKS="hostmidi" on a new host. Existing bindings use the default migration option.
- The host step uses the Windows MIDI Services SDK to save one StudioMute A/B pair and sets the Windows midisrv service to Automatic. It never edits the song or Studio One device settings. Keep the missing-device warning enabled. Reboot before first use if asked. If the DAW was open, reopen it when safe.
- In an elevated terminal, run `studiomute-core.exe provision` for the same setup. Exit 0 means ready, 10 means saved but Windows must restart, 20 means setup failed. `studiomute-core.exe setup` only checks the current ports. Restarting StudioMute cannot fix missing system ports.
- Quitting, turning off startup or uninstalling the application leaves the OS pair and service available for the DAW. To retire the connection permanently, first remove the StudioMute B controller in every affected DAW account and check the projects. Only then remove the pair through Windows MIDI Settings. Leave other MIDI devices and system settings intact.
- Validation on a DAW host must start with the original Studio One shortcut and no StudioMute process or SSH polling, both before first use and after uninstall. See AGENTS.md for release criteria.

<a name="state-and-safety"></a>

## 🛡️ State and safety

The surface sends a toggle and reads back its mute LED. Until the first feedback, state is unknown. Move the actual M control in a safe session to establish feedback. Forced mute and restore refuse to guess when the state is unknown. Last feedback can become stale if the DAW changes mappings or stops sending MIDI without disconnecting. The indicator is not an audio meter or a privacy guarantee. An unknown result after a timeout requires checking the DAW before another toggle.

<a name="ssh"></a>

<a name="guide-6"></a>

## 🔐 SSH

Install the setup package on the DAW computer under the SSH login account. The remote agent runs from AppData/Local/Programs/StudioMute under the account home directory. Choose the Studio One host task during installation or run the elevated provision command there before binding the DAW. The OpenSSH account must start in its home directory, trust the destination host key and allow non-interactive key authentication. Test the SSH alias separately. StudioMute starts the remote agent over standard input and output, without opening another network port. An SSH session may see the Studio One process without access to its window title.


<a name="build-and-test"></a>

## 🛠️ Build and test

Install Rust stable (Windows GNU) and MinGW-w64 including windres, .NET 10 SDK and PowerShell 7. Run `pwsh -File ./Build.ps1`. Cargo outputs and MSBuild intermediates go to TEMP. The SDK installer script verifies the downloaded DLL against the pinned hash. See [Microsoft MIDI SDK release](https://github.com/microsoft/MIDI/releases/tag/inbox-preview-15) and the included license.

For a hardware-independent round trip, close Studio One and disconnect any client of StudioMute B on a test machine with native MIDI Services. Run the following from core after preparing the ports with the built executable. This test actually sends channel 2 controller events.

```powershell
$env:CARGO_TARGET_DIR = Join-Path $env:TEMP 'StudioMute-target'
../dist/studiomute-core.exe setup
cargo test --locked
cargo test --locked native_round_trip -- --ignored
```

<a name="verification-scope"></a>

## 🧪 Verification scope

Windows x64 local release validation covered native loopback with an emulated surface response, hotkey registration and conflict rollback, tray shutdown, dual-display enumeration, popup preview and SSH probing.


<a name="windows-startup"></a>

## 🪟 Windows startup

Startup is off by default and is managed per machine and Windows account. The settings app reads the actual registrations. Opening the app or saving hotkeys never opts you in.

Open **控制面板** → **开机自启动** (available before choosing a computer), select a method and role, and click **应用**. Use **快捷键与浮窗** on the controller after saving a binding. The optional **仅检查 MIDI 端口** login action only checks availability. Studio One can open without StudioMute. To verify the active song over SSH, run **StudioMute - 仅启动后台** from the Start menu on the host. This reuses the tray process or starts it without Settings. With no rules it stays idle and answers project queries. This does not register a login task. Install the full settings directory there to manage startup locally. Keep the software in a stable location. Select **无** before moving or uninstalling it.

- **无** removes StudioMute login registrations without closing the current listener.
- **注册表** uses the current account's Run key.
- **计划任务** uses a limited interactive logon task.
- **服务** requires elevation by the current administrator account. A Windows service starts at boot and launches the selected action in that account's desktop session at sign-in. This does not start Studio One or provide hotkeys before sign-in.

The startup helper uses the Windows .NET Framework 4.x runtime. The build script compiles it using the system Framework64 C# compiler. No login registration is part of the build.

<a name="artwork"></a>

## 🎨 Artwork
StudioMute is an independent project and is not affiliated with Fender or PreSonus. Third-party artwork and trademarks in the icon are excluded from the code license. No rights to those marks are granted by the MIT license.

Installer diagnostics: Inno Setup accepts /LOG="path". Local UI and resident state logs are written to %TEMP%/StudioMute-ui.log and %TEMP%/StudioMute-core.log. Each log resets after approximately 1 MiB. Commands and status codes are logged without audio, key bindings or device addresses.
