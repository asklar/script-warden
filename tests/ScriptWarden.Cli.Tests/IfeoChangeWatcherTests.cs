using Microsoft.Win32;
using ScriptWarden.Windows;
using System.Threading.Channels;

namespace ScriptWarden.Cli.Tests;

public class IfeoChangeWatcherTests
{
    [Theory]
    [InlineData(RegistryView.Registry64)]
    [InlineData(RegistryView.Registry32)]
    public async Task WatcherDetectsValueChangesAndKeyRecreation(RegistryView view)
    {
        string parentPath = $@"Software\ScriptWarden.Tests\{Guid.NewGuid():N}";
        string path = parentPath + @"\IFEO";
        using RegistryKey hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
        var changes = Channel.CreateUnbounded<string>();
        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task ExpectChange(string expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (await changes.Reader.ReadAsync(timeout.Token) != expected) { }
        }
        using (hive.CreateSubKey(parentPath)) { }
        try
        {
            using var watcher = new IfeoChangeWatcher(RegistryHive.CurrentUser, view, path,
                () =>
                {
                    using RegistryKey source = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
                    using RegistryKey? key = source.OpenSubKey(path + @"\test.exe");
                    changes.Writer.TryWrite(key?.GetValue("Debugger") as string ?? "(absent)");
                }, ex =>
                {
                    failed.TrySetResult(ex);
                    changes.Writer.TryComplete(ex);
                });
            using (RegistryKey key = hive.CreateSubKey(path + @"\test.exe"))
            {
                key.SetValue("Debugger", "first");
            }
            await ExpectChange("first");

            // A second value edit must notify without rebuilding the watcher.
            using (RegistryKey key = hive.OpenSubKey(path + @"\test.exe", writable: true)!)
            {
                key.SetValue("Debugger", "second");
            }
            await ExpectChange("second");
            hive.DeleteSubKeyTree(path);
            await ExpectChange("(absent)");
            using (RegistryKey key = hive.CreateSubKey(path + @"\test.exe"))
            {
                key.SetValue("Debugger", "recreated");
            }
            await ExpectChange("recreated");
            if (failed.Task.IsCompleted) throw await failed.Task;
        }
        finally
        {
            hive.DeleteSubKeyTree(parentPath, throwOnMissingSubKey: false);
        }
    }
}
