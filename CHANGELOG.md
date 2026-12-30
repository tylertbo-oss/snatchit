# Changelog

## 2.8.0 - Studio

### Added

- Pick a screen color with **Ctrl+Alt+C**, the capture panel or the tray menu. Change the shortcut in Settings. Existing shortcuts and presets keep their bindings.
- Press **I** in the image editor to sample a pixel from the image and its annotations. In either picker, use the arrow keys for precision, click or press **Enter** to copy HEX, or hold **Shift** to copy RGB. Press **Esc** to cancel.
- Reuse the last six distinct sampled colors from the **Recent colors** row. SnatchIt saves them locally across sessions.

### Changed

- Studio brings consistent typography, spacing and orange-red controls to the editor, capture panel, Settings, welcome screen and dialogs.
- The editor moves tools into **More** as the window narrows. The properties panel groups related controls and keeps swatches in an even grid.
- The library reuses visible tiles and limits thumbnail memory. It now shows loading previews, actions on hover or keyboard focus, and separate states for an empty library, no matches and failed searches.
- The region selector, magnifier, countdown and capture preview have clearer controls. The recording bar separates Stop from Discard and shows when recording is paused.
- Keyboard focus is easier to see. The interface uses system colors in High Contrast and respects the Windows animation setting.

### Fixed

- Arrow keys now adjust focused editor controls. Shift+Tab moves back through shortcut fields.
- Clipboard, file and device failures have better diagnostics and clearer feedback.

### Security

- The updater checks the downloaded installer against the release's **SHA256SUMS.txt** before launching it. Missing, malformed, duplicate or mismatched checksums stop installation.
