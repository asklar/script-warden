using Microsoft.Win32;

namespace ScriptWarden.Windows;

public enum HookState
{
    NotHooked,
    HookedByUs,
    HookedByOther,
    Error,
}

/// <summary>Current IFEO Debugger state for an image in a specific registry view.</summary>
public readonly record struct HookInfo(string Image, RegistryView View, HookState State, string? Value, string? Error = null);

/// <summary>
/// Reads and writes the IFEO <c>Debugger</c> value for interpreter images. IFEO lives only in HKLM,
/// so writes require elevation. Both the 64-bit and 32-bit (WOW6432Node) views are handled so that
/// interpreter launches initiated by either 64-bit or 32-bit parents are caught.
/// </summary>
public static class IfeoRegistry
{
    public const string BasePath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string OwnerMarker = "script-warden.exe";

    public static readonly RegistryView[] Views = [RegistryView.Registry64, RegistryView.Registry32];

    public static string DebuggerValueFor(string installedExePath) => $"\"{installedExePath}\" shim";

    public static string? GetDebugger(string image, RegistryView view)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using RegistryKey? key = baseKey.OpenSubKey($@"{BasePath}\{image}");
        return key?.GetValue("Debugger") as string;
    }

    /// <summary>Writes only to an empty hook slot or replaces a hook already owned by this app.</summary>
    public static bool SetDebugger(string image, string debuggerValue, RegistryView view)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using RegistryKey key = baseKey.CreateSubKey($@"{BasePath}\{image}", writable: true);
        object? current = key.GetValue("Debugger", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (!CanReplaceValue(current))
        {
            return false;
        }
        key.SetValue("Debugger", debuggerValue, RegistryValueKind.String);
        return true;
    }

    /// <summary>Removes our Debugger value only if it currently points at script-warden.</summary>
    public static bool RemoveOurDebugger(string image, RegistryView view)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using RegistryKey? key = baseKey.OpenSubKey($@"{BasePath}\{image}", writable: true);
        if (key is null)
        {
            return false;
        }

        if (key.GetValue("Debugger") is string current && IsOurs(current))
        {
            key.DeleteValue("Debugger", throwOnMissingValue: false);
            return true;
        }
        return false;
    }

    public static HookInfo GetStatus(string image, RegistryView view)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? key = baseKey.OpenSubKey($@"{BasePath}\{image}");
            object? raw = key?.GetValue("Debugger", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is null)
            {
                return new HookInfo(image, view, HookState.NotHooked, null);
            }

            string value = raw as string ?? $"(non-string value: {raw})";
            HookState state = raw is string debuggerValue && IsOurs(debuggerValue)
                ? HookState.HookedByUs
                : HookState.HookedByOther;
            return new HookInfo(image, view, state, value);
        }
        catch (Exception ex)
        {
            return new HookInfo(image, view, HookState.Error, null, ex.Message);
        }
    }

    public static bool CanReplaceValue(object? value) =>
        value is null || value is string debuggerValue && IsOurs(debuggerValue);

    public static bool IsOurs(string debuggerValue)
    {
        if (string.IsNullOrWhiteSpace(debuggerValue))
        {
            return false;
        }

        string command = debuggerValue.TrimStart();
        string executable;
        string arguments;
        if (command[0] == '"')
        {
            int closingQuote = command.IndexOf('"', 1);
            if (closingQuote < 0)
            {
                return false;
            }
            executable = command[1..closingQuote];
            arguments = command[(closingQuote + 1)..];
        }
        else
        {
            int separator = command.IndexOfAny([' ', '\t']);
            if (separator < 0)
            {
                return false;
            }
            executable = command[..separator];
            arguments = command[separator..];
        }

        if (!string.Equals(Path.GetFileName(executable), OwnerMarker, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] args = arguments.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return args.Length > 0 && string.Equals(args[0], "shim", StringComparison.OrdinalIgnoreCase);
    }
}
