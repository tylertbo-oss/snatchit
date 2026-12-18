using System.Windows;
using SnatchIt.App.Capture;
using SnatchIt.App.Shell;
using SnatchIt.Core.Docs;

namespace SnatchIt.App.Instructions;

/// <summary>Entry points for step recording and the instruction builder (tray menu, hotkeys, command line).</summary>
public static class InstructionController
{
    private static InstructionRecorder? _recorder;
    private static InstructionBuilderWindow? _target;
    private static WindowState _targetState;

    public static bool IsRecording => _recorder != null;
    public static event Action? StateChanged;

    internal static InstructionDocument NewDocument()
    {
        var s = AppServices.Settings.Instructions;
        return new InstructionDocument
        {
            Title = "New procedure",
            TemplateId = s.DefaultTemplateId,
            Author = s.Author,
            Company = s.Company,
            Version = "1.0",
        };
    }

    /// <summary>Starts recording a new procedure, or finishes the one being recorded.</summary>
    public static void ToggleRecording()
    {
        if (_recorder != null) { _recorder.Finish(); return; }
        Start(NewDocument(), null);
    }

    /// <summary>Records more steps at the end of a document that is open in the builder.</summary>
    internal static void RecordInto(InstructionBuilderWindow builder)
    {
        if (_recorder != null) { Ui.Error(builder, "Already recording", "Finish the current step recording first."); return; }
        Start(builder.Document, builder);
    }

    private static void Start(InstructionDocument doc, InstructionBuilderWindow? builder)
    {
        _target = builder;
        if (builder != null)
        {
            _targetState = builder.WindowState;
            builder.IsBusyRecording = true;
            builder.WindowState = WindowState.Minimized;
        }
        var rec = new InstructionRecorder(doc);
        _recorder = rec;
        rec.Finished += () => End(rec, keep: true);
        rec.Cancelled += () => End(rec, keep: false);
        try { rec.Start(); }
        catch (Exception ex)
        {
            Log.Error("Starting step recording", ex);
            _recorder = null;
            Restore();
            Ui.Error(null, "Couldn't start recording steps", ex.Message);
            return;
        }
        Notifier.Info("Recording steps", "Click through the task. Each click adds a step. Use Finish on the panel when you're done.");
        StateChanged?.Invoke();
    }

    private static void End(InstructionRecorder rec, bool keep)
    {
        _recorder = null;
        var builder = _target;
        int first = rec.FirstNewIndex, added = rec.StepCount;
        Restore();
        rec.Dispose();
        StateChanged?.Invoke();
        if (!keep) return;
        if (builder != null)
        {
            if (added > 0) builder.StepsAdded(first);
            builder.Activate();
        }
        else if (added > 0)
        {
            var doc = rec.Document;
            doc.AutoTitleSteps();
            InstructionBuilderWindow.ShowNew(doc).StepsAdded(0);
        }
        else Notifier.Info("No steps recorded", "Nothing was captured, so there's nothing to open.");
    }

    private static void Restore()
    {
        if (_target is { } b)
        {
            b.IsBusyRecording = false;
            b.WindowState = _targetState == WindowState.Minimized ? WindowState.Normal : _targetState;
        }
        _target = null;
    }

    /// <summary>Hotkey: adds a step now while recording; otherwise captures a region into the open builder (or a new one).</summary>
    public static async Task AddStepNowAsync()
    {
        if (_recorder != null) { _recorder.CaptureNow(); return; }
        var r = await RegionSelector.SelectAsync(SelectionPurpose.Image);
        if (r == null) return;
        var img = r.Crop();
        var builder = InstructionBuilderWindow.MostRecent ?? InstructionBuilderWindow.ShowNew();
        var win = r.Window != IntPtr.Zero ? WindowList.Describe(r.Window) : null;
        builder.AddImageStep(img, "New step", win?.ProcessName, win?.Title);
        if (builder.WindowState == WindowState.Minimized) builder.WindowState = WindowState.Normal;
        builder.Activate();
    }

    public static void ShowBuilder()
    {
        if (InstructionBuilderWindow.MostRecent is { } w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }
        else InstructionBuilderWindow.ShowNew();
    }

    public static void OpenFile(string path) => InstructionBuilderWindow.OpenFile(path);
}
