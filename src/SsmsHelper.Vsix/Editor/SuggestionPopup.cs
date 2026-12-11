using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;

namespace SsmsHelper.Editor;

/// <summary>One row of a <see cref="SuggestionPopup"/>: the main text, a dimmed description, and the value it stands for.</summary>
internal sealed record SuggestionItem(string Text, string Description, bool IsItalic, object Value);

/// <summary>
/// List of suggestions anchored under a buffer position. Never takes keyboard focus: the command
/// filter drives selection, so typing keeps going to the editor. Colors follow the SSMS theme.
/// </summary>
internal sealed class SuggestionPopup
{
    public const int PageSize = 8;

    private readonly IWpfTextView _view;
    private readonly ISpaceReservationManager _manager;
    private readonly Border _border;
    private readonly ListBox _list;
    private ISpaceReservationAgent? _agent;

    public SuggestionPopup(IWpfTextView view)
    {
        _view = view;
        _manager = view.GetSpaceReservationManager(IntellisenseSpaceReservationManagerNames.CompletionSpaceReservationManagerName);

        _list = new ListBox
        {
            BorderThickness = new Thickness(0),
            Focusable = false,
            MaxHeight = 240,
            MinWidth = 280,
            ItemContainerStyle = CreateItemStyle(),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        _list.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        _list.MouseDoubleClick += (_, _) => ItemChosen?.Invoke(this, EventArgs.Empty);

        _border = new Border { BorderThickness = new Thickness(1), Child = _list, Focusable = false };
        _border.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
    }

    /// <summary>Raised when the user double-clicks an item.</summary>
    public event EventHandler? ItemChosen;

    /// <summary>Raised when the editor removes the popup, for example when its anchor scrolls out of view.</summary>
    public event EventHandler? Closed;

    public bool IsOpen => _agent is not null;

    public SuggestionItem? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as SuggestionItem;

    public void SetItems(IReadOnlyList<SuggestionItem> items)
    {
        var (fontFamily, fontSize) = EditorFont();
        _list.Items.Clear();
        foreach (var item in items)
        {
            _list.Items.Add(new ListBoxItem { Content = Row(item, fontFamily, fontSize), Tag = item });
        }

        _list.SelectedIndex = 0;
        _list.ScrollIntoView(_list.SelectedItem);
    }

    public void MoveSelection(int delta)
    {
        if (_list.Items.Count == 0)
        {
            return;
        }

        var index = Math.Max(0, Math.Min(_list.Items.Count - 1, _list.SelectedIndex + delta));
        _list.SelectedIndex = index;
        _list.ScrollIntoView(_list.SelectedItem);
    }

    /// <summary>Opens the popup under the span, using the same placement rules as IntelliSense.</summary>
    public void Show(SnapshotSpan anchor)
    {
        Hide();
        var trackingSpan = anchor.Snapshot.CreateTrackingSpan(anchor.Span, SpanTrackingMode.EdgeNegative);
        _agent = _manager.CreatePopupAgent(trackingSpan, PopupStyles.None, _border);
        _manager.AgentChanged += OnAgentChanged;
        _manager.AddAgent(_agent);
    }

    public void Hide()
    {
        if (_agent is not { } agent)
        {
            return;
        }

        ClearAgent();
        _manager.RemoveAgent(agent);
    }

    private void OnAgentChanged(object? sender, SpaceReservationAgentChangedEventArgs args)
    {
        if (_agent is not null && args.OldAgent == _agent)
        {
            ClearAgent();
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ClearAgent()
    {
        _manager.AgentChanged -= OnAgentChanged;
        _agent = null;
    }

    private (FontFamily Family, double Size) EditorFont()
    {
        var properties = _view.FormattedLineSource?.DefaultTextProperties;
        return (properties?.Typeface.FontFamily ?? new FontFamily("Consolas"), properties?.FontRenderingEmSize ?? 13);
    }

    private static UIElement Row(SuggestionItem item, FontFamily fontFamily, double fontSize)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = item.Text,
            FontFamily = fontFamily,
            FontSize = fontSize,
            FontStyle = item.IsItalic ? FontStyles.Italic : FontStyles.Normal,
        });
        panel.Children.Add(new TextBlock
        {
            Text = item.Description,
            Margin = new Thickness(16, 0, 0, 0),
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return panel;
    }

    /// <summary>Item template with theme colors; the default template ignores Background when selected.</summary>
    private static Style CreateItemStyle()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));

        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 2, 10, 2)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = border }));

        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.SystemHighlightBrushKey)));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(EnvironmentColors.SystemHighlightTextBrushKey)));
        style.Triggers.Add(selected);
        return style;
    }
}
