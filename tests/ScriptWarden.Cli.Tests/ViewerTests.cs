using ScriptWarden.Core;
using ScriptWarden.Analysis;
using ScriptWarden.Windows;
using ScriptWardenViewer.ViewModels;
using Microsoft.Win32;

namespace ScriptWarden.Cli.Tests;

public class ViewerTests
{
    [Fact]
    public async Task ChangeDuringManualRefreshWaitsForARescanAndShowsCompletedEvent()
    {
        var firstRead = new TaskCompletionSource<(List<AuditEvent>, IReadOnlyList<ResolvedRoot>)>();
        var secondRead = new TaskCompletionSource<(List<AuditEvent>, IReadOnlyList<ResolvedRoot>)>();
        int reads = 0;
        var model = new MainPageViewModel(() => ++reads == 1 ? firstRead.Task : secondRead.Task);
        Task manualRefresh = model.RefreshEventsAsync();
        Task changeNotification = model.RefreshEventsAsync();
        Assert.False(changeNotification.IsCompleted);
        var initial = new AuditEvent { EventId = "pending", HookedImage = "pwsh.exe" };
        firstRead.SetResult(([initial], []));
        Assert.Equal(2, reads);
        Assert.False(manualRefresh.IsCompleted);
        var completed = new AuditEvent { EventId = "pending", HookedImage = "pwsh.exe", ExitCode = 0, DurationMs = 321 };
        secondRead.SetResult(([completed], []));
        await Task.WhenAll(manualRefresh, changeNotification);
        Assert.Equal(321, Assert.Single(model.Events).Event.DurationMs);
        Assert.Equal(0, model.Events[0].Event.ExitCode);
        Assert.False(model.IsRefreshingEvents);
    }

    [Fact]
    public async Task CompletedAndFailedScansDoNotBlockLaterRefreshes()
    {
        int reads = 0;
        var model = new MainPageViewModel(() => ++reads == 2
            ? Task.FromException<(List<AuditEvent>, IReadOnlyList<ResolvedRoot>)>(new IOException("scan unavailable"))
            : Task.FromResult<(List<AuditEvent>, IReadOnlyList<ResolvedRoot>)>((Events(reads), [])));
        await model.RefreshEventsAsync();
        await Assert.ThrowsAsync<IOException>(model.RefreshEventsAsync);
        Assert.False(model.IsRefreshingEvents);
        await model.RefreshEventsAsync();
        Assert.Equal(3, model.Events.Count);
        Assert.False(model.IsRefreshingEvents);
    }

    private static List<AuditEvent> Events(int count) =>
        Enumerable.Range(0, count).Select(i => new AuditEvent
        {
            EventId = i.ToString(),
            TimestampUtc = DateTimeOffset.UnixEpoch.AddMinutes(i),
            HookedImage = i == 0 ? "cmd.exe" : "pwsh.exe",
            Origin = AuditOrigin.CurrentUser,
            CommandLine = $"command {i}",
        }).ToList();

    [Fact]
    public async Task LoadingTaxonomiesRestoresGroupingSelectionAfterItemsArrive()
    {
        var model = new MainPageViewModel();
        string? selectedGroup = null;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.GroupBy))
                selectedGroup = model.Taxonomies.SingleOrDefault(t => t.Id == model.GroupBy)?.Id;
        };
        await model.LoadTaxonomiesAsync();
        Assert.Equal("source", selectedGroup);
    }

    [Fact]
    public void ReloadingTaxonomiesRestoresSelectionsAndRefreshesAvailableLabels()
    {
        var model = new MainPageViewModel();
        model.UpdateTaxonomies([
            new TaxonomyInfoDto { Id = "source", Labels = ["shell"] },
            new TaxonomyInfoDto { Id = "custom", Labels = ["retained", "removed"] },
        ]);
        model.GroupBy = "custom";
        model.TaxonomyFilter = "custom";
        model.LabelFilter = "retained, removed";
        model.Taxonomies.CollectionChanged += (_, args) =>
        {
            if (args.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset) return;
            // A bound ComboBox clears its selection when its ItemsSource is emptied.
            model.GroupBy = "";
            model.TaxonomyFilter = "";
        };

        model.UpdateTaxonomies([
            new TaxonomyInfoDto { Id = "source", Labels = ["shell"] },
            new TaxonomyInfoDto { Id = "custom", Labels = ["retained", "added"] },
            new TaxonomyInfoDto { Id = "new-category" },
        ]);

        Assert.Equal("custom", model.GroupBy);
        Assert.Equal("custom", model.TaxonomyFilter);
        Assert.Equal(["retained", "added"], model.FilterLabels);
        Assert.Equal("retained", model.LabelFilter);
        Assert.Contains(model.Taxonomies, taxonomy => taxonomy.Id == "new-category");
    }

    [Fact]
    public void ReloadingTaxonomiesClearsRemovedFilterAndUsesAnAvailableGrouping()
    {
        var model = new MainPageViewModel();
        model.UpdateTaxonomies([new TaxonomyInfoDto { Id = "removed", Labels = ["label"] }]);
        model.TaxonomyFilter = "removed";
        model.LabelFilter = "label";

        model.UpdateTaxonomies([new TaxonomyInfoDto { Id = "source", Labels = ["shell"] }]);

        Assert.Equal("source", model.GroupBy);
        Assert.Equal("", model.TaxonomyFilter);
        Assert.Equal("", model.LabelFilter);
        Assert.Empty(model.FilterLabels);
    }

    [Fact]
    public void ChangingFilterResetsPaginationAndUpdatesResultsImmediately()
    {
        var model = new MainPageViewModel();
        model.UpdateEvents(Events(205));
        model.MoveEventPage(1);
        Assert.True(model.CanPreviousPage);
        model.ImageFilter = "cmd.exe";
        Assert.Equal("0", Assert.Single(model.Events).Event.EventId);
        Assert.False(model.CanPreviousPage);
        Assert.False(model.CanNextPage);
    }

    [Fact]
    public void ParentFilterMatchesAnySelectedProcessAndClearsBackToAllEvents()
    {
        var model = new MainPageViewModel();
        List<AuditEvent> events = Events(3);
        events[0].ParentProcessName = "first.exe";
        events[1].ParentProcessName = "second.exe";
        events[2].ParentProcessName = "other.exe";
        model.UpdateEvents(events);
        model.ParentFilter = "first.exe, second.exe";
        Assert.Equal(2, model.Events.Count);
        model.ClearEventFilters();
        Assert.Equal(3, model.Events.Count);
    }

    [Fact]
    public void RefreshClampsPaginationAndClearsAnEventThatDisappeared()
    {
        var model = new MainPageViewModel();
        model.UpdateEvents(Events(205));
        model.MoveEventPage(1);
        model.SelectedEventItem = model.Events[0];
        model.UpdateEvents(Events(2));
        Assert.Equal(2, model.Events.Count);
        Assert.False(model.CanPreviousPage);
        Assert.Null(model.SelectedEvent);
    }

    [Fact]
    public void RefreshPreservesSelectedEventAndScript()
    {
        var model = new MainPageViewModel();
        model.UpdateEvents(Events(2));
        model.SelectedEventItem = model.Events[0];
        var script = new CapturedScript();
        model.SelectedScript = script;
        model.ScriptBytes = [1, 2];
        model.UpdateEvents(Events(3));
        Assert.Equal("1", model.SelectedEvent?.EventId);
        Assert.Same(script, model.SelectedScript);
        Assert.True(model.CanSaveScript);
    }

    [Theory]
    [InlineData(100, 101, 0, "0", true)]
    [InlineData(205, 101, 1, "100", false)]
    public void RefreshFollowsSelectedEventAcrossPageBoundaries(
        int initialCount, int refreshedCount, int initialPage, string selectedId, bool hasPreviousPage)
    {
        var model = new MainPageViewModel();
        model.UpdateEvents(Events(initialCount));
        model.MoveEventPage(initialPage);
        model.SelectedEventItem = model.Events.Single(item => item.Event.EventId == selectedId);
        var script = new CapturedScript();
        model.SelectedScript = script;
        model.ScriptBytes = [1, 2];

        model.UpdateEvents(Events(refreshedCount));

        Assert.Equal(selectedId, model.SelectedEvent?.EventId);
        Assert.Contains(model.SelectedEventItem, model.Events);
        Assert.Same(script, model.SelectedScript);
        Assert.True(model.CanSaveScript);
        Assert.Equal(hasPreviousPage, model.CanPreviousPage);
    }

    [Fact]
    public void AnalysisNavigationRevealsAndSelectsAnEventOutsideTheCurrentPage()
    {
        var model = new MainPageViewModel();
        List<AuditEvent> events = Events(205);
        model.UpdateEvents(events);
        model.EventSearch = "no matches";
        model.RevealEvent(events[0]);
        Assert.Equal("", model.EventSearch);
        Assert.Equal(events[0], model.SelectedEvent);
        Assert.Contains(model.SelectedEventItem, model.Events);
        Assert.True(model.CanPreviousPage);
    }

    [Fact]
    public void ExternalSettingsUpdateAppliedStateWithoutOverwritingUnsavedEdits()
    {
        var model = new MainPageViewModel();
        model.ApplyExternalConfig(new WardenConfig());
        model.ExcludedImagesText = "cmd.exe";
        model.ApplyExternalConfig(new WardenConfig { Enabled = false, ExcludedImages = ["pwsh.exe"] });
        Assert.Equal("Capture paused", model.CaptureSummary);
        Assert.Equal("cmd.exe", model.ExcludedImagesText);
        Assert.False(model.IsCapturePaused);
        Assert.True(model.ConfigChangedExternally);
    }

    [Fact]
    public void ExternalSettingsUpdateCleanFormWithoutMarkingItDirty()
    {
        var model = new MainPageViewModel();
        model.ApplyExternalConfig(new WardenConfig { Enabled = false, ExcludedImages = ["pwsh.exe"] });
        Assert.True(model.IsCapturePaused);
        Assert.Equal("pwsh.exe", model.ExcludedImagesText);
        Assert.False(model.HasUnsavedSettings);
        Assert.False(model.ConfigChangedExternally);
    }

    [Fact]
    public void DateFiltersCoverTheSelectedLocalCalendarDays()
    {
        var model = new MainPageViewModel
        {
            SinceDate = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.Zero),
            UntilDate = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.Zero),
        };
        var filter = Assert.Single(model.BuildAnalysisRequest().Filters);
        var start = new DateTime(2026, 3, 8);
        var end = new DateTime(2026, 3, 9);
        Assert.Equal(new DateTimeOffset(start, TimeZoneInfo.Local.GetUtcOffset(start)).ToUnixTimeMilliseconds(), filter.SinceMs);
        Assert.Equal(new DateTimeOffset(end, TimeZoneInfo.Local.GetUtcOffset(end)).ToUnixTimeMilliseconds() - 1, filter.UntilMs);
    }

    [Fact]
    public void ReversedDatesAreRejected()
    {
        var model = new MainPageViewModel { SinceDate = DateTimeOffset.Now, UntilDate = DateTimeOffset.Now.AddDays(-1) };
        Assert.Throws<FormatException>(() => model.BuildAnalysisRequest());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0.5)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidMinimumDurationIsRejected(double duration)
    {
        var model = new MainPageViewModel { MinDurationMs = duration };
        Assert.Throws<FormatException>(() => model.BuildAnalysisRequest());
    }

    [Fact]
    public void AnalysisFiltersPreserveMultipleSelectedLabels()
    {
        var model = new MainPageViewModel { TaxonomyFilter = "source", LabelFilter = "powershell, cmd, powershell" };
        var filter = Assert.Single(model.BuildAnalysisRequest().Filters);
        Assert.Equal(["powershell", "cmd"], filter.Labels);
    }

    [Fact]
    public void InterpreterExclusionsKeepUnknownNamesWithoutDuplicatingKnownNames()
    {
        var model = new MainPageViewModel();
        int knownCount = model.ExcludedInterpreterOptions.Count;
        model.ApplyExternalConfig(new WardenConfig { ExcludedImages = ["CMD.EXE", "custom.exe"] });
        Assert.Equal(knownCount + 1, model.ExcludedInterpreterOptions.Count);
        Assert.Contains("custom.exe", model.ExcludedInterpreterOptions);
        Assert.Contains("custom.exe", model.ExcludedImagesText);
        Assert.False(model.HasUnsavedSettings);
    }

    [Theory]
    [InlineData(HookState.NotHooked, HookState.NotHooked, false, false, true)]
    [InlineData(HookState.HookedByUs, HookState.HookedByUs, false, true, true)]
    [InlineData(HookState.HookedByUs, HookState.NotHooked, false, true, true)]
    [InlineData(HookState.HookedByOther, HookState.NotHooked, false, false, false)]
    [InlineData(HookState.HookedByUs, HookState.HookedByOther, false, true, true)]
    [InlineData(HookState.HookedByUs, HookState.Error, false, true, false)]
    [InlineData(HookState.HookedByUs, HookState.HookedByUs, true, true, false)]
    public void InterpreterSwitchReflectsOwnershipErrorsAndPendingOperations(
        HookState x64, HookState x86, bool busy, bool isOn, bool canChange)
    {
        var interpreter = new InterpreterMonitoringState("cmd.exe") { IsBusy = busy };
        interpreter.Update([
            new HookInfo("cmd.exe", RegistryView.Registry64, x64, null),
            new HookInfo("cmd.exe", RegistryView.Registry32, x86, null),
        ]);
        Assert.Equal(isOn, interpreter.IsOn);
        Assert.Equal(canChange, interpreter.CanChange);
    }

    [Fact]
    public void InterpreterSwitchCannotChangeWhenARegistryViewIsMissing()
    {
        var interpreter = new InterpreterMonitoringState("cmd.exe");
        interpreter.Update([new HookInfo("cmd.exe", RegistryView.Registry64, HookState.NotHooked, null)]);
        Assert.False(interpreter.CanChange);
    }

    [Fact]
    public void MasterSwitchTracksMixedAndExternalChangesWithoutChangingInterpreterChoices()
    {
        var model = new MainPageViewModel();
        Assert.False(model.CanChangeAllMonitoring);
        foreach (InterpreterMonitoringState interpreter in model.Interpreters)
            SetMonitoringState(interpreter, HookState.NotHooked);
        Assert.False(model.IsMonitoringOn);
        Assert.True(model.CanChangeAllMonitoring);

        var notifications = new List<string?>();
        model.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        SetMonitoringState(model.Interpreters[0], HookState.HookedByUs);
        Assert.True(model.IsMonitoringOn);
        Assert.True(model.CanChangeAllMonitoring);
        Assert.Single(model.Interpreters, interpreter => interpreter.IsOn);
        Assert.Contains(nameof(model.IsMonitoringOn), notifications);
        model.IsMonitoringBusy = true;
        Assert.False(model.CanChangeAllMonitoring);
        Assert.All(model.Interpreters, interpreter => Assert.False(interpreter.CanChange));
        model.IsMonitoringBusy = false;
        SetMonitoringState(model.Interpreters[0], HookState.NotHooked);
        Assert.False(model.IsMonitoringOn);
        Assert.True(model.CanChangeAllMonitoring);
    }

    [Theory]
    [InlineData(HookState.Error, false)]
    [InlineData(HookState.HookedByOther, false)]
    [InlineData(HookState.HookedByOther, true)]
    public void MasterSwitchRespectsUnavailableAndForeignHooks(HookState state, bool anotherInterpreterIsOn)
    {
        var model = new MainPageViewModel();
        foreach (InterpreterMonitoringState interpreter in model.Interpreters)
            SetMonitoringState(interpreter, HookState.NotHooked);
        SetMonitoringState(model.Interpreters[0], state);
        if (anotherInterpreterIsOn) SetMonitoringState(model.Interpreters[1], HookState.HookedByUs);
        Assert.Equal(anotherInterpreterIsOn && state != HookState.Error, model.CanChangeAllMonitoring);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MasterOperationTargetsEveryKnownInterpreterInOneCommand(bool enable)
    {
        var start = MainPageViewModel.CreateMonitoringStartInfo("engine.exe", enable);
        Assert.Equal(enable ? "install" : "uninstall", start.ArgumentList[0]);
        Assert.Equal("--images", start.ArgumentList[1]);
        Assert.Equal(ImageCatalog.Known, start.ArgumentList[2].Split(','));
        Assert.Equal(enable, start.ArgumentList.Contains("--no-copy"));
        Assert.DoesNotContain("--force", start.ArgumentList);
        Assert.False(start.UseShellExecute);
    }

    [Fact]
    public void IndividualOperationDoesNotExpandToOtherInterpreters()
    {
        var start = MainPageViewModel.CreateMonitoringStartInfo("engine.exe", true, "cmd.exe");
        Assert.Equal("cmd.exe", start.ArgumentList[2]);
        Assert.Throws<ArgumentException>(() =>
            MainPageViewModel.CreateMonitoringStartInfo("engine.exe", true, "unknown.exe"));
    }

    [Fact]
    public async Task UnavailableScriptClearsSaveStateAndExplainsTheFailure()
    {
        var model = new MainPageViewModel();
        AuditEvent ev = Events(1)[0];
        model.SelectEvent(ev);
        var script = new CapturedScript { Sha256 = "../invalid", Extension = ".ps1" };
        model.ScriptBytes = [1, 2];
        await model.LoadScriptAsync(script);
        Assert.False(model.CanSaveScript);
        Assert.Equal("", model.CurrentScriptText);
        Assert.StartsWith("Script unavailable:", model.ScriptMessage);
    }

    private static void SetMonitoringState(InterpreterMonitoringState interpreter, HookState state) =>
        interpreter.Update([
            new HookInfo(interpreter.Image, RegistryView.Registry64, state, null),
            new HookInfo(interpreter.Image, RegistryView.Registry32, state, null),
        ]);
}
