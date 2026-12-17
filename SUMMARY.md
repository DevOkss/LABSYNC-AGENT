# LabSync — Agent & Backend Project Summary

> **Purpose of this file:** a complete reference for future AI/development sessions. Read this first before making changes. It documents the desktop agent, the Laravel backend, their contracts, behaviors, build steps, and known gotchas.

---

## 1. Overview

LabSync is a lab-PC management system with three parts:

- **Desktop agent** (`D:\2026 FREELANCE\AVILA\labsync-desktop`) - a Windows Forms app (`.NET Framework 4.8`) that runs in the system tray, registers lab PCs with the server, maintains a heartbeat + realtime connection, enforces a **full-screen lock overlay** on each PC, and connects outbound to the Master PC as a LAN client.
- **Master PC** (`D:\2026 FREELANCE\AVILA\LabsyncMaster`, repo <https://github.com/DevOkss/LabsyncMaster>) - a **separate solution + repository** with a Windows Forms host app that runs the LAN listener, authenticates clients with the shared secret, and sends bulk/per-PC lock/unlock/restart/shutdown/info, live screen viewing, a live screen-wall **Live Monitor**, file sharing, and admin-password sync. It has a local administrator password plus a backend teacher login; teachers only see and control the PCs of their currently active scheduled laboratory (lock/unlock, view screen, Live Monitor, share files). Branded with the LabSync logo/icon, configured through `labsync-master.env`, and able to auto-update from its GitHub releases.
- **Backend** (`D:\2026 FREELANCE\AVILA\labsync`) — a Laravel app providing the REST API + Reverb (WebSocket) realtime layer + web dashboard (Inertia).

**Stack:** C# / WinForms / .NET Framework 4.8 / Newtonsoft.Json / ReaLTaiizor 3.8.2.1 (UI) · PHP 8.2 / Laravel 12 / MySQL / Reverb.

---

## 2. Repositories / folders

```
D:\2026 FREELANCE\AVILA\labsync-desktop\
+-- labsync-desktop.sln
+-- labsync-lan\                 <- shared LAN protocol (crypto, messages, command whitelist)
+-- labsync-desktop\            <- desktop agent source (client role only)
|   +-- bin\Debug\              <- build output
|   +-- Resources\ (bg.png, credits.jpg, icon.ico, logo.png)   <- bg=lock bg, credits=credits poster, icon=form/tray icon, logo=header logo
|   +-- Properties\ (AssemblyInfo, Settings, Resources.resx)
|   +-- App.config              <- server/reverb settings (see section 6)
+-- packages\                   <- Newtonsoft.Json, ReaLTaiizor

D:\2026 FREELANCE\AVILA\LabsyncMaster\        <- Master PC repo: https://github.com/DevOkss/LabsyncMaster
+-- LabsyncMaster.sln
+-- build.ps1                   <- build + package + installer
+-- build-release.ps1           <- version bump + GitHub release (auto-update source)
+-- installer\LabsyncMasterSetup.iss
+-- lib\Newtonsoft.Json.dll     <- vendored so a clone builds without NuGet restore
+-- labsync-lan\                <- copy of the shared LAN protocol (keep in sync with this repo)
+-- LabsyncMaster\              <- Master PC host app (separate solution)
|   +-- MasterForm.cs           <- console (admin + teacher modes)
|   +-- MasterLoginForm.cs      <- Administrator / Teacher tabs
|   +-- MasterApiClient.cs      <- backend teacher login + schedule context
|   +-- MasterEnv.cs            <- labsync-master.env parser + MasterConfig
|   +-- MasterUpdater.cs        <- GitHub release check + staged self-update
|   +-- MasterTheme.cs          <- colours/fonts, logo + icon loading, rounded cards
|   +-- Resources\ (logo.png, icon.ico)   <- embedded into the exe
|   +-- LanHostServer.cs        <- LAN listener + bulk command dispatch
|   +-- labsync-master.env      <- runtime config (server URL, update channel)
|   +-- App.config              <- fallback config only

D:\2026 FREELANCE\AVILA\labsync\
+-- app\
|   +-- Console\Commands\MarkOfflineComputers.php   <- offline detection
|   +-- Events\PcCommandEvent.php                   <- realtime command broadcast
|   +-- Http\Middleware\AuthenticateDevice.php      <- device auth middleware
|   +-- Http\Middleware\EnsureEmailVerified.php     <- student/teacher email gate
|   +-- Http\Controllers\Api\Desktop\DesktopController.php  <- ALL desktop endpoints
|   +-- Http\Controllers\Api\Master\MasterAuthController.php <- teacher login/logout for the Master PC
|   +-- Models\  (Computer, PcDevice, PcCommand, Laboratory, Asset, Otp, AuditLog, ...)
+-- database\migrations\
+-- routes\api.php  routes\console.php
+-- composer.json, .env (REVERB_APP_KEY etc.)
```

**NOTE:** the desktop repo, the Master PC app, and the Laravel backend are separate projects. The desktop repo root is where this file lives; the agent and the Master PC app are separate solutions (`labsync-desktop.sln` and `LabsyncMaster.sln`).

---

## 3. Desktop agent — file map

| File | Purpose |
|---|---|
| `Program.cs` | Entry point. Branches `--watchdog` / `--watchdog --once` vs normal app. Agent: single-instance Mutex, Task Manager disable, clears stop flag, starts watchdog + scheduled task, installs `LockHandlers`, `--autostart` launches hidden to tray. |
| `Form1.cs` | Main dashboard. Tray icon + menu (Open Dashboard / Lock PC / Exit), status cards (DEVICE, INTERNET, SERVER, LOCK), buttons (Enable Lock, Register/Unregister, Reconnect, Auto-Lock, Change Admin Password, LAN Settings, Start-with-Windows), tray LAN Settings, LAN client service start/stop, auto-connect, first-run onboarding, password-gated Exit (runs cleanup off the UI thread + logs failures to `error.log`), auto-lock inactivity check, `WndProc` reports offline on `WM_QUERYENDSESSION`. **Friendly 422 handling:** parses `LabSyncApiException.ResponseBody` `errors` to show “Registration blocked: Unit number is already taken…” instead of raw JSON; uses `ApiParse`. **File notices:** subscribes to `LanService.FileReceived`; shows a tray balloon / queued notice when a file from the Master PC is saved (queued while the lock overlay is active, flushed by `RefreshStatus` once unlocked). |
| `AgentWorker.cs` | Core agent: registration, auth, heartbeat loop, Reverb commands, admin-hash sync. Static `Current`. Public `ValidateAccessCodeAsync`, `NotifyUnlocked`, `ReportOfflineAsync`, `SetAdminPassword`, `SetLockState`. **Deduplicates commands by ID** (Reverb + heartbeat + completion re-broadcast overlap), **auto-reconnects the Reverb socket** on every heartbeat, and **serializes lock-state reports with the heartbeat** (SemaphoreSlim) so a stale heartbeat can't overwrite a fresh lock/unlock. **Rejects server-issued `lock`/`unlock`**; those are only allowed locally or from the Master PC. `RegisterAsync` throws if `DeviceToken` is empty (server always issues/rotates token). |
| `LabSyncApi.cs` | REST client. `IsAuthenticated`, `GetLaboratoriesAsync`, `RegisterAsync(identifier,lab,unit,specs)` (always expects `device_token` back), `AuthAsync`, `HeartbeatAsync` (returns `HeartbeatResult` incl. `AdminUnlockHash`), `SendStatusAsync`, `SetAdminUnlockHashAsync`, `UnregisterAsync`, `ValidateAccessCodeAsync`, usage endpoints. Throws `LabSyncApiException(status, body, path)` on non-2xx. |
| `ApiParse.cs` | Safe JSON helper `SafeParseObject(string)` — returns null on empty/malformed, used by `Form1.FriendlyRegisterError` to avoid crashes. |
| `ReverbSocket.cs` | Minimal Pusher-protocol WebSocket client for Laravel Reverb. `GetData()` normalizes `data` (object **or** JSON string) — critical. |
| `CommandExecutor.cs` | `lock` (overlay only, no `LockWorkStation`), `unlock`, `restart`, `shutdown`, `info`. |
| `LockScreen.cs` | Fullscreen topmost overlay + `RoundedPanel`/`ShieldIcon`/`MaroonSkin` helpers. White input pill (plain `TextBox` + GDI+ chevron button), hint placeholder, `ResetState()` on reopen, `ProcessCmdKey` blocks only Tab, `WndProc` blocks `WM_CLOSE`/Alt+F4 but allows `WM_QUERYENDSESSION`, enables `KeyboardGuard` on open. Footer shows a **live internet status** (● Connected / ● Offline, 5s timer) next to the admin sign-in, plus a centered **CREDITS** button that opens an in-form full-screen poster overlay (`credits.jpg` from `Properties.Resources`); CLOSE / Esc / Enter / Space dismisses it and `ResetState()` hides it on reopen; lock glyph is vertically centered against the "STUDENT ACCESS" header. |
| `OfflineUnlock.cs` | Salted SHA-256 (`salt:hex`) hash + `Verify`/`CreateHash` + `Attempt(Form owner)`. |
| `OfflineUnlockPrompt.cs` | Password prompt dialog (custom text + OK-button label). |
| `AdminPasswordForm.cs` | Set/change admin password; requires current password if one is set. |
| `AutoLock.cs` | Persists the auto-lock idle timeout (`%LocalAppData%\LABSYNC\auto-lock-minutes`, 0 = off) + `IdleSeconds()` via `GetLastInputInfo`. |
| `AutoLockSettingsForm.cs` | Sets the idle timeout; **requires the admin password**. |
| `RegistrationForm.cs` | Manual registration: PC name, lab dropdown (from server), unit number, live specs preview, `LoadingOverlay` while fetching labs. |
| `TokenStore.cs` | Persists device token + device identifier (`%LocalAppData%\LABSYNC\`). |
| `AdminCredentialStore.cs` | Local admin hash + pending-sync flag; fallback to `App.config OfflineAdminHash`. |
| `LockStateStore.cs` | Persists "was locked" flag for re-lock after reboot. |
| `LockHarden.cs` | Task Manager registry toggle (`HKCU\...\Policies\System\DisableTaskMgr`). |
| `KeyboardGuard.cs` | Low-level `WH_KEYBOARD_LL` hook blocking the Windows key + Alt+Tab while locked. |
| `LoadingOverlay.cs` | Translucent full-screen overlay with a centered message (replaces spinners). |
| `Watchdog.cs` | `--watchdog` mode: every 30s restarts a killed agent; stop-flag aware; `EnsureWatchdogRunning`/`StopWatchdog`; process detection via WMI command line. |
| `WatchdogScheduler.cs` | Registers a Task Scheduler task running `--watchdog --once` every 5 min. |
| `LockHandlers.cs` | One-time wiring of lock unlock events (student code + admin unlock), independent of the agent window. |
| `AutoStart.cs` | `HKCU\...\Run\LABSYNC = "<exe>" --autostart`. |
| `SystemInfo.cs` | Specs: OS (registry ProductName+build, Win11 heuristic), CPU (registry), RAM (ComputerInfo), storage (WMI `MSFT_PhysicalDisk`, SSD/HDD), GPU (registry display class). |
| `AgentConfig.cs` | App.config accessors + hostname identity helpers. |
| `LanSettings.cs` / `LanSettingsStore.cs` | Client-only Master PC address/port model; JSON settings at `%LocalAppData%\LABSYNC\lan-settings.json`; shared secret protected with Windows DPAPI (current user). Legacy `host` roles normalize to `off`. |
| `LanClient.cs` | Master PC connector: outbound TCP, encrypted hello/welcome, status every 5s, command dedupe, auto-reconnect (2/5/10/30s), result reporting. Handles `screen_start`/`screen_stop` (`LanScreenStreamer`), file transfers (`LanFileReceiver`), and sends a `result` (`CommandType=file_share`, `CommandId`=transferId) after `file_end`. `FileReceived` event raised after a verified save; connection cleanup stops the streamer and aborts partial files. |
| `LanFileReceiver.cs` | Receives files from the Master PC into `%UserProfile%\Downloads\LabSync` (optional ctor directory override for tests): streaming SHA-256 verification, 32 KB chunk validation/order, sanitized filenames, `.labsync-*.part` temp + atomic move, unique `name (1).ext` names, rejected-transfer reasons for `End`. |
| `LanScreenStreamer.cs` | On-demand screen capture for the Master PC: primary screen, scaled to max 1024 px wide, JPEG quality 50, 2 fps loop on a background task, chunks each frame into `screen_frame` messages, stops on `screen_stop`/connection cancel. |
| `LanService.cs` | Process-wide LAN client lifecycle (`Start`/`Stop`), events (incl. `FileReceived`), settings, and status for the UI. |
| `LanCommandHandler.cs` | LAN command execution on the client; routes through `AgentWorker` when online, otherwise local execution/credential update; writes local audit trail. |
| `LanAuditLog.cs` | Append-only `%LocalAppData%\LABSYNC\lan-audit.log` for LAN commands and connection outcomes. |
| `LanSettingsForm.cs` | Admin-only Master PC connection dialog: enable, Master PC IPv4, port, secret paste/copy. |

### Shared LAN project (`labsync-lan`)

| File | Purpose |
|---|---|
| `LanCrypto.cs` | AES-256-CBC + HMAC-SHA256 envelope, fixed-time MAC comparison, 64 KB wire cap. |
| `LanMessages.cs` | Encrypted message DTOs: hello, welcome, status, command, result, ping, pong, `screen_start`, `screen_stop`, `screen_frame`, `file_begin`, `file_chunk`, `file_end`, `file_cancel`; transfer fields (`TransferId`, `FileName`, `FileSize`, `Sha256`, `ChunkIndex`, `ChunkTotal`, `FrameId`); client info and bulk result. |
| `LanMedia.cs` | Media limits shared by both apps: `ChunkBytes=32KB`, `ScreenFps=2`, `ScreenMaxWidth=1024`, `ScreenJpegQuality=50`, `MaxFileBytes=1GB`, `MaxScreenFrameBytes=4MB`, `MaxChunksPerTransfer=100000`; `ChunkCount`, `ToHex`, `Sha256Hex`. |
| `LanCommands.cs` | Single LAN command whitelist (`lock`, `unlock`, `restart`, `shutdown`, `info`, `set_admin_unlock`, `set_admin_password`) plus admin/power classification. |

### Master PC app (`D:\2026 FREELANCE\AVILA\LabsyncMaster`, separate solution + repo `DevOkss/LabsyncMaster`)

| File | Purpose |
|---|---|
| `Program.cs` | Entry point; single-instance mutex `Local\LABSYNC-MASTER-PC`; login loop (sign out returns to the login screen); `--selfupdate <staging> <install>` handoff mode. |
| `MasterLoginForm.cs` | Two tabs: **Administrator** (local Master password, created on first run) and **Teacher** (backend teacher sign-in, remembered usernames). Branded card layout with the embedded logo. |
| `MasterApiClient.cs` | Backend calls: `POST /api/master/login` (Sanctum token) and `GET /api/master/context` (teacher laboratories + `active` flag). Sends `Accept: application/json` so Laravel returns JSON errors instead of redirects. Base URL comes from `MasterConfig`. |
| `MasterEnv.cs` | `labsync-master.env` parser (comments, quotes, `KEY=value`) + `MasterConfig` accessors. Precedence: process env var → env file → `App.config` → built-in default. |
| `MasterUpdater.cs` | GitHub releases check for `DevOkss/LabsyncMaster`, zip download + staging in `%LocalAppData%\LABSYNC\update`, `--selfupdate` file replacement + relaunch. Admin-only UI ("Check for Updates"), optional startup check. |
| `MasterTheme.cs` | Shared colours/fonts, embedded logo + app icon loading, rounded card + gradient panels. |
| `MasterSession.cs` | Signed-in identity: role (Administrator/Teacher), display name, username, bearer token. |
| `MasterTeacherAccountStore.cs` | Remembers teacher **usernames** only (never passwords/tokens) in `%LocalAppData%\LABSYNC\master-teacher-accounts.json`. |
| `MasterForm.cs` | Console: branded header with logo, live client grid, role-based toolbar, teacher schedule scope, command log, switch account, check for updates. Teacher mode shows only **Lock My Lab** / **Unlock My Lab** / **Share File to My Lab** and only the active laboratory's PCs; both roles also get **Live Monitor**. Right-click menu: per-PC Lock/Unlock/Restart/Shutdown/Get Info + **View Screen** and **Send File to This PC...**; toolbar **Share File to All**. Tracks open `MasterScreenViewerForm`s per PC and the single `MasterScreenWallForm`; opening the wall closes all viewers and opening a viewer closes the wall (one screen stream per PC). Closes viewers when a PC leaves scope/disconnects/stop; pushes every `RefreshClients` visible list to an open wall; teacher context is refreshed and targets revalidated before every screen start or file share. |
| `MasterScreenViewerForm.cs` | View-only live viewer window (~2 fps JPEG from `LanHostServer.ScreenFrame`): dark PictureBox (Zoom), filters by ClientId, decodes off the UI thread with a single pending-frame flag (drops stale frames), status timestamp + size, 3.5 s warning if no frames, sends `screen_stop` on close. |
| `MasterScreenWallForm.cs` | Modeless **Live Monitor** grid: one dark tile per visible PC with ~2 fps JPEG (Zoom), display name, lock-state badge, hostname, live timestamp/size status, stale/no-frame warning, off-UI decode with per-tile pending flag, admin/teacher empty-state messages. Starts/stops per-tile streams through `LanHostServer`; retries failed starts; detects reconnects via `ConnectedUtc` (stops old stream, resets tile, starts new); stops all streams on close. |
| `MasterFileShareForm.cs` | Modal progress dialog for `LanHostServer.SendFileAsync`: progress bar/bytes over all targets, Cancel cancels the transfer and sends `file_cancel`, exposes `Summary`/`Failed`/`Sent` for logging and error display. |
| `LanHostServer.cs` | TCP listener on the configured port: client handshake, connected-client table, stale timeout, bulk encrypted dispatch (optional target filter), per-PC commands, command-result events. Screen streams: `StartScreenStreamAsync`/`StopScreenStreamAsync`, reassembles `screen_frame` chunks strictly per stream/frame/chunk order, raises `ScreenFrame`. File send: `SendFileAsync` streams 32 KB `file_chunk`s with `file_begin`/`file_end` (SHA-256), progress callback, cancellation sends `file_cancel`; disconnect clears stream/assembly state. No local host execution. |
| `MasterSettings.cs` / `MasterSettingsStore.cs` | Master port/secret model; `%LocalAppData%\LABSYNC\master-settings.json`; DPAPI-protected secret. |
| `MasterSettingsForm.cs` | Port, shared secret generate/copy, local IPv4 display, firewall helper (administrator only). |
| `MasterCredentials.cs` | Local administrator password (salted SHA-256) at `%LocalAppData%\LABSYNC\master-password`; delete the file to reset. |
| `MasterChangePasswordForm.cs` | Administrator-only dialog to change the local Master password (current + new + confirm). |
| `MasterTeacherAccountsForm.cs` | Administrator-only dialog listing the teacher usernames remembered on this PC, with **Forget Account** / **Forget All**. |
| `MasterAdminPasswordForm.cs` | Prompts for the client admin password before sending `set_admin_unlock` to all clients. |
| `LanNetwork.cs` / `LanFirewall.cs` | Master IPv4 discovery; best-effort `netsh` inbound firewall rule (UAC when adding). |

**Master PC resources:** `logo.png` + `icon.ico` live in `LabsyncMaster\Resources\` and are embedded as **manifest resources** (`MasterTheme` loads them at runtime), so no loose asset files can be lost.

**UI helpers live in `LockScreen.cs`:** `RoundedPanel`, `ShieldIcon` (headers/footer now use the `logo.png` image instead), `MaroonSkin` (shared Material skin).

**Resources:** `icon.ico` = form + tray icon, `logo.png` = dashboard/lock headers, `bg.png` = lock background, `credits.jpg` = lock-screen credits poster — all **embedded in `Properties\Resources.resx` as base64** (re-embed after replacing the files on disk).

---

## 4. Desktop behavior (important flows)

### Registration (manual — no auto-register)
1. If not registered, the app prompts to register (manual launch only).
2. `RegistrationForm`: enter PC name/number, **select laboratory** (loaded from `GET /api/desktop/laboratories`), unit number, review specs preview (OS/CPU/RAM/Storage/GPU), click Register.
3. `AgentWorker.RegisterAsync` → `POST /api/desktop/register` → saves token + identifier → auto-connects. **Server validates per-lab uniqueness:** `unit_number` and `hostname` (PC Name free-text) must be unique within the selected laboratory (422 `errors.unit_number` / `errors.hostname`); same values may repeat across labs. **Friendly error** is shown via `Form1.FriendlyRegisterError`.
4. Server **auto-creates the Computer (lab+unit) and an Asset** `System Unit (PC##)` with `location_id = laboratory.id` + assignment/movement history (see §5). `brand_model` is the `System Unit (PC##)` name (zero-padded).
5. `Register PC` button shows when unregistered; `Unregister` shows when registered.

### Connection (auto — no Start button)
- Registered → `EnsureConnectedAsync` auto-connects (auth + Reverb socket + heartbeat).
- Server card states: **Unregistered** (gray) / **Connected** (green, `Status=Online`) / **Error** (red) / Connecting.
- **Reconnect** button when registered.
- Heartbeat every **5s** reports `status=online` → PC shows online on the web. If the Reverb socket drops, it is **re-established on the next heartbeat** so commands keep arriving in realtime (heartbeat polling is the fallback).

### Lock screen
- Opens via: Enable Lock button, server `lock` command, restart re-lock (`LockStateStore.WasLocked()`), or **auto-lock on inactivity**.
- **Auto-lock:** `AutoLock.Minutes` (persisted `%LocalAppData%\LABSYNC\auto-lock-minutes`, 0 = off) — the UI timer checks `GetLastInputInfo` idle time every second and locks when idle ≥ timeout. The timeout is changed via the **Auto-Lock** dashboard button, which **requires the admin password** (`AutoLockSettingsForm`). The LOCK card sub-label shows the current timeout.
- **Overlay only** (does not call `LockWorkStation`).
- Unlock paths:
  - **Student access key** → server `POST /api/desktop/access` (needs agent connected).
  - **Instructor remote** → server `lock`/`unlock` command via heartbeat/realtime.
  - **Admin password** → `OfflineUnlock.Attempt` (local hash) — works offline/unregistered.
- Hardening: Task Manager disabled while agent runs, `KeyboardGuard` blocks Win+Tab/Alt+Tab, Alt+F4 blocked, Tab blocked, window+tray hidden while locked.
- **Credits overlay:** the footer's centered **CREDITS** button opens an in-form full-screen poster panel (`credits.jpg`) rather than a separate window, keeping the lock screen as the only topmost window; CLOSE, Esc, Enter, or Space closes it and `ResetState()` hides it when the lock reopens.

### Admin password (offline + online)
- Local copy: `AdminCredentialStore` (`%LocalAppData%\LABSYNC\admin-hash`).
- Online copy: **per-computer override** `computers.admin_unlock_hash`, falling back to the **laboratory default** `laboratories.admin_unlock_hash`. The heartbeat returns the effective hash (override wins), so the desktop stays in sync with whichever source changed.
- Change requires the **current** password (when one is set). New hash pushed to server → stored on this **computer** only (`POST /api/desktop/admin-unlock`); offline changes are flagged **pending** and retried on heartbeat.
- Heartbeat returns `admin_unlock_hash` → desktop applies server changes (unless a local change is pending).
- The web console (`/computers/{lab}` → Admin Password) can also push a new hash lab-wide or per-PC; connected agents update instantly via a `set_admin_unlock` command, offline ones sync on reconnect. Hash format is shared (`salt:hex`, `sha256(salt+password)`) so web-set and local-set passwords interoperate.

### Command handling & status sync
- Commands arrive via **Reverb** (instant) and the **heartbeat poll** (fallback). The same command can be delivered by both plus the (now-removed) completion re-broadcast — `AgentWorker` deduplicates by command ID so it executes **once**.
- After executing `lock`/`unlock` the agent **immediately reports the new lock state** (`POST /api/desktop/status`). This report and the heartbeat send are serialized with a SemaphoreSlim so a heartbeat carrying the pre-command state can't overwrite the fresh state on the server.

### LAN bulk control (Master PC app, no backend for the LAN link)
- Purpose: the **Master PC** app controls LAN-connected client PCs for bulk lock/unlock/restart/shutdown/info and admin-password sync. The agent is **client-only** and never listens for inbound LAN connections.
- **Projects:** `LabsyncMaster` (separate solution at `D:\2026 FREELANCE\AVILA\LabsyncMaster`) runs the host listener, settings, local administrator password, teacher login, and Master firewall helper. `labsync-desktop` runs only the outbound client connector. `labsync-lan` contains the shared crypto/messages/command whitelist.
- **Transport:** the Master PC listens on TCP **45873** by default. Clients connect outbound to the configured Master PC IPv4 address. Messages are newline-delimited JSON envelopes encrypted with **AES-256-CBC + HMAC-SHA256**; the shared secret is Base64 (generate at least 16 bytes, 32 generated by the UI).
- **Secret storage:** clients use `%LocalAppData%\LABSYNC\lan-settings.json`; the Master PC uses `%LocalAppData%\LABSYNC\master-settings.json`. Both protect the secret with **Windows DPAPI (current user)**. LAN settings are intentionally **not** in `App.config`, so auto-updates do not overwrite them.
- **Never uses the backend for LAN traffic:** all LAN commands are local. Student access codes remain online-only; the LAN link never stores student/usage/schedule data.
- **Timing/side effects:** clients heartbeat/status every 5s; stale clients are dropped after 30s. The Master console updates live. Client commands use the same `CommandExecutor` path as local commands, so lock/unlock behavior is identical. When a client is connected to the cloud, lock/unlock still reports its state through the existing agent path.
- **No host self-inclusion:** the Master PC is not a lab client and never targets itself in bulk commands. Restart/Shutdown therefore cannot stop the console or command channel.
- **Screen view & file sharing (Master PC → agent, LAN only):**
  - **Screen view:** right-click PC → **View Screen**; Master sends `screen_start` (stream id), agent streams `screen_frame` chunks at ~2 fps (primary screen scaled to max 1024 px wide, JPEG q50, 32 KB chunks, ≤4 MB/frame); closing the viewer / disconnect sends `screen_stop` and clears server stream state. Viewer ignores other PCs' frames; server rejects wrong stream id, out-of-order chunks, and post-stop frames. Multiple viewers can be open (one per PC). View-only.
  - **Live monitor (screen wall):** toolbar **Live Monitor** opens a modeless grid showing every visible PC's screen at once (admin: all connected PCs; teacher: only the active scheduled lab, updated on each context refresh / `RefreshClients`). Each tile has its own stream/tile lifecycle (async start with retry after 3 s, one pending decoded frame per tile, 3.5 s no-frame/stale warning, lock badge). Tiles are added/removed/updated from `MasterForm.RefreshClients`; removal sends `screen_stop`; reconnect (`ConnectedUtc` change) stops the old stream, clears the tile, and starts a new one; closing the wall stops all tile streams. Because `LanHostServer._screenStreams` holds **one stream per client**, wall and single viewers are mutually exclusive: opening Live Monitor closes all viewers, and opening View Screen closes Live Monitor. The server is unchanged by the wall (reuses existing screen messages and `ScreenFrame`).
  - **File sharing:** toolbar **Share File to All** (teacher: **Share File to My Lab**) or per-PC **Send File to This PC...**; confirm dialog then modal progress (Cancel sends `file_cancel`). Master streams each target sequentially: `file_begin` (name/size/chunk total), `file_chunk` (32 KB raw base64, ordered), `file_end` (SHA-256). Agent saves to `%UserProfile%\Downloads\LabSync` via `.labsync-*.part` temp file, verifies SHA-256, sanitizes filename, unique-names duplicates, and replies `result` (`CommandType=file_share`, `CommandId`=TransferId, `completed`/`failed`); `FileReceived` raises tray/dashboard notice. Up to 1 GB / 100,000 chunks; cancelled or failed transfers clean temp files.
  - **Roles:** Administrators can view/share with any connected PC; Teachers only with the active scheduled laboratory's PCs (targets recomputed from backend context and revalidated before screen start/file share; viewers auto-close when a PC leaves scope). Teacher toolbar/menu show share + view; admin-only commands stay hidden.
  - **Rollout:** old agents ignore the new message types; deploy rebuilt agents (with `LanScreenStreamer`/`LanFileReceiver`) to use these features. No backend involvement; audit log gets `screen_view` / `file_share` entries.
- **Admin password sync:** **Sync Admin Password** in the Master console (administrator only) prompts for a client admin password, hashes it, and sends `set_admin_unlock` to all connected clients; each client persists it locally and pushes it to its own cloud computer record (pending until online if needed).
- **Audit:** the agent writes local LAN command/results to `%LocalAppData%\LABSYNC\lan-audit.log`. There is no LAN response visible on the web dashboard.
- **Firewall:** the Master PC needs inbound TCP for the configured port. Master Network Settings offers **Open Firewall Port** (UAC required) and warns if the rule is absent.
- **Rollout:** configure the Master PC first, copy the generated secret to every client, set the Master PC IPv4 and same port on clients. Keep all PCs on the same trusted LAN. A new secret must be deployed to every client before it can reconnect.
- **Console access (two modes):**
  - **Administrator** — local password stored as a salted SHA-256 hash at `%LocalAppData%\LABSYNC\master-password`; first launch creates it, delete the file to reset it, or use **Change Password** in the console header. Full control (all PCs, all commands, network settings, admin-password sync, teacher-account list).
  - **Teacher** — signs in with a **backend** teacher account (`POST /api/master/login` → Sanctum token). The app refreshes `GET /api/master/context` every 30s and shows **only the PCs of the teacher's currently active scheduled laboratory** (Asia/Manila wall clock). Teacher commands are limited to **lock/unlock**, and the target set is re-validated against the schedule before each command. Teacher usernames may be remembered locally; passwords and tokens are never stored.
- **Security boundary:** this is app-layer encryption over plain TCP, intended for a trusted laboratory LAN only; do not expose the port to the internet. DPAPI protection is per Windows user, so moving settings to another user account requires re-entering/generating the secret.

### Background / tray / self-healing
- Window X hides to tray; Exit requires the admin password.
- **Watchdog:** agent + `--watchdog` watch each other (restart within ~30s); Task Scheduler `--watchdog --once` every 5 min as a safety net.
- **Graceful exit:** stop flag set → watchdog stops → no restart. Agent reports `offline`. Exit cleanup runs off the UI thread with a timeout (no deadlock) and never crashes; failures log to `%LocalAppData%\LABSYNC\error.log`.
- **Shutdown:** `WM_QUERYENDSESSION` → best-effort offline report → process ends.

### Offline detection
- Agent killed/closed → server's `labsync:mark-offline` (runs every minute, threshold 60s) marks the PC offline.
- Graceful exit and shutdown send `offline` immediately (best effort).

---

## 5. Backend — endpoints & contracts

All under `/api/desktop`. `device.auth` = `X-Device-Identifier` + `X-Device-Token` headers (middleware `AuthenticateDevice`).

| Method | Route | Auth | Purpose |
|---|---|---|---|
| GET | `laboratories` | no | `{ "laboratories": [{id, code, name}] }` (active labs for the picker) |
| POST | `register` | no | Register/link a PC. Body: `device_identifier, hostname, laboratory_code, unit_number, agent_version, specs{os,cpu,memory,storage,gpu,hostname,agent_version}`. **Per-lab uniqueness** enforced for `unit_number`/`hostname` (422 `errors`). Returns `device.computer_id, device.laboratory, unit_number` and `device_token` **always issued/rotated** (fresh install or re-register). Auto-creates Computer + Asset `System Unit (PC##)` with `location_id = lab` + assignment/movement. |
| POST | `auth` | yes | `{computer:{id,hostname,unit_number,status,lock_state}, laboratory:{...}}` |
| POST | `heartbeat` | yes | `{status, lock_state, agent_version}` → `{server_time, admin_unlock_hash, commands[]}` (`admin_unlock_hash` = per-computer override **or** lab default) |
| POST | `status` | yes | explicit status update |
| GET | `commands` | yes | pending commands |
| POST | `commands/{id}/result` | yes | report completed/failed. **No re-broadcast** (removed — the completion echo caused command re-delivery loops); a completed `lock`/`unlock` **authoritatively sets `computers.lock_state`** server-side |
| POST | `access` | yes | validate + consume student access code, start usage session |
| POST | `usage` | yes | usage session start/end (`action=start\|end`); end also closes the matching `PcAccessSession` and computes `duration_minutes` |
| POST | `admin-unlock` | yes | `{admin_unlock_hash}` → stored on the **computer** (was: laboratory) so one locker's change doesn't apply lab-wide |
| POST | `unregister` | yes | **Always fully removes** the workstation: deletes `PcDevice` + `Computer` + its System Unit `Asset` (peripherals detached → Storage `Available`), session history preserved via `nullOnDelete` |

**Commands** (type): `lock`, `unlock`, `restart`, `shutdown`, `info`, `set_admin_unlock` (payload = hash). Broadcast as `pc.command` on channel `computer.{computerId}` (`PcCommandEvent`, public channel). `PcCommandEvent` and `PcStatusUpdated` implement **`ShouldBroadcastNow`** — they broadcast synchronously and do **not** require the queue worker.

**Stale command expiry:** when a new command is issued for a PC (`ComputerController`, `TeacherMonitorController`), any still-`pending`/`sent` commands for that computer are marked `failed` ("Superseded by a newer command") so an old lock/unlock can't fire out of order after a fresh one.

**Auto-end of usage sessions** (`UsageSession::endActiveForComputer`): an active usage session for a PC is ended automatically (duration computed from `started_at` → `ended_at`, whole minutes ceil) when the PC is **locked** (`lock_state=locked` reported via heartbeat/status → `recordStatus`) or **offline** (`status=offline` in `recordStatus`, or `labsync:mark-offline` marking a stale PC). Idempotent — no-op when no session is active. Applies to any active session type (student_code / teacher_scheduled / admin).

**Registration auto-creates:**
- `Computer(laboratory_id, unit_number, hostname, status=unknown, lock_state=unknown)` if missing.
- `Asset`: category `System Unit`, name = `System Unit (PC##)` (zero-padded unit), `brand_model` same, `location_id = lab`, `asset_tag = "AST-"+6 random chars`, `condition Good`, `status Available` on storage else `In Use`, linked via `computer.asset_id` + `AssetAssignment` + `AssetMovement(TYPE_ASSIGNMENT)`.
- Maps `specs` → `computer.processor/ram/operating_system/storage_summary/gpu`.

**Unregister:** always deletes `Computer` + its System Unit `Asset`; peripherals (`asset_components` where `asset_id = systemUnit`) are detached and returned to Storage (`Available`) via `AssetLocationService` or direct update; `PcDevice` deleted; `pc_access_sessions`/`usage_sessions` null their `computer_id` (history preserved).

### Master PC API (`/api/master`)

Used only by the **LabsyncMaster** app for the teacher sign-in flow. All responses are JSON; clients **must send `Accept: application/json`** or Laravel returns a redirect instead of a validation error.

| Method | Route | Auth | Purpose |
|---|---|---|---|
| POST | `login` | no | Body `{username, password}`. Teacher accounts only (`role=teacher` + a `Teacher` profile); unverified emails are rejected. Returns `{token, user:{id,name,username}, teacher:{id,full_name}}`. Token = Sanctum personal access token named `labsync-master`. Rate limited to 5 attempts/minute per username+IP. |
| GET | `context` | `auth:sanctum` | `{laboratories:[{id,code,name,schedules[],active,computers[]}]}` — the signed-in teacher's scheduled laboratories with an `active` flag (Asia/Manila wall clock). The Master app only shows/controls the labs where `active = true`. |
| POST | `logout` | `auth:sanctum` | Deletes the current Sanctum token. |

---

## 6. App.config (desktop settings)

```xml
<!-- LOCAL (currently active in the working tree): -->
<add key="ServerBaseUrl" value="http://localhost:8003" />
<add key="ReverbHost" value="127.0.0.1" />
<add key="ReverbPort" value="8080" />
<add key="ReverbScheme" value="ws" />
<add key="ReverbAppKey" value="16ac9bd3470f825e" />
<!-- PROD for releases (uncomment and comment LOCAL above): -->
<!-- <add key="ServerBaseUrl" value="https://labsync.devokss.online" /> -->
<!-- <add key="ReverbHost" value="labsync.devokss.online" /> -->
<!-- <add key="ReverbPort" value="443" /> -->
<!-- <add key="ReverbScheme" value="wss" /> -->
<!-- <add key="ReverbAppKey" value="a7f3c9e21b8d4605f3a2" /> -->
<add key="HeartbeatIntervalSeconds" value="5" />
<add key="LaboratoryCodeOverride" value="" />
<add key="UnitNumberOverride" value="" />
<add key="OfflineAdminHash" value="salt:hex" />   <!-- fallback only -->
<add key="AgentVersion" value="1.1.6" />
```

**When the server IP changes**, update: `App.config` `ServerBaseUrl` + `ReverbHost` (every deployed agent, then restart the agent — config is read at startup), backend `.env` `APP_URL` + `REVERB_HOST` (and `REVERB_APP_KEY` must match `ReverbAppKey`), and `vite.config.ts` `server.hmr.host`, then rebuild the frontend (`npm run build`) and re-run `php artisan config:clear`. Production values use `https://labsync.devokss.online:443/wss` with `a7f3c9e21b8d...`; local dev uses `http://localhost:8003` plus `127.0.0.1:8080/ws` with `16ac9bd3...`.

---

## 7. Build & run

### Desktop
```
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" labsync-desktop.sln /t:Build /p:Configuration=Debug
```
- `labsync-desktop.exe --autostart` → runs hidden in the tray (creates watchdog + scheduled task).
- `labsync-desktop.exe --watchdog` / `--watchdog --once` → watchdog modes.
- **The csproj is old-style: every new `.cs` file must be added to `<Compile Include=...>` manually.** (`ApiParse.cs` added for friendly errors.)

### Installer + auto-updater
- `installer\LabSyncSetup.iss` → per-user installer (`%LocalAppData%\Programs\LabSync`, no admin). Build:
  ```
  & "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\LabSyncSetup.iss
  ```
- **Self-update:** on startup and every 6h the agent checks the GitHub latest release (`GitHubOwner`/`GitHubRepo` in `App.config`, public `DevOkss/LABSYNC-AGENT`, no token) against `AgentConfig.AgentVersion`. If newer and the PC is unlocked, it downloads the release zip to `%LocalAppData%\LABSYNC\update\`, spawns the new exe with `--selfupdate <staging> <install>`, which stops watchdog + agent, replaces the installed files, and relaunches. *Previous private repo `LABSYNC-REMOTE-DESKTOP` was retired due to PAT expiration; public repo requires no `GitHubToken`.*
- Release workflow (version bump, Release build, ISCC, zip, `gh release create`): see **`RELEASE.md`**. Each release uploads **both** the update zip and the setup exe to `DevOkss/LABSYNC-AGENT`. Fully automated via **`build-release.ps1 -Version X.Y.Z`** (add `-DryRun` to build without pushing).

### Backend (dev)
- API: `php artisan serve --port=8003` (must match `ServerBaseUrl`; local App.config uses `http://localhost:8003`).
- Realtime: `php artisan reverb:start` (port 8080, binds `0.0.0.0`).
- `pc.command` / `pc.status.updated` broadcasts are **synchronous** (`ShouldBroadcastNow`) → the queue worker is **not** required for lock/unlock/status flow. Run `php artisan queue:work` anyway for the remaining queued broadcasts.
- Offline detection → needs: `php artisan schedule:work` (or cron `* * * * * php artisan schedule:run`).
- Migrations: `php artisan migrate`. Lookup seed: `php artisan db:seed --class=LookupDataSeeder` (creates System Unit category, Good condition, Assigned status, labs).
- **Brevo OTP:** `MAIL_MAILER=smtp`, `MAIL_HOST=smtp-relay.brevo.com:587`, `MAIL_SCHEME=` (empty, STARTTLS auto), `MAIL_USERNAME=912666002@smtp-brevo.com`, `MAIL_PASSWORD=xsmtpsib-...`, `MAIL_FROM_ADDRESS=christopher.casipong16@gmail.com`. `OtpService` 3-min expiry, 60s throttle, 5 attempts; `phpunit.xml` uses `MAIL_MAILER=array`.

---

## 8. Known gotchas (learned the hard way)

1. **ReaLTaiizor `MaterialButton` text color** is skin-driven; `ForeColor` is ignored. White text on maroon requires `MaterialColorScheme(..., MaterialTextShade.WHITE)` + `UseAccentColor`. The input field uses a **plain `TextBox`** (MaterialTextBoxEdit is obsolete/gray).
2. **`ProcessCmdKey => true` blocks all typing** — only block `Tab` (lock screen).
3. **Single-line `TextBox` height is font-locked** — center it manually in a taller pill.
4. **`DrawToBitmap` misses overlays / shows DPI/title-bar artifacts** — verify UI with a real screen capture (`CopyFromScreen`), not DrawToBitmap.
5. **Win+Tab / Alt+Tab** can't be blocked by normal key handling — a low-level `WH_KEYBOARD_LL` hook is required (already in `KeyboardGuard`).
6. **The running app locks `bin\Debug\labsync-desktop.exe`** — close it (and its watchdog) before rebuilding; also delete the `LabSync Watchdog` scheduled task and restore the `DisableTaskMgr` registry value after manual tests.
7. **Watchdog + scheduled task** point at the **current exe path** (bin\Debug during dev). In production the exe must be installed to a stable path.
8. **`App.config`** is currently LOCAL-active with `ReverbAppKey` `16ac9bd...`; release builds use prod `a7f3c9e21b8d...` (must match backend `.env` `REVERB_APP_KEY`).
9. **DPI**: the app is DPI-unaware; Windows stretches it on scaled displays (screen coordinates = logical × scale).
10. **Backend realtime** for `pc.command` / `pc.status.updated` is now **synchronous** (`ShouldBroadcastNow`) — no `queue:work` needed for the lock/unlock flow. Heartbeat polls commands every **5s** regardless, and the agent **auto-reconnects the Reverb socket** on each heartbeat if it drops.
11. **Images are embedded in the resx as base64** — replacing `Resources\icon.ico` / `logo.png` / `bg.png` / `credits.jpg` on disk does **not** update the app until the resx `<data>` values are re-encoded (update `Resources.resx` + rebuild).
12. **Graceful exit** must never block/crash: the offline report + worker stop run on a background thread with a timeout; failures are logged to `%LocalAppData%\LABSYNC\error.log`.
13. **Commands can be delivered twice** (Reverb + heartbeat poll) — `AgentWorker` deduplicates by command ID. The old `commands/{id}/result` re-broadcast (which echoed the command back to the agent) was **removed** server-side; it caused lock/unlock oscillation.
14. **Stale heartbeat vs fresh lock state** — a heartbeat request built before a lock/unlock could overwrite the new state if it arrived after the status report. The agent serializes the heartbeat send and lock-state reports with a SemaphoreSlim, and `commands/{id}/result` authoritatively sets `computers.lock_state` on completion. Don't "optimize" this away.
15. **Stale pending commands** — old `pending` commands are marked `failed` ("Superseded") server-side whenever a new command is issued for a PC, so an old lock/unlock can't fire after a fresh one. Don't remove that expiry.
16. **`App.config` is read at startup** — after changing `ServerBaseUrl`/`ReverbHost` (IP change), every agent must be **restarted** to pick up the new values; a running agent keeps using the old IP.
17. **Admin unlock hash is now per-computer** — `computers.admin_unlock_hash` overrides the `laboratories.admin_unlock_hash` default. The desktop's own password push stores on its computer only; the web can push lab-wide (clears overrides) or per-PC.
18. **`LabSyncApiException.ResponseBody` is the raw JSON 422 body** — `Form1.FriendlyRegisterError` parses `errors` (`errors.unit_number[0]`, `errors.hostname[0]`) for a friendly “Registration blocked” message; don't show the raw exception (it leaks JSON). `ApiParse.SafeParseObject` prevents crashes on malformed bodies.
19. **`REVERB_APP_KEY` must match `ReverbAppKey`** — desktop `App.config` `ReverbAppKey` and backend `.env` `REVERB_APP_KEY` must be identical (`16ac...` local, `a7f3c9e...` prod) or Reverb auth fails with 403.
20. **PC Name (hostname) is free-text per-lab** — validated as unique within the laboratory only; same name may repeat across labs.

21. **LAN settings are deliberately separate from App.config.** Clients use `%LocalAppData%\LABSYNC\lan-settings.json`; the Master PC uses `master-settings.json`. The updater replaces `App.config`, so LAN keys there would be lost or overwrite per-PC settings. Do not add LAN keys to `App.config`.
22. **Every client must use the exact same secret and port as the Master PC.** Rotating the secret in Master Network Settings immediately disconnects old clients and they cannot reconnect until the same secret is saved on each client.
23. **The Master PC is not a lab client.** The host app does not execute bulk commands locally, so Lock All cannot lock the console PC and Restart/Shutdown All cannot stop the listener.
24. **The agent is client-only.** Do not add a listener, Host Console, include-host option, or firewall helper back to `labsync-desktop`; those belong to `LabsyncMaster`.
25. **Server-issued lock/unlock is rejected.** `AgentWorker.HandleCommandAsync` fails `lock`/`unlock` commands from the backend. Unlock is only PC Access Code, admin password, or the Master PC LAN command. Do not restore the old server path.
26. **LAN is a trusted-LAN feature.** The app-layer envelope protects command content, but the listener is plain TCP with no TLS/certificate pinning; do not port-forward it or expose it outside the laboratory network. The Master PC listens on IPv4 `IPAddress.Any`; clients must use the Master IPv4 address, not a hostname that may resolve to IPv6.
27. **Laravel API clients must send `Accept: application/json`.** Without it, a 422 validation error comes back as an HTML redirect (HTTP 302 to `/`) instead of a JSON error body, which makes the app look like it "logged in with no token".
28. **The Master app and the agent are separate solutions AND separate repositories.** `labsync-desktop.sln` builds only the agent + `labsync-lan`; the Master app lives in its own repo (<https://github.com/DevOkss/LabsyncMaster>) with its own `LabsyncMaster.sln`, `build.ps1` and `build-release.ps1`. The Master repo is self-contained: it vendors a copy of `labsync-lan` and `Newtonsoft.Json.dll`, so a clone builds without NuGet restore. **Keep both `labsync-lan` copies identical** when the protocol changes.
29. **Teacher scope is enforced in the Master app, not by the LAN link.** The teacher target list is recomputed from the backend schedule before every lock/unlock, and the LAN bulk send takes an explicit client-ID filter. Do not send teacher commands without that filter.
30. **The Master PC reads its runtime configuration from `labsync-master.env`** (next to the exe), not from `App.config`. Precedence: process environment variable → env file → `App.config` → built-in default. The installer ships the file with `onlyifdoesntexist`, so reinstalling never overwrites a deployment's server URL.
31. **The Master PC auto-updates from its own GitHub releases** (`DevOkss/LabsyncMaster`). `build-release.ps1` bumps the version, builds, tags `vX.Y.Z` and publishes the zip + setup; the app checks `/releases/latest`, stages the zip in `%LocalAppData%\LABSYNC\update` and replaces its files through the `--selfupdate` mode. The self-update skips `labsync-master.env` so deployment config survives an update.
32. **LAN media limits are shared in `LanMedia.cs` (keep both repo copies identical).** 32 KB raw chunks are the maximum that fit the 64 KB encrypted wire cap; do not raise `ChunkBytes` or `LanCrypto.MaxWireBytes` without changing the protocol. Screen view and file transfer are newline-delimited encrypted JSON like commands; old agents ignore them. File transfers write only inside `Downloads\LabSync` (filename sanitized, temp `.part` file removed on failure/cancel), and `FileEnd` returns a `result` message routed through `CommandCompleted`.
33. **Teacher scope also applies to screen view, Live Monitor, and file sharing.** The Master app refreshes `/api/master/context` and revalidates the client IDs from `_visibleClients` before starting a screen stream or sending a file; never bypass that filter for teachers. `RefreshClients` closes viewer windows whose PC is no longer visible and pushes the visible client list to an open `MasterScreenWallForm` so out-of-scope tiles/streams are removed.
34. **Only one screen stream per client (`LanHostServer._screenStreams`).** Do not let `MasterScreenWallForm` and `MasterScreenViewerForm` stream the same PC at once: `MasterForm` closes all viewers before opening Live Monitor and closes the wall before opening a viewer. A wall tile stops its old stream id before starting a new one on reconnect, and an in-flight `StartScreenStreamAsync` that finishes after tile removal/close is stopped as an orphan. Preserve this mutual exclusion if adding more live-screen UIs; single viewers and wall both reuse the same screen protocol with no agent change.

---

## 9. Verification approach (how we test)

- Temporary C# probes (compiled with the .NET Framework `csc`) reference the built assemblies and drive the real forms/APIs, printing status + saving screenshots. They run from a temp dir to avoid stale-assembly issues.
- **LAN probe:** crypto round-trip + tamper rejection, client settings DPAPI round-trip/plaintext-secret check, wrong-secret client rejection, Master handshake, client `info` execution, and Master UI forms constructed/shown in an STA probe. Server-issued `lock`/`unlock` rejection is covered by the backend/desktop validation contract.
- **LAN media probes:** fake encrypted clients against a real `LanHostServer` verify screen stream start/stop, strict frame reassembly (wrong stream/out-of-order/post-stop ignored, disconnect clears stream state), single/bulk file send, empty file, SHA-256, 64 KB wire cap, cancellation (`file_cancel` + `OperationCanceledException`), and that a real `LanFileReceiver` accepts Master-produced messages (including traversal sanitization, duplicate naming, checksum mismatch, out-of-order, cancel). A real `LanClient` against a fake Master verifies agent screen streaming (`screen_start`→valid JPEG frames≤1024px→`screen_stop`), file receive to Downloads\LabSync, `file_share` result, `FileReceived`, checksum rejection, and cancel cleanup. `MasterScreenViewerForm`/`MasterScreenWallForm`/`MasterFileShareForm`/toolbar/menu visibility for admin and teacher are checked by reflection/UI smoke probes. `WallProbe` connects two fake encrypted agents to a real `LanHostServer` and drives a real `MasterScreenWallForm`: two live tiles + `screen_start`s, live frame display and no-frame warning, tile removal/`screen_stop`, reconnect old-stream stop + new stream, re-add, wall close stopping all streams and clearing server stream state, empty-state admin/teacher messages, and no duplicate tiles. The same probe runs inside an `Application.Run` UI loop, injects the real `MasterForm` server/visible clients, and verifies its toolbar methods: Live Monitor starts wall streams; opening a single viewer closes the wall and stops every wall stream; closing the viewer stops its stream; reopening the viewer then Live Monitor closes the viewer, stops its stream, and restarts streams for all wall tiles; `CloseWallIfOpen` clears the reference and stops every stream. Toolbar probes also measure button text widths and assert every visible button fits at minimum width.
- **Master probe:** teacher API login (bad password rejected, good password token issued, bad bearer token → unauthorized), admin/teacher login-form tabs, DPAPI round-trip for the Master password and settings (no plaintext secret), teacher grid shows **only the active laboratory**, teacher toolbar hides the administrator commands, and a teacher lock command reaches the active lab client while **never** reaching a client in another laboratory.
- **Master design probe (offline):** env-file parsing (comments, quotes, booleans, integers, missing file → fallbacks, process env override), embedded logo + icon loading, updater version parsing, and that both forms render with the logo, the branded card and the **Check for Updates** control (hidden for teachers).
- **Master update probe (online):** the GitHub release check finds the published release and its zip asset for an older local version, reports "no update" for a current install, and downloads + stages the release package.
- Backend: direct HTTP calls (Invoke-RestMethod) + `php artisan tinker` to inspect DB state; register → heartbeat → admin-unlock → unregister round-trips verified live. **422 `errors` JSON for duplicate unit/hostname per lab** verified via `Invoke-RestMethod` against `POST /api/desktop/register`.
- UI colors/geometry are validated by **pixel-sampling real screen captures**.

---

## 10. Notes for the next update

- Adding a desktop feature → new `.cs` + csproj entry; keep `LockHandlers`/`AgentWorker.Current` decoupling; respect the tray/background model; keep lock hardening (KeyboardGuard, Tab-block, Alt+F4 block, overlay-only lock); keep exit cleanup non-blocking + logged.
- Changing a UI image → re-embed the new bytes into `Resources.resx` and rebuild.
- Adding a backend endpoint → `routes/api.php` + `DesktopController` method; keep the device-auth header contract; update this file.
- If the backend sends new fields, keep heartbeat responses additive (`admin_unlock_hash` pattern).
- **Server IP changed?** Update `App.config` (`ServerBaseUrl`, `ReverbHost`) on every agent + restart; `.env` (`APP_URL`, `REVERB_HOST`); `vite.config.ts` (`server.hmr.host`); rebuild the frontend; `php artisan config:clear`. See §6. Local uses `http://localhost:8003` + `127.0.0.1:8080/ws`; production uses `https://labsync.devokss.online:443/wss`.
- **Admin unlock hash** is resolved as `computers.admin_unlock_hash ?? laboratories.admin_unlock_hash` (`DesktopController::adminUnlockHashFor`) — keep that precedence when changing auth flows.
- **Keep command flow rules intact:** no re-broadcast on `commands/{id}/result`; expire stale pending commands on new issuance; desktop must dedupe by command ID and serialize lock-state reports with the heartbeat.
- **Keep registration rules:** per-lab `unit_number`/`hostname` uniqueness; `System Unit (PC##)` naming; `location_id = lab` with assignment/movement; `device_token` always issued/rotated (never null).

