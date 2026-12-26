# The Windows installer

**Written 2026-10-27, revised 2026-10-29 and 2026-11-16, ST-112 and ST-113.** Why it is built this way is ADR-0007, and ADR-0008 for updates. This page is how to build it, how
signing is switched on, how an MSP deploys it, and what an uninstall removes.

Two files come out of a build:

| File | For |
|---|---|
| `ScreenTrail.msi` | MSP deployment (Intune, RMM, GPO). Per machine. Needs the Visual C++ 2015-2022 x64 runtime already on the machine, and refuses to install without it |
| `ScreenTrail-Setup.exe` | Any machine, including a fresh Windows: installs that runtime if it is missing or older, then the MSI |

Both install to `C:\Program Files\ScreenTrail` for every user of the machine, start the capture service
at each sign-in, and put ScreenTrail in the Start menu. **Until the code-signing certificate exists every
build is unsigned**: a development build, which Windows SmartScreen will warn about and which the two
processes accept from each other only because they sit in the same folder. **Never deploy an unsigned
build to a technician's machine.** It is for test VMs: the peer checks run in their development form,
and nothing tells a user that the program is ours.

The install folder is always `C:\Program Files\ScreenTrail` (the machine's own 64-bit Program Files).
Setting `INSTALLFOLDER` on the command line makes the install fail rather than put ScreenTrail somewhere
ordinary users can change, because the uninstall runs the installed service as the system account. The
same check runs on an uninstall and a repair: a command line that names another folder there fails too,
and an ordinary uninstall or repair (no `INSTALLFOLDER`) is unaffected.

## Build it

On a Windows machine with the .NET 10 SDK, from a clone:

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\build.ps1 -Version 0.1.0
```

The packages land in `artifacts\installer\packages`. The script prints each step: the payload it
published and checked, what the native libraries need, what it signed (or would have signed), and the
sizes against the ticket's 250 MB limit. It downloads WiX 5 and its two extensions from nuget.org, and
refuses each unless its SHA-256 is the one pinned in `installer\tools.json` and its NuGet signatures
verify. It also downloads the Visual C++ runtime installer pinned in the same file (see "The pinned
Visual C++ runtime" below), refuses it unless its SHA-256 and file version are the pinned ones, and
checks that Microsoft signed it.

`-Stage Payload` publishes and checks the payload alone, and never signs. `installer\package.ps1`
wraps a payload one step at a time (`-Step Msi`, `Bundle`, `Detach`, `Reattach`) and signs nothing;
`build.ps1` calls it with a `sign.ps1` step between each, because every layer is signed before the next
one wraps it (ADR-0007). On a developer's machine the whole build, without `-Stage`, is the one to use.
To move to a newer WiX or signing client, change its version and hash in `tools.json` in a reviewed
pull request.

CI builds it on every pull request that touches `client/` or `installer/` (the **Installer (Windows)**
job): it runs the same steps the signing job runs, with nothing signed, then installs, upgrades over an
older build, runs both installed programs, uninstalls, and checks what each step left. It also builds a
second package of the same version from the same payload and installs it over the first, and checks that
it replaced it as an upgrade: one product registered, no uninstall step run, the user's data kept. It also upgrades
three ways (msiexec `/qn`, msiexec `/passive /norestart`, and the setup program, held open for reading only as the update installer holds it) while
another process reads `ScreenTrail.Service.exe` for 4 seconds from the moment the old service ends, and
each must exit 0 with nothing left for a restart. After the setup program installs, and after it upgrades
an MSI install, every source Windows Installer keeps for a repair must be in `C:\ProgramData\Package Cache`
(review finding C-01). It pushes another build's MSI over a setup install and checks that "Uninstall it"
below (by product, then the setup entry) leaves nothing (C-05). It installs the setup program with `BACKENDURL` and
checks the machine-wide `BackendUrl` value holds it, gives `msiexec` the address before the setup
program's upgrade and checks the upgrade, given none, kept it, and checks that no installer log shows the
address but for Windows Installer's record of the registry write (see "The backend address" below). It
gives an installed package's repair another address (`msiexec /fm`, `msiexec /i` with `REINSTALL=ALL`, and
a standard user's `/fm`) and checks the address on the machine is unchanged and each repair was either
refused by the package's check or never handed `BACKENDURL` to Windows Installer's service, which it reads
from the service's command line in the verbose log; the output says which, as a `NOTE`. The unsigned packages are a workflow artifact, `screentrail-installer-unsigned`,
kept seven days. To try one: download it from the run's summary page, on a throwaway VM.

For every run of the setup program the test also reads the setup program's own log, because its exit
code cannot say which package wanted a restart. ScreenTrail's package must report `restart: None`, the
last line must say `restarting: No` with the exit code the test saw, and the machine's pending-restart
state is printed before and after. When the Visual C++ runtime's installer exits 3010 (the hosted
image's runtime is older than the pinned one and in use), the test passes and says so in a
`NOTE` line, a notice on the run and a row of the summary, with the runtime's exit code; the runtime's
own log, `setup-install_000_VcRuntimeX64.log`, is in the `installer-logs` artifact. A restart wanted by
ScreenTrail's package is still a failure. This is what the job met on 2026-11-11, when Microsoft
published a newer runtime than the image carries (see "Restarts and the setup program" under "Deploy it silently").

`installer\smoke-test.ps1` is that check, and can be run on a VM by hand. It uninstalls ScreenTrail and
deletes its data folder, so it refuses to run where ScreenTrail is installed unless given `-Force`.

### The pinned Visual C++ runtime

`ScreenTrail-Setup.exe` carries one exact `vc_redist.x64.exe`, pinned under `downloads` in
`installer\tools.json`: a versioned `download.visualstudio.microsoft.com/download/pr/...` URL, the
file's four-part version (today `14.52.37029.0`) and its SHA-256. `package.ps1 -Step Bundle` downloads
that URL and nothing else, and the build stops with a plain sentence if the download fails, if the
file's SHA-256 is not the pinned one, if its file version is not the pinned one, or if Microsoft did
not sign it. There is no fallback to the `aka.ms` "latest" links. The pinned version's build number
(`37029`) is the bundle's detect condition, `VcRuntimeX64Build >= 37029`: a machine with that build or
newer skips the runtime, an older one is updated. So two builds of one commit carry the same runtime,
and a new Microsoft release changes nothing until the pin is moved. Before the pin (up to #276) the
build took whatever Microsoft served that day, which is how 14.52 changed the detect condition and
broke CI on 2026-11-11.

To move to a newer runtime, in a reviewed pull request:

1. Find the versioned URL Microsoft's link currently points at, without downloading:
   `curl -sSIL -o /dev/null -w '%{url_effective}\n' https://aka.ms/vc14/vc_redist.x64.exe`. It has the
   form `https://download.visualstudio.microsoft.com/download/pr/<id>/<SHA-256 in capitals>/VC_redist.x64.exe`.
   Pin that URL, never an `aka.ms` link, which moves with each release.
2. Download it once and check it yourself: its SHA-256 (`Get-FileHash -Algorithm SHA256`, or
   `shasum -a 256`) must equal the hash in the URL's path, and its file version
   (`(Get-Item .\VC_redist.x64.exe).VersionInfo.FileVersion`) is the version to pin. Check in its
   Properties, or with `Get-AuthenticodeSignature`, that Microsoft signed it.
3. Put the URL, the version and the lowercase SHA-256 in `tools.json`. `scripts/ci/check_installer_jobs.py`
   refuses a pin whose URL is not a versioned Microsoft one, whose hash differs from the one in its
   URL, or whose version is not four numbers.
4. Read the **Installer (Windows)** run. The build log says
   `vc_redist.x64 <version>, SHA-256 and version verified against installer/tools.json`. The smoke
   test's runtime lines show whether the hosted image already has the new runtime: if it does, the
   setup log's `Condition 'VcRuntimeX64Installed = 1 AND VcRuntimeX64Build >= <build>'` evaluates to
   true and the test prints no runtime line; if the image's runtime is older, the test prints
   `The setup program ran the Visual C++ runtime's installer: exit 0`, or a `NOTE` with exit 3010
   when the old runtime was in use (a pass, as above). The setup logs are in the `installer-logs`
   artifact. Either way ScreenTrail's package must still install with `restart: None`.

A pin Microsoft later takes down fails the build at the download, with the URL in the message: move
the pin as above.

### The pinned .NET runtime

Both executables are self-contained, so each carries its own .NET runtime, and that runtime is the
patch the SDK on the build machine ships (today 10.0.16, from SDK 10.0.405 on the hosted image).
`installer\tools.json` pins it under `runtime`: `Microsoft.NETCore.App.Runtime.win-x64` and
`Microsoft.WindowsDesktop.App.Runtime.win-x64`, one version for both, and the SHA-256 of each
package. After publishing, `build.ps1` reads the runtime packs each executable names inside it (the
single file is not compressed, so its dependency list reads `runtimepack.<id>/<version>`), stops if
either is another version, checks the SHA-256 of each package in the NuGet folder it was restored
from, and prints `<id> <version>, SHA-256 <hash>` in the log and the job summary. That line is the
record of which runtime a build ships. `scripts/ci/check_installer_jobs.py` holds the pin and the check.

**.NET monthly update: rebuild and ship.** Microsoft ships a .NET patch, often a security fix, on
the second Tuesday of most months, and the hosted image picks up the new SDK within about a week. From
then the **Installer (Windows)** job fails with "carries ... not the ... pinned": that is the reminder,
not a fault. In a reviewed pull request:

1. Read the new patch and its SDK at
   `https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json` (`latest-runtime`;
   the hosted image's SDK is in the job's `dotnet --version` line). Stay on 10.0: a new major or minor
   is a decision of its own.
2. Hash both packages without running anything from them, for example
   `curl -sSfL https://api.nuget.org/v3-flatcontainer/microsoft.netcore.app.runtime.win-x64/<version>/microsoft.netcore.app.runtime.win-x64.<version>.nupkg | shasum -a 256`,
   and the same for `microsoft.windowsdesktop.app.runtime.win-x64`.
3. Put the version and both lowercase hashes in `tools.json`, merge once **Installer (Windows)**
   passes, and ship that build: a client keeps the runtime it was built with until it is updated.

## Switch signing on

Nothing in the repository changes when the certificate arrives: signing is configured where the
repository cannot see it, and `installer\sign.ps1` is already the step every file goes through.

**Recommended: Azure Artifact Signing** (formerly Trusted Signing). No key to keep, CI can sign, and
Windows trusts the certificate's root.

### Owner steps (done by the repository owner in Azure and in GitHub's settings, not by a pull request)

None of these is in the repository, and nothing in CI creates or changes them.

1. **Azure:** create an Artifact Signing account and a certificate profile (identity validation takes
   a few days). Note the account's endpoint, its name and the profile's name.
2. **Azure:** create an app registration and give it the certificate profile signer role on the
   profile (*Trusted Signing Certificate Profile Signer* before the service was renamed). **Do not
   create a client secret.** Add a *federated credential* to it instead: scenario *GitHub Actions
   deploying Azure resources*, organisation `hiratinspace`, repository `ScreenTrail`, entity type
   *Environment*, name `signing`. Its subject is then exactly
   `repo:hiratinspace/ScreenTrail:environment:signing`, so Azure accepts a token from the signing job
   in that environment and from nothing else.
3. **GitHub, *Settings → Environments → New environment*:** `signing`.
   - **Mandatory: under *Deployment branches and tags*, choose *Selected branches and tags* and allow
     `main` only.** Azure trusts the environment, not the branch. Without this rule, a workflow run
     from any other branch that names the `signing` environment gets a token Azure accepts, and can
     sign whatever that branch builds. The job's own "main only" condition lives in a file a branch
     can change; this rule does not.
   - **Recommended by default: *Required reviewers*** (the owner), so every signing run waits for a
     person to approve it.
   - Add these environment **variables** (none of them is a credential): `AZURE_TENANT_ID`,
     `AZURE_CLIENT_ID` (the app registration's), `SCREENTRAIL_SIGNING_ENDPOINT`,
     `SCREENTRAIL_SIGNING_ACCOUNT` and `SCREENTRAIL_SIGNING_PROFILE`.
4. **GitHub, *Settings → Secrets and variables → Actions → Variables*:** add the repository variable
   `SCREENTRAIL_SIGNING` = `true`. This is the switch, and the last step: before it, no signing job runs.

### What CI then does

Every merge to main that touches the client or the installer runs three installer jobs:

- **Installer (Windows)**, as on a pull request, with no token and no signing setting. It also hands
  the checked payload, and only that, to the next job as the artifact `screentrail-installer-payload`
  (kept one day), with the artifact's id, its digest and the SHA-256 of every file as job outputs.
- **Installer (Windows, signing)**, the only job that may ask GitHub for an OIDC token, always in the
  `signing` environment. It checks out the same commit, downloads the payload by the id the first job
  reported, and refuses to sign unless the artifact's digest and every file match what the first job
  recorded. Then it runs one exact command per step: sign the payload, build the MSI from it, sign the MSI, build the setup program from that, detach its engine,
  sign the engine, reattach it, sign the setup program, check every signature, upload the artifact
  `screentrail-installer`. It runs no restore, no build and nothing compiled from the repository, and
  nothing it runs comes from the first job: WiX is downloaded and checked against `tools.json` in this
  job. Its one SDK command, the NuGet signature check of each pinned package, runs from a new empty
  folder under the system temp folder, so the repository's `global.json` cannot choose the SDK it runs
  with (and the check holds `global.json` to its three known keys). Each `sign.ps1` step asks for the token itself, hands it to `signtool` in a temporary file and
  deletes it. It fails rather than upload an unsigned build if the configuration is incomplete.
- **Installer (Windows, signed, smoke test)**, with no token: the smoke test on the signed build, now
  with the peer checks taking the signed path.

**Installer (Windows)** runs on every pull request that touches the client or the installer, as
above. Only the payload handoff, the signing job and the signed smoke test never run for a pull
request.

What actually keeps the signing token safe is the signing job's own conditions (a push to main, the
switch), the `signing` environment's branch rule, and Azure trusting that environment alone. The check
in the `workflows` job (`scripts/ci/check_installer_jobs.py`) is a second layer: it holds the signing
job's exact steps, how they run, its permissions, the pinned actions and tools, and the WiX authoring,
so an edit that would weaken them fails before it merges. It tries itself first on made-up samples
that must pass and must fail, so a check that waved everything through would fail rather than be
trusted.

**On a developer's machine**, set the same three `SCREENTRAIL_SIGNING_*` variables in the shell and sign in
with `az login`, or, for a certificate on a hardware token or a cloud HSM that appears in the Windows
certificate store, set `SCREENTRAIL_SIGNING_THUMBPRINT` (and optionally `SCREENTRAIL_TIMESTAMP_URL`). Then
run `build.ps1` as above. A private key in a file is deliberately not supported. Nothing about signing is
ever committed.

When signing first works, record it: run the signed package on a fresh Windows 11 with Defender on, and
write down what SmartScreen says (ticket AC1). Artifact Signing builds reputation over the first downloads.

To give a customer a signed build, follow [release.md](release.md).

## Updates (ST-113)

Why it works this way is ADR-0008. In short: the capture service checks a signed manifest on a static
HTTPS feed, downloads a newer release in the background while no session is recording, and Settings →
Updates offers **Install update** when it is ready. Pressing it checks the package again and starts
it. An update is the setup program, `ScreenTrail-Setup.exe` (DEC-05), which asks for an administrator's
approval (UAC) for the per-machine package. Its engine copies the package into
`C:\ProgramData\Package Cache`, which only administrators can write, before Windows Installer reads it,
so a later repair reads that copy and never the technician's update folder (review finding C-01). The
MSI is still built, for RMM tools and Intune.
ScreenTrail closes while it installs, and the capture service starts again at the next sign-in. MSPs
that push updates with their own tools keep doing so; an admin can turn checks off (`updateCheckHours` 0).

**Nothing is switched on in the repository yet.** `shared/release/update-trust.json`, compiled into the
client, has no feed and no key, so a build makes no update request at all and Settings says so. A build
nobody signed never updates itself either.

### What the client checks

- The manifest's ECDSA P-256 signature, with a key compiled into the client, before anything in it is read.
- That the key is trusted for the manifest's channel: each key in the trust file is for pilot or for
  stable, never both, so the pilot key cannot make a stable release (nor the stable key a pilot one).
- Its channel (the device's: stable or pilot; the channel is inside the signed bytes), its architecture,
  a version newer than the installed one and not older than one this installation already saw, an
  installed version not older than the release's minimum, a package URL on a compiled-in host, a
  well-formed SHA-256 and a size up to 512 MB. Any failure is refused and logged (`Update refused:` and
  a fixed sentence; never the manifest's text).
- The download's size and SHA-256. Then, just before the setup program starts, the same again through
  a handle that stops the file being changed, renamed or deleted (on the path Windows reports for that
  handle, which must be the package's own on a local disk with no link on the way, review finding C-03), plus its Authenticode signature, its
  timestamp and its publisher, compared by identity (subject and Artifact Signing's validation EKU), not
  by leaf certificate. A build signed with a store certificate, which has no validation EKU, updates only
  to a package signed with the same key. So **moving from a store certificate to Artifact Signing, or
  renewing a store certificate with a new key, needs one manual install** of the new package on each
  machine; updates work again from then on. In Artifact Signing mode `sign.ps1 -Verify` fails a release
  whose signatures lack the validation EKU, since installed builds would refuse it as an update.
- Never during a session: Install is refused while recording, and no session starts while the setup
  program runs.

### Admin policy

`--set-policy <tenant-id> update-channel=stable|pilot update-channel-locked=true|false update-hours=0-168
update-local-only=true|false`. Only the fields named change; the others keep the tenant's latest
policy (they used to fall back to their defaults, which lifted a locked local-only). Defaults for a tenant
with no policy yet: stable, chosen by the technician, every 24 hours, and **no update checks under
local-only**. `update-local-only=true` lets update checks through a local-only the admin
locked on (`local-only=true locked=true`) and nothing else: a local-only the technician turned on
themselves stops update checks whatever this says. A change is acted on when it is fetched: a check
runs at once, and an update downloaded under the old policy is not installed when the new one turns
checks off or names another channel (review finding C-12).
Until a run of the service has fetched the tenant's policy, Settings says it is waiting for the admin's
policy; after an hour without it the service checks anyway, under the defaults with every stricter
setting of the cached policy kept: a cached "off" or channel lock stays, local-only (cached or the
technician's own) stops every check, and with no cached policy the channel is stable (review finding
C-13, ADR-0008).

### Switch it on (owner steps)

None of these is in the repository except the trust file, which changes in a reviewed pull request.

**Pilot and stable are separate from the first day: two keys, two Azure identities, two environments.**
Each key in the trust file is trusted for one channel, and the client believes a manifest only when the
key that signed it is trusted for the channel the manifest names. So the signing job, which every push
to main runs, can only ever make a pilot release: it holds the pilot key's identity and nothing else,
and a stable manifest signed with the pilot key is refused by every installation. A stable release
needs the stable key, which only the `release-stable` environment's identity can use, behind the
owner's approval.

1. **Azure Key Vault, two keys:** a vault (Premium, for HSM-backed keys) with two **EC P-256** keys for
   signing, for example `screentrail-update-pilot` and `screentrail-update-stable`. Never one key for both:
   the trust file and the client refuse the same key listed for two channels. Note each key identifier
   **with its version**.
2. **Azure, two app registrations for the manifests** (separate from the Artifact Signing one above),
   for example `screentrail-update-pilot` and `screentrail-update-stable`:
   - the pilot one gets a federated credential for entity type *Environment*, name `signing`
     (subject `repo:<owner>/<repo>:environment:signing`), and on the **pilot key only** a role that
     allows only `keys/sign/action` (a custom role; *Key Vault Crypto User* works but allows more);
   - the stable one gets a federated credential for entity type *Environment*, name `release-stable`
     (subject `repo:<owner>/<repo>:environment:release-stable`), and the same role on the **stable key
     only**.
   Give neither any role on the other's key, nor on the vault as a whole.
3. **The public keys, in a pull request:** for each key, `az keyvault key download --vault-name <vault>
   --name <key> --encoding DER --file key.der`, then its base64 into `shared/release/update-trust.json`
   under `keys`, with an id and its channel:
   `{ "id": "pilot-2026-1", "channel": "pilot", "spki": "..." }` and
   `{ "id": "stable-2026-1", "channel": "stable", "spki": "..." }`. Never commit the key file itself to
   anything but that one public value.
4. **Hosting (ST-007), in the same pull request:** the feed URL (an HTTPS folder ending in `/`) and the
   exact host names packages are served from, into `feed` and `packageHosts`. **If a CDN redirects the
   download, list every host it redirects to, exactly, in `packageHosts` too**: the client follows a
   redirect only onto a listed host, so an unlisted CDN edge host makes every download fail.
5. **GitHub, the `signing` environment** (it already has deployment branches `main` only, from "Switch
   signing on"): **environment** variables `SCREENTRAIL_UPDATE_PILOT_KEY` (the pilot key's versioned
   identifier), `SCREENTRAIL_UPDATE_PILOT_CLIENT_ID` (the pilot app registration's client id) and
   `SCREENTRAIL_UPDATE_BASE` (the packages' HTTPS folder, ending in `/`). From then on every signed build
   on main also writes `pilot/win-x64.json` (artifact `screentrail-update-manifests`, kept 90 days).
   **Builds are signed for pilot only.**
6. **GitHub, a new environment `release-stable`**, for promotion to stable. Mandatory: deployment
   branches `main` only, and required reviewers (the owner; tick *Prevent self-review* if anyone else can
   push to main). **Environment** variables: `SCREENTRAIL_STABLE_RELEASE` = `true`,
   `SCREENTRAIL_UPDATE_STABLE_KEY` (the stable key's versioned identifier),
   `SCREENTRAIL_UPDATE_STABLE_CLIENT_ID` (the stable app registration's client id) and `AZURE_TENANT_ID`.
   Until this exists, the promotion workflow fails closed.

**Set every one of these on its environment, never as a repository or organisation variable**: a job
falls back to those when its environment has no such variable, which would put one channel's settings
in front of the other's job (and `SCREENTRAIL_STABLE_RELEASE` there would open the gate). The script
refuses to sign while it can see the other channel's settings, and `scripts/ci/check_installer_jobs.py`
fails a change that names them in the wrong workflow. The old shared names (`SCREENTRAIL_UPDATE_KEY`,
and `AZURE_CLIENT_ID` for the manifests) are not used: the script refuses to run while
`SCREENTRAIL_UPDATE_KEY` is set.

Rotating a key: add the new one for the same channel in a pull request, ship a release signed by the
old key, then switch that environment's `..._KEY` variable to the new key; remove the old key from the
trust file a release later.

### Release to pilot, then promote to stable

Before a release, check that `tools.json`'s .NET runtime is the latest 10.0 patch (above, ".NET
monthly update: rebuild and ship").

1. From a signing run on main, upload `ScreenTrail-Setup.exe` to `<base><version>/ScreenTrail-Setup.exe` and
   `pilot/win-x64.json` to `<feed>pilot/win-x64.json`. Check it first:
   `powershell -File .\installer\update-manifest.ps1 -Verify pilot\win-x64.json`.
2. To promote that release: *Actions → promote-stable → Run workflow* on main, with the ci run's id and
   the version, and approve it. It first checks that the run is a successful ci.yml run of a push to main,
   and refuses anything else. Upload the `stable/win-x64.json` it produces (artifact
   `screentrail-stable-manifest`, kept one day) to `<feed>stable/win-x64.json`.

### Laptop checks, with the first signed build

The hosted runner has no desktop, so these are checked once by hand on the laptop and written down:

- Install update from Settings under a standard account: the UAC prompt appears, names the package and
  its verified publisher, and asks for administrator credentials; cancelling leaves the update ready.
- The same under an administrator account: the consent prompt, then the upgrade, with user data kept.
- During a recording the button is disabled, and the tray says nothing about the update until it ends.

## Deploy it silently (for MSPs)

Every command runs as an administrator or the system account, which is what Intune and RMM agents use.

```powershell
# Machines that may not have the Visual C++ runtime (any fresh Windows)
ScreenTrail-Setup.exe BACKENDURL=https://screentrail.example.com /quiet /norestart /log C:\Windows\Temp\screentrail-setup.log

# Machines where the runtime is deployed separately
msiexec /i ScreenTrail.msi BACKENDURL=https://screentrail.example.com /qn /norestart /l*v C:\Windows\Temp\screentrail-install.log
```

Put your ScreenTrail backend's address in place of `https://screentrail.example.com`. `/passive` in
place of `/quiet` (or `/qn`) shows a progress bar and asks nothing, and takes `BACKENDURL` the same way.
Left out, nothing is written (see below). Install `ScreenTrail.msi` from a folder only administrators can
write (not a Downloads folder), since Windows Installer keeps that folder as the package's source for a
later repair (review finding C-01); the setup program does this for you by caching its package in
`C:\ProgramData\Package Cache`.

- **The backend address:** an installed ScreenTrail reads it only from
  `HKEY_LOCAL_MACHINE\SOFTWARE\ScreenTrail`, value `BackendUrl` (a string), which only an administrator can
  change, and ignores the `SCREENTRAIL_BACKEND` and `SCREENTRAIL_DEVICE_TOKEN` variables those development
  builds use. "Installed" means being the build the installer packages (wherever it runs, whatever its
  file is called, signed or not), running from `ScreenTrail` under the machine's Program Files, the one
  folder the package installs into, or being the signed `ScreenTrail.Service.exe` wherever it runs. On a
  machine with a `BackendUrl` value, a development build reads that value too and ignores the variables,
  unless an administrator also set `AllowDevelopmentOverrides` (a DWORD, 1) under the same key; never do
  that on a customer's machine:

  ```powershell
  reg add HKLM\SOFTWARE\ScreenTrail /v AllowDevelopmentOverrides /t REG_DWORD /d 1 /f /reg:64
  ```
  `BACKENDURL` writes it, on the `msiexec` line or on the setup program's, which passes it on to the
  package. Write the name in capitals, as above; the setup program also takes it in any case. It is read
  only when the package is installed or upgraded, and only from a command line that already runs
  elevated: a prompt opened with *Run as administrator*, or the system account, as Intune and RMM tools
  run it (the setup program elevates itself, so its command line always counts). From a prompt that is
  not elevated, Windows Installer leaves `msiexec`'s `BACKENDURL` out even when the UAC prompt is approved,
  and the machine keeps the address it had. An upgrade or a repair without it keeps the value already
  there, and a new `BACKENDURL` on an install or an upgrade replaces it. A repair never changes it:
  `msiexec /f` hands none of its command line's properties to Windows Installer's service, so a
  `BACKENDURL` given with it is not read at all (the repair runs and keeps the address), and a repair
  whose command line does carry a different one, such as `msiexec /i` of the installed product with
  `REINSTALL=ALL`, is refused by the package's own check (exit `1603`, the reason in the log). That check
  is also the second guard behind the first: should a policy or a later change ever let a standard user's
  `BACKENDURL` through, a repair still cannot change the address. The address must be the backend's `https://` address, with
  a host name and no user name, password or query, or the install is refused the same way. The logs name `BACKENDURL` and show asterisks for
  its value (the setup program's log, and Windows Installer's command line and property lines), as the
  service never logs the address. One line is the exception: a verbose Windows Installer log (`/l*v`,
  and the package log the setup program writes beside its own) records the registry write with its
  value (`Executing op: RegAddValue(Name=BackendUrl,Value=...)`), so never put a user name or password
  in the address. To see what a machine got, read the registry. To change the address in place without
  reinstalling, write the value with your RMM tool or Group Policy:

  ```powershell
  reg add HKLM\SOFTWARE\ScreenTrail /v BackendUrl /t REG_SZ /d https://screentrail.example.com /f /reg:64
  ```

  The service reads it when it starts, at the next sign-in. Without it nothing is sent, sessions are
  drafted on the device, and the device card in Settings and the diagnostics panel say that an
  administrator sets the address. The service holds the value to the same rule as the install (`https://`
  with a host name, no user name, password or query; a port and a path are taken), whoever wrote it
  (ST-198). One that breaks the rule is not used, and those two places say that an address is set but
  cannot be used, without showing it.

- **Upgrading from a build that used `SCREENTRAIL_BACKEND`:** builds before the 2026-11-15 security review
  also read the address from that environment variable. An installed copy no longer does, so a machine
  that relied on it has no backend after the upgrade until the address is set: pass `BACKENDURL` on the
  upgrade's `msiexec` or `ScreenTrail-Setup.exe` line, or run the `reg add` line above, before or after
  upgrading. Setup programs built before the 2026-11-16 follow-up did not pass `BACKENDURL` on: with one
  of those, use `msiexec` or the `reg add` line. Development builds,
  the demo and the end-to-end run are not installed and keep reading the variable, on a machine with no
  `BackendUrl` value or with `AllowDevelopmentOverrides` set.

- **Intune:** add `ScreenTrail.msi` as a *line-of-business app* (product code detection is automatic), with
  the Visual C++ 2015-2022 x64 runtime as a Win32 app it depends on; or wrap `ScreenTrail-Setup.exe` as a
  Win32 app with the commands above and detect the file `C:\Program Files\ScreenTrail\ScreenTrail.Service.exe`.
- **RMM tools:** run either command above. Exit code `0` is success, `3010` success with a restart
  pending, `1618` another installation in progress (retry), anything else a failure; the log says why.
- **Restarts and the setup program:** `ScreenTrail-Setup.exe` updates the Visual C++ runtime when the
  machine's is older than the one it carries (Microsoft's current one on the day of the build). When
  another program has the old runtime loaded, Microsoft's installer replaces what it can, leaves the
  rest for the next restart and exits `3010`. The setup program does not pass that on: it installs
  ScreenTrail, which runs on the runtime that was already there, and exits with the package's own code,
  so `0`. The runtime's update finishes at the machine's next restart, whenever that is. To see whether
  it happened, look in the setup log for `The process for package: VcRuntimeX64 exited with code: 0xbc2`;
  the runtime's own log is written next to it, with `_000_VcRuntimeX64` in its name. **Builds before
  this fix (2026-11-11) stopped there instead:** exit `1641`, ScreenTrail not installed until the setup
  program was run again after a restart, and without `/norestart` a `/quiet` install restarted the
  machine without asking. Keep `/norestart` on every command line all the same.
- **Upgrades:** deploy the newer package the same way. It replaces the old version and keeps every
  user's data. After an upgrade by the other package (the MSI over a setup install, or an update from
  Settings, which is the setup program, over an MSI one), uninstall as "Uninstall it" below says. A package of the version already installed (a rebuild, or the signed package of the same
  build) replaces it the same way; only an older version is refused. Running ScreenTrail processes are ended first, so no restart is needed. That reaches
  every signed-in user when the installer runs as the system account (as Intune and RMM tools run it);
  run by hand from one user's session, it may only reach that session. Where Windows Installer's Restart
  Manager reaches a session (the session the installer was started from), it asks first, and both
  programs close by themselves: the service stops capture and closes its store, and a session that was
  recording is left for the next start to recover, exactly as after a crash. **After an upgrade the service
  stays down until each technician's next sign-in**, so schedule upgrades outside working hours; a
  session that was recording is recovered when the service next starts. A first install or a repair
  ends nothing. Before the old version's files are removed, its removal waits, the way the uninstall
  does (below), until no other program has one of them open, so a scanner reading the service's
  executable does not turn the upgrade into `3010`; the log says so in lines starting
  `ScreenTrail upgrade:`. That wait is part of the version being removed, so it covers upgrades from the
  first version that has it: an upgrade from an older build can still ask for a restart once.
- The service and the UI start at each user's **next sign-in**, both from the machine's Run key
  (`ScreenTrail.Service`, and `ScreenTrail.UI` with `--background --at-sign-in`), so after a silent
  deployment the first sign-in shows the tray icon and setup (review finding C-I7, owner decision 4:
  "Start UI at login" is on by default). A technician who turns it off in Settings is not started: the
  UI reads their choice from its own preferences and ends. Nothing starts for a user who is already
  signed in until then; opened from the Start menu, the UI starts the capture service itself when none
  answers within 3 seconds (review finding C-I4).

## Uninstall it

**After any upgrade, and whenever you do not know which package was installed last, uninstall by
product, then remove a leftover setup entry** (review finding C-05). ScreenTrail can be installed by one
package and upgraded by the other: an RMM tool pushes `ScreenTrail.msi` over a setup program's install,
or a ScreenTrail update (which is the setup program) runs over an MSI an RMM tool installed. After the
first of those, the setup program's own uninstall may remove only its entry and leave ScreenTrail
installed, still started at every sign-in. These two steps work whichever package came last; run them as
an administrator or the system account, in Windows PowerShell:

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

Each line it prints is an exit code: `0` is success, `3010` success with a restart pending, `1605` from
step 1 means that product was already gone. Step 2 prints nothing when no setup entry is left. **A
leftover setup entry is harmless:** after a setup update over an MSI an RMM tool installed, step 1
leaves the setup program's row in Programs and Features, which installs and removes nothing more; step 2
removes it. **Detection** (for an RMM check or Intune): ScreenTrail is installed while
`C:\Program Files\ScreenTrail\ScreenTrail.Service.exe` exists, and it is gone once that file is gone and
no product is registered under the upgrade code above.

Where only one package was ever used, its own uninstall also works:

```powershell
# Installed with the setup program, never upgraded by the MSI
"C:\ProgramData\Package Cache\<id>\ScreenTrail-Setup.exe" /uninstall /quiet /norestart
# or, from the same file that installed it
ScreenTrail-Setup.exe /uninstall /quiet /norestart

# Installed with the MSI, never updated from Settings
msiexec /x ScreenTrail.msi /qn /norestart /l*v C:\Windows\Temp\screentrail-uninstall.log
# or by product code, from Programs and Features or:
#   Get-Package ScreenTrail | Select-Object -ExpandProperty FastPackageReference
```

Or *Settings → Apps → ScreenTrail → Uninstall* (after an MSI was pushed over a setup install there are
two ScreenTrail rows; uninstall both).

**What an uninstall removes, for everybody:** the program files, the Start menu shortcut, the machine
entry that starts the service at sign-in, every running ScreenTrail process, and the "Start UI at login"
entry of every signed-in user.

**Usually no restart needed.** Before Windows Installer deletes the program files, the uninstall waits
until no other program has one of them open, and checks twice, a quarter of a second apart. Virus
scanners and endpoint agents read a program's file while it runs, and one still reading
`ScreenTrail.Service.exe` when the files go would make Windows Installer leave it for a restart (exit
code `3010`, the folder left behind until then). The log says how long it waited and how many files were
still open (`waited ... ms for other programs`); when the wait ran out, the next line names those files
by their path inside the install folder and says whether the hold shares deletion (only one that does not
costs a restart). A restart can still be asked for when:

- a program keeps a file open for longer than the wait (15 seconds at most, less when stopping running
  copies and removing data took a while: the whole step has to end inside the minute Windows
  Installer's helper gives it); the log then says how many files were still open;
- a program opens a file in the moment after the second check, before the step exits;
- a running ScreenTrail copy could not be stopped.

**Running copies close by themselves when Windows asks.** The capture service has one hidden window
for this (ST-112): at sign-out, at shutdown, when Restart Manager asks for an installer, and on a
`WM_CLOSE` (`taskkill /im ScreenTrail.Service.exe` without `/f`), it stops capture, releases the
microphone, closes its store and exits, in well under a second when idle and never holding Windows more
than four seconds. A session that was recording is not finalized then: it is recovered as partial at the
next start, as after a crash, because finishing a note needs up to twenty seconds of redaction that
Windows does not give. The UI already closed on Windows' request. In the uninstall log, the step's line
`N running copies stopped` counts only the copies Restart Manager did not close: other users' sessions
when the installer runs as the system account, and any session where another program (a scanner, an
endpoint agent) held an installed file at that moment, because ScreenTrail's package asks only programs
registered for restart and asks nobody when something else is in the way (`MSIRMSHUTDOWN=2`).

**Other programs' installers can close ScreenTrail, and it starts again.** Any installer that replaces a
file ScreenTrail has loaded, a silent Visual C++ runtime update for one, can now ask it to close through
Restart Manager, and it does. The service is registered for restart, so Restart Manager starts it again
when that installer is done, in its ordinary state: watching, not recording. A session that was recording
then is split: the part before the close is recovered as partial when the service starts again, and the
technician starts a new one if the support session goes on. ScreenTrail's own installer does not
restart it (`MSIDISABLERMRESTART`): after a ScreenTrail upgrade or uninstall the service stays down until
the next sign-in, as above. The UI is registered for restart too, so a running UI does not keep
Windows Installer from asking the service. Another program holding an installed file (a virus scanner,
an endpoint agent) still does: ScreenTrail's package then asks nobody, and the service is ended as
before. **Neither process runs elevated**: started with "Run as administrator", restarted by an
elevated installer, run as a user who is not the one signed in, or in session 0, the service or the UI
exits with 0 and starts normally at the next sign-in (or, for the UI, from the Start menu). Each refusal
leaves a warning in the Windows Application log, source `ScreenTrail`, event 1100 to 1103 for the service
and 1200 to 1203 for the UI, with a fixed sentence and nothing about the user. A person who opened the UI
as administrator or as another user is also told in one message box; a start with `--background` (sign-in,
Restart Manager) never shows it. Start the UI with `--background` in anything unattended. Run the service from a
normal, not elevated, prompt on a developer's machine too, unless UAC is off.

**The stop time in the middle of a recording is measured automatically** (ST-112). The Windows test
`Host/StopTimeTests` runs the real capture host, composed as `Program.cs` composes it but over a
throwaway folder and a pipe of its own, with no backend address or device token, starts a session over
the pipe as the UI does, and records for three seconds with the input hooks in and a synthetic window of
a remote-tool class in front whose text changes while moments are marked. Then it marks a burst of
moments with no pause and asks the service to close three ways: sign-out (`WM_ENDSESSION` with
`ENDSESSION_LOGOFF`), Restart Manager (`ENDSESSION_CLOSEAPP`) and `WM_CLOSE`.

What it requires, on the hosted runner and the laptop alike:
- at least one frame still waiting for OCR and redaction when Windows asks, with the session still
  recording;
- the store closed within the four-second budget, and `WM_ENDSESSION` answered only after that;
- no `store.db-wal` or `-shm` left, and the next start of the real service recovering the session as
  partial;
- every frame kept carrying a word from the test window in its OCR text. That shows each kept frame was
  read off a screen showing the test's words; it does not show that nothing else was ever captured, since
  a frame still waiting at the stop is lost unread.

On the laptop, in the sign-out case only, it also requires a microphone the service can open and the
speech model in the service's memory before the recording counts. It refuses to run while a visible
window on its desktop looks like a real remote-support session: a remote tool's window by the registry's
processes and classes, or a browser whose title matches a browser entry. It gives the count, never a name.
A remote tool's background agent with no window there does not stop it. On the hosted runner, which has no
microphone, it measured 38 to 115 ms with one frame in flight (earlier rounds without the burst, 20 to
about 100 ms). On the laptop (run 41927796271, 2026-11-04) it measured 98 to 191 ms, the slowest being
sign-out with the microphone open and the speech model loaded; each run's figures are in the job summary and `measurements.txt`, as numbers.

A stop while Whisper is transcribing was not measured here at first, and it was the slow case: with
sound at the laptop's microphone the sign-out ran past the budget twice (runs 42031407710 and
42051212812, 2026-11-05), about 3.95 s spent after "Capture service stopping" in the speech model's
disposal, because Whisper.net will not free a model while a native call is running on it. **Owner's
decision, 2026-11-05: the stop does not wait for a transcription in flight.** It is told to abort (the
token reaches whisper.cpp's abort callback), the recorder drops the segment rather than half-keeping it,
and the recogniser's disposal waits at most 500 ms (`StopBound.Default`); after that the call is left to
end by itself and free the model, or to go with the process. The service logs a count when it does this,
nothing else. `SpeechUnloadTests.AStopDoesNotWaitForATranscriptionInFlight` measures it on the laptop with
ten minutes of audio certainly in flight, since the microphone cannot be made to speak on cue in this
test. It enforces two things (2026-11-08, owner proxy; the second amended 2026-11-17): **the stop does not
wait past `StopBound.Default`** (the disposal returns within 500 ms plus 150 ms for the scheduler), and
**the abort is answered within 8 s** (the native call lets go of the model within 8 s of the stop, where ten minutes of audio unaborted
would take about 100 s; until 2026-11-17 this was 3 s timed on the transcription's own task, which
Whisper.net ends at once on the abort whatever whisper.cpp is doing, so it held nothing). Whether the call
let go inside the 500 ms bound (the recogniser's "abandoned" count, logged as "The speech model was still
busy at stop") and when it did are reported, not enforced: whisper.cpp reads its abort only before each
window, after each whole encoder pass and after each decoder step, never inside the mel spectrogram or an
encoder pass, and Whisper.net 1.9.1 offers nothing finer (see `docs/dev/performance.md`, "What a stop
waits for"). The 500 ms bound itself is unchanged; past it the release finishes by itself. The narration segment is still dropped and counted
(`NarrationRecorder.AbandonedAtStop`, one per segment that was with the model; a stop that lands once the
model has answered is not counted). `StopTimeTests` reports, in the real host, whether a segment was with
the model at the ask and whether the "still busy" line appeared, with the stop held to the 4 s budget,
and `StopTimeTests.TheProcessEndsWithATranscriptionStillInFlight` runs a child
process that returns with five minutes of audio still being transcribed and the recogniser not disposed,
and requires that process to end, with success, within 5 s.

What it does not show: a frame still waiting for
redaction at the stop is lost with the process, not counted as purged (#251). The idle figure from the
installed service is about 150 ms (smoke test).

`3010` still means the uninstall succeeded; the files left are deleted at the next restart.

**For a technician who is signed in at that moment:** their whole ScreenTrail data folder,
`%LOCALAPPDATA%\ScreenTrail`: the recorded sessions and drafts, the store's key, the device's sign-in
token and the name and id of its company, the speech models, settings and crash reports. The key and the token go first. It runs with that
technician's own rights.

**For a technician who is not signed in** (an RMM uninstall at night, a colleague's account on a shared
machine): the store's key, the device's sign-in token with its backup and temporary file, the pipe token
and the note of which company the PC belongs to (`device.company`) are removed, and nothing else. **The recorded sessions and drafts stay on disk but can no longer be read**:
they are encrypted, and the key is gone. Also left in their folder: files with no session content
(settings, the cached tenant policy, the UI's preferences, the speech models, stack-only crash reports),
and the folder itself. They, or an administrator, delete `%LOCALAPPDATA%\ScreenTrail` in that profile to
clear the rest.

**Left alone, everywhere:**

- a data folder reached through a link (a junction or a symbolic link), and any file in a data folder
  that is a link or otherwise not what it should be;
- the data folder of a technician whose Local AppData is redirected away from their profile;
- a "Start UI at login" entry in the registry of a technician who is not signed in. It names a program
  that no longer exists, and Windows passes over it;
- the Visual C++ runtime, which other software shares.

The uninstall log counts each of these: search it for `ScreenTrail uninstall:`.

**To erase a technician's data completely, use "Delete everything" in ScreenTrail's Settings while
ScreenTrail is still installed** (INV-12). It removes the store, its key and the device's token, and asks
first. Once ScreenTrail is uninstalled that button is gone with it, and the rules above are what apply.
