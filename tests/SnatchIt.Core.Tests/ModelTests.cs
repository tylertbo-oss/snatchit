using SnatchIt.Core.Annotations;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Settings;
using SnatchIt.Core.Util;

namespace SnatchIt.Core.Tests;

public class AnnotationTests
{
    private static AnnotationDocument Sample()
    {
        var d = new AnnotationDocument(400, 200);
        d.Items.Add(new ArrowAnnotation { Start = new PointD(10, 10), End = new PointD(100, 50) });
        d.Items.Add(new ShapeAnnotation { Rect = new RectD(50, 50, 100, 40) });
        d.Items.Add(new TextAnnotation { Position = new PointD(200, 20), Text = "Click **here**", MeasuredWidth = 100, MeasuredHeight = 30 });
        d.Items.Add(new StepMarkerAnnotation { Center = new PointD(300, 100), Number = 9 });
        d.Items.Add(new StepMarkerAnnotation { Center = new PointD(320, 150), Number = 9 });
        d.Items.Add(new RedactionAnnotation { Rect = new RectD(0, 100, 60, 60), Mode = RedactionMode.Pixelate, Strength = 10 });
        d.Items.Add(new FreehandAnnotation { Points = { new PointD(1, 1), new PointD(20, 30) } });
        d.Items.Add(new SpotlightAnnotation { Rect = new RectD(10, 10, 30, 30) });
        d.Items.Add(new HighlightAnnotation { Rect = new RectD(5, 5, 50, 10) });
        return d;
    }

    [Fact]
    public void Json_round_trip_keeps_every_type()
    {
        var d = Sample();
        var back = AnnotationDocument.FromJson(d.ToJson());
        Assert.Equal(d.Items.Select(i => i.GetType()), back.Items.Select(i => i.GetType()));
        Assert.Equal(d.ToJson(), back.ToJson());
        Assert.Equal("Click **here**", ((TextAnnotation)back.Items[2]).Text);
        Assert.Contains("\"type\":\"arrow\"", d.ToJson());
    }

    [Fact]
    public void Step_markers_renumber_in_order_and_format()
    {
        var d = Sample();
        Assert.Equal(3, d.RenumberSteps()); // returns the next number to use
        var steps = d.Items.OfType<StepMarkerAnnotation>().ToList();
        Assert.Equal(new[] { 1, 2 }, steps.Select(s => s.Number));
        Assert.Equal("C", AnnotationDocument.FormatStepNumber(3, StepNumbering.UpperLetters));
        Assert.Equal("aa", AnnotationDocument.FormatStepNumber(27, StepNumbering.LowerLetters));
        Assert.Equal("XIV", AnnotationDocument.FormatStepNumber(14, StepNumbering.Roman));
        d.StepStart = 5; d.RenumberSteps();
        Assert.Equal(5, steps[0].Number);
    }

    [Fact]
    public void Hit_test_returns_topmost_and_respects_order_changes()
    {
        var d = new AnnotationDocument(100, 100);
        var a = new ShapeAnnotation { Rect = new RectD(10, 10, 50, 50), Fill = ArgbColor.Red };
        var b = new ShapeAnnotation { Rect = new RectD(20, 20, 50, 50), Fill = ArgbColor.Red };
        d.Items.Add(a); d.Items.Add(b);
        Assert.Same(b, d.HitTest(new PointD(30, 30), 2));
        d.BringToFront(a);
        Assert.Same(a, d.HitTest(new PointD(30, 30), 2));
        Assert.Null(d.HitTest(new PointD(95, 5), 2));
        var arrow = new ArrowAnnotation { Start = new PointD(0, 0), End = new PointD(100, 0), Thickness = 4 };
        Assert.True(arrow.HitTest(new PointD(50, 3), 2));
        Assert.False(arrow.HitTest(new PointD(50, 20), 2));
    }

    [Fact]
    public void Crop_resize_and_rotate_move_annotations_with_the_image()
    {
        var d = new AnnotationDocument(400, 200);
        var marker = new StepMarkerAnnotation { Center = new PointD(150, 60), Size = 30 };
        d.Items.Add(marker);
        d.ApplyCrop(new RectI(100, 50, 200, 100));
        Assert.Equal(new PointD(50, 10), marker.Center);
        Assert.Equal((200, 100), (d.ImageWidth, d.ImageHeight));
        d.ApplyResize(400, 200);
        Assert.Equal(new PointD(100, 20), marker.Center);
        Assert.Equal(60, marker.Size, 6);
        d.ApplyRotate(RotateDirection.Clockwise90);
        Assert.Equal((200, 400), (d.ImageWidth, d.ImageHeight));
        Assert.Equal(new PointD(180, 100), marker.Center); // (h - y, x)

        // The same pixel follows the same rotation in ImageOps
        var img = new PixelBuffer(400, 200);
        img.SetPixel(100, 20, 0xFF112233);
        var rot = ImageOps.Rotate(img, RotateDirection.Clockwise90);
        Assert.Equal(0xFF112233u, rot.GetPixel(179, 100));
    }

    [Fact]
    public void Redactions_are_burned_into_a_copy_only()
    {
        var img = ImagingTests.Noise(100, 100, 20);
        var d = new AnnotationDocument(100, 100);
        d.Items.Add(new RedactionAnnotation { Rect = new RectD(0, 0, 40, 40), Mode = RedactionMode.Pixelate, Strength = 20 });
        var outImg = d.ApplyRedactions(img);
        Assert.Equal(outImg.GetPixel(0, 0), outImg.GetPixel(19, 19));
        Assert.NotEqual(img.GetPixel(0, 0), img.GetPixel(19, 19));
        Assert.Equal(img.GetPixel(80, 80), outImg.GetPixel(80, 80));
    }

    [Fact]
    public void Project_file_round_trips_image_and_annotations()
    {
        var dir = Tools.TempDir();
        try
        {
            var path = Path.Combine(dir, "a" + SnapProjectFile.Extension);
            var png = PngCodec.Encode(ImagingTests.Noise(30, 20, 21));
            var d = Sample();
            SnapProjectFile.Save(path, png, d, new SnapProjectFile.Meta(1, DateTime.UtcNow, "notepad", "Untitled"));
            var (png2, d2, meta) = SnapProjectFile.Load(path);
            Assert.Equal(png, png2);
            Assert.Equal(d.ToJson(), d2.ToJson());
            Assert.Equal("notepad", meta!.SourceApp);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Undo_and_redo_restore_states_and_cap_history()
    {
        var h = new UndoHistory<string>(3);
        string state = "a";
        foreach (var next in new[] { "b", "c", "d", "e" }) { h.Record(state, "edit " + next); state = next; }
        Assert.Equal(3, h.UndoCount);
        state = h.Undo(state); Assert.Equal("d", state);
        state = h.Undo(state); Assert.Equal("c", state);
        state = h.Redo(state); Assert.Equal("d", state);
        h.Record(state, "branch"); state = "x";
        Assert.False(h.CanRedo);
        state = h.Undo(state); Assert.Equal("d", state);
        state = h.Undo(state); state = h.Undo(state);
        Assert.False(h.CanUndo);
        Assert.Equal("b", state);
    }

    [Fact]
    public void DiscardLast_drops_an_abandoned_change_without_creating_redo()
    {
        var h = new UndoHistory<string>();
        h.Record("a", "edit");
        h.Record("b", "add text");
        Assert.True(h.DiscardLast());
        Assert.False(h.CanRedo);
        Assert.Equal("edit", h.UndoLabel);
        Assert.Equal("a", h.Undo("b"));
        Assert.False(h.DiscardLast());
    }
}

public class SettingsTests
{
    [Theory]
    [InlineData("Ctrl+Shift+S")]
    [InlineData("Ctrl+Alt+PrintScreen")]
    [InlineData("PrintScreen")]
    [InlineData("Win+Shift+F12")]
    [InlineData("Ctrl++")]
    public void Hotkeys_round_trip_through_text(string text)
    {
        var g = HotkeyGesture.Parse(text);
        var again = HotkeyGesture.Parse(g.ToString());
        Assert.Equal(g, again);
    }

    [Fact]
    public void Hotkey_parsing_rejects_bad_input_and_flags_unreasonable_keys()
    {
        Assert.False(HotkeyGesture.TryParse("Ctrl+A+B", out _));
        Assert.False(HotkeyGesture.TryParse("Ctrl+Shift", out _));
        Assert.False(HotkeyGesture.TryParse("Ctrl+Bogus", out _));
        Assert.True(HotkeyGesture.Parse("shift+printscreen").Modifiers.HasFlag(HotkeyModifiers.Shift));
        Assert.False(HotkeyGesture.Parse("A").IsReasonableGlobalHotkey);
        Assert.True(HotkeyGesture.Parse("F9").IsReasonableGlobalHotkey);
        Assert.True(HotkeyGesture.Parse("Ctrl+Alt+R").IsReasonableGlobalHotkey);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Color_picker_respects_existing_shortcuts_on_upgrade(bool command, bool preset)
    {
        var settings = new AppSettings();
        var shortcut = HotkeyGesture.Parse("Ctrl+Alt+C");
        settings.Hotkeys.Remove(HotkeyAction.PickColor);
        if (command) settings.Hotkeys[HotkeyAction.OpenLibrary] = shortcut;
        if (preset) settings.Presets = [new CapturePreset { Hotkey = shortcut }];
        settings.Normalize();
        Assert.Equal(command || preset ? HotkeyGesture.None : shortcut, settings.Hotkeys[HotkeyAction.PickColor]);
        Assert.Empty(settings.FindHotkeyConflicts());
        settings.Hotkeys[HotkeyAction.PickColor] = HotkeyGesture.None;
        settings.Normalize();
        Assert.True(settings.Hotkeys[HotkeyAction.PickColor].IsEmpty);
    }

    [Fact]
    public void Sampled_colors_and_custom_shortcut_round_trip_locally()
    {
        var dir = Tools.TempDir();
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            var settings = store.Load();
            settings.RecentColors = ["#aa2244", "#AA2244", "invalid", "#FCBE00"];
            settings.Hotkeys[HotkeyAction.PickColor] = HotkeyGesture.Parse("Ctrl+Alt+K");
            store.Save(settings);
            var loaded = store.Load();
            Assert.Equal(new[] { "#AA2244", "#FCBE00" }, loaded.RecentColors);
            Assert.Equal("Ctrl+Alt+K", loaded.Hotkeys[HotkeyAction.PickColor].ToString());
            Assert.True(loaded.CheckForUpdates);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Default_hotkeys_cover_every_action_without_conflicts()
    {
        var s = new AppSettings();
        Assert.Empty(s.FindHotkeyConflicts());
        foreach (HotkeyAction a in Enum.GetValues<HotkeyAction>()) Assert.True(s.Hotkeys.ContainsKey(a), a.ToString());
        s.Hotkeys[HotkeyAction.OpenLibrary] = s.Hotkeys[HotkeyAction.RecordVideo];
        var conflict = Assert.Single(s.FindHotkeyConflicts());
        Assert.Equal(2, conflict.Actions.Length);
    }

    [Fact]
    public void Settings_save_load_round_trip_and_recover_from_corruption()
    {
        var dir = Tools.TempDir();
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            var s = store.Load();
            s.Recording.FrameRate = 30; s.Theme = ThemePreference.Dark;
            s.Hotkeys[HotkeyAction.CaptureRegion] = HotkeyGesture.Parse("Ctrl+Shift+4");
            s.Hotkeys.Remove(HotkeyAction.OcrRegion);
            store.Save(s);
            var json = File.ReadAllText(store.FilePath);
            Assert.Contains("Ctrl+Shift+4", json);
            var back = store.Load();
            Assert.Equal(30, back.Recording.FrameRate);
            Assert.Equal(ThemePreference.Dark, back.Theme);
            Assert.Equal(HotkeyGesture.Parse("Ctrl+Shift+4"), back.Hotkeys[HotkeyAction.CaptureRegion]);
            Assert.True(back.Hotkeys.ContainsKey(HotkeyAction.OcrRegion)); // restored by Normalize

            File.WriteAllText(store.FilePath, "{ not json");
            var recovered = store.Load();
            Assert.Equal(60, recovered.Recording.FrameRate);
            Assert.Single(Directory.GetFiles(dir, "settings.json.corrupt-*"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void File_names_follow_the_pattern_and_windows_rules()
    {
        var s = new AppSettings { FileNamePattern = "{app} - {title} {date:yyyyMMdd} #{counter:000}" };
        var name = s.BuildFileName(new DateTime(2026, 12, 17, 9, 5, 0), "chrome", "Inbox: <3 new>?", 7);
        Assert.Equal("chrome - Inbox_ _3 new__ 20261217 #007", name);
        Assert.Equal("_CON", FileNameSanitizer.Sanitize("CON"));
        Assert.Equal("report", FileNameSanitizer.Sanitize("report. . "));
        Assert.Equal(120, FileNameSanitizer.Sanitize(new string('x', 300)).Length);
        var dir = Tools.TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "shot.png"), "");
            File.WriteAllText(Path.Combine(dir, "shot (2).png"), "");
            Assert.Equal(Path.Combine(dir, "shot (3).png"), FileNameSanitizer.MakeUnique(dir, "shot", ".png"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
