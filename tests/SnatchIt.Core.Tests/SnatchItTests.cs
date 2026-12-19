using SnatchIt.Core.Annotations;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Library;
using SnatchIt.Core.Settings;
using SnatchIt.Core.Util;
using Xunit;

namespace SnatchIt.Core.Tests;

public class SnatchItTests
{
    private static string OldPictures => Path.Combine(Path.GetDirectoryName(AppSettings.DefaultStorageDirectory())!, "SnapDesk");

    [Fact]
    public void Old_settings_are_upgraded_once()
    {
        var f = Path.Combine(Tools.TempDir(), "settings.json");
        File.WriteAllText(f, $$"""
        { "schemaVersion": 1, "fileNamePattern": "SnapDesk {date:yyyy-MM-dd HH.mm.ss}", "storageDirectory": {{System.Text.Json.JsonSerializer.Serialize(OldPictures)}},
          "showToolbarOnStartup": true, "capture": { "copyToClipboard": false },
          "hotkeys": { "CaptureRegion": "PrintScreen", "CaptureWindow": "Ctrl+PrintScreen", "OpenLibrary": "Ctrl+Alt+Q" } }
        """);
        var store = new SettingsStore(f);
        var s = store.Load();
        Assert.Equal(AppSettings.DefaultStorageDirectory(), s.StorageDirectory);
        Assert.StartsWith("SnatchIt", s.FileNamePattern);
        Assert.Equal("PrintScreen", s.Hotkeys[HotkeyAction.CaptureAllInOne].ToString());
        Assert.Equal("Ctrl+Shift+PrintScreen", s.Hotkeys[HotkeyAction.CaptureRegion].ToString());
        Assert.Equal("Ctrl+Alt+Q", s.Hotkeys[HotkeyAction.OpenLibrary].ToString());
        Assert.False(s.CurrentCapture.CopyToClipboard);
        Assert.Empty(s.FindHotkeyConflicts());
        Assert.NotEmpty(s.Presets!);

        s.Hotkeys[HotkeyAction.CaptureAllInOne] = HotkeyGesture.None;
        s.Presets!.Clear();
        store.Save(s);
        var again = store.Load();
        Assert.True(again.Hotkeys[HotkeyAction.CaptureAllInOne].IsEmpty);
        Assert.Empty(again.Presets!);
    }

    [Fact]
    public void Custom_folder_pattern_and_print_screen_choice_are_kept()
    {
        var f = Path.Combine(Tools.TempDir(), "settings.json");
        var mine = Tools.TempDir();
        File.WriteAllText(f, $$"""{ "schemaVersion": 1, "fileNamePattern": "{app} {counter}", "storageDirectory": {{System.Text.Json.JsonSerializer.Serialize(mine)}}, "hotkeys": { "CaptureRegion": "Ctrl+Alt+1", "CaptureWindow": "PrintScreen" } }""");
        var s = new SettingsStore(f).Load();
        Assert.Equal(mine, s.StorageDirectory);
        Assert.Equal("{app} {counter}", s.FileNamePattern);
        Assert.True(s.Hotkeys[HotkeyAction.CaptureAllInOne].IsEmpty);
        Assert.Equal("PrintScreen", s.Hotkeys[HotkeyAction.CaptureWindow].ToString());
        Assert.Empty(s.FindHotkeyConflicts());
    }

    [Fact]
    public void Presets_survive_a_save()
    {
        var store = new SettingsStore(Path.Combine(Tools.TempDir(), "settings.json"));
        var s = store.Load();
        s.Presets!.Add(new CapturePreset { Name = "Ticket shot", Mode = CaptureMode.Scrolling, DelaySeconds = 3, Hotkey = HotkeyGesture.Parse("Ctrl+Alt+9") });
        store.Save(s);
        var p = store.Load().Presets!.Last();
        Assert.Equal(("Ticket shot", CaptureMode.Scrolling, 3, "Ctrl+Alt+9"), (p.Name, p.Mode, p.DelaySeconds, p.Hotkey.ToString()));
        var copy = p.Copy("Other");
        Assert.NotEqual(p.Id, copy.Id);
        Assert.True(copy.Hotkey.IsEmpty);
    }

    [Fact]
    public void Old_library_and_settings_are_copied_and_the_originals_stay()
    {
        string old = Tools.TempDir(), fresh = Path.Combine(Tools.TempDir(), "SnatchIt");
        var shot = Path.Combine(old, "shot.png");
        File.WriteAllText(shot, "x");
        new CaptureLibrary(Path.Combine(old, "library.db")).Add(new CaptureItem { FilePath = shot, Title = "shot" });
        File.WriteAllText(Path.Combine(old, "settings.json"), "{}");
        Directory.CreateDirectory(Path.Combine(old, "Templates"));
        File.WriteAllText(Path.Combine(old, "Templates", "mine.json"), "t");

        Assert.True(LegacyData.Import(old, fresh));
        Assert.Equal(shot, new CaptureLibrary(Path.Combine(fresh, "library.db")).All().Single().FilePath);
        Assert.True(File.Exists(Path.Combine(fresh, "Templates", "mine.json")));
        Assert.True(File.Exists(Path.Combine(old, "settings.json")));
        File.WriteAllText(Path.Combine(fresh, "settings.json"), "mine now");
        Assert.False(LegacyData.Import(old, fresh));
        Assert.Equal("mine now", File.ReadAllText(Path.Combine(fresh, "settings.json")));
        Assert.False(LegacyData.Import(Path.Combine(old, "missing"), Path.Combine(old, "n")));
    }

    [Fact]
    public void Admin_policy_overrides_settings_and_machine_wins()
    {
        Environment.SetEnvironmentVariable("SNATCHIT_TEST_ROOT", OperatingSystem.IsWindows() ? @"C:\Shared" : "/shared");
        var machine = new Dictionary<string, object?> { ["DisableUpdates"] = 1, ["StorageFolder"] = OperatingSystem.IsWindows() ? @"%SNATCHIT_TEST_ROOT%\Captures\" : "%SNATCHIT_TEST_ROOT%/Captures/" };
        var user = new Dictionary<string, object?> { ["DisableUpdates"] = 0, ["StartWithWindows"] = "0" };
        var p = AdminPolicy.From(n => machine.GetValueOrDefault(n), n => user.GetValueOrDefault(n));
        Assert.True(p.UpdatesDisabled);
        Assert.False(p.StartWithWindows);
        Assert.Equal(OperatingSystem.IsWindows() ? @"C:\Shared\Captures" : "/shared/Captures", p.StorageDirectory);

        var s = new AppSettings { CheckForUpdates = true, StartWithWindows = true };
        p.ApplyTo(s);
        Assert.False(s.CheckForUpdates);
        Assert.False(s.StartWithWindows);
        Assert.Equal(p.StorageDirectory, s.StorageDirectory);

        var none = AdminPolicy.From(_ => null, _ => null);
        Assert.True(none.IsEmpty);
        var keep = new AppSettings { CheckForUpdates = true, StorageDirectory = "x" };
        none.ApplyTo(keep);
        Assert.True(keep.CheckForUpdates);
        Assert.Equal("x", keep.StorageDirectory);
        Assert.Null(AdminPolicy.From(n => n == "StorageFolder" ? "relative\\path" : null, _ => null).StorageDirectory);
    }

    [Fact]
    public void Old_project_files_still_open()
    {
        Assert.True(SnapProjectFile.IsProject(@"C:\a\b.SNAPDESK"));
        Assert.True(SnapProjectFile.IsProject(@"C:\a\b.snatchit"));
        Assert.False(SnapProjectFile.IsProject(@"C:\a\b.png"));
    }

    public static IEnumerable<object[]> AllStyles() => new[] { QuickStyles.Arrows(), QuickStyles.Callouts(), QuickStyles.Texts(), QuickStyles.Steps(), QuickStyles.Shapes(), QuickStyles.Highlights(), QuickStyles.Redactions(), QuickStyles.Pens(), QuickStyles.Spotlights(), QuickStyles.Stamps(), QuickStyles.Lenses() }
        .Select(l => new object[] { l });

    [Theory, MemberData(nameof(AllStyles))]
    public void Every_tool_has_distinct_styles_that_survive_saving(IReadOnlyList<Annotation> styles)
    {
        Assert.Equal(styles.Count, styles.Select(QuickStyles.Key).Distinct().Count());
        Assert.All(styles, s => Assert.Equal(QuickStyles.Key(s), QuickStyles.Key(QuickStyles.Extract(s).Clone())));
    }

    [Fact]
    public void Applying_a_style_keeps_position_text_and_number()
    {
        var t = new TextAnnotation { Text = "Click here", Position = new PointD(10, 20), CalloutTarget = new PointD(90, 90), MaxWidth = 200 };
        Assert.True(QuickStyles.Apply(t, QuickStyles.Callouts()[1]));
        Assert.Equal(("Click here", new PointD(10, 20), (PointD?)new PointD(90, 90), 200d), (t.Text, t.Position, t.CalloutTarget, t.MaxWidth));
        Assert.Equal(QuickStyles.Yellow, t.Fill);
        var m = new StepMarkerAnnotation { Number = 4, Center = new PointD(5, 5), Label = "x" };
        QuickStyles.Apply(m, QuickStyles.Steps()[1]);
        Assert.Equal((4, "x", QuickStyles.Blue), (m.Number, m.Label, m.Fill));
        Assert.False(QuickStyles.Apply(m, t));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Cutting_out_a_strip_joins_the_two_sides(bool rows)
    {
        var img = new PixelBuffer(10, 8);
        for (int y = 0; y < 8; y++) for (int x = 0; x < 10; x++) img.Data[(y * 10 + x) * 4] = (byte)(rows ? y : x);
        var cut = ImageOps.CutOut(img, rows, 2, 3);
        Assert.Equal(rows ? (10, 5) : (7, 8), (cut.Width, cut.Height));
        int n = rows ? cut.Height : cut.Width;
        Assert.Equal(Enumerable.Range(0, rows ? 8 : 10).Where(i => i is < 2 or >= 5), Enumerable.Range(0, n).Select(i => (int)cut.Data[(rows ? i * 10 : i) * 4]));
        Assert.Same(img, ImageOps.CutOut(img, rows, 4, 0));
        Assert.Throws<ArgumentException>(() => ImageOps.CutOut(img, rows, 0, 100));
    }

    [Fact]
    public void Cutting_out_moves_markup_below_and_drops_what_was_inside()
    {
        var d = new AnnotationDocument(200, 400);
        var above = new StampAnnotation { Center = new PointD(50, 40), Size = 20 };
        var inside = new StepMarkerAnnotation { Center = new PointD(50, 150), Size = 20 };
        var below = new StepMarkerAnnotation { Center = new PointD(50, 300), Size = 20, Number = 2 };
        var across = new ArrowAnnotation { Start = new PointD(10, 80), End = new PointD(10, 350) };
        d.Items.AddRange(new Annotation[] { above, inside, below, across });
        d.ApplyCutOut(true, 100, 100);
        Assert.Equal(300, d.ImageHeight);
        Assert.DoesNotContain(inside, d.Items);
        Assert.Equal((40d, 200d, 1), (above.Center.Y, below.Center.Y, below.Number));
        Assert.Equal((80d, 250d), (across.Start.Y, across.End.Y));
        Assert.Equal(3, d.Clone().Items.Count);
    }

    [Fact]
    public void Problem_reports_leave_out_names_and_folders()
    {
        var log = "12:00 [INFO] Recording 10x10 hardware -> C:\\Users\\Sam Jones\\Pictures\\SnatchIt\\2026-12\\Chat with my doctor 1.mp4\n"
                + "12:01 [ERROR] Opening C:\\Users\\Sam Jones\\My secret plan.png: System.IO.IOException: in use\n"
                + "12:02 [INFO] Notify error: Something went wrong: payroll.xlsx is locked\n"
                + "12:03 [INFO] Hotkey Ctrl+1 for preset Bank stuff is in use by another program";
        var s = LogScrubber.Clean(log, "Sam Jones");
        foreach (var secret in new[] { "Sam", "Jones", "doctor", "secret", "payroll", "Bank" }) Assert.DoesNotContain(secret, s);
        foreach (var kept in new[] { "Recording 10x10", "(path).mp4", "IOException", "Something went wrong", "Ctrl+1" }) Assert.Contains(kept, s);
    }

    [Fact]
    public void Text_split_into_columns_is_read_back_row_by_row()
    {
        // How Windows returns "Line 01 alpha / Line 02 bravo": the words column, then the numbers, then the names.
        var boxes = new List<RectD>();
        for (int c = 0; c < 3; c++) for (int r = 0; r < 4; r++) boxes.Add(new RectD(c * 60 + (c == 2 ? 3 : 0), r * 20 + (c == 1 ? 2 : 0), 40, 14));
        var rows = ReadingOrder.Rows(boxes);
        Assert.Equal(4, rows.Count);
        for (int r = 0; r < 4; r++) Assert.Equal(new[] { r, 4 + r, 8 + r }, rows[r]);
        Assert.Equal(2, ReadingOrder.Rows(new[] { new RectD(0, 0, 50, 14), new RectD(0, 16, 50, 14) }).Count);
    }

    private static PixelBuffer Solid(int w, int h) { var b = new PixelBuffer(w, h); b.Fill(ArgbColor.FromRgb(200, 40, 40)); return b; }
    private static byte Alpha(PixelBuffer b, int x, int y) => b.Data[(y * b.Width + x) * 4 + 3];

    [Fact]
    public void Torn_bottom_edge_cuts_only_the_bottom_and_is_the_same_every_time()
    {
        var o = new EffectOptions { Edge = EdgeStyle.Torn, Sides = EdgeSides.Bottom, EdgeSize = 20 };
        var a = ImageEffects.Apply(Solid(300, 200), o, out int dx, out int dy);
        var b = ImageEffects.Apply(Solid(300, 200), o, out _, out _);
        Assert.Equal((0, 0, 300, 200), (dx, dy, a.Width, a.Height));
        Assert.Equal(a.Data, b.Data);
        Assert.Equal(255, Alpha(a, 150, 5));
        Assert.Equal(255, Alpha(a, 2, 100));
        Assert.Equal(0, Alpha(a, 150, 199));
        Assert.Equal(255, Alpha(a, 150, 170));
        var cut = Enumerable.Range(0, 300).Select(x => Enumerable.Range(0, 200).Count(y => Alpha(a, x, y) < 128)).ToList();
        Assert.True(cut.Distinct().Count() > 6, "the tear should be ragged, not straight");
        Assert.True(cut.Max() <= 21);
    }

    [Theory, InlineData(EdgeStyle.Wave), InlineData(EdgeStyle.Fade)]
    public void Wave_and_fade_edges_touch_every_side_asked_for(EdgeStyle style)
    {
        var a = ImageEffects.Apply(Solid(200, 160), new EffectOptions { Edge = style, Sides = EdgeSides.All, EdgeSize = 16 }, out _, out _);
        Assert.Equal(255, Alpha(a, 100, 80));
        foreach (var (x, y) in new[] { (0, 80), (199, 80), (100, 0), (100, 159) }) Assert.True(Alpha(a, x, y) < 200, $"{style} at {x},{y}");
    }

    [Fact]
    public void Border_corners_shadow_and_filter_combine_and_report_the_shift()
    {
        var o = new EffectOptions { BorderThickness = 10, CornerRadius = 20, Shadow = true, ShadowSize = 12, Filter = ColorFilter.Grayscale };
        var a = ImageEffects.Apply(Solid(100, 80), o, out int dx, out int dy);
        Assert.Equal((34, 34), (dx, dy));
        Assert.True(a.Width >= 100 + 20 + 48);
        Assert.Equal(255, Alpha(a, dx + 50, dy + 40));
        int i = ((dy + 40) * a.Width + dx + 50) * 4;
        Assert.Equal(a.Data[i], a.Data[i + 2]);
        Assert.True(Alpha(a, dx - 10 + 1, dy - 10 + 1) < 200, "rounded corner");
        Assert.True(new EffectOptions().IsEmpty);
        Assert.Equal(5, o.Scaled(0.5).BorderThickness);
    }

    [Fact]
    public void Update_check_reads_the_newest_release()
    {
        var json = """{"tag_name":"v2.6.0","html_url":"https://github.com/x/y/releases/tag/v2.6.0","assets":[{"name":"checksums.txt","browser_download_url":"a"},{"name":"SnatchIt-Setup-2.6.0.exe","browser_download_url":"https://dl/SnatchIt-Setup-2.6.0.exe"}]}""";
        var u = UpdateInfo.Parse(json)!;
        Assert.Equal(new Version(2, 6, 0), u.Version);
        Assert.Equal("https://dl/SnatchIt-Setup-2.6.0.exe", u.InstallerUrl);
        Assert.True(u.IsNewerThan(new Version(2, 5, 0, 0)));
        Assert.False(u.IsNewerThan(new Version(2, 6, 0)));
        Assert.Equal(new Version(3, 0, 0), UpdateInfo.ParseVersion("3.0-beta"));
        Assert.Null(UpdateInfo.Parse("{}"));
    }
}
