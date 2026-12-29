# SnatchIt – Windows test plan

Run these checks on Windows 11 with sample data. Record the commit, Windows version, graphics
hardware, display layout and scaling. For each failure, record the steps, expected behavior and
actual result. Review `%LOCALAPPDATA%\SnatchIt\snatchit.log` for private details before sharing relevant lines.

---

## 0. Build and install

- [ ] Install the tools: `winget install Microsoft.DotNet.SDK.10`, `winget install JRSoftware.InnoSetup`, `winget install Gyan.FFmpeg`.
- [ ] From the `snatchit` folder run `powershell -ExecutionPolicy Bypass -File .\build\build.ps1`.
      Expect: tests pass, `found encoder h264_nvenc`, `hevc_nvenc` and `av1_nvenc` (the 4080 Super supports all three), and `artifacts\installer\SnatchIt-Setup-<version>.exe`.
- [ ] Run the installer with the defaults. Expect no admin prompt (per-user install), Start menu entries for SnatchIt, SnatchIt Library and SnatchIt Instructions, and SnatchIt opening at the end.
- [ ] Run the installer again over the top while SnatchIt is running. Expect SnatchIt to close by itself, the upgrade to finish, and SnatchIt to start again.
- [ ] Double-click a `.sdsteps` file and a `.snatchit` file. Both open in SnatchIt.

## 1. First run, tray and look

- [ ] The tray icon appears. Left-click shows the floating capture toolbar; right-click shows the menu.
- [ ] If Snipping Tool owns Print Screen, verify that the welcome prompt offers a choice. Decline first and confirm Windows keeps the key. On a fresh profile, accept and verify SnatchIt can use Print Screen or directs you to Windows Settings.
- [ ] Settings > General: switch Light, Dark and System. Every open window (toolbar, editor, library, recorder bar, GIF creator, instruction builder) follows the switch without a restart.
- [ ] Icons render everywhere (Segoe Fluent Icons). No boxes or missing glyphs.
- [ ] Toggle switches in Settings look like Windows 11 switches and work with the keyboard.
- [ ] Sign out and back in. SnatchIt starts in the tray (Settings > Start SnatchIt when I sign in).

### Studio appearance and keyboard

- [ ] Repeat the capture, editor and library checks in light, dark and a Windows contrast theme at 100%, 150% and 200%. Move windows between monitors with different scaling. Check that labels, dialogs and actions stay visible.
- [ ] Change the Windows accent to blue. In light and dark themes, primary buttons, sliders and checks keep the orange-red accent. In a contrast theme, confirm focus and selection remain distinct.
- [ ] Tab and Shift+Tab through Settings, including shortcut boxes. Use Space to toggle a switch. Turn off Windows animation effects and verify switches and panels update immediately.
- [ ] Test the capture panel and tray menu with the keyboard. Check that Esc cancels a countdown and the capture notification offers working Edit and Copy actions.

## 2. Screenshots

Use two monitors with **different scaling** for this section, for example 150% and 100%. Add a third monitor or portrait orientation if you have one.

- [ ] Print Screen: the region overlay covers every monitor, frozen at the moment of the press. Moving between monitors is smooth and the crosshair lines line up with real pixels on both.
- [ ] The magnifier follows the pointer, shows the exact pixel under it, and its coordinates match the pixel you end up capturing. Arrow keys move one pixel.
- [ ] Hovering a window highlights it. A click captures exactly that window, including on the 100% monitor while the main monitor is at 150%.
- [ ] Drag a region that **spans both monitors**. The image is complete with no gap, offset or scaling seam at the border.
- [ ] Ctrl+Print Screen (window): rounded corners and shadows are clean, with no wallpaper behind the corners. Try a window that's partly off-screen.
- [ ] Shift+Print Screen (full screen): one image of the whole desktop, at full resolution on both monitors.
- [ ] Ctrl+Alt+M: only the monitor under the pointer.
- [ ] Ctrl+Alt+D (delayed): the countdown shows, and an open menu or tooltip is still visible in the capture.
- [ ] Ctrl+Alt+S (scrolling): capture a long web page and a long document in Explorer or Word. The stitched result has no repeated or missing rows. A sticky header is not repeated.
- [ ] After each capture, the image is on the clipboard (paste into Paint or Teams) when "Copy to clipboard" is on.
- [ ] SnatchIt's own toolbar never appears in a capture.
- [ ] Ctrl+Alt+L repeats the last region.
- [ ] Ctrl+Alt+T (OCR region) puts the recognised text on the clipboard.
- [ ] Settings > Shortcuts: change a shortcut, then try one that another app already owns. SnatchIt says it's taken.

### Screen and photo color pickers

- [ ] Open a test PNG with a solid `#123456` block next to a different color. Disable **Show the magnifier** for ordinary captures. Start the picker with Ctrl+Alt+C, **Pick color** on the capture panel, and **Pick a screen color** in the tray. The picker still shows the magnifier.
- [ ] Sample the solid block on each monitor, including one left of the primary display. Paste into Notepad. A click copies `#123456`. Shift+click copies `rgb(18, 52, 86)`. Verify that the library count and last capture region stay unchanged.
- [ ] Open the PNG in the editor, zoom and scroll. Choose **Pick color** or press I. Check the preview over the original image and a filled annotation. Sampling leaves the image and undo history intact.
- [ ] In both pickers, cross a color boundary one pixel at a time with arrow keys. Test Enter for HEX and Shift+Enter for RGB. Press Esc and confirm the clipboard and recent colors stay unchanged.
- [ ] Sample seven distinct colors across both pickers and repeat one. Restart SnatchIt. Confirm **Recent colors** contains the six most recent distinct colors, newest first. Use a sample for an arrow.
- [ ] Change the screen picker shortcut under **Settings > Shortcuts**. Confirm the new combination works after restart. Check that an existing custom Ctrl+Alt+C binding survives an upgrade.

## 3. Screenshot editor

- [ ] Narrow the editor until tools move into **More**. Invoke Crop there and widen the window again. Verify that every tool remains reachable and the labels stay readable.
- [ ] Tab through toolbar tools and swatches. Choose a swatch with Space. With an annotation selected, focus a slider and use the arrow keys. Only the slider should move. Check that A selects Arrow when focus returns to the canvas.

- [ ] Arrows, rectangles, ellipses, lines, text, highlighter and pen draw where the pointer is, at 100% and 150% scaling and when zoomed in.
- [ ] Step markers number themselves 1, 2, 3. Deleting #2 renumbers the rest.
- [ ] Blur and pixelate hide the content in the saved PNG, not just on screen. Open the saved file in another viewer to check.
- [ ] Crop, resize, rotate left and right, and flip.
- [ ] OCR panel: the text is right, and Copy works.
- [ ] Undo and redo walk back through every kind of change, including crop and resize.
- [ ] Combine: pick 3 captures from the library and combine them side by side and stacked.
- [ ] Save, close and reopen from the library. The annotations are still editable.

## 4. Video recording

### Basics
- [ ] Ctrl+Alt+R: pick a region. The countdown runs, a red border marks the area (not shown in the video), and the control bar appears outside the area.
- [ ] Record a window. Move the window during recording. The video follows it.
- [ ] Tray > Record full screen records the monitor under the pointer.
- [ ] Record on the **150% monitor** and then the **100% monitor**. Both are sharp and correctly sized with nothing cut off.
- [ ] Pause and resume twice (Ctrl+Alt+P or the bar). The final video has no frozen frames or jumps in the paused gaps, and the audio stays in sync after each resume.
- [ ] Stop (Ctrl+Alt+X). The file is added to the library and the video editor opens.
- [ ] Discard asks first and deletes the file.

### Audio
- [ ] Microphone only, system audio only, then both. Each recording has only the tracks you chose.
- [ ] With both on, mute each one from the control bar during recording. The muted part is silent in that track only.
- [ ] Unplug or disable the microphone before recording. SnatchIt warns and records without it instead of failing.
- [ ] Play audio at 44.1 kHz (most music) while the output device is set to 48 kHz. There's no pitch shift or crackle.

### Audio and video sync (measured)
1. Make a sync test clip with the bundled FFmpeg (a white flash and a beep at the start of every second):
   ```
   "%LOCALAPPDATA%\Programs\SnatchIt\ffmpeg\ffmpeg.exe" -f lavfi -i "color=black:s=1280x720:r=60,drawbox=c=white:t=fill:enable='lt(mod(t\,1)\,0.1)'" -f lavfi -i "sine=f=1000:sample_rate=48000,volume='if(lt(mod(t\,1)\,0.1)\,1\,0)':eval=frame" -t 60 -c:v libx264 -c:a aac sync-test.mp4
   ```
2. Play `sync-test.mp4` full screen in Media Player and record that monitor with system audio for 10 minutes. Pause once in the middle for about 20 seconds.
3. Open the recording in SnatchIt's video editor and step frame by frame (← and →) to a flash. The beep should start within **one frame (about 17 ms at 60 fps)** of the flash, both at the start and at the end of the 10 minutes.
- [ ] Offset at the start: ____ ms. Offset at the end: ____ ms. Expect both within ±40 ms, with no growth over time.

### Performance (RTX 4080 Super)
- [ ] Record a 4K or 1440p monitor at 60 fps while running a game or a 4K video. Task Manager shows "Video Encode" load on the GPU (NVENC), and SnatchIt's CPU use stays low (around 5% or less of the 9700X).
- [ ] Probe the file: `ffprobe -v error -show_entries stream=codec_name,avg_frame_rate,width,height -of compact recording.mp4`. The frame rate is the one you set, and the size matches the area.
- [ ] In a 10-minute 60 fps recording, `ffprobe -count_frames` gives roughly 36,000 frames (fewer only if the screen was idle).
- [ ] Settings > Video > Encoder set to Processor. Recording still works, without NVENC.
- [ ] Record for 30 minutes. Memory use in Task Manager stays flat.

### Cursor and clicks
- [ ] Cursor highlight follows the pointer smoothly in the video.
- [ ] Left and right clicks show rings in their colours in the video.
- [ ] With cursor recording off, there's no cursor in the video.

## 5. Video editor and exports

- [ ] The video plays in the editor. If it says Windows can't play it, install the "HEVC Video Extensions" or "AV1 Video Extension" from the Microsoft Store for those codecs. MP4 with H.264 should always play.
- [ ] The frame strip shows thumbnails. I and O set the in and out points. Dragging the handles trims.
- [ ] Export MP4 (H.264, HEVC and AV1 with NVENC), WebM (VP9 with Opus) and GIF. Each one plays in a browser, and the trim is exact to about one frame.
- [ ] Export with both audio tracks. The exported file keeps both tracks.
- [ ] "Trim this recording" replaces the file, and the library entry updates its length and thumbnail.
- [ ] Cancel an export halfway. No partial file is left behind.

## 6. GIF creator

- [ ] Open from the video editor (GIF format) and from the tray menu (Make a GIF from a video). The trim carries over.
- [ ] The size estimate appears right away and then gets more exact. Compare it with the real size after saving: within about 25%.
- [ ] Discord preset with a 20-second clip: if the estimate is over the limit, "Make it fit" lowers the settings and the saved GIF is under 10 MB.
- [ ] Teams and Documentation presets give GIFs that play correctly when pasted into Teams and in a Word document.
- [ ] Changing frame rate, width, colours, dithering, speed and loop all change the output.

## 7. Instruction builder

- [ ] Ctrl+Alt+I starts recording steps. Click through a real IT task (for example, opening Settings > Accounts > Sign-in options).
- [ ] Each click makes one step. Clicks on SnatchIt's own recording panel don't.
- [ ] **Timing:** each screenshot shows the screen **before** the click took effect, with the red ring on the item you clicked. Note any step where the screenshot shows the result of the click instead.
- [ ] **Step text:** titles name the control you clicked, for example "Click **Sign-in options**". Note any step that says only "Click here" or names the wrong control.
- [ ] A double-click becomes one "Double-click" step. A right click becomes a right-click step when that setting is on.
- [ ] Pressing Enter makes a step when "Capture on Enter" is on.
- [ ] Ctrl+Alt+A adds a step without clicking. Pause stops capturing; Resume restarts it.
- [ ] Finish opens the builder with all steps. Cancel asks first and drops them.
- [ ] In the builder: drag to reorder, Alt+Up and Alt+Down, duplicate, delete, then "Undo delete".
- [ ] Edit a title and description, using `**bold**` for a button name. Add a Note, a Tip and a Warning.
- [ ] Annotate opens the editor. Add an arrow and a blur, save, and close. The builder shows the annotated image.
- [ ] Record steps again from the builder. The new steps are added at the end.
- [ ] Add steps from a region capture, an image file, the clipboard, and a text-only step.
- [ ] Fill in Document details (ID, version, purpose, scope, prerequisites, revisions).
- [ ] Export PDF, Word, HTML and Markdown with each of the four built-in templates. Check numbering, headings, images, notes, header and footer, table of contents and title page. Open the Word file in Word without a repair prompt.
- [ ] Templates: duplicate "IT SOP", change the accent colour, font, logo and classification label, then export again. The changes appear. Built-in templates can't be edited.
- [ ] Save, close and reopen the `.sdsteps` file from the library. Everything is still there.

## 8. Library

- [ ] In a fresh library, use the empty-state capture button. Search for a missing term and clear the search from the empty results.
- [ ] With at least 3,000 sample captures, scroll rapidly and resize thumbnails while a visible tile is selected. Check for pauses, wrong thumbnails and lost selection as more items load.
- [ ] Check that placeholders resolve into previews. Reach tile actions by hovering and by keyboard focus. Confirm the action affects the intended capture after scrolling.

- [ ] All captures, recordings, GIFs and instruction files appear with thumbnails.
- [ ] Search finds a word that only appears inside a screenshot (OCR), a filename, a tag, `type:video`, and a date range.
- [ ] Favourites and collections work, and a capture can be in two collections.
- [ ] Settings > General > Saving: change the folder to another drive. New captures go there, and the old ones are still listed.
- [ ] Copy a PNG into the storage folder by hand. It appears in the library after a restart.
- [ ] Settings > Library > Automatic cleanup: set "delete after 1 day", then run it. Favourites are kept, and the preview lists exactly what will go.

## 9. Offline use, privacy and updates

- [ ] Turn off networking (Wi-Fi off or the cable out) and repeat a capture, a recording, an export and an instruction export. Everything works.
- [ ] With **Settings > About > Check for updates automatically** off, restart online. Watch Resource Monitor while capturing, sampling colors and exporting locally. Without requesting an update or opening external links, expect no connections from SnatchIt or FFmpeg.
- [ ] On a fresh unmanaged profile, confirm automatic checks are on by default. Observe the daily GitHub release check. No installer should download automatically.
- [ ] On a disposable Windows installation with an older build, use **Get update**. Verify the release checksum file and installer download, and that installation starts only after verification. Run `dotnet test tests/SnatchIt.Core.Tests -c Release --filter FullyQualifiedName~UpdateTests` to check missing, malformed, duplicate and mismatched hashes without launching an installer.
- [ ] On a managed test profile with the **DisableUpdates** policy enabled, confirm the automatic check is disabled, **Get update** is hidden and SnatchIt makes no update requests.

## 10. Uninstall

- [ ] Windows Settings > Apps > Installed apps > SnatchIt > Uninstall while SnatchIt is running. It closes by itself.
- [ ] The uninstaller asks whether to remove settings and the library index (default: No). Your captures in Pictures\SnatchIt are kept either way.
- [ ] After uninstalling, SnatchIt is gone from Start, the sign-in startup list and the file associations.

---

## Known risks to watch for

These behaviors depend on Windows, display configuration or hardware.

1. **Mixed DPI and multi-monitor**: region overlay alignment, window bounds on the non-primary monitor, and the per-monitor recording composite.
2. **NVENC through Media Foundation**: the hardware encoder MFT and the DXGI device manager. The software fallback should engage if it fails.
3. **Audio sync over long recordings and across pause and resume.**
4. **Recording overlays**: the border and control bar should *not* appear in videos; cursor highlight and click rings *should*.
5. **Step screenshot timing** (before or after the click redraws) and **UI Automation names** for the step text.
6. **Video editor playback** of HEVC and AV1 needs the Store codec extensions.
7. **Fluent theme details**: icon font glyphs and the toggle switch style.
