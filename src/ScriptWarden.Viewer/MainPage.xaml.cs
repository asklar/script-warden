using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ScriptWarden.Analysis;
using ScriptWarden.Core;
using ScriptWardenViewer.ViewModels;
using Windows.Storage.Pickers;

namespace ScriptWardenViewer;

public sealed partial class MainPage : Page
{
    private readonly DispatcherTimer _autoRefreshTimer = new();
    private bool _initialized;
    private bool _refreshing;
    private bool _scriptPreviewReady;

    public MainPageViewModel ViewModel { get; } = new();

    public MainPage()
    {
        InitializeComponent();
        _autoRefreshTimer.Interval = TimeSpan.FromSeconds(30);
        _autoRefreshTimer.Tick += async (_, _) => await RefreshEventsSafelyAsync();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;
        await ViewModel.InitializeAsync();
        await InitializeScriptPreviewAsync();
        _autoRefreshTimer.Start();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => _autoRefreshTimer.Stop();

    private async Task InitializeScriptPreviewAsync()
    {
        try
        {
            await ScriptPreview.EnsureCoreWebView2Async();
            ScriptPreview.CoreWebView2.Settings.AreDevToolsEnabled = false;
            ScriptPreview.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            ScriptPreview.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (!string.Equals(args.Uri, "about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                }
            };
            ScriptPreview.CoreWebView2.WebMessageReceived += ScriptPreview_WebMessageReceived;
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScriptWardenViewer.ScriptViewer.html");
            if (stream is null)
            {
                ViewModel.ScriptMessage = "The syntax highlighter asset is missing. Build the web project before building the app.";
                return;
            }
            using var reader = new StreamReader(stream);
            ScriptPreview.NavigateToString(await reader.ReadToEndAsync());
        }
        catch (Exception ex)
        {
            ViewModel.ScriptMessage = $"Script preview could not be initialized: {ex.Message}";
        }
    }

    private void ScriptPreview_WebMessageReceived(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(e.WebMessageAsJson);
            if (document.RootElement.TryGetProperty("type", out JsonElement type) &&
                type.GetString() == "ready")
            {
                _scriptPreviewReady = true;
                _ = RenderScriptAsync();
            }
        }
        catch (JsonException)
        {
        }
    }

    private async Task RenderScriptAsync()
    {
        if (!_scriptPreviewReady || ViewModel.ScriptBytes is null)
        {
            return;
        }
        string payload = JsonSerializer.Serialize(new
        {
            type = "script",
            text = ViewModel.CurrentScriptText,
            language = ViewModel.ScriptLanguage,
        });
        ScriptPreview.CoreWebView2.PostWebMessageAsJson(payload);
    }

    private async Task RefreshEventsSafelyAsync()
    {
        if (_refreshing)
        {
            return;
        }
        _refreshing = true;
        try
        {
            await ViewModel.RefreshEventsAsync();
        }
        catch (Exception ex)
        {
            ViewModel.RootWarning = $"Could not refresh events: {ex.Message}";
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async void RefreshEvents_Click(object sender, RoutedEventArgs e) => await RefreshEventsSafelyAsync();

    private void EventList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.SelectEvent(EventList.SelectedItem as AuditEvent);

    private async void ScriptList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScriptList.SelectedItem is not CapturedScript script)
        {
            return;
        }
        await ViewModel.LoadScriptAsync(script);
        await RenderScriptAsync();
    }

    private async void SaveScript_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedScript is null || ViewModel.ScriptBytes is null)
        {
            ViewModel.ScriptMessage = "Select a script before saving.";
            return;
        }

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads,
                SuggestedFileName = ViewModel.SelectedScript.Sha256 + ViewModel.SelectedScript.Extension,
            };
            picker.FileTypeChoices.Add("Captured script", [ViewModel.SelectedScript.Extension]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                ViewModel.ScriptMessage = "Save cancelled.";
                return;
            }
            await File.WriteAllBytesAsync(file.Path, ViewModel.ScriptBytes);
            ViewModel.ScriptMessage = $"Saved captured bytes to {file.Path}.";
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

    private void AnalysisEventList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListView list && list.SelectedItem is AuditEvent ev)
        {
            ViewModel.SelectEvent(ev);
            MainTabs.SelectedIndex = 0;
        }
    }

    private async void RefreshHooks_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RefreshHookStatusesAsync();

    private async void EnableMonitoring_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RunMonitoringOperationAsync(enable: true);

    private async void DisableMonitoring_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RunMonitoringOperationAsync(enable: false);

    private async void SaveConfig_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.SaveConfigAsync();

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

        var result = await ViewModel.ClearCapturedDataAsync();
        ViewModel.SettingsMessage = $"Cleared {result.Events:N0} events and {result.Scripts:N0} scripts.";
        await RefreshEventsSafelyAsync();
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox?.SelectedItem is not string theme)
        {
            return;
        }
        RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }
}
