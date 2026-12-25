# Releasing the Windows client

The list to follow each time a new installer goes to a customer (ST-164). One release is one pass
through it, top to bottom, with a date beside each step. Where a step repeats something another page
explains, it links there; change it there.

**Not followed yet.** No signed installer has been made. The list has been read against the workflows,
not run. The first real pass corrects it.

"Owner" is the repository owner. "Agent" is whoever prepares the release, person or program. An agent
never approves an environment, changes a GitHub setting or publishes a file.

## What a version is

A build from `main` is version `0.1.<run number>`, where the run number is the number GitHub gives that
`ci` run. Nobody types it. The MSI, the setup program and the installed app all show it.

**Never re-run a run that has signed.** A re-run keeps its number, so two different packages would carry
one version and Windows would not see the second as an upgrade. If a signing run fails half way, merge
the fix and let the next run make the next version.

## Before: once, not per release

| Step | Who | Done when |
|---|---|---|
| Signing is switched on ([installer.md, "Switch signing on"](installer.md#switch-signing-on)) | Owner | `SCREENTRAIL_SIGNING` is `true` and the `signing` environment allows `main` only and has a required reviewer |
| There is one fixed `https://` address for downloads, which only the owner can write to | Owner | A test file opens there from another computer |
| The installer has been installed, upgraded, repaired and removed on a clean Windows 11 PC by a standard user | Owner | The result is written down with its date |

The update trust file, `shared/release/update-trust.json`, **stays empty for the first pilot build**, and
no step here fills it in. Until it is filled, customers get a new version only by installing it.
Switching updates on is its own piece of work: [installer.md, "Updates"](installer.md#updates-st-113).

## 1. Choose the commit

1. **Agent.** Pick a commit on `main`. Its `ci` run is complete and `ci-ok` is green.
2. **Agent.** The latest `hardware-checks` run at or after that commit is green, and its skips are inside
   the baseline. Read the numbers in the log, not the color of the step.
3. **Agent.** Write the release notes: what a technician will notice, in at most ten plain lines, and
   anything an administrator must do. No ticket numbers.
4. **Owner.** Read the notes and say go.

## 2. Sign

1. **Owner.** Open the `ci` run. The job "Installer (Windows, signing)" waits for approval. Check that the
   commit is the one chosen, then approve it.
2. **Agent.** "Installer (Windows, signed, smoke test)" is green.
3. **Agent.** Download the artifact `screentrail-installer` from that run. It holds `ScreenTrail.msi` and
   `ScreenTrail-Setup.exe`.

## 3. Check the two files on a Windows PC

1. **Owner.** For each file: right-click, Properties, Digital Signatures. There is one signature, it is
   valid, it has a timestamp, and the name is the company's. In PowerShell,
   `Get-AuthenticodeSignature <file>` says `Valid`.
2. **Agent.** Record the version and the SHA-256 of each file (`Get-FileHash <file>`).
3. **Owner.** Open the setup program as a customer would, from a download, on a PC that has never had
   ScreenTrail. Write down word for word what SmartScreen says, or that it said nothing.
4. **Owner.** Install it, connect it to the backend with an invite, record one short made-up session and
   publish it to a test ticket.
5. **Owner.** Install it over the previous release. The version changes, and settings and past sessions
   are still there.

Stop here if anything differs from what was expected. Nothing has reached a customer yet.

## 4. Publish

1. **Owner.** Put both files at the fixed address under names that include the version. Do not overwrite
   an earlier release.
2. **Agent.** Download both again from that address and compare their SHA-256 with step 3.2.
3. **Owner.** Set `Admin__ClientDownloadUrl` in the backend's `api.env` to the new setup program's address
   and restart the API ([deploy.md](deploy.md)). In the web admin, "Download client" fetches the new file.
4. **Agent.** Add a row to the table at the end of this page in a pull request.

## 5. Tell the customer

1. **Owner.** Send the notes, the version, the two addresses, the SHA-256 of each file and the silent
   install command ([installer.md, "Deploy it silently"](installer.md#deploy-it-silently-for-msps)).
2. **Owner.** Agree the day they will roll it out, and to which PCs first.
3. **Owner.** The next day, ask whether anything looks wrong.

## Taking a release back

1. **Owner.** Set `Admin__ClientDownloadUrl` back to the previous release, or delete the line, and restart
   the API. New installs stop at once.
2. **Owner.** Remove the two files from the fixed address.
3. **Owner.** Tell the customer which version, what is wrong with it, and what to do: usually leave it
   installed and wait for the next one.
4. **Agent.** Fix it on `main` and release a **higher** version by this same list. The installer refuses to
   go back to a lower version, and nobody is asked to try.
5. **Agent.** Mark the release "withdrawn" in the table, with the reason in a few words.

## Releases

| Version | Date | Commit | SHA-256 of the MSI | SHA-256 of the setup program | SmartScreen said | State |
|---|---|---|---|---|---|---|
| none yet | | | | | | |
