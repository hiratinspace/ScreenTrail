using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ScreenTrail.Api.Auth;

namespace ScreenTrail.Api.Tests.Auth;

/// <summary>
/// <c>Devices:TokenRotation</c> and <c>Devices:IdleSignOutDays</c> (ST-181) are checked when the service
/// starts: a value it cannot read stops the start, and is never read as another value.
/// </summary>
public sealed class DeviceOptionsTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public void LeftOutTheModeIsReportAndTheIdleLimitSixtyDays()
    {
        var options = api.Services.GetRequiredService<DeviceOptions>();

        Assert.Equal(TokenRotation.Report, options.Rotation);
        Assert.Equal(TimeSpan.FromDays(60), options.IdleLimit);
        new DeviceOptions().Validate();
        Assert.Equal(TokenRotation.Report, new DeviceOptions().Rotation);
        Assert.Equal(60, new DeviceOptions().IdleSignOutDays);
    }

    [Theory]
    [InlineData("off", TokenRotation.Off)]
    [InlineData("report", TokenRotation.Report)]
    [InlineData("revoke", TokenRotation.Revoke)]
    [InlineData("Revoke", TokenRotation.Revoke)]
    [InlineData(" OFF ", TokenRotation.Off)]
    public void TheThreeModesAreRead(string text, TokenRotation mode)
    {
        var options = new DeviceOptions { TokenRotation = text };

        options.Validate();

        Assert.Equal(mode, options.Rotation);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("on")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("revoked")]
    [InlineData("report,revoke")]
    [InlineData("0")]
    public void AnyOtherModeIsRefused(string text)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => new DeviceOptions { TokenRotation = text }.Validate());

        Assert.Contains("Devices:TokenRotation", thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(60)]
    [InlineData(365)]
    public void ZeroAndSevenToThreeHundredSixtyFiveDaysAreTaken(int days)
    {
        var options = new DeviceOptions { IdleSignOutDays = days };

        options.Validate();

        Assert.Equal(days == 0 ? null : TimeSpan.FromDays(days), options.IdleLimit);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(366)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void AnyOtherNumberOfDaysIsRefused(int days)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => new DeviceOptions { IdleSignOutDays = days }.Validate());

        Assert.Contains("Devices:IdleSignOutDays", thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Devices:TokenRotation", "on")]
    [InlineData("Devices:TokenRotation", "")]
    [InlineData("Devices:IdleSignOutDays", "3")]
    [InlineData("Devices:IdleSignOutDays", "sixty")]
    [InlineData("Devices:IdleSignOutDays", "60.5")]
    public void TheServiceDoesNotStartWithASettingItCannotRead(string setting, string value)
    {
        using var host = api.WithWebHostBuilder(builder => builder.UseSetting(setting, value));

        var thrown = Assert.ThrowsAny<Exception>(() => host.CreateClient());

        Assert.Contains(setting, thrown.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheSettingsReachTheService()
    {
        using var host = api.WithWebHostBuilder(builder => builder.UseSetting("Devices:TokenRotation", "revoke").UseSetting("Devices:IdleSignOutDays", "0"));

        var options = host.Services.GetRequiredService<DeviceOptions>();

        Assert.Equal(TokenRotation.Revoke, options.Rotation);
        Assert.Null(options.IdleLimit);
    }
}
