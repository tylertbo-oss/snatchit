using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SnatchIt.App.Library;

/// <summary>Uniform, vertically scrolling rows. Keep one extra row on each side for keyboard navigation.</summary>
public sealed class CaptureGridPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty TileWidthProperty = DependencyProperty.Register(
        nameof(TileWidth), typeof(double), typeof(CaptureGridPanel),
        new FrameworkPropertyMetadata(220d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double TileWidth
    {
        get => (double)GetValue(TileWidthProperty);
        set => SetValue(TileWidthProperty, value);
    }

    public int Columns { get; private set; } = 1;
    private double _rowHeight;
    private int _first;

    protected override Size MeasureOverride(Size available)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        int count = owner.Items.Count;
        var children = InternalChildren;
        var generator = (IRecyclingItemContainerGenerator)ItemContainerGenerator;
        int columns = Math.Max(1, (int)(available.Width / (TileWidth + 16)));
        double width = available.Width / columns;
        double height = Math.Round(width * 0.62) + 64;
        // Keep the current row in view when the inspector opens or the size slider moves.
        if (_rowHeight > 0 && (Columns != columns || _rowHeight != height))
        {
            int anchor = (int)(VerticalOffset / _rowHeight) * Columns;
            if (owner is ListBox list && list.SelectedIndex >= anchor &&
                list.SelectedIndex / Columns * _rowHeight < VerticalOffset + ViewportHeight)
                anchor = list.SelectedIndex;
            double screenY = anchor / Columns * _rowHeight - VerticalOffset;
            VerticalOffset = anchor / columns * height - Math.Clamp(screenY, 0, Math.Max(0, available.Height - height));
        }
        Columns = columns;
        _rowHeight = height;
        ViewportWidth = available.Width;
        ViewportHeight = available.Height;
        ExtentHeight = ((count + columns - 1) / columns) * height;
        VerticalOffset = Clamp(VerticalOffset);
        ScrollOwner?.InvalidateScrollInfo();

        _first = Math.Max(0, (int)(VerticalOffset / height) - 1) * columns;
        int end = Math.Min(count, ((int)Math.Ceiling((VerticalOffset + ViewportHeight) / height) + 1) * columns);
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            int index = generator.IndexFromGeneratorPosition(position);
            if (index >= _first && index < end) continue;
            generator.Recycle(position, 1);
            RemoveInternalChildRange(i, 1);
        }

        if (end > _first)
        {
            var start = generator.GeneratorPositionFromIndex(_first);
            using var scope = generator.StartAt(start, GeneratorDirection.Forward, true);
            for (int i = _first; i < end; i++)
            {
                var child = (UIElement)generator.GenerateNext(out _);
                // Recycled containers are also detached from the visual tree.
                if (i - _first >= children.Count || children[i - _first] != child)
                {
                    InsertInternalChild(i - _first, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(new Size(width, height));
            }
        }
        return available;
    }

    protected override Size ArrangeOverride(Size final)
    {
        double width = final.Width / Columns;
        for (int i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(new Rect(i % Columns * width,
                (_first + i) / Columns * _rowHeight - VerticalOffset, width, _rowHeight));
        return final;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        if (args.Action == NotifyCollectionChangedAction.Reset) VerticalOffset = 0;
        if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace)
            RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
        if (args.Action == NotifyCollectionChangedAction.Move)
            RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        double y = index / Columns * _rowHeight;
        if (y < VerticalOffset) SetVerticalOffset(y);
        else if (y + _rowHeight > VerticalOffset + ViewportHeight)
            SetVerticalOffset(y + _rowHeight - ViewportHeight);
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (!IsAncestorOf(visual)) return Rect.Empty;
        var bounds = visual.TransformToAncestor(this).TransformBounds(rectangle);
        double before = VerticalOffset;
        if (bounds.Top < 0) SetVerticalOffset(before + bounds.Top);
        else if (bounds.Bottom > ViewportHeight) SetVerticalOffset(before + bounds.Bottom - ViewportHeight);
        bounds.Offset(0, before - VerticalOffset);
        return Rect.Intersect(bounds, new Rect(0, 0, ViewportWidth, ViewportHeight));
    }

    private double Clamp(double offset) => Math.Clamp(offset, 0, Math.Max(0, ExtentHeight - ViewportHeight));
    public void SetVerticalOffset(double offset)
    {
        if (VerticalOffset == Clamp(offset)) return;
        VerticalOffset = Clamp(offset);
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public double ExtentHeight { get; private set; }
    public double ExtentWidth => ViewportWidth;
    public double ViewportHeight { get; private set; }
    public double ViewportWidth { get; private set; }
    public double VerticalOffset { get; private set; }
    public double HorizontalOffset => 0;
    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public void LineUp() => SetVerticalOffset(VerticalOffset - 32);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 32);
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - 96);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + 96);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double offset) { }
}
