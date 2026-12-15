using System.Windows.Media;
using MiDesk;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class AuditUiTests
{
    [Fact]
    public void AddressBookTrust_Unchecking_Revokes_Id()
    {
        var revoked = AddressBookTrust.RevokedIds("123456789", true, "123456789", false);

        Assert.Single(revoked);
        Assert.Equal("123456789", revoked[0]);
    }

    [Fact]
    public void AddressBookTrust_Changing_Id_Revokes_Previous_Id()
    {
        var revoked = AddressBookTrust.RevokedIds("123456789", true, "987654321", true);

        Assert.Single(revoked);
        Assert.Equal("123456789", revoked[0]);
    }

    [Fact]
    public void AddressBookTrust_Changing_Id_And_Unchecking_Revokes_Both()
    {
        var revoked = AddressBookTrust.RevokedIds("123456789", true, "987654321", false);

        Assert.Equal(2, revoked.Count);
        Assert.Contains("123456789", revoked);
        Assert.Contains("987654321", revoked);
    }

    [Fact]
    public void AddressBookTrust_New_Or_Unchanged_Trusted_Has_No_Revocations()
    {
        Assert.Empty(AddressBookTrust.RevokedIds("", false, "123456789", true));
        Assert.Empty(AddressBookTrust.RevokedIds("123456789", true, "123456789", true));
        Assert.Empty(AddressBookTrust.RevokedIds("123456789", false, "987654321", true));
    }

    private static readonly string[] BaseArgs = { "MiDesk.exe" };
    private static readonly string[] TrayArgs = { "MiDesk.exe", "--tray" };
    private static readonly string[] SelfTestArgs = { "MiDesk.exe", "--selftest" };

    [Fact]
    public void Startup_AddressBook_Respects_Flag_And_Special_Modes()
    {
        Assert.True(MainWindow.ShouldOpenAddressBookOnStart(true, BaseArgs));
        Assert.False(MainWindow.ShouldOpenAddressBookOnStart(false, BaseArgs));
        Assert.False(MainWindow.ShouldOpenAddressBookOnStart(true, TrayArgs));
        Assert.False(MainWindow.ShouldOpenAddressBookOnStart(true, SelfTestArgs));
    }

    [Theory]
    [InlineData("https://example.com/news", true)]
    [InlineData("http://example.com/news", true)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void News_Url_Only_Allows_Http_And_Https(string? url, bool allowed)
    {
        Assert.Equal(allowed, MainWindow.IsAllowedNewsUrl(url));
    }

    [Fact]
    public void ImageMapping_Uniform_Centers_And_Scales_Proportionally()
    {
        var layout = ImageMapping.ComputeLayout(Stretch.Uniform, 200, 200, 100, 50);

        Assert.Equal(0, layout.OffsetX, 3);
        Assert.Equal(50, layout.OffsetY, 3);
        Assert.Equal(200, layout.DrawWidth, 3);
        Assert.Equal(100, layout.DrawHeight, 3);
        var mapped = ImageMapping.MapPoint(Stretch.Uniform, 200, 200, 100, 50, 100, 100);
        Assert.True(mapped.HasValue);
        Assert.Equal(0.5, mapped.Value.X, 3);
        Assert.Equal(0.5, mapped.Value.Y, 3);
    }

    [Fact]
    public void ImageMapping_Fill_Uses_Full_Viewport()
    {
        var layout = ImageMapping.ComputeLayout(Stretch.Fill, 200, 100, 100, 100);

        Assert.Equal(0, layout.OffsetX, 3);
        Assert.Equal(0, layout.OffsetY, 3);
        Assert.Equal(200, layout.DrawWidth, 3);
        Assert.Equal(100, layout.DrawHeight, 3);
        var mapped = ImageMapping.MapPoint(Stretch.Fill, 200, 100, 100, 100, 50, 50);
        Assert.True(mapped.HasValue);
        Assert.Equal(0.25, mapped.Value.X, 3);
        Assert.Equal(0.5, mapped.Value.Y, 3);
    }

    [Fact]
    public void ImageMapping_None_Draws_Native_Size_Centered()
    {
        var layout = ImageMapping.ComputeLayout(Stretch.None, 200, 100, 100, 100);

        Assert.Equal(50, layout.OffsetX, 3);
        Assert.Equal(0, layout.OffsetY, 3);
        Assert.Equal(100, layout.DrawWidth, 3);
        Assert.Equal(100, layout.DrawHeight, 3);
        var topLeft = ImageMapping.MapPoint(Stretch.None, 200, 100, 100, 100, 50, 0);
        Assert.True(topLeft.HasValue);
        Assert.Equal(0.0, topLeft.Value.X, 3);
        Assert.Equal(0.0, topLeft.Value.Y, 3);
        var bottomRight = ImageMapping.MapPoint(Stretch.None, 200, 100, 100, 100, 150, 100);
        Assert.True(bottomRight.HasValue);
        Assert.Equal(1.0, bottomRight.Value.X, 3);
        Assert.Equal(1.0, bottomRight.Value.Y, 3);
        Assert.Null(ImageMapping.MapPoint(Stretch.None, 200, 100, 100, 100, 20, 50));
    }

    [Fact]
    public void All_Permission_Labels_Are_Translated()
    {
        LocalizationService.SetLanguage("en");
        try
        {
            foreach (var (_, label) in Permissions.All)
            {
                var translated = LocalizationService.T(label);
                Assert.NotEqual(label, translated);
            }
            Assert.Equal("Account", LocalizationService.T("Cuenta"));
            Assert.Equal("Settings", LocalizationService.T("Ajustes"));
        }
        finally
        {
            LocalizationService.SetLanguage("es");
        }
    }
}
