using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace OpenSix.App.Tools;

/// <summary>
/// Faded example text in an empty field or list (<c>tools:FieldHint.Text="e.g. my_animations"</c>), gone as soon as it
/// holds something, so a form shows what each box wants before anything is typed.
/// </summary>
public static class FieldHint
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(FieldHint), new PropertyMetadata(null, Attach));

    static readonly DependencyProperty AdornerProperty =
        DependencyProperty.RegisterAttached("Adorner", typeof(HintAdorner), typeof(FieldHint));

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    static void Attach(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Control control)
            return;
        if (e.OldValue != null)
        {
            ((HintAdorner?)control.GetValue(AdornerProperty))?.InvalidateVisual();
            Update(control);
            return;
        }
        control.Loaded += (_, _) => Update(control);
        control.IsVisibleChanged += (_, _) => Update(control);
        switch (control)
        {
            case TextBox box:
                box.TextChanged += (_, _) => Update(box);
                break;
            case ComboBox combo:
                combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Update(combo)));
                combo.SelectionChanged += (_, _) => Update(combo);
                break;
            case ItemsControl list:
                ((INotifyCollectionChanged)list.Items).CollectionChanged += (_, _) => Update(list);
                break;
        }
    }

    static bool IsEmpty(Control control) => control switch
    {
        TextBox box => box.Text.Length == 0,
        ComboBox combo => string.IsNullOrEmpty(combo.Text),
        ItemsControl list => list.Items.Count == 0,
        _ => false,
    };

    static void Update(Control control)
    {
        var shown = (HintAdorner?)control.GetValue(AdornerProperty);
        bool show = control.IsVisible && IsEmpty(control) && !string.IsNullOrEmpty(GetText(control));
        if (show == (shown != null))
            return;
        if (AdornerLayer.GetAdornerLayer(control) is not { } layer)
            return;
        if (show)
        {
            var adorner = new HintAdorner(control, centred: control is ItemsControl and not ComboBox);
            layer.Add(adorner);
            control.SetValue(AdornerProperty, adorner);
        }
        else
        {
            layer.Remove(shown);
            control.ClearValue(AdornerProperty);
        }
    }

    sealed class HintAdorner : Adorner
    {
        readonly Control control;
        readonly bool centred;

        public HintAdorner(Control control, bool centred) : base(control)
        {
            this.control = control;
            this.centred = centred;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        protected override void OnRender(DrawingContext drawing)
        {
            // Lists follow the theme; the fields keep Windows' white box in both themes, so their hint is a grey that reads on white.
            var brush = centred ? control.TryFindResource("AppMutedTextBrush") as Brush ?? Brushes.Gray : SystemColors.GrayTextBrush;
            var formatted = new FormattedText(GetText(control) ?? "", CultureInfo.CurrentUICulture, control.FlowDirection,
                new Typeface(control.FontFamily, FontStyles.Italic, control.FontWeight, control.FontStretch), control.FontSize, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, control.ActualWidth - 12),
                MaxLineCount = centred ? 4 : 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            if (centred)
            {
                formatted.TextAlignment = TextAlignment.Center;
                drawing.DrawText(formatted, new Point(6, Math.Max(0, (control.ActualHeight - formatted.Height) / 2)));
            }
            else
                drawing.DrawText(formatted, new Point(control.Padding.Left + 4, (control.ActualHeight - formatted.Height) / 2));
        }
    }
}
