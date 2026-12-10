using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ScriptWarden.Analysis;
using ScriptWarden.Core;
using ScriptWarden.Windows;

namespace ScriptWardenViewer.ViewModels;

public partial class MainPageViewModel : ObservableObject
{
    private const int PageSize = 100;
    private readonly AnalysisService _analysis = new();
    private List<AuditEvent> _allEvents = [];
    private List<AnalysisFilter> _analysisFilters = [];
    private string _rollupGroupBy = "source";
    private int _eventOffset;
    private bool _loadingConfig;
    private bool _updatingEvents;
    private WardenConfig? _appliedConfig;
    private readonly Func<Task<(List<AuditEvent> Events, IReadOnlyList<ResolvedRoot> Roots)>> _readEvents;
    private Task? _refreshEventsTask;
    private bool _refreshEventsPending;

    public ObservableCollection<EventListItem> Events { get; } = [];
    public ObservableCollection<ProcessRef> SelectedAncestors { get; } = [];
    public ObservableCollection<CapturedScript> SelectedScripts { get; } = [];
    public ObservableCollection<TaxonomyInfoDto> Taxonomies { get; } = [];
    public ObservableCollection<RollupRowDto> Rollups { get; } = [];
    public ObservableCollection<EventListItem> AnalysisEvents { get; } = [];
    public ObservableCollection<InterpreterMonitoringState> Interpreters { get; } =
        new(ImageCatalog.Known.Select(image => new InterpreterMonitoringState(image)));
    public ObservableCollection<string> ImageOptions { get; } = ["All interpreters"];
    public ObservableCollection<string> ParentOptions { get; } = [];
    public ObservableCollection<string> OriginOptions { get; } = ["All sources", "Current user", "System"];
    public ObservableCollection<string> TaxonomyOperations { get; } = ["Include", "Exclude"];
    public ObservableCollection<string> FilterLabels { get; } = [];
    public ObservableCollection<string> ExcludedInterpreterOptions { get; } = new(ImageCatalog.Known);

    public MainPageViewModel() : this(() => Task.Run(() =>
    {
        List<AuditEvent> events = AuditStore.ReadAllForViewer(out IReadOnlyList<ResolvedRoot> roots);
        return (events, roots);
    }))
    {
    }

    internal MainPageViewModel(Func<Task<(List<AuditEvent> Events, IReadOnlyList<ResolvedRoot> Roots)>> readEvents)
    {
        _readEvents = readEvents;
        foreach (InterpreterMonitoringState interpreter in Interpreters)
        {
            interpreter.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(InterpreterMonitoringState.IsOn)
                    or nameof(InterpreterMonitoringState.HasError) or nameof(InterpreterMonitoringState.HasOtherOwner))
                {
                    OnPropertyChanged(nameof(IsMonitoringOn));
                    OnPropertyChanged(nameof(CanChangeAllMonitoring));
                    OnPropertyChanged(nameof(MonitoringSwitchHelp));
                }
            };
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEvent))]
    [NotifyPropertyChangedFor(nameof(SelectedEventTime))]
    [NotifyPropertyChangedFor(nameof(SelectedEventDuration))]
    [NotifyPropertyChangedFor(nameof(SelectedEventOutcome))]
    [NotifyPropertyChangedFor(nameof(SelectedEventSource))]
    [NotifyPropertyChangedFor(nameof(SelectedEventProcessIds))]
    [NotifyPropertyChangedFor(nameof(SelectedEventVisibility))]
    public partial AuditEvent? SelectedEvent { get; set; }
    [ObservableProperty] public partial EventListItem? SelectedEventItem { get; set; }
    [ObservableProperty] public partial string EventSearch { get; set; } = "";
    [ObservableProperty] public partial string ImageFilter { get; set; } = "All interpreters";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParentSelectionSummary))]
    public partial string ParentFilter { get; set; } = "";
    [ObservableProperty] public partial string OriginFilter { get; set; } = "All sources";
    [ObservableProperty] public partial string EventPageSummary { get; set; } = "No events loaded.";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRootWarning))]
    public partial string RootWarning { get; set; } = "";
    [ObservableProperty] public partial string ScriptMessage { get; set; } = "Select a captured script to view or save it.";
    [ObservableProperty] public partial string CurrentScriptText { get; set; } = "";
    [ObservableProperty] public partial string ScriptLanguage { get; set; } = "Unknown";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveScript))]
    public partial byte[]? ScriptBytes { get; set; }
    [ObservableProperty] public partial CapturedScript? SelectedScript { get; set; }
    [ObservableProperty] public partial string GroupBy { get; set; } = "source";
    [ObservableProperty] public partial string TaxonomyFilter { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LabelSelectionSummary))]
    public partial string LabelFilter { get; set; } = "";
    [ObservableProperty] public partial string TaxonomyOperation { get; set; } = "Include";
    [ObservableProperty] public partial string AnalysisParents { get; set; } = "";
    [ObservableProperty] public partial string AnalysisQuery { get; set; } = "";
    [ObservableProperty] public partial DateTimeOffset? SinceDate { get; set; }
    [ObservableProperty] public partial DateTimeOffset? UntilDate { get; set; }
    [ObservableProperty] public partial double MinDurationMs { get; set; } = double.NaN;
    [ObservableProperty] public partial string AnalysisMessage { get; set; } = "Refresh analysis to group your captured events.";
    [ObservableProperty] public partial bool IsCapturePaused { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExcludedInterpreterSummary))]
    public partial string ExcludedImagesText { get; set; } = "";
    [ObservableProperty] public partial string ExcludedParentsText { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSettingsMessage))]
    public partial string SettingsMessage { get; set; } = "";
    [ObservableProperty] public partial string DataRootsMessage { get; set; } = "";
    [ObservableProperty] public partial bool IsRefreshingEvents { get; set; }
    [ObservableProperty] public partial bool IsAnalyzing { get; set; }
    [ObservableProperty] public partial bool IsSavingSettings { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeAllMonitoring))]
    public partial bool IsMonitoringBusy { get; set; }
    [ObservableProperty] public partial bool AnalysisFailed { get; set; }
    [ObservableProperty] public partial bool SettingsFailed { get; set; }
    [ObservableProperty] public partial bool CanPreviousPage { get; set; }
    [ObservableProperty] public partial bool CanNextPage { get; set; }
    [ObservableProperty] public partial bool HasNoEvents { get; set; } = true;
    [ObservableProperty] public partial string EventEmptyTitle { get; set; } = "No captures yet";
    [ObservableProperty] public partial string EventEmptyMessage { get; set; } = "Enable monitoring in Settings, then run a script to see it here.";
    [ObservableProperty] public partial bool HasNoRollups { get; set; } = true;
    [ObservableProperty] public partial bool HasNoAnalysisEvents { get; set; } = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRollup))]
    public partial RollupRowDto? SelectedRollup { get; set; }
    [ObservableProperty] public partial string DrilldownTitle { get; set; } = "Matching events";
    [ObservableProperty] public partial bool HasUnsavedSettings { get; set; }
    [ObservableProperty] public partial bool ConfigChangedExternally { get; set; }
    [ObservableProperty] public partial string MonitoringSummary { get; set; } = "Checking monitoring...";
    [ObservableProperty] public partial string CaptureSummary { get; set; } = "Checking capture settings...";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusError))]
    public partial string StatusError { get; set; } = "";

    public bool HasSelectedEvent => SelectedEvent is not null;
    public bool HasSelectedRollup => SelectedRollup is not null;
    public bool CanSaveScript => ScriptBytes is not null;
    public bool HasRootWarning => !string.IsNullOrWhiteSpace(RootWarning);
    public bool HasStatusError => !string.IsNullOrWhiteSpace(StatusError);
    public bool HasSettingsMessage => !string.IsNullOrWhiteSpace(SettingsMessage);
    public string SelectedEventTime => SelectedEvent?.TimestampUtc.ToLocalTime().ToString("f") ?? "";
    public string SelectedEventDuration => EventListItem.FormatDuration(SelectedEvent?.DurationMs);
    public string SelectedEventOutcome => SelectedEvent?.ExitCode is int code ? $"Exit code {code}" : "Not recorded";
    public string SelectedEventSource => SelectedEvent?.Origin switch
    {
        AuditOrigin.CurrentUser => "Current user",
        AuditOrigin.System => "System",
        _ => "Unknown",
    };
    public string SelectedEventProcessIds => SelectedEvent is { } ev
        ? $"Interpreter: {FormatProcessId(ev.ChildProcessId)} | Parent: {FormatProcessId(ev.ParentProcessId)}"
        : "";
    public string SelectedEventVisibility => SelectedEvent is { } ev ? new EventListItem(ev).Visibility : "Unknown";
    public string LabelSelectionSummary => string.IsNullOrWhiteSpace(LabelFilter) ? "Any label" : $"{ParseNames(LabelFilter).Length} selected";
    public string ParentSelectionSummary => string.IsNullOrWhiteSpace(ParentFilter) ? "All parent processes" : $"{ParseNames(ParentFilter).Length} selected";
    public string ExcludedInterpreterSummary => string.IsNullOrWhiteSpace(ExcludedImagesText) ? "No interpreters excluded." : ExcludedImagesText;
    public bool IsMonitoringOn => Interpreters.Any(interpreter => interpreter.IsOn);
    public bool CanChangeAllMonitoring => !IsMonitoringBusy && Interpreters.All(interpreter =>
        !interpreter.HasError && (IsMonitoringOn || !interpreter.HasOtherOwner));
    public string MonitoringSwitchHelp => Interpreters.Any(interpreter => interpreter.HasError)
        ? "Some monitoring settings are unavailable. Resolve them before changing all monitoring."
        : !IsMonitoringOn && Interpreters.Any(interpreter => interpreter.HasOtherOwner)
            ? "Another tool manages some interpreters. Use the individual switches for available interpreters."
            : "Turn off to stop all monitoring. Turn on to enable every interpreter, or use individual switches to monitor only some.";

    partial void OnEventSearchChanged(string value) => ResetEventPage();
    partial void OnImageFilterChanged(string value) => ResetEventPage();
    partial void OnParentFilterChanged(string value) => ResetEventPage();
    partial void OnOriginFilterChanged(string value) => ResetEventPage();
    partial void OnIsCapturePausedChanged(bool value) => MarkConfigDirty();
    partial void OnExcludedImagesTextChanged(string value) => MarkConfigDirty();
    partial void OnExcludedParentsTextChanged(string value) => MarkConfigDirty();
    partial void OnIsMonitoringBusyChanged(bool value)
    {
        foreach (InterpreterMonitoringState interpreter in Interpreters) interpreter.IsBusy = value;
    }
    partial void OnSelectedEventItemChanged(EventListItem? value)
    {
        if (!_updatingEvents) SelectEvent(value?.Event);
    }

    partial void OnTaxonomyFilterChanged(string value)
    {
        LabelFilter = "";
        FilterLabels.Clear();
        foreach (string label in Taxonomies.FirstOrDefault(t => t.Id == value)?.Labels ?? [])
        {
            FilterLabels.Add(label);
        }
    }

    private void MarkConfigDirty()
    {
        if (!_loadingConfig) HasUnsavedSettings = true;
    }

    private void ResetEventPage()
    {
        _eventOffset = 0;
        ApplyEventFilter();
    }

    public void ClearEventFilters()
    {
        EventSearch = "";
        ImageFilter = ImageOptions[0];
        ParentFilter = "";
        OriginFilter = OriginOptions[0];
    }

    public async Task InitializeAsync()
    {
        await Task.WhenAll(RefreshEventsAsync(), LoadTaxonomiesAsync());
    }

    public async Task RefreshEventsAsync()
    {
        _refreshEventsPending = true;
        if (_refreshEventsTask is { } running)
        {
            await running;
            return;
        }
        Task refresh = RefreshEventsCoreAsync();
        _refreshEventsTask = refresh;
        try
        {
            await refresh;
        }
        finally
        {
            _refreshEventsTask = null;
        }
    }

    private async Task RefreshEventsCoreAsync()
    {
        IsRefreshingEvents = true;
        try
        {
            do
            {
                _refreshEventsPending = false;
                var result = await _readEvents();
                UpdateEvents(result.Events);
                RootWarning = BuildRootWarning(result.Roots);
                DataRootsMessage = string.Join(Environment.NewLine, result.Roots.Select(root =>
                    $"{root.Origin}: {root.Path} ({(!root.Exists ? "no captures yet" : root.Readable ? "available" : "unavailable")})"));
            } while (_refreshEventsPending);
        }
        finally
        {
            IsRefreshingEvents = false;
        }
    }

    internal void UpdateEvents(List<AuditEvent> events)
    {
        _allEvents = events;
        AuditFacets facets = AuditQuery.Facets(events);
        foreach (string image in facets.Images)
        {
            if (!ImageOptions.Contains(image)) ImageOptions.Add(image);
        }
        foreach (string parent in facets.Parents)
        {
            if (!ParentOptions.Contains(parent)) ParentOptions.Add(parent);
        }
        ApplyEventFilter(preserveSelection: true);
    }

    public void ApplyEventFilter(bool preserveSelection = false)
    {
        string? selectedId = SelectedEvent?.EventId;
        bool locateSelection = preserveSelection && selectedId is not null;
        EventsPage page = AuditQuery.Query(
            _allEvents,
            image: ImageFilter == ImageOptions[0] ? null : ImageFilter,
            parent: string.IsNullOrWhiteSpace(ParentFilter) ? null : ParentFilter,
            origin: OriginFilter == OriginOptions[0] ? null : OriginFilter == "Current user" ? "CurrentUser" : OriginFilter,
            search: EventSearch,
            offset: locateSelection ? 0 : _eventOffset,
            limit: locateSelection ? int.MaxValue : PageSize);
        if (locateSelection)
        {
            int selectedIndex = page.Events.FindIndex(ev => ev.EventId == selectedId);
            if (selectedIndex >= 0) _eventOffset = selectedIndex / PageSize * PageSize;
            page.Events = page.Events.Skip(_eventOffset).Take(PageSize).ToList();
        }
        if (_eventOffset > 0 && _eventOffset >= page.Total)
        {
            _eventOffset = Math.Max(0, (page.Total - 1) / PageSize * PageSize);
            ApplyEventFilter();
            return;
        }
        _updatingEvents = true;
        try
        {
            Events.Clear();
            foreach (AuditEvent ev in page.Events) Events.Add(new EventListItem(ev));
            SelectedEventItem = selectedId is null ? null : Events.FirstOrDefault(e => e.Event.EventId == selectedId);
        }
        finally
        {
            _updatingEvents = false;
        }
        SelectEvent(SelectedEventItem?.Event);
        CanPreviousPage = _eventOffset > 0;
        CanNextPage = _eventOffset + PageSize < page.Total;
        HasNoEvents = page.Total == 0;
        EventEmptyTitle = _allEvents.Count == 0 ? "No captures yet" : "No matching events";
        EventEmptyMessage = _allEvents.Count == 0
            ? "Enable monitoring in Settings, then run a script to see it here."
            : "Try another search or clear the filters.";
        EventPageSummary = page.Total == 0
            ? "0 events"
            : $"{_eventOffset + 1:N0}-{_eventOffset + page.Events.Count:N0} of {page.Total:N0} events";
    }

    public void MoveEventPage(int direction)
    {
        if (direction < 0 && CanPreviousPage || direction > 0 && CanNextPage)
        {
            _eventOffset = Math.Max(0, _eventOffset + direction * PageSize);
            ApplyEventFilter();
        }
    }

    public void SelectEvent(AuditEvent? ev)
    {
        bool sameEvent = ev is not null && SelectedEvent?.EventId == ev.EventId;
        SelectedEvent = ev;
        if (sameEvent) return;
        SelectedAncestors.Clear();
        SelectedScripts.Clear();
        ScriptBytes = null;
        CurrentScriptText = "";
        SelectedScript = null;
        ScriptMessage = ev is null || ev.Scripts.Count > 0
            ? "Select a captured script to view or save it."
            : "No script content was captured for this event.";
        if (ev is null) return;
        foreach (ProcessRef ancestor in ev.Ancestors) SelectedAncestors.Add(ancestor);
        foreach (CapturedScript script in ev.Scripts) SelectedScripts.Add(script);
    }

    public void RevealEvent(AuditEvent ev)
    {
        ClearEventFilters();
        if (!_allEvents.Any(item => item.EventId == ev.EventId)) _allEvents.Add(ev);
        List<AuditEvent> sorted = AuditQuery.Query(_allEvents, limit: int.MaxValue).Events;
        _eventOffset = sorted.FindIndex(item => item.EventId == ev.EventId) / PageSize * PageSize;
        ApplyEventFilter();
        SelectedEventItem = Events.First(item => item.Event.EventId == ev.EventId);
    }

    public async Task LoadScriptAsync(CapturedScript? script)
    {
        SelectedScript = script;
        ScriptBytes = null;
        CurrentScriptText = "";
        AuditEvent? ev = SelectedEvent;
        if (script is null || ev is null) return;
        try
        {
            byte[] bytes = await Task.Run(() => ReadScriptBytes(ev.Origin, script));
            if (SelectedScript != script || SelectedEvent?.EventId != ev.EventId) return;
            ScriptBytes = bytes;
            CurrentScriptText = ScriptText.DecodeToText(bytes);
            ScriptLanguage = script.Language.ToString();
            ScriptMessage = script.Truncated
                ? "This capture was truncated at collection time."
                : bytes.Length > 1024 * 1024
                    ? "Large script: syntax highlighting is disabled to keep viewing responsive."
                    : $"{bytes.Length:N0} bytes | {script.Language}";
        }
        catch (Exception ex)
        {
            if (SelectedScript == script) ScriptMessage = $"Script unavailable: {ex.Message}";
        }
    }

    public async Task LoadTaxonomiesAsync()
    {
        List<TaxonomyInfoDto> taxonomies = await Task.Run(_analysis.Taxonomies);
        UpdateTaxonomies(taxonomies);
    }

    internal void UpdateTaxonomies(List<TaxonomyInfoDto> taxonomies)
    {
        string groupBy = GroupBy;
        string taxonomyFilter = TaxonomyFilter;
        string labelFilter = LabelFilter;
        Taxonomies.Clear();
        foreach (TaxonomyInfoDto taxonomy in taxonomies) Taxonomies.Add(taxonomy);
        GroupBy = Taxonomies.FirstOrDefault(t => t.Id.Equals(groupBy, StringComparison.OrdinalIgnoreCase))?.Id
            ?? Taxonomies.FirstOrDefault()?.Id ?? "";
        // Reapply selection after the asynchronous ItemsSource population.
        OnPropertyChanged(nameof(GroupBy));
        TaxonomyFilter = Taxonomies.FirstOrDefault(t => t.Id.Equals(taxonomyFilter, StringComparison.OrdinalIgnoreCase))?.Id ?? "";
        OnTaxonomyFilterChanged(TaxonomyFilter);
        LabelFilter = string.Join(", ", ParseNames(labelFilter).Where(label => FilterLabels.Contains(label)));
    }

    public async Task RefreshAnalysisAsync() => await RunAnalysisAsync(refresh: true);
    public async Task ApplyAnalysisFiltersAsync() => await RunAnalysisAsync(refresh: false);

    private async Task RunAnalysisAsync(bool refresh)
    {
        if (IsAnalyzing) return;
        IsAnalyzing = true;
        AnalysisFailed = false;
        AnalysisMessage = refresh ? "Refreshing analysis..." : "Applying analysis filters...";
        try
        {
            if (refresh)
            {
                await Task.Run(_analysis.Refresh);
                await LoadTaxonomiesAsync();
            }
            if (!Taxonomies.Any(t => t.Id.Equals(GroupBy, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Choose an available category in Group by.");
            }
            AnalysisRequest request = BuildAnalysisRequest();
            RollupResponse result = await Task.Run(() => _analysis.Rollup(request));
            _analysisFilters = request.Filters;
            _rollupGroupBy = request.GroupBy;
            Rollups.Clear();
            SelectedRollup = null;
            foreach (RollupRowDto row in result.Rows) Rollups.Add(row);
            AnalysisEvents.Clear();
            HasNoRollups = Rollups.Count == 0;
            HasNoAnalysisEvents = true;
            DrilldownTitle = "Matching events";
            AnalysisMessage = $"{result.MatchedEvents:N0} matching events of {result.TotalEvents:N0}. Select a category to see its events.";
        }
        catch (Exception ex)
        {
            AnalysisFailed = true;
            AnalysisMessage = $"Could not {(refresh ? "refresh" : "query")} analysis: {ex.Message}";
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    public async Task DrillIntoAsync(RollupRowDto? row)
    {
        if (row is null || IsAnalyzing) return;
        SelectedRollup = row;
        IsAnalyzing = true;
        AnalysisFailed = false;
        AnalysisMessage = $"Loading events for '{row.Label}'...";
        try
        {
            var request = new AnalysisRequest
            {
                GroupBy = _rollupGroupBy,
                DrillLabel = row.Label,
                Filters = _analysisFilters,
                Limit = PageSize,
            };
            (int total, List<AuditEvent> events) = await Task.Run(() => _analysis.Drill(request));
            AnalysisEvents.Clear();
            foreach (AuditEvent ev in events) AnalysisEvents.Add(new EventListItem(ev));
            HasNoAnalysisEvents = AnalysisEvents.Count == 0;
            DrilldownTitle = row.Label;
            AnalysisMessage = $"Showing {events.Count:N0} of {total:N0} events for '{row.Label}'.";
        }
        catch (Exception ex)
        {
            AnalysisFailed = true;
            AnalysisMessage = $"Could not load matching events: {ex.Message}";
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    public async Task RefreshMonitoringAsync()
    {
        var result = await Task.Run(() =>
        {
            var statuses = new List<HookInfo>();
            var monitored = new HashSet<string>();
            int unavailable = 0;
            foreach (string image in ImageCatalog.Known)
            {
                foreach (RegistryView view in IfeoRegistry.Views)
                {
                    HookInfo info = IfeoRegistry.GetStatus(image, view);
                    if (info.State == HookState.HookedByUs) monitored.Add(image);
                    if (info.State == HookState.Error) unavailable++;
                    statuses.Add(info);
                }
            }
            return (statuses, monitored: monitored.Count, unavailable, config: ReadConfig());
        });
        foreach (InterpreterMonitoringState interpreter in Interpreters)
        {
            interpreter.Update(result.statuses.Where(status => status.Image == interpreter.Image).ToList());
        }
        MonitoringSummary = result.unavailable > 0
            ? $"Monitoring status incomplete ({result.unavailable} unavailable)"
            : result.monitored > 0 ? $"Monitoring on ({result.monitored} of {Interpreters.Count} interpreters)" : "Monitoring off";
        ApplyExternalConfig(result.config);
        StatusError = result.unavailable > 0 ? "Some interpreter settings could not be read. See Settings for details." : "";
    }

    internal void ApplyExternalConfig(WardenConfig config)
    {
        foreach (string image in config.ExcludedImages)
        {
            if (!ExcludedInterpreterOptions.Contains(image, StringComparer.OrdinalIgnoreCase)) ExcludedInterpreterOptions.Add(image);
        }
        CaptureSummary = config.Enabled ? "Capture enabled" : "Capture paused";
        if (HasUnsavedSettings)
        {
            ConfigChangedExternally |= _appliedConfig is not null && !ConfigsEqual(_appliedConfig, config);
        }
        else
        {
            PopulateConfig(config);
        }
        _appliedConfig = config;
    }

    private static bool ConfigsEqual(WardenConfig a, WardenConfig b) =>
        a.Enabled == b.Enabled && a.ExcludedImages.SequenceEqual(b.ExcludedImages) &&
        a.ExcludedParents.SequenceEqual(b.ExcludedParents);

    private void PopulateConfig(WardenConfig config)
    {
        _loadingConfig = true;
        try
        {
            IsCapturePaused = !config.Enabled;
            ExcludedImagesText = string.Join(", ", config.ExcludedImages);
            ExcludedParentsText = string.Join(", ", config.ExcludedParents);
            HasUnsavedSettings = false;
            ConfigChangedExternally = false;
        }
        finally
        {
            _loadingConfig = false;
        }
    }

    public async Task ReloadConfigAsync()
    {
        WardenConfig config = await Task.Run(ReadConfig);
        PopulateConfig(config);
        _appliedConfig = config;
        CaptureSummary = config.Enabled ? "Capture enabled" : "Capture paused";
    }

    public async Task SaveConfigAsync()
    {
        if (IsSavingSettings) return;
        IsSavingSettings = true;
        SettingsFailed = false;
        try
        {
            var config = new WardenConfig
            {
                Enabled = !IsCapturePaused,
                ExcludedImages = [.. ParseNames(ExcludedImagesText)],
                ExcludedParents = [.. ParseNames(ExcludedParentsText)],
            };
            await Task.Run(() => ConfigStore.Save(DataRoots.CurrentUserRoot(), config));
            _appliedConfig = config;
            HasUnsavedSettings = false;
            ConfigChangedExternally = false;
            CaptureSummary = config.Enabled ? "Capture enabled" : "Capture paused";
            SettingsMessage = "Capture settings saved. Installed monitoring hooks were not changed.";
        }
        catch (Exception ex)
        {
            SettingsFailed = true;
            SettingsMessage = $"Could not save capture settings: {ex.Message}";
        }
        finally
        {
            IsSavingSettings = false;
        }
    }

    internal static ProcessStartInfo CreateMonitoringStartInfo(string helper, bool enable, string? image = null)
    {
        if (image is not null && !ImageCatalog.IsKnown(image))
            throw new ArgumentException($"Unknown interpreter: {image}.", nameof(image));
        var start = new ProcessStartInfo
        {
            FileName = helper,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(enable ? "install" : "uninstall");
        start.ArgumentList.Add("--images");
        start.ArgumentList.Add(image ?? string.Join(',', ImageCatalog.Known));
        if (enable) start.ArgumentList.Add("--no-copy");
        return start;
    }

    public async Task RunMonitoringOperationAsync(bool enable, string? image = null)
    {
        if (IsMonitoringBusy) return;
        SettingsFailed = false;
        if (image is not null && !ImageCatalog.IsKnown(image))
        {
            SettingsFailed = true;
            SettingsMessage = $"Unknown interpreter: {image}.";
            return;
        }
        string helper = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "script-warden", "script-warden.exe");
        if (!File.Exists(helper))
        {
            SettingsFailed = true;
            SettingsMessage = $"Monitoring engine not found at {helper}. Run the CLI's install command first.";
            return;
        }
        IsMonitoringBusy = true;
        SettingsMessage = "Waiting for administrator approval...";
        try
        {
            ProcessStartInfo start = CreateMonitoringStartInfo(helper, enable, image);
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the monitoring engine.");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string output = string.Join(Environment.NewLine, new[] { await stdout, await stderr }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
            bool cancelled = output.Contains("Elevation was declined", StringComparison.OrdinalIgnoreCase);
            SettingsFailed = !cancelled && process.ExitCode != 0;
            SettingsMessage = cancelled ? "Administrator approval was cancelled."
                : process.ExitCode == 0 ? "Monitoring settings updated."
                : $"Monitoring returned exit code {process.ExitCode}. Partial changes may have occurred.{Environment.NewLine}{output}";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            SettingsMessage = "Administrator approval was cancelled.";
        }
        catch (Exception ex)
        {
            SettingsFailed = true;
            SettingsMessage = $"Could not update monitoring: {ex.Message}";
        }
        finally
        {
            try
            {
                await RefreshMonitoringAsync();
            }
            finally
            {
                IsMonitoringBusy = false;
            }
        }
    }

    public async Task<(int Events, int Scripts)> ClearCapturedDataAsync() =>
        await Task.Run(() =>
        {
            int events = 0, scripts = 0;
            foreach (ResolvedRoot root in DataRoots.ForViewer().Where(r => r.Readable))
            {
                (int e, int s) = AuditStore.ClearRoot(root.Path);
                events += e;
                scripts += s;
            }
            return (events, scripts);
        });

    public AnalysisRequest BuildAnalysisRequest()
    {
        var filters = new List<AnalysisFilter>();
        if (!string.IsNullOrWhiteSpace(TaxonomyFilter) && !string.IsNullOrWhiteSpace(LabelFilter))
        {
            filters.Add(new AnalysisFilter
            {
                Type = "taxonomy", Taxonomy = TaxonomyFilter,
                Op = TaxonomyOperation.ToLowerInvariant(), Labels = [.. ParseNames(LabelFilter)],
            });
        }
        string[] parents = ParseNames(AnalysisParents);
        if (parents.Length > 0) filters.Add(new AnalysisFilter { Type = "parent", Values = [.. parents] });
        if (!string.IsNullOrWhiteSpace(AnalysisQuery)) filters.Add(new AnalysisFilter { Type = "content", Query = AnalysisQuery.Trim() });
        long? since = LocalMidnight(SinceDate)?.ToUnixTimeMilliseconds();
        long? until = UntilDate is { } end ? LocalMidnight(end.AddDays(1))?.AddMilliseconds(-1).ToUnixTimeMilliseconds() : null;
        if (since > until) throw new FormatException("From date must be on or before Through date.");
        if (since is not null || until is not null) filters.Add(new AnalysisFilter { Type = "time", SinceMs = since, UntilMs = until });
        if (!double.IsNaN(MinDurationMs))
        {
            if (!double.IsFinite(MinDurationMs) || MinDurationMs < 0 ||
                MinDurationMs >= long.MaxValue || MinDurationMs != Math.Truncate(MinDurationMs))
            {
                throw new FormatException("Minimum duration must be a non-negative whole number of milliseconds.");
            }
            filters.Add(new AnalysisFilter { Type = "duration", MinDurationMs = (long)MinDurationMs });
        }
        return new AnalysisRequest { GroupBy = GroupBy, Filters = filters, Limit = PageSize };
    }

    private static byte[] ReadScriptBytes(AuditOrigin origin, CapturedScript script)
    {
        if (!Regex.IsMatch(script.Sha256, "^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant) ||
            !Regex.IsMatch(script.Extension, "^\\.[a-zA-Z0-9]{1,16}$", RegexOptions.CultureInvariant))
        {
            throw new InvalidDataException("The captured script reference is invalid.");
        }
        string root = origin == AuditOrigin.System ? DataRoots.SystemRoot() : DataRoots.CurrentUserRoot();
        string scriptsDir = Path.GetFullPath(DataRoots.ScriptsDir(root)) + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(new ScriptStore(root).ScriptPath(script.Sha256, script.Extension));
        if (!fullPath.StartsWith(scriptsDir, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The script path is outside the capture directory.");
        return File.ReadAllBytes(fullPath);
    }

    private static string[] ParseNames(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string FormatProcessId(int pid) => pid > 0 ? pid.ToString() : "Not recorded";

    private static WardenConfig ReadConfig()
    {
        string path = ConfigStore.ConfigPath(DataRoots.CurrentUserRoot());
        if (!File.Exists(path)) return new WardenConfig();
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize(stream, AuditJsonContext.Default.WardenConfig)
            ?? throw new InvalidDataException("Capture settings are empty.");
    }

    private static DateTimeOffset? LocalMidnight(DateTimeOffset? value)
    {
        if (value is not { } date) return null;
        return new DateTimeOffset(date.Date, TimeZoneInfo.Local.GetUtcOffset(date.Date));
    }

    private static string BuildRootWarning(IEnumerable<ResolvedRoot> roots) =>
        string.Join(" ", roots.Where(root => root.Exists && !root.Readable)
            .Select(root => $"{root.Origin} captures are unavailable: {root.Error}"));
}

public sealed class EventListItem(AuditEvent ev)
{
    public AuditEvent Event { get; } = ev;
    public string Interpreter => Event.HookedImage;
    public string Timestamp => Event.TimestampUtc.ToLocalTime().ToString("g");
    public string CommandLine => Event.CommandLine;
    public string Context => $"{Event.ParentProcessName ?? "Unknown parent"} | {Visibility} | {FormatDuration(Event.DurationMs)}";
    public string Visibility => Event.Window switch
    {
        WindowVisibility.Windowed => "Visible",
        WindowVisibility.NoWindow => "Hidden",
        _ => "Visibility unknown",
    };
    public static string FormatDuration(long? milliseconds) =>
        milliseconds is { } value ? $"{value:N0} ms" : "Duration not recorded";
    public override string ToString() => $"{Interpreter}, {Timestamp}, {Context}";
}

public sealed partial class InterpreterMonitoringState(string image) : ObservableObject
{
    public string Image { get; } = image;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    public partial bool IsOn { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    public partial bool IsBusy { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    public partial bool HasOtherOwner { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    public partial bool HasError { get; set; } = true;
    [ObservableProperty] public partial string Detail { get; set; } = "Checking monitoring status...";
    public bool CanChange => !IsBusy && !HasError && (!HasOtherOwner || IsOn);

    public void Update(IReadOnlyList<HookInfo> statuses)
    {
        HasError = statuses.Count != 2 || statuses.Any(status => status.State == HookState.Error);
        HasOtherOwner = statuses.Any(status => status.State == HookState.HookedByOther);
        IsOn = statuses.Any(status => status.State == HookState.HookedByUs);
        Detail = string.Join(" | ", statuses.Select(status =>
            $"{(status.View == RegistryView.Registry64 ? "64-bit" : "32-bit")}: {Describe(status)}"));
    }

    private static string Describe(HookInfo status) => status.State switch
    {
        HookState.HookedByUs => "On",
        HookState.HookedByOther => "Managed by another tool",
        HookState.Error => $"Unavailable ({status.Error})",
        _ => "Off",
    };
}
