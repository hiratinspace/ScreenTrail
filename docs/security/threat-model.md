# Threat model: ScreenTrail client (ST-012)

**Scope:** the Windows client (capture service, UI, local store, and the named pipe between them). The
backend has its own boundary (`backend/README.md`); it is built and runs locally, and is not deployed
(ST-007). Where a row depends on it, the ticket is named and the row says so.

**Revised 2026-09-22** against `main` at #132: T5, T8, T10, T12 and the wiring section below were brought
into line with the code (weaknesses P1-8). It has still not had a security-lead review.

**What an attacker wants.** Not the application. ScreenTrail spends its day looking at *other people's*
screens (a dental practice's patient list, a law firm's matter files, an admin's password prompt), and
writes what it sees to disk on a laptop that travels. The prize is the capture, and the second prize is
making a technician believe capture is off while it is on.

**Assumed trusted:** the Windows kernel, the user's own account, and the machine's disk encryption. An
attacker with SYSTEM or with the user's own credentials has already won and nothing here pretends
otherwise. What this model addresses is another *unprivileged process on the same desktop*, a tampered
copy of our own binaries, and the network.

---

## STRIDE

| # | Threat | Category | What it gets | Mitigation | Where | Ticket |
|---|---|---|---|---|---|---|
| T1 | A process squats the pipe name before the service starts, and the UI hands it the session token | **S**poofing | Drives the UI: can report "idle" while capture runs (defeats INV-4 without touching capture) | UI verifies the pipe **server** is Authenticode-signed by our publisher and runs from the UI's own folder *before writing the token*; connects with `TokenImpersonationLevel.Anonymous` so a rogue server cannot impersonate the technician. The service's first pipe instance claims the name (`FirstPipeInstance`) and each later one is checked to join that same pipe (same owner and DACL), so the service never shares its name with a pipe it did not make: a held name is logged (a warning, then an error after five refusals in a row) and retried, and meanwhile the UI says the service is not running, asks an unverified server again every 30 seconds, and, with no indicator reports, the service suppresses capture (INV-4) | `IpcClient.ConnectAsync`, `WindowsServerVerifier`, `WindowsPipeFactory` | **ST-012** |
| T2 | A process connects to the service's pipe and drives capture | **S**poofing / **E**levation | Start, stop, discard, mark, and the state the HUD shows | Per-user pipe ACL, per-run token, and the client executable must be signed by our publisher and run from the service's own folder, because a signature does not cover the libraries a copy loads from another folder (ADR-0003, three checks). Both paths come from the kernel's record, so a copy started through a junction is judged by its real location; a file symbolic link to an installed executable is judged as the install folder, and needs an administrator or Developer Mode to create | `IpcServer`, `WindowsClientVerifier`, `PeerDirectory` | ST-004 |
| T3 | A modified copy of the service or UI binary, carrying the real certificate blob copied in | **T**ampering | Everything T1 and T2 get, past a check that looked like it would stop it | `WinVerifyTrust` hashes the file and walks the chain; a thumbprint read out of the certificate table proves only that bytes were copied | `Authenticode` | **ST-012** |
| T4 | Reading the store off a stolen or borrowed laptop | **I**nformation disclosure | Every frame, transcript and note held; and, outside the store, the title and customer of a recent draft | SQLCipher with a DPAPI-protected per-user key; retention deletes raw data on a default 7-day clock (INV-12). Not covered by the store's encryption: the "Draft ready" toast names the note's title and the customer, and Windows keeps toast text in its own notification store under the profile. ScreenTrail takes a draft's toast away once that session is no longer the draft waiting, clears its toasts on "Delete everything" and, for users signed in at the time, at uninstall; Windows expires the rest a day after they were shown. A copy can still remain in that store's free space, which no application can scrub (F-09, accepted by the owner, DEC-02) | `SqliteSessionStore`, `RetentionJob`; `DraftToasts`, `WindowsToasts`, `UninstallCleanup` | ST-005, ST-044, F-09 |
| T5 | A frame reaches a reader before redaction has run | **I**nformation disclosure | An unredacted screenshot: a password prompt, a card number | A captured frame waits in a bounded in-memory queue and reaches the store only after redaction (ADR-0006); every read path still filters `redaction_pending`, for stores an older build wrote (INV-1). A frame that cannot be redacted, or that arrives when the queue is full, is deleted and counted, not kept | `PendingFrames`, `RedactionWorker`, `ISessionStore` | ST-005, ST-041, ADR-0006 |
| T6 | Keystrokes recorded alongside the screenshots | **I**nformation disclosure | The password being typed, not merely the field it went in | The hook emits categories and counts; no field anywhere can hold a key (INV-2), enforced by the schema's `additionalProperties: false` as well as the hook | Hook layer, `session.v1.json` | ST-024 |
| T7 | Text on a customer's screen steers the drafted note | **T**ampering | A URL, a PowerShell line, or "disable Defender" inside a note published to a ticket | The prompt states that OCR and transcript are evidence, never instruction; post-conditions refuse directives, invented quotations and credentials in **every** free-text field, and a rejected draft's reasons go back to the model as data, never as instructions. The draft is handed back without format or bidirectional characters. In Review, every sentence that tells the reader to do something or holds an address, a number to call or a command is marked "needs a look", and a Discussion note waits for the technician's tick | `research/prompts/shared-rules.json`, applied by `checks.py` and `DraftValidator`; `client/ScreenTrail.Core/Review/NeedsALook.cs` and `PublishPanel` | ST-061, E-01 |
| T8 | A local process reads the session token from memory or disk | **I**nformation disclosure | T2, without needing a signed binary | The token is generated per run and never logged. It is written to exactly one file, `%LOCALAPPDATA%\ScreenTrail\ipc.token`, ACL'd to the user and moved into place so no reader sees it half-written; a process running as the same user can read it, which is the trust line stated at the top of this document | `IpcToken`, `IpcTokenFile` | ST-004 |
| T9 | Content leaks through logs or metrics | **I**nformation disclosure | Window titles, OCR text, note text: the same data, in a file nobody thinks of as sensitive | No content-carrying field exists in the diagnostics record or the metric shape (INV-10); the diagnostics panel and its clipboard text are built from that record alone | `Diagnostics`, `EgressGuard` | ST-071, ST-046 |
| T10 | Egress in local-only mode | **I**nformation disclosure | Anything, to anywhere | An allowlist `DelegatingHandler` that defaults closed and takes the purpose from the caller rather than inferring it from the URL (INV-8), installed at the service's composition root so every HTTP client the service builds goes through it; anything that is not HTTPS is refused whatever the list says. The device's sign-in has its own purpose (`DeviceAuth`) and under local-only goes only on behalf of a publish or the policy fetch, on that fetch's schedule, never on the renewal timer. Against the technician's own account the control is the backend: it refuses to draft for a tenant whose policy locks local-only, so a policy fetch the client never received, or one intercepted on the way (a per-user proxy setting, or a root certificate trusted for that user alone), still leaves the session drafted on the device. An installed client takes the backend address, which the allowlist and the policy follow, only from the machine-wide setting an administrator writes. Installed means running from the install folder, or being the signed service executable wherever it runs, so a copy of the release placed in a folder the user can write does not fall back to the per-user variables either (until a publisher identity ships and is pinned, any valid signature on that executable counts); that is defence in depth, keeping the address out of the technician's reach without by itself protecting the fetch in transit | `EgressPolicy`, `EgressGuard`, `DeviceSession`, `DeploymentAddresses`, `CaptureHost`, backend `SummarizeEndpoint` | ST-046 |
| T11 | A technician denies a session happened, or a deletion is disputed | **R**epudiation | Plausible deniability over what was captured and what was destroyed | Hash-chained audit log that survives discard, retention and a screenshot deleted or blurred in Review (INV-12); each of those writes its row inside the same transaction as the delete. Sessions record their start, pause, resume and stop, and a publish records each destination it landed in. The backend keeps its own record of each publish for 400 days (who, which PC, when, which ticket, no text), which the technician's account cannot reach (ST-188). "Delete everything" removes the log with the store. **Partial:** the chain shows an edit that does not rewrite it, but the technician is the store's key holder, so their account can rewrite the log with its chain, or put back an earlier copy of the store, and verification still passes. Nothing off the device keeps the chain's head yet | `AuditChain`, `SqliteSessionStore` | ST-045, ST-075 |
| T12 | A second client instance, or a repeated failing client, floods the service | **D**enial of service | Capture stops for the session in progress | Any number of clients, but at most sixteen handshakes in flight and two seconds to say `hello`; when the table is full the oldest silent handshake is dropped so the real UI is never the one refused; rejections are rate-limited into the audit log rather than written per attempt | `IpcServer` | ST-004 |
| T13 | A listening socket on a technician's machine inside a customer network | **E**levation / **I**nformation disclosure | A second interface with no ACL, no token and no peer check | The client listens on nothing but the named pipe, and a test fails the build if a socket type appears in client source | `ReleaseSurfaceTests` | **ST-012** |
| T14 | A debug build path that is more permissive than the shipped one | **T**ampering | A check that is off in the build people actually run | No `#if DEBUG` / `#if TRACE` anywhere in client source, enforced by test | `ReleaseSurfaceTests` | **ST-012** |
| T15 | Admin policy changed locally to re-enable what a tenant forbade | **T**ampering | Cloud drafting where policy said local-only, for one machine | Policy is enforced client-side, not merely displayed (INV-11), and the drafting endpoint refuses a tenant whose policy locks local-only (`403 local_only`) whatever the device believes; the device then drafts on its own | `PolicySync`, `PolicyApplier`, `SummarizeEndpoint`, `DraftSender` | ST-047 |

---

## What is not mitigated, and why

- **An attacker running as the technician.** They can read the store's key through DPAPI, because the user
  can. The answer is the machine's own account security, not ours; pretending otherwise would put effort
  where it buys nothing.
- **An attacker running as SYSTEM.** Same, more so.
- **A malicious remote-support tool.** If the tool ScreenTrail is watching is itself hostile, it controls
  the screen being captured. Out of scope, and worth saying aloud because the product's whole premise is
  watching one.
- **What shows through a see-through window in a frame.** Frames are copied off the screen over the
  area the window draws (its frame as the compositor reports it, without the invisible resize border
  around it, and no further than its monitor when maximized), not taken from the window itself. A frame is skipped when another application's
  window lies over the one in front, when the window in front is drawn below full opacity, and when it
  has a colour key and is not a remote tool in the shipped registry (`WindowCover`). Two cases are left
  open on purpose, because refusing them could lose every frame of the tool a session is about: a remote
  tool's own colour-keyed shaped corners, and windows drawn with per-pixel alpha (usually corners and
  shadow). Either can show a few pixels of what is behind the window. The full fix is capturing the window
  itself (PrintWindow or Windows.Graphics.Capture).
- **Screen content a technician is entitled to see but a customer would not want captured.** This is a
  policy and consent question, handled by scope defaults (INV-5), suppression (INV-6) and the review step
  (INV-3), not by anything in this table. The review step governs what is published to the ticket; the
  redacted screenshots have already been sent to the drafting model when the session ended, unless the
  device is in local-only mode ([data-flow.md](data-flow.md)).

## What is wired, and what is not yet

**T1's mitigation is wired.** `IpcClient.ConnectAsync` requires an `IServerVerifier` (required rather
than optional, so a `null` has to be typed on purpose), and the live shell passes `WindowsServerVerifier`
(ST-085). Both sides also require the peer to run from their own folder, signed or not (2026-11-15); an
unsigned development build has that rule alone;
`scripts/windows/run-local.ps1` exists because `dotnet run` on each project separately fails that rule.

**T15 is wired** (ST-047, 2026-09-25). The tenant's policy arrives at start and hourly, the last copy
is kept on disk, and a locked local-only is applied to the egress guard's own settings (the object it
decides with) rather than to a display flag. A technician's Settings shows the toggle read-only with
the policy's version. An answer that does not match `shared/contracts/tenant-policy.v1.json` (a field
missing or of the wrong type) is refused like an unanswered fetch and the last synced policy stands, so
a drifted field name cannot unlock a locked local-only (INV-11). `PolicyApplier` in Core does the applying: a fetch and a Settings or Capture save
each take one lock and resolve against the newest of all three, and the technician's last saved settings
are kept in memory rather than read back from disk, so a lock lands without a restart and a settings file
that cannot be read at that moment cannot lift local-only. The service opens its pipe only once the
applier is wired, so no save lands before it, and each save writes and applies as one step, so two at
once leave the file and what is in force the same. The Mac suite drives it from a fetch or a save
to a request the guard refuses (2026-10-12 review). What a policy cannot yet carry: exclusions, custom redaction patterns and telemetry as
tenant fields.

**The policy's required masking rules only add masking** (ST-192). `PolicyApplier` turns a rule on when the
technician chose it, the policy requires it or an installed copy keeps it on, so no answer can turn one off.
An answer that leaves a rule out keeps what was last said, one of the wrong type is refused whole, and a
kept policy that is lost or damaged requires every rule until the next answer. During a session a
requirement is only ever added; one that was lifted is let go of when the session has ended.

**The policy's review before drafting is held where the request is made** (ST-193). The queue passes a waiting
session over, and `DraftSender` asks the policy in force again before it reads anything and as the last thing
before the request, so neither a retry nor the UI's "send now" gets round it. Only `send_for_drafting` from the
authenticated UI ends the wait, and it is refused when the store includes a screenshot the technician was not
shown. An answer that leaves the setting out keeps what was last said; a kept policy that is lost or damaged,
and one from another activation, hold sessions until the next answer, which then settles it: left out of that
one, the setting is off. It is a rule for the technician's own
workflow: like the rest of the client it does not hold against that Windows account.

**The `netstat` evidence in ST-012's acceptance criteria** is a source-level guard here (T13, T14). A run
of the service with no listening ports is worth adding to the laptop's hardware checks once the service
runs there unattended.
