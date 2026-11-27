# SCT Makro — Project Rules & Invariants

## 1. Architecture & Runtime
- **Standalone Zero-Dependency Native Binary:** `SCTMakro.exe` is compiled locally from `SCTMakro.cs` using .NET Framework 4.x `csc.exe` (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`) with `assets\app.ico` embedded both as Win32 icon (`/win32icon:`) and assembly resource (`/resource:...,sctmakro.app.ico`).
- **C# 5.0 Compatibility:** `SCTMakro.cs` MUST strictly adhere to C# 5.0 syntax (no `$""` interpolation, `?.`, `nameof`, inline `out` declarations, or expression-bodied members) so both `build.ps1` and the in-app `SelfUpdater` always compile on stock Windows 10/11 without installing extra SDKs.
- **UTF-8 BOM Safety:** `SCTMakro.cs` MUST remain UTF-8 with BOM (enforced automatically by `build.ps1` and `SelfUpdater`) and compiled with `/codepage:65001` so Turkish UI labels render cleanly.
- **No `.exe` in GitHub Repo:** Compiled binaries (`SCTMakro.exe`, `*.old*`) are NEVER committed or uploaded to GitHub. GitHub hosts source + manifest + icon only; clients verify SHA-256 hashes and rebuild locally with `csc.exe`.

## 2. Macro Engine & Input Safety Invariants
- **1ms Precision Timer Hygiene:** Every `timeBeginPeriod(1)` call MUST be paired with `timeEndPeriod(1)` when the macro stops or exits.
- **Hardware ScanCode + Extended Key Delivery:** Keyboard injection uses `SendInput` with `KEYEVENTF_SCANCODE` (and `KEYEVENTF_EXTENDEDKEY` for extended keys such as arrows/nav/right modifiers) plus a realistic press-hold window so DirectInput/RawInput games never drop clicks.
- **Injected Event Loop Prevention:** Both `WH_KEYBOARD_LL` and `WH_MOUSE_LL` callbacks MUST ignore synthetic events (`LLKHF_INJECTED` / `LLMHF_INJECTED` / `LOWER_IL_INJECTED` and `SCT_EXTRA_INFO`) so the macro never triggers its own hotkey or capture mode.
- **Guaranteed Key-Up Release:** Stopping the macro mid-cycle MUST always send a matching key/button UP event so no key or mouse button ever gets stuck held down.
- **Global Panic Guard:** `Ctrl + Shift + Esc` ALWAYS stops the macro immediately regardless of window focus.

## 3. GitHub Auto-Update & Build ID Invariants
- **Build ID Synchronization (CRITICAL):** `Program.APP_VERSION` and `Program.APP_BUILD_ID` in `SCTMakro.cs` MUST strictly match `version` and `buildId` in `version.json`.
- **Fail-Closed SHA-256 Verification:** `SelfUpdater` MUST reject updates if any required file hash (`SCTMakro.cs`, `app.manifest`, `assets/app.ico`) is missing, empty, or mismatched, or if `APP_BUILD_ID` inside downloaded `SCTMakro.cs` does not match `version.json`.
- **Atomic Release Push:** `node scripts/push-github.mjs` updates `version.json` hashes, verifies invariants, blocks `.exe` uploads, and commits all tracked files atomically to `mrzaknafein/SCT-Makro` (`main`).
- **Token Hygiene:** NEVER hardcode or commit GitHub Personal Access Tokens anywhere in the repository. `scripts/push-github.mjs` reads the token only from environment variable `SCT_GITHUB_TOKEN` / `GITHUB_TOKEN` or local external file `C:\Users\Çağatay\.gemini\config\sct_github_token.txt`.
