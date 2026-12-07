using Microsoft.Win32;
using ScriptWarden;
using ScriptWarden.Windows;

namespace ScriptWarden.Cli.Tests;

public class RegistryTests
{
    [Fact]
    public void GetStatus_UnhookedImage_ReturnsNotHooked()
    {
        // A random image name that no one has an IFEO Debugger for.
        string image = $"sw-unhooked-{Guid.NewGuid():N}.exe";
        HookInfo info = IfeoRegistry.GetStatus(image, RegistryView.Registry64);
        Assert.Equal(HookState.NotHooked, info.State);
        Assert.Null(info.Value);
    }

    [Fact]
    public void DebuggerValueFor_ProducesQuotedShimValue()
    {
        string value = IfeoRegistry.DebuggerValueFor(@"C:\Program Files\script-warden\script-warden.exe");
        Assert.Equal("\"C:\\Program Files\\script-warden\\script-warden.exe\" shim", value);
        Assert.True(IfeoRegistry.IsOurs(value));
    }

    [Theory]
    [InlineData("\"C:\\tools\\script-warden.exe\" shim", true)]
    [InlineData("C:\\WINDOWS\\system32\\vsjitdebugger.exe", false)]
    [InlineData("\"C:\\Debuggers\\windbg.exe\" -p %ld -e %ld -g", false)]
    [InlineData("\"C:\\tools\\debugger.exe\" --name script-warden.exe shim", false)]
    [InlineData("\"C:\\tools\\script-warden-helper.exe\" shim", false)]
    [InlineData("\"C:\\tools\\script-warden.exe\" install", false)]
    [InlineData("C:\\Program Files\\script-warden\\script-warden.exe shim", false)]
    public void IsOurs_DetectsOwnership(string debuggerValue, bool expected)
    {
        Assert.Equal(expected, IfeoRegistry.IsOurs(debuggerValue));
    }

    [Fact]
    public void CanReplaceValue_PreservesHooksNotOwnedByUs()
    {
        Assert.True(IfeoRegistry.CanReplaceValue(null));
        Assert.True(IfeoRegistry.CanReplaceValue("\"C:\\tools\\script-warden.exe\" shim"));
        Assert.False(IfeoRegistry.CanReplaceValue("\"C:\\tools\\windbg.exe\" -p %ld"));
        Assert.False(IfeoRegistry.CanReplaceValue(42));
    }
}
