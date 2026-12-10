using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ScriptWarden.Windows;

public sealed partial class IfeoChangeWatcher : IDisposable
{
    private readonly RegistryHive _hive;
    private readonly RegistryView _view;
    private readonly string _path;
    private readonly Action _changed;
    private readonly Action<Exception> _failed;
    private readonly AutoResetEvent _notification = new(false);
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread _thread;
    private RegistryKey? _key;
    private bool _disposed;

    public IfeoChangeWatcher(RegistryView view, Action changed, Action<Exception> failed)
        : this(RegistryHive.LocalMachine, view, IfeoRegistry.BasePath, changed, failed)
    {
    }

    internal IfeoChangeWatcher(RegistryHive hive, RegistryView view, string path, Action changed, Action<Exception> failed)
    {
        _hive = hive;
        _view = view;
        _path = path;
        _changed = changed;
        _failed = failed;
        _thread = new Thread(Watch) { IsBackground = true, Name = $"Script Warden registry watcher ({view})" };
        try
        {
            Arm();
            _thread.Start();
        }
        catch
        {
            _key?.Dispose();
            _notification.Dispose();
            _stop.Dispose();
            throw;
        }
    }

    private void Arm()
    {
        using RegistryKey hive = RegistryKey.OpenBaseKey(_hive, _view);
        string path = _path;
        // Watch an existing ancestor if IFEO was removed; subtree notifications cover its recreation.
        while (true)
        {
            _key?.Dispose();
            _key = null;
            try
            {
                _key = hive.OpenSubKey(path, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.Notify);
                if (_key is not null)
                {
                    const uint name = 0x1, lastSet = 0x4, threadAgnostic = 0x10000000;
                    int error = RegNotifyChangeKeyValue(_key.Handle, true, name | lastSet | threadAgnostic,
                        _notification.SafeWaitHandle, true);
                    if (error == 0) return;
                    if (error != 1018) throw new Win32Exception(error, "Could not watch interpreter monitoring settings.");
                }
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 1018)
            {
                // The key was deleted between opening it and registering the notification.
            }
            if (path.Length == 0) throw new IOException("The registry hive is unavailable for monitoring notifications.");
            int separator = path.LastIndexOf('\\');
            path = separator < 0 ? "" : path[..separator];
        }
    }

    private void Watch()
    {
        try
        {
            while (WaitHandle.WaitAny([_stop, _notification]) == 1)
            {
                // Rearm before notifying the UI so changes during its refresh are not missed.
                Arm();
                _changed();
            }
        }
        catch (Exception ex)
        {
            _failed(ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Set();
        _thread.Join();
        _key?.Dispose();
        _notification.Dispose();
        _stop.Dispose();
    }

    [LibraryImport("advapi32.dll")]
    private static partial int RegNotifyChangeKeyValue(
        SafeRegistryHandle key,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree,
        uint notifyFilter,
        SafeWaitHandle notification,
        [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
