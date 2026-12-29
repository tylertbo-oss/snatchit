using System.Printing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnatchIt.App.Shell;

/// <summary>Sends a finished capture to Outlook, PowerPoint or a printer. Office is driven through its own
/// automation interface, so nothing is installed into Office and nothing leaves the PC except what the user sends.</summary>
public static class ShareTargets
{
    public enum EmailResult { Opened, PasteIntoNewEmail, NoMailApp }

    // ---------------- email ----------------

    /// <summary>Opens a new email with the image in the body (classic Outlook), or attached (another mail app that
    /// supports Windows' Simple MAPI). Otherwise opens a blank email in the default mail app (new Outlook, Mail, a web
    /// mail handler) for the image to be pasted in: PasteIntoNewEmail. NoMailApp when nothing handles email.</summary>
    public static Task<EmailResult> EmailAsync(byte[] png, int width, string title) => RunSta(() =>
    {
        var path = SaveTemp(png, title);
        if (TryOutlook(path, width, title)) return EmailResult.Opened;
        if (HasSimpleMapiClient() && TrySimpleMapi(path, title)) return EmailResult.Opened;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mailto:?subject=" + Uri.EscapeDataString(title)) { UseShellExecute = true });
            return EmailResult.PasteIntoNewEmail;
        }
        catch (Exception ex) { Log.Info("No mailto handler: " + ex.GetType().Name); return EmailResult.NoMailApp; }
    });

    /// <summary>True when a mail app has registered for Simple MAPI. Without one, Windows answers with its own
    /// "no email program" box, so it isn't worth asking.</summary>
    private static bool HasSimpleMapiClient()
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            try
            {
                using var k = hive.OpenSubKey(@"SOFTWARE\Clients\Mail");
                if (k?.GetValue("") is string name && name.Length > 0 && !name.Contains("Outlook (new)", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception ex) { Log.Error("Read default mail client", ex); }
        }
        return false;
    }

    private static bool TryOutlook(string path, int width, string title)
    {
        var type = Type.GetTypeFromProgID("Outlook.Application");
        if (type == null) return false;
        try
        {
            dynamic outlook = Activator.CreateInstance(type)!;
            dynamic mail = outlook.CreateItem(0); // olMailItem
            mail.Subject = title;
            _ = mail.GetInspector; // loads the user's signature into the body
            const string cid = "snatchit-capture";
            dynamic att = mail.Attachments.Add(path, 1, 0, Path.GetFileName(path)); // olByValue
            att.PropertyAccessor.SetProperty("http://schemas.microsoft.com/mapi/proptag/0x3712001F", cid); // PR_ATTACH_CONTENT_ID
            string body = mail.HTMLBody ?? "";
            string img = $"<p><img src=\"cid:{cid}\" width=\"{Math.Min(width, 800)}\" alt=\"{System.Net.WebUtility.HtmlEncode(title)}\"></p>";
            int bodyTag = body.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
            int insertAt = bodyTag < 0 ? -1 : body.IndexOf('>', bodyTag);
            mail.HTMLBody = insertAt < 0 ? img + body : body.Insert(insertAt + 1, img);
            mail.Display(false);
            return true;
        }
        catch (Exception ex) { Log.Error("Email with Outlook", ex); return false; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class MapiFileDescW
    {
        public int ulReserved;
        public int flFlags;
        public int nPosition = -1;
        public string? lpszPathName;
        public string? lpszFileName;
        public IntPtr lpFileType;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class MapiMessageW
    {
        public int ulReserved;
        public string? lpszSubject;
        public string? lpszNoteText;
        public string? lpszMessageType;
        public string? lpszDateReceived;
        public string? lpszConversationID;
        public int flFlags;
        public IntPtr lpOriginator;
        public int nRecipCount;
        public IntPtr lpRecips;
        public int nFileCount;
        public IntPtr lpFiles;
    }

    [DllImport("mapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "MAPISendMailW")]
    private static extern int MAPISendMailW(IntPtr session, IntPtr hwnd, MapiMessageW message, int flags, int reserved);

    private static bool TrySimpleMapi(string path, string title)
    {
        IntPtr files = IntPtr.Zero;
        var file = new MapiFileDescW { lpszPathName = path, lpszFileName = Path.GetFileName(path) };
        try
        {
            files = Marshal.AllocHGlobal(Marshal.SizeOf<MapiFileDescW>());
            Marshal.StructureToPtr(file, files, false);
            var msg = new MapiMessageW { lpszSubject = title, nFileCount = 1, lpFiles = files };
            const int MAPI_LOGON_UI = 0x1, MAPI_DIALOG = 0x8, MAPI_USER_ABORT = 1;
            int r = MAPISendMailW(IntPtr.Zero, IntPtr.Zero, msg, MAPI_LOGON_UI | MAPI_DIALOG, 0);
            if (r != 0 && r != MAPI_USER_ABORT) Log.Info($"Simple MAPI answered {r}");
            return r == 0 || r == MAPI_USER_ABORT;
        }
        catch (Exception ex) { Log.Info("Simple MAPI unavailable: " + ex.GetType().Name); return false; }
        finally
        {
            if (files != IntPtr.Zero) { Marshal.DestroyStructure<MapiFileDescW>(files); Marshal.FreeHGlobal(files); }
        }
    }

    // ---------------- PowerPoint ----------------

    /// <summary>Adds a slide with the image to the open presentation, or to a new one. Returns null on success, or what went wrong.</summary>
    public static Task<string?> PowerPointAsync(byte[] png, int width, int height, string title) => RunSta<string?>(() =>
    {
        var type = Type.GetTypeFromProgID("PowerPoint.Application");
        if (type == null) return "PowerPoint isn't installed on this PC.";
        var path = SaveTemp(png, title);
        try
        {
            dynamic pp = Activator.CreateInstance(type)!;
            pp.Visible = -1; // msoTrue
            dynamic pres;
            if ((int)pp.Presentations.Count > 0)
            {
                try { pres = pp.ActivePresentation; }
                catch { pres = pp.Presentations[1]; }
            }
            else pres = pp.Presentations.Add(-1);
            int index = (int)pres.Slides.Count + 1;
            dynamic slide = pres.Slides.Add(index, 12); // ppLayoutBlank
            double sw = (double)pres.PageSetup.SlideWidth, sh = (double)pres.PageSetup.SlideHeight;
            double w = width * 0.75, h = height * 0.75; // pixels at 96 dpi to points
            double scale = Math.Min(1, Math.Min(sw * 0.92 / w, sh * 0.92 / h));
            w *= scale; h *= scale;
            slide.Shapes.AddPicture(path, 0, -1, (sw - w) / 2, (sh - h) / 2, w, h); // linked: no, saved with document: yes
            try { pp.ActiveWindow.View.GotoSlide(index); pp.ActiveWindow.Activate(); } catch (Exception ex) { Log.Error("Activate PowerPoint slide", ex); }
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Send to PowerPoint", ex);
            return "PowerPoint didn't accept the picture. If a dialog is open in PowerPoint, close it and try again.";
        }
    });

    // ---------------- printing ----------------

    /// <summary>Shows the print dialog and prints the image on one page, shrunk to fit (never enlarged).</summary>
    public static void Print(BitmapSource image, string title)
    {
        var dlg = new PrintDialog();
        try { dlg.PrintTicket.PageOrientation = image.PixelWidth > image.PixelHeight ? PageOrientation.Landscape : PageOrientation.Portrait; }
        catch (Exception ex) { Log.Error("Choose print orientation", ex); }
        if (dlg.ShowDialog() != true) return;
        double pageW = dlg.PrintableAreaWidth, pageH = dlg.PrintableAreaHeight, margin = 36; // half an inch
        double w = image.PixelWidth, h = image.PixelHeight; // print at 96 pixels per inch, like the screen
        double scale = Math.Min(1, Math.Min((pageW - 2 * margin) / w, (pageH - 2 * margin) / h));
        w *= scale; h *= scale;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawImage(image, new Rect((pageW - w) / 2, margin, w, h));
        dlg.PrintVisual(visual, title);
    }

    // ---------------- helpers ----------------

    private static string SaveTemp(byte[] png, string title)
    {
        var dir = Path.Combine(AppServices.TempDirectory, "Share", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var name = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (name.Length == 0) name = "SnatchIt capture";
        if (name.Length > 80) name = name[..80];
        var path = Path.Combine(dir, name + ".png");
        File.WriteAllBytes(path, png);
        return path;
    }

    private static Task<T> RunSta<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>();
        var t = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { IsBackground = true, Name = "SnatchIt share" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }
}
