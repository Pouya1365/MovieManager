using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Data;
using System.Windows.Documents;

namespace MovieManager.Localization;

/// <summary>
/// Applies the shared localization catalog to static WPF labels throughout the application.
/// It covers windows, user controls, buttons, labels, tabs, menu items, tooltips, popups,
/// bound grid headers and dynamically created controls. Open overlays are revisited when
/// the language changes, in addition to all open windows.
/// </summary>
public static class LocalizationRuntime
{
    // Bound media values are data, not UI phrases (e.g. a movie titled "Seconds").
    public static readonly DependencyProperty PreserveTextProperty = DependencyProperty.RegisterAttached(
        "PreserveText", typeof(bool), typeof(LocalizationRuntime),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetPreserveText(DependencyObject target) => (bool)target.GetValue(PreserveTextProperty);
    public static void SetPreserveText(DependencyObject target, bool value) => target.SetValue(PreserveTextProperty, value);

    private sealed class Snapshot
    {
        public readonly Dictionary<DependencyProperty, object?> Original = new();
        public readonly Dictionary<DependencyProperty, object?> LastApplied = new();
        public readonly HashSet<DependencyProperty> Watching = new();
        public bool Applying;
        public readonly HashSet<DependencyProperty> BoundWatching = new();
        public readonly Dictionary<DependencyProperty, string> BoundOriginal = new();
    }

    private static readonly ConditionalWeakTable<DependencyObject, Snapshot> State = new();
    private sealed class ColumnSnapshot
    {
        public object? OriginalHeader { get; set; }
        public object? LastAppliedHeader { get; set; }
        public bool Applying { get; set; }
        public bool Watching { get; set; }
    }
    private static readonly ConditionalWeakTable<DataGridColumn, ColumnSnapshot> ColumnState = new();
    private sealed class RunSnapshot { public string OriginalText { get; init; } = string.Empty; }
    private static readonly ConditionalWeakTable<Run, RunSnapshot> RunState = new();
    private sealed class PopupSnapshot { public bool WatchingOpened { get; set; } }
    private static readonly ConditionalWeakTable<Popup, PopupSnapshot> PopupState = new();
    // Popups, context menus and tooltips are hosted outside their owner window's
    // ordinary tree. Keep weak references so an already-open overlay also reacts
    // when the user switches languages.
    private static readonly List<WeakReference<DependencyObject>> ActiveOverlays = new();
    private static readonly DependencyProperty[] TextProperties =
    [
        TextBlock.TextProperty,
        AccessText.TextProperty,
        ContentControl.ContentProperty,
        ContentPresenter.ContentProperty,
        HeaderedContentControl.HeaderProperty,
        HeaderedItemsControl.HeaderProperty,
        Window.TitleProperty,
        ToolTipService.ToolTipProperty
    ];

    private static Application? _application;
    private static bool _initialized;

    /// <summary>
    /// Explicitly localizes an already-created window or control tree.
    /// This is used by window constructors as a deterministic fallback in addition
    /// to the global Loaded class handler, including secondary windows and tab content.
    /// </summary>
    public static void Localize(DependencyObject root)
    {
        if (root is null) return;
        Walk(root);
    }

    public static void Initialize(Application application)
    {
        if (_initialized) return;
        _application = application;
        _initialized = true;
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(ElementLoaded), true);
        // Context menus and tooltips are hosted in separate presentation trees and may
        // be populated only when opened. Localize them at the point they become visible.
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ContextMenuOpeningEvent,
            new ContextMenuEventHandler(ContextMenuOpening), true);
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ToolTipOpeningEvent,
            new ToolTipEventHandler(ToolTipOpening), true);
        LocalizationService.Current.PropertyChanged += LanguageChanged;
    }

    private static void ElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;

        if (element is Window or UserControl)
        {
            element.FlowDirection = LocalizationService.Current.Direction;
            element.Language = System.Windows.Markup.XmlLanguage.GetLanguage(
                LocalizationService.Current.Culture.Name);

            // A Loaded event on a secondary window may occur after its children were
            // constructed in a different module. Walk the whole subtree so every
            // descendant (including tab headers, grid columns and inline runs) is localized.
            Walk(element);
            return;
        }

        CaptureAndApply(element);
    }

    private static void ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement element && element.ContextMenu is { } menu)
        {
            TrackOverlay(menu);
            LocalizeOverlay(menu);
        }
    }

    private static void ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is FrameworkElement element && ToolTipService.GetToolTip(element) is DependencyObject tip)
        {
            TrackOverlay(tip);
            LocalizeOverlay(tip);
        }
    }

    private static void LanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(LocalizationService.Language) or nameof(LocalizationService.Direction) or "Item[]")) return;
        var app = _application;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            foreach (Window window in app.Windows)
            {
                window.FlowDirection = LocalizationService.Current.Direction;
                window.Language = System.Windows.Markup.XmlLanguage.GetLanguage(LocalizationService.Current.Culture.Name);
                Walk(window);
            }

            // Revisit overlays that were opened before the language changed.
            for (var i = ActiveOverlays.Count - 1; i >= 0; i--)
            {
                if (!ActiveOverlays[i].TryGetTarget(out var overlay))
                {
                    ActiveOverlays.RemoveAt(i);
                    continue;
                }
                LocalizeOverlay(overlay);
            }
        }));
    }

    private static void LocalizeOverlay(DependencyObject overlay)
    {
        // Popup, ContextMenu and ToolTip roots do not reliably inherit the owning
        // window's language or flow direction because they use separate HWNDs.
        if (overlay is FrameworkElement element)
        {
            element.FlowDirection = LocalizationService.Current.Direction;
            element.Language = System.Windows.Markup.XmlLanguage.GetLanguage(
                LocalizationService.Current.Culture.Name);
        }
        Walk(overlay);
    }

    private static void TrackOverlay(DependencyObject overlay)
    {
        if (ActiveOverlays.Any(reference =>
                reference.TryGetTarget(out var existing) && ReferenceEquals(existing, overlay)))
            return;
        ActiveOverlays.Add(new WeakReference<DependencyObject>(overlay));
    }

    private static void Walk(DependencyObject root)
    {
        var visited = new HashSet<DependencyObject>();
        WalkCore(root, visited);
    }

    private static void WalkCore(DependencyObject root, HashSet<DependencyObject> visited)
    {
        if (!visited.Add(root)) return;
        if (root is FrameworkElement localizedRoot && (root is Window or UserControl))
        {
            localizedRoot.FlowDirection = LocalizationService.Current.Direction;
            localizedRoot.Language = System.Windows.Markup.XmlLanguage.GetLanguage(LocalizationService.Current.Culture.Name);
        }
        CaptureAndApply(root);

        // Visual traversal covers normal controls; logical traversal additionally reaches
        // context menus, menu item trees and content that is not represented in the visual tree.
        if (root is Visual || root is System.Windows.Media.Media3D.Visual3D)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++) WalkCore(VisualTreeHelper.GetChild(root, i), visited);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            WalkCore(child, visited);

        if (root is FrameworkElement element)
        {
            if (element.ContextMenu is { } contextMenu)
                WalkCore(contextMenu, visited);

            // ToolTip content is hosted outside the owner's normal visual/logical tree.
            if (ToolTipService.GetToolTip(element) is DependencyObject toolTip)
                WalkCore(toolTip, visited);
        }

        if (root is Popup popup)
        {
            var popupState = PopupState.GetValue(popup, _ => new PopupSnapshot());
            if (!popupState.WatchingOpened)
            {
                popupState.WatchingOpened = true;
                popup.Opened += (_, _) =>
                {
                    if (popup.Child is DependencyObject child)
                    {
                        TrackOverlay(child);
                        LocalizeOverlay(child);
                    }
                };
            }
            if (popup.Child is DependencyObject popupChild)
                WalkCore(popupChild, visited);
        }
    }

    private static void CaptureAndApply(DependencyObject target)
    {
        if (GetPreserveText(target)) return;
        var snapshot = State.GetValue(target, _ => new Snapshot());
        foreach (var property in GetApplicableProperties(target))
        {
            if (BindingOperations.IsDataBound(target, property))
            {
                WatchBound(target, property, snapshot);
                ApplyBound(target, property, snapshot);
                continue;
            }
            if (target.ReadLocalValue(property) == DependencyProperty.UnsetValue) continue;
            var value = target.GetValue(property);
            if (value is not string text || string.IsNullOrWhiteSpace(text)) continue;

            if (!snapshot.Original.ContainsKey(property))
            {
                snapshot.Original[property] = LocalizationService.Current.TryGetSourceText(text, out var canonical) ? canonical : text;
                Watch(target, property, snapshot);
                Apply(target, property, snapshot);
            }
            else if (snapshot.LastApplied.TryGetValue(property, out var last) && Equals(value, last))
            {
                Apply(target, property, snapshot);
            }
        }

        if (target is TextBlock textBlock && textBlock.Inlines.Count > 0
            && !BindingOperations.IsDataBound(textBlock, TextBlock.TextProperty))
            TranslateInlines(textBlock.Inlines);

        if (target is DataGrid grid)
        {
            foreach (var column in grid.Columns)
                LocalizeColumnHeader(column);
        }
    }

    private static void LocalizeColumnHeader(DataGridColumn column)
    {
        var state = ColumnState.GetValue(column, c => new ColumnSnapshot { OriginalHeader = c.Header });
        var isBound = BindingOperations.IsDataBound(column, DataGridColumn.HeaderProperty);
        var current = column.Header;

        if (isBound)
        {
            // Keep the source binding intact. Header is presentation-only, so a one-way
            // binding can safely receive a localized target value via SetCurrentValue.
            var expression = BindingOperations.GetBindingExpression(column, DataGridColumn.HeaderProperty);
            var mode = expression?.ParentBinding.Mode ?? BindingMode.Default;
            var bindsTwoWayByDefault = DataGridColumn.HeaderProperty.GetMetadata(column.GetType()) is FrameworkPropertyMetadata metadata
                && metadata.BindsTwoWayByDefault;
            if (mode is BindingMode.TwoWay or BindingMode.OneWayToSource
                || mode == BindingMode.Default && bindsTwoWayByDefault)
                return;

            if (!state.Watching)
            {
                var descriptor = DependencyPropertyDescriptor.FromProperty(DataGridColumn.HeaderProperty, column.GetType());
                if (descriptor is not null)
                {
                    state.Watching = true;
                    descriptor.AddValueChanged(column, (_, _) =>
                    {
                        if (state.Applying) return;
                        var latest = column.Header;
                        if (Equals(latest, state.LastAppliedHeader)) return;
                        state.OriginalHeader = latest;
                        ApplyColumnHeader(column, state);
                    });
                }
            }

            if (!Equals(current, state.LastAppliedHeader))
                state.OriginalHeader = current;
            ApplyColumnHeader(column, state);
            return;
        }

        if (!state.Watching)
        {
            var descriptor = DependencyPropertyDescriptor.FromProperty(DataGridColumn.HeaderProperty, column.GetType());
            if (descriptor is not null)
            {
                state.Watching = true;
                descriptor.AddValueChanged(column, (_, _) =>
                {
                    if (state.Applying) return;
                    var latest = column.Header;
                    if (Equals(latest, state.LastAppliedHeader)) return;
                    state.OriginalHeader = LocalizationService.Current.TryGetSourceText(latest?.ToString(), out var canonical)
                        ? canonical : latest;
                    ApplyColumnHeader(column, state);
                });
            }
        }
        else if (!Equals(current, state.LastAppliedHeader))
        {
            state.OriginalHeader = current;
        }

        ApplyColumnHeader(column, state);
    }

    private static void ApplyColumnHeader(DataGridColumn column, ColumnSnapshot state)
    {
        if (state.OriginalHeader is not string originalHeader) return;
        var translated = LocalizationService.Current.TranslateText(originalHeader);
        if (Equals(column.Header, translated))
        {
            state.LastAppliedHeader = translated;
            return;
        }

        try
        {
            state.Applying = true;
            if (BindingOperations.IsDataBound(column, DataGridColumn.HeaderProperty))
                column.SetCurrentValue(DataGridColumn.HeaderProperty, translated);
            else
                column.Header = translated;
            state.LastAppliedHeader = translated;
        }
        finally { state.Applying = false; }
    }

    private static void TranslateInlines(InlineCollection inlines)
    {
        // Updating Run.Text can invalidate WPF's InlineCollection enumerator.
        // Always enumerate a stable snapshot while applying translations.
        var snapshot = inlines.Cast<Inline>().ToArray();
        foreach (var inline in snapshot)
        {
            if (inline is Run run)
            {
                // Keep the original source text so switching languages never
                // translates an already translated string.
                var state = RunState.GetValue(run, r => new RunSnapshot { OriginalText = r.Text });
                var translated = LocalizationService.Current.TranslateText(state.OriginalText);
                if (!string.Equals(run.Text, translated, StringComparison.Ordinal))
                    run.Text = translated;
            }
            else if (inline is Span span)
            {
                TranslateInlines(span.Inlines);
            }
        }
    }

    private static IEnumerable<DependencyProperty> GetApplicableProperties(DependencyObject target)
    {
        foreach (var property in TextProperties)
        {
            if (property == TextBlock.TextProperty && target is not TextBlock) continue;
            if (property == AccessText.TextProperty && target is not AccessText) continue;
            if (property == ContentControl.ContentProperty && target is not ContentControl) continue;
            if (property == ContentPresenter.ContentProperty && target is not ContentPresenter) continue;
            if (property == HeaderedContentControl.HeaderProperty && target is not HeaderedContentControl) continue;
            if (property == HeaderedItemsControl.HeaderProperty && target is not HeaderedItemsControl) continue;
            if (property == Window.TitleProperty && target is not Window) continue;
            if (property == ToolTipService.ToolTipProperty && target is not FrameworkElement) continue;
            yield return property;
        }
    }

    // Bound text is translated at the target without replacing its BindingExpression.
    // Only known catalog phrases/templates are changed; media titles, paths and identifiers remain untouched.
    private static void WatchBound(DependencyObject target, DependencyProperty property, Snapshot snapshot)
    {
        if (snapshot.BoundWatching.Contains(property) || target is not FrameworkElement element) return;
        var descriptor = DependencyPropertyDescriptor.FromProperty(property, target.GetType());
        if (descriptor is null) return;
        snapshot.BoundWatching.Add(property);
        descriptor.AddValueChanged(element, (_, _) =>
        {
            if (snapshot.Applying || !BindingOperations.IsDataBound(target, property)) return;
            ApplyBound(target, property, snapshot);
        });
    }

    private static void ApplyBound(DependencyObject target, DependencyProperty property, Snapshot snapshot)
    {
        if (GetPreserveText(target)) return;
        if (snapshot.Applying || target.GetValue(property) is not string current || string.IsNullOrWhiteSpace(current)) return;

        // Never translate an editable/two-way value in place: SetCurrentValue could
        // otherwise write presentation text back into the ViewModel.
        var expression = BindingOperations.GetBindingExpression(target, property);
        var bindingMode = expression?.ParentBinding.Mode ?? BindingMode.Default;
        var bindsTwoWayByDefault = property.GetMetadata(target.GetType()) is FrameworkPropertyMetadata metadata
            && metadata.BindsTwoWayByDefault;
        if (bindingMode is BindingMode.TwoWay or BindingMode.OneWayToSource
            || bindingMode == BindingMode.Default && bindsTwoWayByDefault)
            return;

        // A changed source value becomes the new canonical value. If the target still
        // contains our last translation, keep using the cached source when the language changes.
        if (!snapshot.LastApplied.TryGetValue(property, out var last) || !Equals(current, last))
            snapshot.BoundOriginal[property] = current;
        if (!snapshot.BoundOriginal.TryGetValue(property, out var original))
            snapshot.BoundOriginal[property] = original = current;

        var translated = LocalizationService.Current.TranslateText(original);
        snapshot.LastApplied[property] = translated;
        if (string.Equals(current, translated, StringComparison.Ordinal)) return;
        try
        {
            snapshot.Applying = true;
            // SetCurrentValue preserves the active binding, unlike SetValue.
            target.SetCurrentValue(property, translated);
        }
        finally { snapshot.Applying = false; }
    }

    private static void Watch(DependencyObject target, DependencyProperty property, Snapshot snapshot)
    {
        if (snapshot.Watching.Contains(property) || target is not FrameworkElement element) return;
        var descriptor = DependencyPropertyDescriptor.FromProperty(property, target.GetType());
        if (descriptor is null) return;
        snapshot.Watching.Add(property);
        descriptor.AddValueChanged(element, (_, _) =>
        {
            if (snapshot.Applying || BindingOperations.IsDataBound(target, property)) return;
            if (target.GetValue(property) is not string current || string.IsNullOrWhiteSpace(current)) return;
            if (snapshot.LastApplied.TryGetValue(property, out var last) && Equals(current, last)) return;
            // Only translate code-behind updates that are known catalog phrases. Unknown values
            // are treated as user/media data (titles, names, paths, file labels) and left intact.
            if (!LocalizationService.Current.TryGetSourceText(current, out var canonical)) return;
            snapshot.Original[property] = canonical;
            Apply(target, property, snapshot);
        });
    }

    private static void Apply(DependencyObject target, DependencyProperty property, Snapshot snapshot)
    {
        if (GetPreserveText(target)) return;
        if (!snapshot.Original.TryGetValue(property, out var original) || original is not string text) return;
        var translated = LocalizationService.Current.TranslateText(text);
        if (Equals(target.GetValue(property), translated))
        {
            snapshot.LastApplied[property] = translated;
            return;
        }
        try
        {
            snapshot.Applying = true;
            target.SetValue(property, translated);
            snapshot.LastApplied[property] = translated;
        }
        finally { snapshot.Applying = false; }
    }
}
