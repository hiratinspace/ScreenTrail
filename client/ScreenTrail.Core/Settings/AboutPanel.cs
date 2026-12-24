using System.Text;
using ScreenTrail.Core.Shell;
using ScreenTrail.Core.Update;

namespace ScreenTrail.Core.Settings;

/// <param name="Words">What the link says: the page's name, never its address.</param>
public sealed record TrustLink(string Words, Uri Address);

/// <summary>
/// Settings → About (ST-167): which ScreenTrail this is and which backend it talks to, for a technician
/// asked on the phone. Read from what the Activation and Updates cards have already loaded, so opening it
/// asks nothing of its own (INV-8). Nothing from a session is here (INV-10).
/// </summary>
/// <param name="windowVersion">This window's own version, shown until the service has said the installed one.</param>
public sealed class AboutPanel(ActivationPanel device, UpdatesPanel updates, string windowVersion)
{
    public const string NotSet = "Not set";
    public const string Unknown = "Unknown: the capture service is not answering";

    private readonly ActivationPanel _device = device ?? throw new ArgumentNullException(nameof(device));
    private readonly UpdatesPanel _updates = updates ?? throw new ArgumentNullException(nameof(updates));

    /// <summary>The number Updates and Diagnostics show, from the same answer.</summary>
    public string Version => _updates.InstalledVersion.Length > 0 ? _updates.InstalledVersion : windowVersion;

    public string Channel => !_updates.Answered ? Unknown : _updates.Channel == UpdateChannel.Pilot ? "Pilot" : "Stable";

    /// <summary>The backend's host name alone, never the whole address.</summary>
    public string Backend => !_device.Answered ? Unknown : string.IsNullOrEmpty(_device.BackendHost) ? NotSet : _device.BackendHost;

    public string ToClipboardText() => new StringBuilder()
        .Append("ScreenTrail ").AppendLine(Version)
        .Append("Channel: ").AppendLine(Channel)
        .Append("Backend: ").AppendLine(Backend)
        .ToString();

    /// <summary>
    /// The pages a customer's approver asks for, shown in About and in Privacy. A page is listed once it is
    /// published, by its address here, and the app never looks to see whether it is: none is yet.
    /// </summary>
    public static IReadOnlyList<TrustLink> Links { get; } = Listed(
        ("Security and privacy", null),
        ("Security questionnaire", null));

    /// <summary>The links whose address is set and is a plain https one (<see cref="ExternalLinks.IsWebLink"/>).</summary>
    public static IReadOnlyList<TrustLink> Listed(params (string Words, string? Address)[] links)
    {
        ArgumentNullException.ThrowIfNull(links);
        return [.. from link in links
                   where Uri.TryCreate(link.Address, UriKind.Absolute, out var address) && ExternalLinks.IsWebLink(address)
                   select new TrustLink(link.Words, new Uri(link.Address!))];
    }
}
