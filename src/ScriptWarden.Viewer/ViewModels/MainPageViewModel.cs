using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using ScriptWarden.Analysis;
using ScriptWarden.Core;
using ScriptWarden.Windows;
using Microsoft.Win32;

namespace ScriptWardenViewer.ViewModels;

public partial class MainPageViewModel : ObservableObject
{
    private const int PageSize = 100;
    private readonly AnalysisService _analysis = new();
    private List<AuditEvent> _allEvents = [];
    private List<ResolvedRoot> _roots = [];
    private List<AnalysisFilter> _analysisFilters = [];
    private int _eventOffset;
    private int _filteredEventCount;

    public ObservableCollection<AuditEvent> Events { get; } = [];
    public ObservableCollection<ProcessRef> SelectedAncestors { get; } = [];
    public ObservableCollection<CapturedScript> SelectedScripts { get; } = [];
    public ObservableCollection<TaxonomyInfoDto> Taxonomies { get; } = [];
    public ObservableCollection<RollupRowDto> Rollups { get; } = [];
    public ObservableCollection<AuditEvent> AnalysisEvents { get; } = [];
    public ObservableCollection<string> HookStatuses { get; } = [];
    public ObservableCollection<string> TaxonomyOperations { get; } = ["include", "exclude"];

    [ObservableProperty] public partial AuditEvent? SelectedEvent { get; set; }
    [ObservableProperty] public partial string SelectedEventSummary { get; set; } = "Select an event to inspect its details.";
    [ObservableProperty] public partial string SelectedCommandLine { get; set; } = "";
    [ObservableProperty] public partial string EventSearch { get; set; } = "";
    [ObservableProperty] public partial string ImageFilter { get; set; } = "";
    [ObservableProperty] public partial string ParentFilter { get; set; } = "";
    [ObservableProperty] public partial string OriginFilter { get; set; } = "";
    [ObservableProperty] public partial string EventPageSummary { get; set; } = "No events loaded.";
    [ObservableProperty] public partial string RootWarning { get; set; } = "";
    [ObservableProperty] public partial string ScriptMessage { get; set; } = "Select a captured script to view or save it.";
    [ObservableProperty] public partial string CurrentScriptText { get; set; } = "";
    [ObservableProperty] public partial string ScriptLanguage { get; set; } = "Unknown";
    [ObservableProperty] public partial byte[]? ScriptBytes { get; set; }
    [ObservableProperty] public partial CapturedScript? SelectedScript { get; set; }
    [ObservableProperty] public partial string GroupBy { get; set; } = "source";
    [ObservableProperty] public partial string TaxonomyFilter { get; set; } = "";
    [ObservableProperty] public partial string LabelFilter { get; set; } = "";
    [ObservableProperty] public partial string TaxonomyOperation { get; set; } = "include";
    [ObservableProperty] public partial string AnalysisParents { get; set; } = "";
    [ObservableProperty] public partial string AnalysisQuery { get; set; } = "";
    [ObservableProperty] public partial string SinceMs { get; set; } = "";
    [ObservableProperty] public partial string UntilMs { get; set; } = "";
    [ObservableProperty] public partial string MinDurationMs { get; set; } = "";
    [ObservableProperty] public partial string AnalysisMessage { get; set; } = "Select Refresh analysis to ingest captured events.";
    [ObservableProperty] public partial bool IsCapturePaused { get; set; }
    [ObservableProperty] public partial string ExcludedImagesText { get; set; } = "";
    [ObservableProperty] public partial string ExcludedParentsText { get; set; } = "";
    [ObservableProperty] public partial string SettingsMessage { get; set; } = "";
    [ObservableProperty] public partial string DataRootsMessage { get; set; } = "";

    public async Task InitializeAsync()
    {
        await Task.WhenAll(RefreshEventsAsync(), LoadTaxonomiesAsync(), LoadConfigAsync());
        await RefreshHookStatusesAsync();
    }

    public async Task RefreshEventsAsync()
    {
        (List<AuditEvent> events, List<ResolvedRoot> roots) = await Task.Run(() =>
        {
            List<AuditEvent> loaded = AuditStore.ReadAllForViewer(out IReadOnlyList<ResolvedRoot> resolved);
            return (loaded, resolved.ToList());
        });
        _allEvents = events;
        _roots = roots;
        RootWarning = BuildRootWarning(roots);
        ApplyEventFilter();
    }

    public void ApplyEventFilter()
    {
        Events.Clear();
        EventsPage page = AuditQuery.Query(
            _allEvents,
            image: string.IsNullOrWhiteSpace(ImageFilter) ? null : ImageFilter.Trim(),
            parent: string.IsNullOrWhiteSpace(ParentFilter) ? null : ParentFilter.Trim(),
            origin: string.IsNullOrWhiteSpace(OriginFilter) ? null : OriginFilter.Trim(),
            search: EventSearch,
            offset: _eventOffset,
            limit: PageSize);
        _filteredEventCount = page.Total;
        foreach (AuditEvent ev in page.Events)
        {
            Events.Add(ev);
        }
        EventPageSummary = page.Total == 0
            ? "No matching events."
            : $"Showing {_eventOffset + 1}-{_eventOffset + page.Events.Count} of {page.Total} events (100 per page).";
    }

    public void MoveEventPage(int direction)
    {
        int next = Math.Max(0, _eventOffset + direction * PageSize);
        if (next != _eventOffset && (direction < 0 || next < _filteredEventCount))
        {
            _eventOffset = next;
            ApplyEventFilter();
        }
    }

    public void SelectEvent(AuditEvent? ev)
    {
        SelectedEvent = ev;
        SelectedAncestors.Clear();
        SelectedScripts.Clear();
        ScriptBytes = null;
        CurrentScriptText = "";
        SelectedScript = null;
        if (ev is null)
        {
            SelectedEventSummary = "Select an event to inspect its details.";
            SelectedCommandLine = "";
            ScriptMessage = "Select a captured script to view or save it.";
            return;
        }

        SelectedEventSummary =
            $"{ev.TimestampUtc.ToLocalTime():g} · {ev.HookedImage} · {ev.Origin} · parent {ev.ParentProcessName ?? "unknown"} (PID {ev.ParentProcessId}) · child PID {ev.ChildProcessId} · duration {ev.DurationMs?.ToString(CultureInfo.CurrentCulture) ?? "unknown"} ms";
        SelectedCommandLine = ev.CommandLine;
        foreach (ProcessRef ancestor in ev.Ancestors)
        {
            SelectedAncestors.Add(ancestor);
        }
        foreach (CapturedScript script in ev.Scripts)
        {
            SelectedScripts.Add(script);
        }
    }

    public async Task LoadScriptAsync(CapturedScript? script)
    {
        SelectedScript = script;
        ScriptBytes = null;
        CurrentScriptText = "";
        if (script is null || SelectedEvent is null)
        {
            ScriptMessage = "Select a captured script to view or save it.";
            return;
        }

        try
        {
            byte[] bytes = await Task.Run(() => ReadScriptBytes(SelectedEvent.Origin, script));
            ScriptBytes = bytes;
            CurrentScriptText = ScriptTextDecoder(bytes);
            ScriptLanguage = script.Language.ToString();
            ScriptMessage = script.Truncated
                ? "This capture was truncated at collection time."
                : bytes.Length > 1024 * 1024
                    ? "Large script: syntax highlighting is disabled to keep viewing responsive."
                    : $"{bytes.Length:N0} bytes · {script.Language}";
        }
        catch (Exception ex)
        {
            ScriptMessage = $"Script unavailable: {ex.Message}";
        }
    }

    public async Task LoadTaxonomiesAsync()
    {
        List<TaxonomyInfoDto> taxonomies = await Task.Run(_analysis.Taxonomies);
        Taxonomies.Clear();
        foreach (TaxonomyInfoDto taxonomy in taxonomies)
        {
            Taxonomies.Add(taxonomy);
        }
        if (Taxonomies.Count > 0 && !Taxonomies.Any(t => t.Id.Equals(GroupBy, StringComparison.OrdinalIgnoreCase)))
        {
            GroupBy = Taxonomies[0].Id;
        }
    }

    public async Task RefreshAnalysisAsync()
    {
        try
        {
            RefreshResponse result = await Task.Run(_analysis.Refresh);
            AnalysisMessage = $"Analysis refreshed: {result.Total:N0} events, {result.Ingested:N0} newly ingested" +
                              (result.Reclassified ? ", taxonomy changes reclassified." : ".");
            await LoadTaxonomiesAsync();
            await ApplyAnalysisFiltersAsync();
        }
        catch (Exception ex)
        {
            AnalysisMessage = $"Analysis refresh failed: {ex.Message}";
        }
    }

    public async Task ApplyAnalysisFiltersAsync()
    {
        if (!Taxonomies.Any(t => t.Id.Equals(GroupBy, StringComparison.OrdinalIgnoreCase)))
        {
            AnalysisMessage = $"Unknown taxonomy '{GroupBy}'. Refresh taxonomies and choose an available group.";
            return;
        }

        try
        {
            AnalysisRequest request = BuildAnalysisRequest();
            _analysisFilters = request.Filters;
            RollupResponse result = await Task.Run(() => _analysis.Rollup(request));
            Rollups.Clear();
            foreach (RollupRowDto row in result.Rows)
            {
                Rollups.Add(row);
            }
            AnalysisEvents.Clear();
            AnalysisMessage = $"{result.MatchedEvents:N0} matching events of {result.TotalEvents:N0}; select a rollup to drill down.";
        }
        catch (Exception ex)
        {
            AnalysisMessage = $"Analysis query failed: {ex.Message}";
        }
    }

    public async Task DrillIntoAsync(RollupRowDto? row)
    {
        if (row is null)
        {
            return;
        }
        try
        {
            AnalysisRequest request = new()
            {
                GroupBy = GroupBy,
                DrillLabel = row.Label,
                Filters = _analysisFilters,
                Limit = PageSize,
            };
            (int total, List<AuditEvent> events) = await Task.Run(() => _analysis.Drill(request));
            AnalysisEvents.Clear();
            foreach (AuditEvent ev in events)
            {
                AnalysisEvents.Add(ev);
            }
            AnalysisMessage = $"Showing {events.Count:N0} of {total:N0} matching events for '{row.Label}'.";
        }
        catch (Exception ex)
        {
            AnalysisMessage = $"Drill-down failed: {ex.Message}";
        }
    }

    public async Task LoadConfigAsync()
    {
        WardenConfig config = await Task.Run(() => ConfigStore.Load(DataRoots.CurrentUserRoot()));
        IsCapturePaused = !config.Enabled;
        ExcludedImagesText = string.Join(", ", config.ExcludedImages);
        ExcludedParentsText = string.Join(", ", config.ExcludedParents);
        DataRootsMessage = BuildRootWarning(_roots.Count > 0 ? _roots : DataRoots.ForViewer().ToList());
    }

    public async Task SaveConfigAsync()
    {
        try
        {
            var config = new WardenConfig
            {
                Enabled = !IsCapturePaused,
                ExcludedImages = [.. ParseNames(ExcludedImagesText)],
                ExcludedParents = [.. ParseNames(ExcludedParentsText)],
            };
            await Task.Run(() => ConfigStore.Save(DataRoots.CurrentUserRoot(), config));
            SettingsMessage = "Capture settings saved. Pause/resume does not change installed IFEO hooks.";
        }
        catch (Exception ex)
        {
            SettingsMessage = $"Could not save capture settings: {ex.Message}";
        }
    }

    public async Task RefreshHookStatusesAsync()
    {
        HookStatuses.Clear();
        foreach (string image in ImageCatalog.Known)
        {
            foreach (RegistryView view in IfeoRegistry.Views)
            {
                HookInfo info = await Task.Run(() => IfeoRegistry.GetStatus(image, view));
                string viewName = view == RegistryView.Registry64 ? "64-bit" : "32-bit";
                string state = info.State switch
                {
                    HookState.HookedByUs => "Script Warden",
                    HookState.HookedByOther => $"Other tool: {info.Value}",
                    HookState.Error => $"Status unavailable: {info.Error}",
                    _ => "Not installed",
                };
                HookStatuses.Add($"{image} · {viewName}: {state}");
            }
        }
    }

    public async Task RunMonitoringOperationAsync(bool enable)
    {
        string helper = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "script-warden",
            "script-warden.exe");
        if (!File.Exists(helper))
        {
            SettingsMessage = $"Monitoring helper not found at {helper}. Install the MSI monitoring engine first.";
            return;
        }

        SettingsMessage = "Requesting administrator approval for machine-wide IFEO changes…";
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = helper,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(enable ? "install" : "uninstall");
            if (enable)
            {
                start.ArgumentList.Add("--no-copy");
            }

            using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the monitoring helper.");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Task.WhenAll(stdoutTask, stderrTask);
            string output = string.Join(Environment.NewLine, new[] { stdoutTask.Result, stderrTask.Result }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
            bool cancelled = output.Contains("Elevation was declined", StringComparison.OrdinalIgnoreCase);
            await RefreshHookStatusesAsync();
            SettingsMessage = cancelled
                ? "Administrator approval was cancelled. Hook status was re-read; no success was assumed."
                : process.ExitCode == 0
                    ? $"Monitoring operation completed. Hook status was re-read.{FormatOutput(output)}"
                    : $"Monitoring operation returned exit code {process.ExitCode}. Hook status was re-read; partial changes may have occurred.{FormatOutput(output)}";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            await RefreshHookStatusesAsync();
            SettingsMessage = "Administrator approval was cancelled. Hook status was re-read; no success was assumed.";
        }
        catch (Exception ex)
        {
            await RefreshHookStatusesAsync();
            SettingsMessage = $"Monitoring operation failed; hook status was re-read. {ex.Message}";
        }
    }

    public async Task<(int Events, int Scripts)> ClearCapturedDataAsync()
    {
        return await Task.Run(() =>
        {
            int events = 0;
            int scripts = 0;
            foreach (ResolvedRoot root in DataRoots.ForViewer().Where(r => r.Readable))
            {
                (int e, int s) = AuditStore.ClearRoot(root.Path);
                events += e;
                scripts += s;
            }
            return (events, scripts);
        });
    }

    public AnalysisRequest BuildAnalysisRequest()
    {
        var filters = new List<AnalysisFilter>();
        string[] labels = ParseNames(LabelFilter);
        if (!string.IsNullOrWhiteSpace(TaxonomyFilter) && labels.Length > 0)
        {
            filters.Add(new AnalysisFilter
            {
                Type = "taxonomy",
                Taxonomy = TaxonomyFilter.Trim(),
                Op = TaxonomyOperation,
                Labels = [.. labels],
            });
        }
        string[] parents = ParseNames(AnalysisParents);
        if (parents.Length > 0)
        {
            filters.Add(new AnalysisFilter { Type = "parent", Values = [.. parents] });
        }
        if (!string.IsNullOrWhiteSpace(AnalysisQuery))
        {
            filters.Add(new AnalysisFilter { Type = "content", Query = AnalysisQuery.Trim() });
        }
        long? since = ParseLong(SinceMs, "Since");
        long? until = ParseLong(UntilMs, "Until");
        if (since is not null || until is not null)
        {
            filters.Add(new AnalysisFilter { Type = "time", SinceMs = since, UntilMs = until });
        }
        long? duration = ParseLong(MinDurationMs, "Minimum duration");
        if (duration is not null)
        {
            filters.Add(new AnalysisFilter { Type = "duration", MinDurationMs = duration });
        }
        return new AnalysisRequest { GroupBy = GroupBy, Filters = filters, Limit = PageSize };
    }

    private byte[] ReadScriptBytes(AuditOrigin origin, CapturedScript script)
    {
        if (!Regex.IsMatch(script.Sha256, "^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant) ||
            !Regex.IsMatch(script.Extension, "^\\.[a-zA-Z0-9]{1,16}$", RegexOptions.CultureInvariant))
        {
            throw new InvalidDataException("The captured script reference is invalid.");
        }

        string root = origin == AuditOrigin.System ? DataRoots.SystemRoot() : DataRoots.CurrentUserRoot();
        string scriptsDir = Path.GetFullPath(DataRoots.ScriptsDir(root)) + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(new ScriptStore(root).ScriptPath(script.Sha256, script.Extension));
        if (!fullPath.StartsWith(scriptsDir, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The script path is outside the capture directory.");
        }
        return File.ReadAllBytes(fullPath);
    }

    private static string ScriptTextDecoder(byte[] bytes) => ScriptText.DecodeToText(bytes);

    private static string[] ParseNames(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static long? ParseLong(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long result))
        {
            throw new FormatException($"{name} must be an integer number of milliseconds.");
        }
        return result;
    }

    private static string BuildRootWarning(IEnumerable<ResolvedRoot> roots)
    {
        var messages = new List<string>();
        foreach (ResolvedRoot root in roots)
        {
            if (root.Origin == AuditOrigin.System && !root.Exists)
            {
                messages.Add("SYSTEM capture root is not present; no SYSTEM-level captures are available.");
            }
            else if (!root.Readable)
            {
                messages.Add($"{root.Origin} capture root is unavailable: {root.Error}");
            }
        }
        return string.Join(" ", messages);
    }

    private static string FormatOutput(string output) =>
        string.IsNullOrWhiteSpace(output) ? "" : $" {output}";
}
