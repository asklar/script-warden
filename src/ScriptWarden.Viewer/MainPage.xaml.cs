using System.ComponentModel;
using Microsoft.Win32;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.System;
using ScriptWarden.Analysis;
using ScriptWarden.Core;
using ScriptWarden.Windows;
using ScriptWardenViewer.ViewModels;
using Windows.Storage.Pickers;
using Windows.UI.ViewManagement;
using WinUIEditor;

namespace ScriptWardenViewer;

public sealed partial class MainPage : Page
{
    private readonly List<IDisposable> _watchers = [];
    private readonly UISettings _uiSettings = new();
    private ThemeSettings? _themeSettings;
    private bool _initialized;
    private bool _active;
    private bool _processingChanges;
    private bool _statusPending;
    private bool _eventsPending;
    private bool _syncingSelections;
    private string _watcherError = "";
    private bool _scriptEditorReady;
    private string? _renderedScriptText;
    private ScriptLanguage _renderedScriptLanguage;
    private int _renderedScriptByteLength;
    private string? _inspectedEventId;

    public MainPageViewModel ViewModel { get; } = new();

    public MainPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_active)
        {
            return;
        }
        _active = true;
        App.Window.Activated += Window_Activated;
        App.Window.Closed += Window_Closed;
        Navigation.SelectedItem = EventsNavigationItem;
        try
        {
            _themeSettings = ThemeSettings.CreateForWindowId(App.Window.AppWindow.Id);
            _themeSettings.Changed += ThemeSettings_Changed;
            _uiSettings.TextScaleFactorChanged += TextScaleFactorChanged;
            if (!_initialized)
            {
                await ViewModel.InitializeAsync();
                _initialized = true;
            }
            StartWatching();
            QueueRefresh(status: true, events: true);
        }
        catch (Exception ex)
        {
            ViewModel.StatusError = $"Could not initialize the viewer: {ex.Message}";
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => StopWatching();
    private void Window_Closed(object sender, WindowEventArgs args) => StopWatching();

    private void StopWatching()
    {
        _active = false;
        App.Window.Activated -= Window_Activated;
        App.Window.Closed -= Window_Closed;
        if (_themeSettings is not null) _themeSettings.Changed -= ThemeSettings_Changed;
        _themeSettings = null;
        _uiSettings.TextScaleFactorChanged -= TextScaleFactorChanged;
        foreach (IDisposable watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
    }

    private void StartWatching()
    {
        foreach (IDisposable watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
        _watcherError = "";
        foreach (RegistryView view in IfeoRegistry.Views)
        {
            try
            {
                _watchers.Add(new IfeoChangeWatcher(view,
                    () => DispatchRefresh(status: true, events: false),
                    WatcherFailed));
            }
            catch (Exception ex)
            {
                _watcherError += $"Live monitoring updates are unavailable for {view}: {ex.Message} ";
            }
        }
        string userRoot = DataRoots.CurrentUserRoot();
        DataRoots.EnsureLayout(userRoot);
        foreach (ResolvedRoot root in DataRoots.ForViewer().Where(root => root.Exists && root.Readable))
        {
            try
            {
                var watcher = new FileSystemWatcher(root.Path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                };
                bool isUser = root.Origin == AuditOrigin.CurrentUser;
                string eventsPath = DataRoots.EventsDir(root.Path);
                void Changed(object sender, FileSystemEventArgs args)
                {
                    bool config = isUser && string.Equals(args.FullPath, ConfigStore.ConfigPath(userRoot), StringComparison.OrdinalIgnoreCase);
                    bool events = args.FullPath.StartsWith(eventsPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(args.FullPath, eventsPath, StringComparison.OrdinalIgnoreCase);
                    if (config || events) DispatchRefresh(config, events);
                }
                watcher.Changed += Changed;
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Renamed += (sender, args) =>
                {
                    Changed(sender, args);
                    Changed(sender, new FileSystemEventArgs(WatcherChangeTypes.Deleted,
                        Path.GetDirectoryName(args.OldFullPath)!, Path.GetFileName(args.OldFullPath)));
                };
                watcher.Error += (_, args) => WatcherFailed(args.GetException());
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex)
            {
                _watcherError += $"Live updates for {root.Origin} captures are unavailable: {ex.Message} ";
            }
        }
    }

    private void WatcherFailed(Exception error) =>
        App.DispatcherQueue.TryEnqueue(() =>
        {
            if (!_active) return;
            _watcherError = $"Live updates stopped: {error.Message}. Return to this window to reconnect.";
            ViewModel.StatusError = _watcherError;
        });

    private void DispatchRefresh(bool status, bool events) =>
        App.DispatcherQueue.TryEnqueue(() => QueueRefresh(status, events));

    private async void QueueRefresh(bool status, bool events)
    {
        if (!_active) return;
        _statusPending |= status;
        _eventsPending |= events;
        if (_processingChanges) return;
        _processingChanges = true;
        try
        {
            while (_active && (_statusPending || _eventsPending))
            {
                // Coalesce bursts from an atomic config save or a multi-interpreter install.
                await Task.Delay(150);
                bool refreshStatus = _statusPending;
                bool refreshEvents = _eventsPending;
                _statusPending = _eventsPending = false;
                if (refreshStatus)
                {
                    try
                    {
                        await ViewModel.RefreshMonitoringAsync();
                        ViewModel.StatusError = string.Join(" ", new[] { ViewModel.StatusError, _watcherError }.Where(s => s.Length > 0));
                    }
                    catch (Exception ex)
                    {
                        ViewModel.MonitoringSummary = "Monitoring status unavailable";
                        ViewModel.CaptureSummary = "Capture state unknown";
                        ViewModel.StatusError = $"Could not refresh monitoring status: {ex.Message}";
                    }
                }
                if (refreshEvents) await RefreshEventsSafelyAsync();
            }
        }
        finally
        {
            _processingChanges = false;
        }
    }

    private void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated || !_initialized) return;
        try
        {
            StartWatching();
            QueueRefresh(status: true, events: true);
        }
        catch (Exception ex)
        {
            ViewModel.StatusError = $"Could not reconnect live updates: {ex.Message}";
        }
    }

    public bool Not(bool value) => !value;
    public Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Hidden(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public bool CanSaveSettings(bool dirty, bool busy) => dirty && !busy;
    public bool HasItems(int count) => count > 0;
    public Visibility ShowMessage(bool hasMessage, bool failed) => Visible(hasMessage && !failed);
    public Visibility ShowEmpty(bool empty, bool busy) => Visible(empty && !busy);
    public Visibility ShowAnalysisEmpty(bool empty, bool busy, bool failed) => Visible(empty && !busy && !failed);
    public static string RollupMeasures(int count, long totalMs) => $"{count:N0} events | {totalMs:N0} ms total";

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ViewModel.HasSelectedEvent)) UpdateEventLayout();
        if (args.PropertyName == nameof(ViewModel.HasSelectedRollup)) UpdateAnalysisLayout();
        if (args.PropertyName == nameof(ViewModel.SelectedEvent) && ViewModel.SelectedEvent?.EventId != _inspectedEventId)
        {
            _inspectedEventId = ViewModel.SelectedEvent?.EventId;
            EventSections.SelectedItem = EventDetailsSection;
        }
        if (args.PropertyName == nameof(ViewModel.LabelFilter)) SyncSelection(AnalysisLabelList, ViewModel.LabelFilter);
        if (args.PropertyName == nameof(ViewModel.ParentFilter)) SyncSelection(EventParentList, ViewModel.ParentFilter);
        if (args.PropertyName == nameof(ViewModel.ExcludedImagesText)) SyncSelection(ExcludedInterpreterList, ViewModel.ExcludedImagesText);
    }

    private void SyncSelection(ListView list, string names)
    {
        if (list is null || _syncingSelections) return;
        _syncingSelections = true;
        try
        {
            string[] selected = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            list.SelectedItems.Clear();
            foreach (string item in list.Items.OfType<string>())
            {
                if (selected.Contains(item, StringComparer.OrdinalIgnoreCase)) list.SelectedItems.Add(item);
            }
        }
        finally
        {
            _syncingSelections = false;
        }
    }

    private void AnalysisLabels_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncingSelections) ViewModel.LabelFilter = string.Join(", ", AnalysisLabelList.SelectedItems.OfType<string>());
    }

    private void EventParents_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncingSelections) ViewModel.ParentFilter = string.Join(", ", EventParentList.SelectedItems.OfType<string>());
    }

    private void ExcludedInterpreters_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncingSelections) ViewModel.ExcludedImagesText = string.Join(", ", ExcludedInterpreterList.SelectedItems.OfType<string>());
    }

    private async void GroupBy_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_initialized && AnalysisPage.Visibility == Visibility.Visible) await ViewModel.ApplyAnalysisFiltersAsync();
    }

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (EventsPage is null) return;
        string destination = args.IsSettingsSelected ? "settings" : (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "events";
        EventsPage.Visibility = Visible(destination == "events");
        AnalysisPage.Visibility = Visible(destination == "analysis");
        SettingsPage.Visibility = Visible(destination == "settings");
        Navigation.Header = destination switch { "analysis" => "Analysis", "settings" => "Settings", _ => "Events" };
        if (_active) QueueRefresh(status: true, events: destination == "events");
    }

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateEventLayout();
        UpdateAnalysisLayout();
        UpdateFilterViewport(EventFilterScroll, EventsWorkspace);
        UpdateFilterViewport(AnalysisFilterScroll, AnalysisWorkspace);
    }

    private static void UpdateFilterViewport(ScrollViewer filters, FrameworkElement workspace)
    {
        if (filters is null || workspace is null || workspace.ActualWidth <= 0) return;
        const double minimumResultsHeight = 160;
        double height = Math.Clamp(filters.ActualHeight + workspace.ActualHeight - minimumResultsHeight, 48, 240);
        if (Math.Abs(filters.MaxHeight - height) > 0.5) filters.MaxHeight = height;
    }

    private void UpdateAnalysisLayout()
    {
        if (AnalysisWorkspace is null) return;
        bool wide = AnalysisWorkspace.ActualWidth >= 850;
        DrilldownColumn.Width = new GridLength(wide ? 1 : 0, GridUnitType.Star);
        RollupPane.Visibility = Visible(wide || !ViewModel.HasSelectedRollup);
        DrilldownPane.Visibility = Visible(wide || ViewModel.HasSelectedRollup);
        Grid.SetColumn(DrilldownPane, wide ? 1 : 0);
        BackToCategories.Visibility = Visible(!wide);
        AnalysisWorkspace.ColumnSpacing = wide ? 16 : 0;
    }

    private void BackToCategories_Click(object sender, RoutedEventArgs e)
    {
        RollupList.SelectedItem = null;
        ViewModel.SelectedRollup = null;
    }

    private void FilterGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var grid = (Grid)sender;
        double minimumFieldWidth = 220 * _uiSettings.TextScaleFactor;
        int columns = Math.Max(1, Math.Min(grid.Children.Count,
            (int)((e.NewSize.Width + grid.ColumnSpacing) / (minimumFieldWidth + grid.ColumnSpacing))));
        if (grid.ColumnDefinitions.Count == columns) return;
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (int column = 0; column < columns; column++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int index = 0; index < grid.Children.Count; index++)
        {
            if (index % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var child = (FrameworkElement)grid.Children[index];
            Grid.SetRow(child, index / columns);
            Grid.SetColumn(child, index % columns);
        }
    }

    private void CommandGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var grid = (Grid)sender;
        var command = (FrameworkElement)grid.Children[1];
        double contentWidth = grid.Children[0] is Button first
            ? first.DesiredSize.Width : 220;
        bool stacked = e.NewSize.Width < contentWidth + command.DesiredSize.Width + grid.ColumnSpacing;
        if (grid.RowDefinitions.Count == 0)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        grid.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : GridLength.Auto;
        Grid.SetColumn(command, stacked ? 0 : 1);
        Grid.SetRow(command, stacked ? 1 : 0);
    }

    private void UpdateEventLayout()
    {
        if (EventsWorkspace is null) return;
        bool wide = EventsWorkspace.ActualWidth >= 900;
        EventToolbar.Visibility = Visible(wide || !ViewModel.HasSelectedEvent);
        EventDetailsColumn.Width = new GridLength(wide ? 6 : 0, GridUnitType.Star);
        EventListPane.Visibility = Visible(wide || !ViewModel.HasSelectedEvent);
        EventDetailsPane.Visibility = Visible(wide || ViewModel.HasSelectedEvent);
        Grid.SetColumn(EventDetailsPane, wide ? 1 : 0);
        EventDetailsPane.Margin = wide ? new Thickness(16, 0, 0, 0) : new Thickness(0);
        BackToEvents.Visibility = Visible(!wide);
    }

    private void BackToEvents_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedEventItem = null;
    private void ClearFilters_Click(object sender, RoutedEventArgs e) => ViewModel.ClearEventFilters();

    private void ClearAnalysisFilters_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.TaxonomyFilter = "";
        ViewModel.LabelFilter = "";
        ViewModel.TaxonomyOperation = "Include";
        ViewModel.AnalysisParents = "";
        ViewModel.AnalysisQuery = "";
        ViewModel.SinceDate = ViewModel.UntilDate = null;
        ViewModel.MinDurationMs = double.NaN;
    }

    private void RenderScript()
    {
        if (!_scriptEditorReady) return;
        string text = ViewModel.CurrentScriptText;
        ScriptLanguage language = ViewModel.SelectedScript?.Language ?? ScriptLanguage.Unknown;
        int byteLength = ViewModel.ScriptBytes?.Length ?? 0;
        try
        {
            Editor editor = ScriptPreview.Editor;
            if (_renderedScriptText != text || _renderedScriptLanguage != language || _renderedScriptByteLength != byteLength)
            {
                editor.ReadOnly = false;
                try
                {
                    editor.SetText(text);
                    editor.EmptyUndoBuffer();
                }
                finally
                {
                    editor.ReadOnly = true;
                }
                NativeScriptPreview.SetLanguage(editor, language, byteLength);
                _renderedScriptText = text;
                _renderedScriptLanguage = language;
                _renderedScriptByteLength = byteLength;
            }
            ApplyScriptStyles();
            UpdateScriptWrapping();
            ScriptPreview.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            ViewModel.ScriptMessage = $"Could not display the captured script: {ex.Message}";
            ScriptPreview.Visibility = Visibility.Collapsed;
        }
    }

    private void ScriptPreview_Loaded(object sender, RoutedEventArgs e)
    {
        _scriptEditorReady = true;
        ScriptPreview.Editor.ReadOnly = true;
        ScriptPreview.LayoutUpdated -= ScriptPreview_LayoutUpdated;
        if (!NameScriptDocument(ScriptPreview)) ScriptPreview.LayoutUpdated += ScriptPreview_LayoutUpdated;
        RenderScript();
    }

    private void ScriptPreview_LayoutUpdated(object? sender, object args)
    {
        if (NameScriptDocument(ScriptPreview)) ScriptPreview.LayoutUpdated -= ScriptPreview_LayoutUpdated;
    }

    private static bool NameScriptDocument(DependencyObject node)
    {
        if (node is EditorBaseControl editor)
        {
            AutomationProperties.SetName(editor, "Captured script");
            AutomationProperties.SetAutomationId(editor, "ScriptPreviewText");
            return true;
        }
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            if (NameScriptDocument(VisualTreeHelper.GetChild(node, index))) return true;
        return false;
    }

    private void WrapScript_Click(object sender, RoutedEventArgs e) => UpdateScriptWrapping();

    private void UpdateScriptWrapping()
    {
        if (!_scriptEditorReady) return;
        bool wrap = WrapScript.IsChecked != false;
        ScriptPreview.Editor.WrapMode = wrap ? Wrap.Word : Wrap.None;
        ScriptPreview.Editor.HScrollBar = !wrap;
    }

    private void ThemeSettings_Changed(ThemeSettings sender, object args) =>
        App.DispatcherQueue.TryEnqueue(ApplyScriptStyles);

    private void TextScaleFactorChanged(UISettings sender, object args) =>
        App.DispatcherQueue.TryEnqueue(ApplyScriptStyles);

    private void ScriptPreview_SyntaxHighlightingApplied(object sender, ElementTheme args) => ApplyScriptStyles();

    private void ApplyScriptStyles()
    {
        if (_scriptEditorReady)
            NativeScriptPreview.ApplyStyles(ScriptPreview.Editor, ViewModel.SelectedScript?.Language ?? ScriptLanguage.Unknown,
                ActualTheme, _themeSettings?.HighContrast == true, _uiSettings.TextScaleFactor);
    }

    private async Task RefreshEventsSafelyAsync()
    {
        try
        {
            await ViewModel.RefreshEventsAsync();
        }
        catch (Exception ex)
        {
            ViewModel.RootWarning = $"Could not refresh events: {ex.Message}";
        }
    }

    private async void RefreshEvents_Click(object sender, RoutedEventArgs e) => await RefreshEventsSafelyAsync();

    private void EventSections_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (EventMetadata is null || ScriptInspector is null) return;
        bool scripts = sender.SelectedItem == ScriptSection;
        EventMetadata.Visibility = Hidden(scripts);
        ScriptInspector.Visibility = Visible(scripts);
        if (scripts && ScriptSelector.SelectedItem is null && ViewModel.SelectedScripts.Count > 0)
            ScriptSelector.SelectedIndex = 0;
    }

    private async void ScriptSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScriptSelector.SelectedItem is not CapturedScript script)
        {
            return;
        }
        await ViewModel.LoadScriptAsync(script);
        RenderScript();
    }

    private async void SaveScript_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedScript is not { } script || ViewModel.ScriptBytes is not { } bytes)
        {
            ViewModel.ScriptMessage = "Select a script before saving.";
            return;
        }

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads,
                SuggestedFileName = script.Sha256 + script.Extension,
            };
            picker.FileTypeChoices.Add("Captured script", [script.Extension]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                ViewModel.ScriptMessage = "Save cancelled.";
                return;
            }
            await File.WriteAllBytesAsync(file.Path, bytes);
            ViewModel.ScriptMessage = $"Saved {bytes.Length:N0} captured bytes.";
        }
        catch (Exception ex)
        {
            ViewModel.ScriptMessage = $"Could not save script: {ex.Message}";
        }
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e) => ViewModel.MoveEventPage(-1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => ViewModel.MoveEventPage(1);

    private async void RefreshAnalysis_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RefreshAnalysisAsync();

    private async void ApplyAnalysis_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ApplyAnalysisFiltersAsync();

    private async void RollupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RollupList.SelectedItem is RollupRowDto row)
        {
            await ViewModel.DrillIntoAsync(row);
        }
    }

    private void RollupList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        AutomationProperties.SetName(args.ItemContainer, args.Item is RollupRowDto row && !args.InRecycleQueue
            ? $"{row.Label}, {row.Count:N0} events, {row.TotalMs:N0} milliseconds total"
            : "");
    }

    private void AnalysisEventList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is EventListItem item)
        {
            ViewModel.RevealEvent(item.Event);
            Navigation.SelectedItem = EventsNavigationItem;
            EventList.ScrollIntoView(ViewModel.SelectedEventItem);
        }
    }

    private async void InterpreterMonitoring_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: string image } toggle) return;
        InterpreterMonitoringState interpreter = ViewModel.Interpreters.First(item => item.Image == image);
        // Model-driven updates must not launch an elevated command.
        if (toggle.IsOn == interpreter.IsOn) return;
        bool enable = toggle.IsOn;
        toggle.IsOn = interpreter.IsOn;
        if (!interpreter.CanChange) return;
        await SetMonitoringAsync(enable, image);
    }

    private async void AllMonitoring_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle || toggle.IsOn == ViewModel.IsMonitoringOn) return;
        bool enable = toggle.IsOn;
        toggle.IsOn = ViewModel.IsMonitoringOn;
        if (ViewModel.CanChangeAllMonitoring) await SetMonitoringAsync(enable);
    }

    private async Task SetMonitoringAsync(bool enable, string? image = null)
    {
        try
        {
            await ViewModel.RunMonitoringOperationAsync(enable, image);
        }
        catch (Exception ex)
        {
            ViewModel.SettingsFailed = true;
            ViewModel.SettingsMessage = $"Could not refresh monitoring after the operation: {ex.Message}";
        }
        QueueRefresh(status: true, events: false);
    }

    private async void SaveConfig_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.SaveConfigAsync();

    private async void ReloadConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.ReloadConfigAsync();
        }
        catch (Exception ex)
        {
            ViewModel.SettingsFailed = true;
            ViewModel.SettingsMessage = $"Could not reload capture settings: {ex.Message}";
        }
    }

    private async void ClearData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Permanently clear captured data?",
            Content = "This deletes captured event and script files from all readable user and SYSTEM data roots. It does not remove monitoring hooks or change capture settings.",
            PrimaryButtonText = "Clear captured data",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            var result = await ViewModel.ClearCapturedDataAsync();
            ViewModel.SettingsFailed = false;
            ViewModel.SettingsMessage = $"Cleared {result.Events:N0} events and {result.Scripts:N0} scripts.";
            await RefreshEventsSafelyAsync();
        }
        catch (Exception ex)
        {
            ViewModel.SettingsFailed = true;
            ViewModel.SettingsMessage = $"Could not clear captured data: {ex.Message}";
        }
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox?.SelectedItem is not string theme)
        {
            return;
        }
        if (App.Window?.Content is not FrameworkElement root) return;
        root.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }

    private void Page_ActualThemeChanged(FrameworkElement sender, object args) => ApplyScriptStyles();
}
