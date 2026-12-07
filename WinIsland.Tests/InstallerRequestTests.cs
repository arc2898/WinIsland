using Microsoft.Win32;
using WinIsland.Services.Platform;

namespace WinIsland.Tests;

public sealed class InstallerRequestTests : IDisposable
{
    private const string TestRoot = @"Software\WinIsland-Tests";

    // A throw-away key per test, so nothing here touches the real one that a running WinIsland reads.
    private readonly string _path = TestRoot + @"\" + Guid.NewGuid().ToString("N");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(TestRoot, throwOnMissingSubKey: false);

    private void Write(object value, RegistryValueKind kind)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_path);
        key.SetValue(InstallerRequest.StartWithWindowsValue, value, kind);
    }

    [Fact]
    public void Nothing_is_requested_when_the_key_does_not_exist()
    {
        Assert.False(InstallerRequest.TakeStartWithWindows(_path));
    }

    [Fact]
    public void A_request_is_returned_once_and_then_gone()
    {
        Write(1, RegistryValueKind.DWord);

        Assert.True(InstallerRequest.TakeStartWithWindows(_path));
        Assert.False(InstallerRequest.TakeStartWithWindows(_path));
    }

    [Fact]
    public void A_zero_is_not_a_request_but_it_is_cleared()
    {
        Write(0, RegistryValueKind.DWord);

        Assert.False(InstallerRequest.TakeStartWithWindows(_path));

        using var key = Registry.CurrentUser.OpenSubKey(_path);
        Assert.NotNull(key);
        Assert.Null(key.GetValue(InstallerRequest.StartWithWindowsValue));
    }

    [Fact]
    public void Text_is_not_a_request()
    {
        Write("1", RegistryValueKind.String);

        Assert.False(InstallerRequest.TakeStartWithWindows(_path));
    }
}
