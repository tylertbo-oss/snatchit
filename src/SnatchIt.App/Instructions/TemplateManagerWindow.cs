using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SnatchIt.App.Shell;
using SnatchIt.Core.Docs;
using TextBlock = System.Windows.Controls.TextBlock;

namespace SnatchIt.App.Instructions;

/// <summary>
/// Lists the documentation templates and edits the custom ones. Built-in templates are read-only;
/// "Duplicate" makes an editable copy (the usual start for a company SOP template).
/// </summary>
internal sealed class TemplateManagerWindow : ThemedWindow
{
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ContentControl _editor = new();
    private DocumentTemplate? _current;
    private bool _dirty;

    /// <summary>The template the user picked with "Use this template", if any.</summary>
    public string? ChosenTemplateId { get; private set; }

    public TemplateManagerWindow(string? selectId)
    {
        Title = "Documentation templates";
        Width = 980; Height = 720; MinWidth = 760; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var root = new Grid { Margin = new Thickness(16) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new DockPanel();
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Ui.IconButton(Ui.Glyph.Duplicate, "Duplicate the selected template", Duplicate, "Duplicate"));
        buttons.Children.Add(Ui.IconButton(Ui.Glyph.Delete, "Delete the selected custom template", Delete, "Delete"));
        DockPanel.SetDock(buttons, Dock.Bottom);
        left.Children.Add(buttons);
        left.Children.Add(_list);
        root.Children.Add(left);

        var right = new DockPanel { Margin = new Thickness(20, 0, 0, 0) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        bar.Children.Add(Ui.Button("Use this template", () => { if (SaveCurrent()) { ChosenTemplateId = _current?.Id; Close(); } }, primary: true));
        bar.Children.Add(Ui.Button("Close", () => Close()).Also(b => b.Margin = new Thickness(8, 0, 0, 0)));
        DockPanel.SetDock(bar, Dock.Bottom);
        right.Children.Add(bar);
        right.Children.Add(new ScrollViewer { Content = _editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;

        _list.SelectionChanged += (_, e) =>
        {
            if (_list.SelectedItem is not ListBoxItem { Tag: DocumentTemplate t } || ReferenceEquals(t, _current)) return;
            if (!SaveCurrent())
            {
                // Keep the bad edit visible rather than silently switching away from it.
                _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, _current));
                return;
            }
            Load(t);
        };
        Reload(selectId);
        Closing += (_, e) => { if (!SaveCurrent()) e.Cancel = true; };
    }

    private void Reload(string? selectId)
    {
        _list.Items.Clear();
        ListBoxItem? select = null;
        foreach (var t in AppServices.Templates.LoadAll())
        {
            var p = new StackPanel { Margin = new Thickness(2, 4, 2, 4) };
            var name = new StackPanel { Orientation = Orientation.Horizontal };
            var swatch = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            swatch.Background = Ui.TryParseColor(t.AccentColor, out var c) ? new SolidColorBrush(c) : Brushes.Gray;
            name.Children.Add(swatch);
            name.Children.Add(Ui.Label(t.Name, weight: FontWeights.SemiBold));
            p.Children.Add(name);
            p.Children.Add(Ui.Label(t.BuiltIn ? "Built-in" : "Custom", secondary: true, size: 11));
            var item = new ListBoxItem { Content = p, Tag = t };
            _list.Items.Add(item);
            if (t.Id == selectId) select = item;
        }
        _current = null;
        _list.SelectedItem = select ?? (_list.Items.Count > 0 ? _list.Items[0] : null);
    }

    private void Load(DocumentTemplate t)
    {
        _current = t;
        _dirty = false;
        _editor.Content = BuildEditor(t);
    }

    private bool SaveCurrent()
    {
        if (_current == null || !_dirty || _current.BuiltIn) return true;
        if (string.IsNullOrWhiteSpace(_current.Name)) { Ui.Error(this, "Name the template", "A template needs a name."); return false; }
        if (!Ui.TryParseColor(_current.AccentColor, out _)) { Ui.Error(this, "Accent color", "Use a color like #0F6CBD."); return false; }
        try
        {
            AppServices.Templates.Save(_current);
            _dirty = false;
            return true;
        }
        catch (Exception ex)
        {
            Ui.Error(this, "Couldn't save the template", ex.Message);
            return false;
        }
    }

    private void Duplicate()
    {
        if (_current == null || !SaveCurrent()) return;
        var copy = AppServices.Templates.Duplicate(_current, _current.Name + " (copy)");
        Reload(copy.Id);
    }

    private void Delete()
    {
        if (_current is not { BuiltIn: false } t) return;
        if (Ui.Ask(this, "Delete \u201C" + t.Name + "\u201D?", "Documents that use it will fall back to the IT SOP template.", MessageBoxButton.YesNo, "Delete", "Keep") != MessageBoxResult.Yes) return;
        _dirty = false;
        AppServices.Templates.Delete(t.Id);
        Reload(null);
    }

    private UIElement BuildEditor(DocumentTemplate t)
    {
        var p = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        p.Children.Add(Ui.Header(t.Name));
        if (t.BuiltIn)
        {
            var note = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12) };
            note.SetResourceReference(Border.BackgroundProperty, "SD.SurfaceAlt");
            note.Child = Ui.Label("Built-in templates can't be changed. Duplicate it to make your own version.", secondary: true).Also(x => x.TextWrapping = TextWrapping.Wrap);
            p.Children.Add(note);
        }
        if (!string.IsNullOrWhiteSpace(t.Description) && t.BuiltIn) p.Children.Add(Ui.Label(t.Description, secondary: true).Also(x => { x.TextWrapping = TextWrapping.Wrap; x.Margin = new Thickness(0, 0, 0, 12); }));

        void Changed() => _dirty = true;
        TextBox Text(string v, Action<string> set, string? hint = null) => Ui.TextBox(v, x => { set(x); Changed(); }, hint);
        CheckBox Check(string label, bool v, Action<bool> set) => Ui.Check(label, v, x => { set(x); Changed(); });

        var form = new StackPanel { IsEnabled = !t.BuiltIn };
        form.Children.Add(Ui.Labeled("Name", Text(t.Name, v => t.Name = v)));
        form.Children.Add(Ui.Labeled("Description", Text(t.Description, v => t.Description = v)));

        var look = new Grid();
        look.ColumnDefinitions.Add(new ColumnDefinition());
        look.ColumnDefinitions.Add(new ColumnDefinition());
        look.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        var accent = Ui.ColorPicker("Accent color", Ui.TryParseColor(t.AccentColor, out var ac) ? ac : Colors.SteelBlue, c => { t.AccentColor = Ui.Hex(Color.FromRgb(c.R, c.G, c.B)); Changed(); }, allowTransparent: false);
        look.Children.Add(accent);
        var fonts = Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(s => s).Distinct().ToList();
        if (!fonts.Contains(t.FontFamily)) fonts.Insert(0, t.FontFamily);
        var fontCombo = Ui.Combo(fonts.Select(f => (f, f)), t.FontFamily, f => { t.FontFamily = f; Changed(); });
        var fontBox = Ui.Labeled("Font", fontCombo);
        ((FrameworkElement)fontBox).Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(fontBox, 1);
        look.Children.Add(fontBox);
        var size = Ui.Labeled("Size (pt)", Ui.IntBox((int)Math.Round(t.BaseFontSize), 8, 16, v => { t.BaseFontSize = v; Changed(); }));
        Grid.SetColumn(size, 2);
        look.Children.Add(size);
        form.Children.Add(look);

        form.Children.Add(Ui.Divider());
        form.Children.Add(Ui.Label("Sections", weight: FontWeights.SemiBold));
        var sections = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        sections.Children.Add(Check("Title page", t.IncludeTitlePage, v => t.IncludeTitlePage = v));
        sections.Children.Add(Check("Table of contents", t.IncludeTableOfContents, v => t.IncludeTableOfContents = v));
        sections.Children.Add(Check("Document information table", t.IncludeDocumentInfo, v => t.IncludeDocumentInfo = v));
        sections.Children.Add(Check("Purpose", t.IncludePurpose, v => t.IncludePurpose = v));
        sections.Children.Add(Check("Scope", t.IncludeScope, v => t.IncludeScope = v));
        sections.Children.Add(Check("Prerequisites", t.IncludePrerequisites, v => t.IncludePrerequisites = v));
        sections.Children.Add(Check("Revision history", t.IncludeRevisionHistory, v => t.IncludeRevisionHistory = v));
        sections.Children.Add(Check("App and window for each step", t.IncludeStepContext, v => t.IncludeStepContext = v));
        sections.Children.Add(Check("Each step on a new page", t.PageBreakBetweenSteps, v => t.PageBreakBetweenSteps = v));
        sections.Children.Add(Check("Border around screenshots", t.ImageBorder, v => t.ImageBorder = v));
        form.Children.Add(sections);
        form.Children.Add(Ui.Slider("Screenshot width", 30, 100, t.ImageWidthRatio * 100, v => { t.ImageWidthRatio = v / 100; Changed(); }, "0'%'", 5));

        form.Children.Add(Ui.Divider());
        form.Children.Add(Ui.Label("Text", weight: FontWeights.SemiBold));
        form.Children.Add(Ui.Labeled("Step heading ({n} = number, {title} = step title)", Text(t.StepHeadingFormat, v => t.StepHeadingFormat = v)));
        form.Children.Add(Ui.Labeled("Page header", Text(t.HeaderText, v => t.HeaderText = v)));
        form.Children.Add(Ui.Labeled("Page footer", Text(t.FooterText, v => t.FooterText = v)));
        form.Children.Add(Ui.Label("Header and footer can use {Title}, {DocumentId}, {Version}, {Author}, {Company} and {Date}.", secondary: true, size: 12).Also(x => x.TextWrapping = TextWrapping.Wrap));
        form.Children.Add(Ui.Labeled("Classification label", Text(t.ClassificationLabel, v => t.ClassificationLabel = v, "e.g. INTERNAL USE ONLY")));

        var headings = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        FrameworkElement H(string label, string v, Action<string> set) => Ui.Labeled(label, Text(v, set)).Also(e => e.Margin = new Thickness(0, 0, 8, 0));
        headings.Children.Add(H("Purpose heading", t.PurposeHeading, v => t.PurposeHeading = v));
        headings.Children.Add(H("Scope heading", t.ScopeHeading, v => t.ScopeHeading = v));
        headings.Children.Add(H("Prerequisites heading", t.PrerequisitesHeading, v => t.PrerequisitesHeading = v));
        headings.Children.Add(H("Procedure heading", t.ProcedureHeading, v => t.ProcedureHeading = v));
        headings.Children.Add(H("Revision heading", t.RevisionHeading, v => t.RevisionHeading = v));
        form.Children.Add(headings);

        form.Children.Add(Ui.Divider());
        var logoRow = new DockPanel();
        var logoText = Ui.Label(string.IsNullOrEmpty(t.LogoPath) ? "No logo" : Path.GetFileName(t.LogoPath), secondary: true);
        var logoButtons = new StackPanel { Orientation = Orientation.Horizontal };
        logoButtons.Children.Add(Ui.Button("Choose logo…", () =>
        {
            var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg" };
            if (dlg.ShowDialog(this) != true) return;
            // Copy the logo next to the templates so moving or deleting the original doesn't break exports.
            var dest = Path.Combine(AppServices.Templates.Directory, t.Id + "-logo" + Path.GetExtension(dlg.FileName).ToLowerInvariant());
            Directory.CreateDirectory(AppServices.Templates.Directory);
            File.Copy(dlg.FileName, dest, overwrite: true);
            t.LogoPath = dest;
            logoText.Text = Path.GetFileName(dest);
            Changed();
        }));
        logoButtons.Children.Add(Ui.Button("Remove", () => { t.LogoPath = null; logoText.Text = "No logo"; Changed(); }).Also(b => b.Margin = new Thickness(6, 0, 0, 0)));
        DockPanel.SetDock(logoButtons, Dock.Right);
        logoRow.Children.Add(logoButtons);
        logoRow.Children.Add(new StackPanel { Children = { Ui.Label("Logo (title page and header)"), logoText } });
        form.Children.Add(logoRow);

        p.Children.Add(form);
        return p;
    }
}
