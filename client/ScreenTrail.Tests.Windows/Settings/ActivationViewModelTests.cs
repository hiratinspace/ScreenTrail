using System.Runtime.Versioning;
using System.Windows;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Settings;
using ScreenTrail.UI.Settings.Activation;

namespace ScreenTrail.Tests.Windows.Settings;

/// <summary>
/// What the activation card shows for each standing of this PC (ST-198). The rules are the panel's, tested
/// in Core. No window: the view model is plain properties.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ActivationViewModelTests
{
    [Fact]
    public async Task ARevokedPcShowsTheCodeBoxAndNoActivatedBadge()
    {
        var card = await CardAsync(new DeviceStanding(true, "Acme IT", 0, false, true, DeviceSession.RevokedStanding));

        Assert.Equal(Visibility.Visible, card.FormVisibility);
        Assert.Equal(Visibility.Collapsed, card.ActivatedVisibility);
        Assert.Equal(DeviceSession.RevokedStanding, card.Standing);
        Assert.False(card.CanActivate);

        card.Code = InviteCodes.Example;
        Assert.True(card.CanActivate);

        await card.ActivateCommand.ExecuteAsync(null);
        Assert.Equal(Visibility.Collapsed, card.FormVisibility);
        Assert.Equal(Visibility.Visible, card.ActivatedVisibility);
    }

    [Fact]
    public async Task AnActivatedPcShowsTheBadgeAndNoCodeBox()
    {
        var card = await CardAsync(new DeviceStanding(true, "Acme IT", 0, false, false, "Activated with Acme IT."));

        Assert.Equal(Visibility.Collapsed, card.FormVisibility);
        Assert.Equal(Visibility.Visible, card.ActivatedVisibility);
    }

    [Fact]
    public async Task APcNeverActivatedShowsTheCodeBox()
    {
        var card = await CardAsync(new DeviceStanding(false, null, 0, false, false, "Not activated. Enter the code from your invite."));

        Assert.Equal(Visibility.Visible, card.FormVisibility);
        Assert.Equal(Visibility.Collapsed, card.ActivatedVisibility);
    }

    private static async Task<ActivationViewModel> CardAsync(DeviceStanding standing)
    {
        var card = new ActivationViewModel(new ActivationPanel(new FakeDevice(standing), "TECH-LAPTOP"));
        await card.LoadAsync(TestContext.Current.CancellationToken);
        return card;
    }

    private sealed class FakeDevice(DeviceStanding standing) : IDeviceGateway
    {
        private DeviceStanding _standing = standing;

        public Task<DeviceStanding?> StandingAsync(CancellationToken ct = default) => Task.FromResult<DeviceStanding?>(_standing);

        public Task<ActivationAnswer> ActivateAsync(string code, string deviceName, CancellationToken ct = default)
        {
            _standing = new DeviceStanding(true, "Acme IT", 0, false, false, "Activated with Acme IT.");
            return Task.FromResult(new ActivationAnswer("Acme IT", null));
        }
    }
}
