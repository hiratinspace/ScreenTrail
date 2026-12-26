# The pilot runbook

For the MSP running a ScreenTrail pilot: the admin who sets it up, and the technicians who use it. It goes
from installing ScreenTrail to removing it. Written 2026-12-24.

**Filled in before this is handed to anyone:**

- **Backend address:** `TO FILL IN: https address` (used wherever this page says `https://screentrail.example.com`)
- **Where the installer is downloaded:** `TO FILL IN: https address`
- **Who answers, and where to write:** `TO FILL IN: support address`
- **How soon you hear back:** `TO FILL IN: response time`
- **How long you have to install a new version once told:** `TO FILL IN: days`

Every command here is copied from [the installer page](../dev/installer.md) or
[the deployment page](../dev/deploy.md), which are tested against the product and say more. If one of
those changes, change it here in the same pull request.

## What to know first

- **Nothing reaches a ticket by itself.** A technician reads each note and presses Publish.
- **Recording always shows.** A small pill stays on the technician's screen while a session is recorded.
  It is left out of screen sharing, so the customer does not see it.
- **Only the technician's microphone is used.** The customer's voice is not recorded.
- **Keys are never recorded**, only that typing happened and how much.
- **The draft is written by a hosted AI model.** When a session ends, the masked screenshots, the text
  read from them and the masked transcript are sent to write it, before the technician opens the note. In
  local-only mode none of that is sent, and a simpler note is written on the PC.
- **Masking is careful, not perfect.** It blanks out what it recognises, such as passwords beside a label
  and card numbers. The technician still reads every screenshot before publishing.

What is captured, masked, kept and sent is set out in full in
[What ScreenTrail does with your data](../security/data-flow.md). Before the first real session, read
[the consent guidance](../legal/consent-guidance.md) and ask your own lawyer about your contracts.

## 1. Install

**You need** a 64-bit Windows PC, administrator rights, and the backend address above. Only install a build
that is signed, which means Windows names the publisher when it asks for permission. Never install an
unsigned one on a technician's PC.

**With your RMM tool or Intune,** run one of these as an administrator or the system account:

```powershell
# Any PC: also installs the Visual C++ runtime when it is missing
ScreenTrail-Setup.exe BACKENDURL=https://screentrail.example.com /quiet /norestart /log C:\Windows\Temp\screentrail-setup.log

# PCs that already have the Visual C++ 2015-2022 x64 runtime
msiexec /i ScreenTrail.msi BACKENDURL=https://screentrail.example.com /qn /norestart /l*v C:\Windows\Temp\screentrail-install.log
```

| Exit code | Meaning |
|---|---|
| `0` | Installed |
| `3010` | Installed, a restart is pending |
| `1618` | Another installation is running. Try again |
| Anything else | It failed. The log file says why |

**By hand,** open a prompt with *Run as administrator* and run the first command without `/quiet`.

**The address matters.** Without it nothing is sent, and drafts are written on the PC. To set or change it
later, run this as an administrator. It takes effect at the next sign-in:

```powershell
reg add HKLM\SOFTWARE\ScreenTrail /v BackendUrl /t REG_SZ /d https://screentrail.example.com /f /reg:64
```

**Afterwards** ScreenTrail is in `C:\Program Files\ScreenTrail` and in the Start menu. After a silent
install it starts at each technician's next sign-in, with an icon in the tray.

**To install a new version,** run the same command with the newer file. Sessions and settings are kept.
ScreenTrail stays closed until each technician next signs in, so do it outside working hours.

*Source: installer page, "Deploy it silently (for MSPs)".*

## 2. Connect each technician

**The admin**, in the web admin:

1. Sign in with Google. The first time, name your organisation.
2. Open **Technicians and seats** and invite the technician. The code is shown once: copy it and hand it
   over privately. It works once, on one PC, for 72 hours.
3. Under **Integrations**, connect ConnectWise, and Hudu if you use it. See
   [ConnectWise](../integrations/connectwise.md) and [Hudu](../integrations/hudu.md) for the access each needs.
4. Under **Policy**, choose how many days raw recordings are kept (7 unless you change it, 1 to 30), and
   whether every PC is held in local-only mode. PCs pick a change up within the hour.

**The technician** opens ScreenTrail, enters the code where setup asks for it, or later in **Settings >
Activation**, and presses Activate. The PC appears in the web admin's list within a few seconds of a
refresh.

If the code is refused, check it against the invite. If it is more than three days old or already used, ask
for a new one.

*Source: deployment page, section 6, and [the web admin page](../dev/web-admin.md).*

## 3. The first session

Try it first on a test ticket and a PC of your own, not a customer's.

1. **Connect** with your remote-support tool. The pill appears when recording starts. To start by hand,
   press `Ctrl+Alt+R` with the remote session in front, or use the tray icon.
2. **Work as usual.** Say aloud what you are doing: it makes a better note. ScreenTrail captures the
   remote session and common admin tools, not your other windows.
3. **Pause** with `Ctrl+Alt+P` whenever something should not be captured. It also pauses by itself for some
   sensitive screens. It cannot see a password box *inside* the remote session as one, so pause for those.
4. **Finish** with `Ctrl+Alt+S`. ScreenTrail also finishes by itself once you have been away from the
   remote session for a while. The draft is ready soon after.
5. **Check it.** Read every step. Blur or leave out any screenshot that should not go on the ticket.
6. **Choose the ticket and press Publish.** The receipt says what went where. If it says a part was not
   confirmed, look at the ticket before trying again.

To throw a session away, use Discard in Review or in the tray. If a customer objects, pause or discard: the
consent guidance has words to use.

## 4. Getting help

**Send a support file.** Click the ScreenTrail tray icon, open **Diagnostics**, press **Save a support
file**, and choose where to save it. The panel lists what the file holds first. It has no screenshots,
notes or transcript. Send it to the support address at the top, with the time it went wrong and what you
were doing. Do not send screenshots of a customer's session.

| ScreenTrail says | What to do |
|---|---|
| "This version of ScreenTrail is too old to connect." | Install the current version (part 1). Sessions already on the PC are kept |
| "This PC's access was revoked." | The admin sends a new invite, if that was not intended. Enter its code in **Settings**, **Activation**. Sessions still waiting on the PC are then drafted |
| "This PC was activated with" your company, "but its sign-in cannot be read" | The admin sends a new invite. Enter its code in **Settings**, **Activation**. Sessions still waiting on the PC are then drafted |
| "This PC cannot tell whether the code is from the company it was activated with" | Choose **Delete everything on this PC** in **Settings**, **Privacy**, then enter the code again. That deletes every session on it for good, the waiting ones too |
| "This code is for" another company | The PC keeps the company it was activated with, and the code is used up. Ask that company's admin for a new invite. To move the PC to the other company, choose **Delete everything on this PC** in **Settings**, **Privacy** first. That deletes every session on it for good, the waiting ones too. The other company's owner also presses **Revoke** beside this PC in **Technicians and seats**, which frees the seat the used code took |
| "A backend address is set on this computer but cannot be used" | Set the address again (part 1): `https://` and a host name, with no user name, password or query. Then sign out of Windows and in again |
| "The backend has not answered" for some days | Check the PC's internet connection and the backend address. Recording goes on, and drafts wait |
| "Capture service not running" | Sign out of Windows and in again. If it returns, send a support file |

**What we can see:** your organisation's name, the technicians' names and email addresses, their PCs' names
and when each last connected, your settings and who changed the connections, how many drafts were written,
from which PC and what they cost, and the names of customer companies you matched between ConnectWise and Hudu. For each
publish, also who sent it, from which PC and when, the ticket's number, the note type, what was sent, the
minutes and whether it landed. That record is kept for 400 days, and your owner sees it in the web admin
under **Integrations**. When telemetry is on, also counts and times for each session. **What the backend does not keep:** your
screenshots, transcripts and notes. It handles them only while it writes a draft or publishes.

## 5. Uninstall

**First, on each PC, if its recordings should be erased completely:** the technician opens **Settings >
Privacy** and chooses **Delete everything on this PC**. Once ScreenTrail is uninstalled that button is gone.
Notes already published stay on their tickets.

**Then uninstall,** in Windows PowerShell as an administrator or the system account. This works whichever
installer was used last:

```powershell
# 1. Every ScreenTrail product, found by its upgrade code, removed by Windows Installer
$get = [Reflection.BindingFlags]::GetProperty
$msi = New-Object -ComObject WindowsInstaller.Installer
$list = $msi.GetType().InvokeMember('RelatedProducts', $get, $null, $msi, @('{85199A85-ACAA-43AA-8CDC-BA38D3570929}'))
$count = $list.GetType().InvokeMember('Count', $get, $null, $list, $null)
for ($i = 0; $i -lt $count; $i++) {
    $product = $list.GetType().InvokeMember('Item', $get, $null, $list, @($i))
    (Start-Process msiexec.exe "/x $product /qn /norestart /l*v C:\Windows\Temp\screentrail-uninstall.log" -Wait -PassThru).ExitCode
}

# 2. Then the setup program's entry in Programs and Features, if one is left
Get-ChildItem HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall, HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall |
    Get-ItemProperty | Where-Object { $_.BundleUpgradeCode -contains '{B06B249C-CE0B-47AF-AD9E-C7FF7D00A4C0}' } |
    ForEach-Object {
        if ($_.QuietUninstallString -match '^"([^"]+)"\s*(.*)$') {
            (Start-Process $Matches[1] "$($Matches[2]) /norestart" -Wait -PassThru).ExitCode
        }
    }
```

`0` means removed, `3010` means removed with a restart pending, `1605` means it was already gone. On a
single PC, *Settings > Apps > ScreenTrail > Uninstall* does the same. If there are two ScreenTrail rows,
uninstall both.

**What goes:** the program for everybody, and for the technician signed in at that moment, all of their
ScreenTrail data.

**What can stay:** for a technician who is not signed in, the recordings stay on the disk but can no longer
be read, because their key is deleted. Settings files stay too. To clear them, delete
`%LOCALAPPDATA%\ScreenTrail` in that person's Windows profile. The Visual C++ runtime stays, since other
programs use it.

*Source: installer page, "Uninstall it", which lists the rarer cases.*

## 6. Leaving

**One technician leaves.** In **Technicians and seats**, press **Switch off** beside their name. Their PCs
are cut off and unused invites are withdrawn. Then uninstall (part 5).

**One PC is lost or replaced.** Press **Revoke** beside that PC. It can send nothing more. A new PC needs a
new invite.

**The pilot ends.**

1. Uninstall from every PC (part 5).
2. Tell us in writing, from the owner's address. We delete everything the backend holds for you: people,
   PCs, settings, company matches, stored ConnectWise and Hudu credentials, the record of publishes, and counts. It cannot be undone. Backups made
   before that day hold a copy until they expire.
3. Remove ScreenTrail's API keys in ConnectWise and Hudu yourself.

**What stays with you:** every note, time entry and article already published. They are in your own systems.

**A PC that was never uninstalled** can send nothing once it is revoked. Its recordings stay on it,
encrypted, and are deleted at the end of the retention period while ScreenTrail still runs there. Uninstall
it to be sure.

**For whoever runs the backend,** the deletion is two commands. The first only shows what would go:

```bash
docker compose run --rm api --offboard-tenant <tenant-id>                          # shows what it holds, deletes nothing
docker compose run --rm api --offboard-tenant <tenant-id> --confirm "<tenant name>"  # deletes every row of it
```

*Source: deployment page, section 6.*
