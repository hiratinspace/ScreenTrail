# Security review and fixes, late November 2026

**Written:** 2026-11-29, of `main` at `0dd842c2` (#419).
**Scope:** the second internal security review, of late November 2026, and the fixes merged as #401 on
2026-11-29.

## Summary

After the hardening of 2026-11-16 (`2026-11-hardening.md`), a second internal review read `main` again.
Its fixes reach the capture and masking path, the pipe between the UI and the capture service, the
installer and the update path, the backend and its deployment, CI, and the public website. They were
written on one branch on 2026-11-27 and 2026-11-28, most of them as a test commit followed by the commit
that makes it pass, checked by CI and by the hardware checks on the test laptop, and merged as one pull
request, #401, on 2026-11-29 (223 commits). The review's own text stays private.

This page says what was hardened, area by area. The design behind it is in `threat-model.md`,
`data-flow.md` and `questionnaire.md` beside this file, which were corrected in the same pull request.
The pack has still not been read by an MSP security lead (ST-114).

## What was hardened

**More of what a screenshot can hold is masked.** The rules now also take ITINs, BitLocker recovery
keys, the setup key an authenticator app shows and the secret in an `otpauth://` address, a password
inside a web address, a Wi-Fi key as Windows lists it, every cell of a table's Password column, the
password on the command line of the common Windows tools, and a password beside its label in several
languages besides English. A QR code is found by its corner squares and masked on the screenshot before
the screenshot is stored. Where the OCR engine read only part of a frame, the worker looks at the
picture itself for text no word box covers and masks it as blocks, and a frame whose picture cannot be
checked is deleted and counted. The store has no method left that writes a frame without its redaction
(INV-1).

**A save that loosens a privacy setting is confirmed.** A save that turns a redaction rule on or off, takes
away a custom pattern, an excluded app or local-only, or turns on "all windows" needs a one-use
confirmation that the capture service issued to that same connection in the last 30 seconds. In an
installed build the four built-in rules (social security numbers, cards, API keys, passwords) stay on,
and Settings shows them on and read-only. Each change to a privacy or capture-scope setting saved in Settings, and each tenant policy that takes effect, is written to the audit log by the setting's name, never its value.

**The recording indicator's report is checked.** The UI tells the service that the recording pill is on
screen. The service now believes that report only where the process it verified has a visible window
in that place, takes it from one connection at a time, and records a change of reporting connection in
the audit log. A UI that closes its connection has its report withdrawn at once. A screenshot covers
the area the window draws, without the invisible border Windows keeps around it.

**The pipe and the device.** Verifying a connecting UI has its own time limit, so a slow first check
after a restart is answered with a reason and not cut short. A PC that is already activated refuses a
second activation without asking the backend. A capture service whose store will not open keeps
running, captures nothing, and offers only a retry and "Delete everything" with its typed confirmation.

**Credentials and keys.** No route returns any part of a stored credential. The backend checks the vault's keys and the token signing key when it
starts and refuses one that is not random data of the right length, naming the setting and never the
key. The token signing key can be rotated with the previous key still accepted, so nobody is signed
out (`key-rotation.md`), and the lifetime of a device's access token is held between 15 minutes and 24
hours.

**Publishing takes less on trust from the device.** A knowledge-base article is filed under the company
ConnectWise gives the ticket, read when the article is published; the company a request names is not
used. A time entry may start at most ten minutes ahead of the backend's clock and at most 365 days
behind it. One device publishes at most 30 times in ten minutes and one tenant 300. A receipt's link to
a Hudu article is kept only when it points at the connected Hudu site.

**Drafts are checked harder before a person relies on them.** A draft is handed back without format or
bidirectional characters, and a rejected draft's reasons go back to the model as data, never as
instructions. In Review, a sentence that reads as an instruction to the reader, or holds an address, a number to call or a command, is marked "needs a look", and a Discussion note, which the customer reads,
waits for the technician's tick.

**Less is left behind on the machine.** A "Draft ready" toast is taken away once its session is no
longer the draft waiting, and ScreenTrail clears its toasts on "Delete everything" and at uninstall.
When crash reports are switched on, the report is a stack trace with no message; the process then ends
itself before the .NET runtime would write the error to the Application log, tells Windows Error
Reporting to take no copy of its memory, and the installer lists both programs as excluded from it. A
screenshot deleted or blurred in Review writes its audit row in the same transaction as the delete.

**The installer and updates.** An update is the setup program. Its engine copies the package into a
folder only administrators can write before Windows Installer reads it, and the client checks the
download's size, hash and signature again through a handle that stops the file being changed, just
before it runs. The backend address is written only from a command line that already runs elevated,
must be an `https://` address with no user name, password or query, and is never changed by a repair.
On a machine that has that address, a development build reads it too, unless an administrator has said
otherwise. A change of the tenant's update policy is acted on when it is fetched: an update downloaded
under the old policy is not installed when the new one turns checks off or names another channel. The
.NET runtime each build ships is pinned by version and hash, and the build stops if it carries another
(`docs/dev/installer.md`).

**The backend's operator tools and its database role.** `--set-policy` changes only the fields it names
and keeps the rest of the tenant's policy, and turning a lock or local-only off needs a second,
explicit flag. Removing a tenant shows what it holds and deletes nothing until the tenant's name is
typed. An invite is refused for an address the web admin would refuse or for a tenant that does not
exist. The API's database role may read and write rows and nothing else: no tables, no large objects,
no connection to the server's other databases (`docs/dev/deploy.md`).

**CI and the self-hosted runner.** A pull request runs on the laptop only once the owner has put the
`run-on-laptop` label on it, Dependabot's included, and every laptop job empties its work folder before
it checks out. The check on laptop jobs treats a job as hosted only when it names one of the two hosted
images exactly, so any other job is held to the laptop rules. The hardware evidence gate fails when it
cannot label a pull request that has no evidence. The names of changed files are printed where they
cannot be read as workflow commands. Every production image is pinned by digest, and
`scripts/ci/check_images.py` holds that. In the signing job, the one SDK command runs from an empty
folder, so nothing in the repository chooses the SDK it runs with.

**Dependencies.** Dependabot now watches every manifest the product is built from: the site and its
deploy tooling, the web admin, the shared schema, the client and backend packages, and the images. It
does not update the workflows. `scripts/ci/check_dependabot.py` holds the list. The first updates were
merged on 2026-11-29 (#402, #404, #408, #411).

**The website** (built, not yet published). The site's deploy is two jobs: one installs, tests and builds with no secret, and the
other, the only one that holds the deploy token, installs the deploy tool with install scripts off and
runs nothing else (`scripts/ci/check_site_deploy.py`). The pilot form is rate-limited per visitor, with
an IPv6 visitor counted by network block, and has a ceiling for all visitors together. Every page is set to be sent with a two-year `Strict-Transport-Security` header that covers subdomains.

## Where the detail is

- What is masked, what leaves the device and what the audit log holds: `data-flow.md`.
- The pipe's commands, states and version history (v17 to v19 came with these fixes):
  `docs/ipc-contract.md`.
- Installing, repairing, updating and signing: `docs/dev/installer.md`.
- The deployment, its secrets and the operator's commands: `docs/dev/deploy.md`, `key-rotation.md`.
- What a publish sends and how it is bounded: `docs/integrations/connectwise.md`,
  `docs/integrations/hudu.md`.
- The laptop runner and its label: `docs/dev/windows-test-loop.md`. The website: `docs/dev/site.md`.
