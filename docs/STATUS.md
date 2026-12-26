# ScreenTrail: project standing

**Snapshot taken:** 2026-12-26, of `main` at `779ac254` (#513). The one before it was of `0dd842c2` (#419),
2026-11-29.
**Purpose:** one page to come back to: what exists, what's decided, what's open, and what happens next.
**Source of truth:** the **Status** line on each ticket in `Build Plan/02-Backlog-v0.4.md`. This page
summarises; the backlog decides. `docs/README.md` says which document is which.

---

## 1. Where things stand

**In short.** The product is built from end to end: a Windows client that records a remote support session
and masks it, a backend that has a note drafted from it, a Review screen, publishing to ConnectWise and
Hudu, a web admin for the company's owner, an installer, and a public website. **Nothing is deployed,
signed or published, and no customer has it installed.** What stands between here and a pilot is mostly
accounts, a Windows PC with a microphone, and people (§5).

**One real session has run end to end**, on 2026-11-13, on the demo laptop. AnyDesk coming to the front
started a session by itself; about six minutes later the masked bundle went to the backend, Claude answered
in 17.5 s, and the note was read in Review and judged good. Publish was not part of it. This is the "M1
session" other documents mention. It is not the whole of milestone M1: the eval harness has no corpus yet
(ST-062), and the scope's exit test (two technicians' judgement, an edit rate under 25% on 20 sessions) has
not been measured.

### What was checked, and what was not

| Checked | How |
|---|---|
| The whole of `main` | CI is green at `779ac254` (run 51909698077), where only the web admin's jobs had anything to run. The last run of every product suite is 51899994798, on `20866fb3` (#508) |
| The loop, from a session to the note on a ticket | Unattended on a hosted Windows machine, with a scripted drafting provider and the demo PSA: 20 of 20 steps (run 51907186926, #510). A required check |
| The Windows tests that need a real desktop | 2026-12-25, on a **virtual machine without a microphone**, on the commit that became #508: 681 tests, none failed, 5 skipped; and 9 of 9 with injected typing and clicks (run 51897285165) |

**Not checked:**

- **ConnectWise and Hudu have never been called for real.** Both clients are tested against recorded shapes
  and stand-in servers.
- **No real session has been published**, not even to the demo PSA.
- **Many by-hand Windows checks are open** (§5): almost all the design work since the M1 session, and most
  client tickets of December.
- **The loop with real clicks and hotkeys has not passed.** On 2026-12-25 it stopped at setup, because the
  virtual machine has no PostgreSQL connection saved. That step only reports; it fails nothing.
- **Nothing that needs a microphone is covered by that Windows run.** The spare laptop that had one is gone;
  the virtual machine replaced it in December.
- **The nightly Windows run** last finished on 2026-12-25, on `c75cf11b`, with five failures. ST-168, merged
  after it with #487, deals with those five; no nightly run on `main` has finished since.
- **The database changes of ST-180 and ST-194**, and everything built on them, have run in tests and in CI's
  deployment check, never on a deployed server.

### What landed since 2026-11-29

- **For the technician** (#470, #487, #490, #491): a 30-second wait with Discard and Send now before a
  session is sent for drafting (ST-173); two ways on from a failed draft, again or on this PC (ST-174); a
  plain message when notes wait because the PC is not activated (ST-175); a notice when a publish out of
  sight did not wholly work (ST-176); a line saying the customer reads a Discussion note (ST-178).
- **For trust and support:** what left this PC, per session (ST-166); Settings, About (ST-167); a support
  file with no session content (ST-163); a stated reason when ScreenTrail will not start as administrator
  or as another user (ST-183).
- **For the company's owner, in the web admin** (#508 and before): how time entries are rounded (ST-187);
  the shortest wait before drafting (ST-190); email addresses masked on every PC (ST-192); each PC's version
  and why it was signed out (ST-191); a record of each publish, without its text (ST-188); switching a
  technician back on (ST-172). The pages fit a phone (ST-196, #513).
- **For whoever runs the backend:** change seats (ST-161), pause and resume a company (ST-171), a minimum
  client version (ST-162), and a scheduled backup, a restore check and a health check (#426, ST-007).
- **Sign-in, data and masking:** a PC gets a new sign-in token each time and is signed out after 60 idle days
  (ST-181); the sign-in survives a power loss (ST-182); the database ties every row to its company (ST-180,
  and #510, ST-194, for rows already stored); one PC's share of the drafting budget holds across a restart
  (ST-189); more is masked, on command lines and for misread card numbers (ST-185; ST-042, #423).
- **Documents:** the release checklist (`docs/dev/release.md`, ST-164) and the pilot runbook
  (`docs/pilot/runbook.md`, ST-165). Neither has been followed by anyone yet.
- **Upkeep:** less duplicate and unused code (ST-145 to ST-160), the December .NET patch (ST-148, ST-153),
  updated web and site packages (ST-169, ST-177).

### Open pull requests, read on 2026-12-26

- **#512, ST-193** (draft): a company can have each session reviewed before it is sent for drafting. Not
  merged; it waits for a Windows run.
- **#514, ST-197** (draft): current parsers in the website's build tools. Not merged.
- **#418, ST-061** (draft): a redesign of the draft validator's rules, deferred on purpose.
- **Ten from Dependabot.** Only #410 has its required check green; the rest need work or a decision. Four
  are major updates: PostgreSQL 19 (#403), Node 26 (#467), React 19 (#409) and `@types/node` 26 (#410).

### The tickets

**Of 156 tickets, 138 are done or built, 9 are Partial and 9 are Open** (counted from the Status lines on
2026-12-26). The 50 new since the last snapshot are ST-145 to ST-192, ST-194 and ST-196, all merged. "Built"
often still owes a check by hand; the ticket names it.

| Partial | Waits for |
|---|---|
| ST-007 hosting | A host, a name, a mail provider, and the cloud half |
| ST-013 end-to-end harness | A passing run with real clicks, the golden replay, resource figures, a nightly schedule |
| ST-014 wireframes | Two technician sessions |
| ST-027 speech | The word error rate on a technician's own narration |
| ST-031 performance | The golden replay, and a narrated session on real hardware |
| ST-042 redaction | Its 98% recall gate, which needs ST-030's labelled captures |
| ST-112 installer | A code-signing certificate |
| ST-113 auto-update | Signing keys, hosting and the release environment |
| ST-114 privacy pack | A security lead's review |

**Open:** ST-017 (usability round), ST-030 (golden sessions), ST-110, ST-111 and ST-116 (the pilot), and the
later-version tickets ST-120 to ST-123.

## 2. What exists

Test counts are from the CI runs named in §1: #513 for the web admin, #510 for the backend, #508 for the
rest.

| Piece | Where | State |
|---|---|---|
| Repository (**public**) | https://github.com/hiratinspace/ScreenTrail | A pull request and a green `ci-ok` are required on `main`; no force-push, no deletion |
| Build plan | `Build Plan/` | Spec **v0.7.39**, the backlog with its ordered plan (Part C) and amendments (Part D) |
| Client | `client/` | Capture service, UI and shared libraries. Pipe contract **v27**, store migrations to 0016. **6,392 tests** that run anywhere and **681** Windows-only (10 of those skipped on the hosted machine by design) |
| Backend | `backend/` | ASP.NET Core API on PostgreSQL: companies, devices, invites, policy, drafting (Gemini or Claude), publishing, the credential vault, the web admin's routes. **2,218 tests**, 2 skipped |
| Web admin | `web/`, `docs/dev/web-admin.md` | Technicians, Policy, Integrations and Download, with Google sign-in, off until a client id is set. **148 unit tests**, **5 browser tests** |
| Deployment | `deploy/`, `docs/dev/deploy.md` | Docker Compose for one Linux host, with backup, restore check and health check. Started and checked by `deploy/smoke.sh` in CI. No host chosen |
| Installer and updates | `installer/`, `docs/dev/installer.md` | An MSI and a setup program, unsigned; **326 of 326** smoke checks. Auto-update is built and off: the trust file has no keys |
| Website | `site/`, `docs/dev/site.md` | Static pages and a pilot form; no cookies or trackers. **62 unit tests**; **82 browser tests** passed, 4 skipped. Not published |
| Research | `research/` | Fixtures, the note prompt (`note_v2`), the draft-quality harness, speech measurements. **259 tests** |
| Shared contracts | `shared/` | The session schema, wire contracts, design tokens (**v0.7.0**, Iris) and brand files |
| Accessibility suite | `client/ScreenTrail.Tests.Windows/Accessibility`, `docs/ux/a11y-audit.md` | 45 Accessibility Insights scans in the #508 run. The Narrator pass needs a person |
| Demo and loop harness | `scripts/windows/demo/`, `scripts/windows/e2e/` | The demo for a person at a PC (`docs/dev/demo.md`), and the unattended loop (`docs/dev/e2e.md`) |
| Windows test machines | `docs/dev/windows-test-loop.md` | A hosted machine for every pull request that touches the client, and the virtual machine for hardware checks, which must be started and needs the `run-on-laptop` label |

## 3. What the code does today

**On the PC**

- **A session starts** when a registered remote tool comes to the front, or by hand, and ends when the tool
  has been away for a grace period. A session with nothing in it is discarded.
- **Recording always shows.** The service captures nothing unless the UI reports the pill on screen (INV-4).
- **What is captured:** screenshots of the window in scope (one per change), clicks, the fact and amount of
  typing but never the keys, and the technician's own microphone, transcribed on the PC. Password fields,
  excluded apps and windows out of scope are left out.
- **Masking happens before anything is stored.** An unmasked frame never touches the disk, and one that
  cannot be read is dropped and counted. Masking is best effort: `docs/security/data-flow.md` says what is
  recognised and what is not.
- **After Stop** the session waits (30 seconds by default) and then goes for drafting. In local-only mode, or
  with no backend, a simpler note is written on the PC. Offline work queues.
- **Review** shows the note as it will land on the ticket. Nothing is published without a click. Note, time
  entry and knowledge-base article are separate destinations, and one that may have landed is held as "not
  confirmed" until the technician has looked.
- **Keeping within bounds:** capture steps down when it uses too much of the processor; stored sessions are
  deleted after the retention period; "Delete everything" empties the PC; every request goes through one
  allowlist by purpose; a hash-chained audit log records what was done.
- **The UI and the service must be the same version**, or the pipe refuses the connection.

**On the backend**

- **One model call per session**, inside a daily budget per company and a share per PC. Session content is
  not stored. A record of each draft's cost and of each publish is, without its text.
- **Integrations are the owner's.** ConnectWise and Hudu are connected in the web admin; a technician sees
  their status and can test them, never the credential.
- **A company's policy** covers retention, local-only, capture scope, rounding, the wait before drafting and
  masking rules. The PC enforces it, and offline it keeps the last one.
- **Operator commands** (invite, seats, policy, pause, offboard) are in `docs/dev/deploy.md`, section 6.

**Not built:** the local text model (ST-065), the cloud half of hosting (ST-007), and mail for invites and
receipts (ST-010).
**Built and switched off:** signing, auto-update, owner sign-in with Google, and a minimum client version
(none is set).

### Security

Two internal reviews, in mid and late November, were fixed in #321 to #333 and #401. Their public summaries
are `docs/security/2026-11-hardening.md` and `docs/security/2026-11-review-and-fixes.md`. The threat model,
the data flow and the questionnaire are beside them. No outside party has reviewed any of it.

## 4. Decisions already made

**Product**

- **The brand is Iris and the layout is "Outbox"**; light mode covers the whole window; no unnecessary em
  dashes anywhere (November 2026).
- **For an open UX choice, take the friendliest option, record it and keep going** (2026-11-12).
- **A draft reports unrounded active minutes, and the client applies the company's rounding:** up to a
  multiple of 1 to 60 minutes, with a shortest entry; 15 and 15 unless the owner says otherwise (ST-187).
- **The wait before drafting** is the technician's own or the company's shortest, whichever is longer, and is
  fixed when the session ends (ST-173, ST-190).
- **A company can add masking, never take it away.** Installed copies keep four rules on by themselves
  (ST-192).
- **A publish that may have landed needs the technician's word** (#265).
- **A stop does not wait for a transcription in flight** (#262, #263).
- **The pill may be missing only between sessions**, never while one is recorded (INV-4).
- **Integration credentials are owner-only, edited in the web admin** (#327).
- **Owners sign in with Google** (ADR-0009). US only for now.

**Technical**

- **.NET 10 LTS.** Whisper `base.en` on one thread, on the PC. OCR on the full-size frame.
- **Drafting model:** Gemini Flash (`gemini-3.6-flash`) is the backend's default; Claude (`claude-opus-5-5`)
  is the other provider, and the one the M1 session used.
- **PC sign-in** (ST-181): a new token each time and sign-out after 60 idle days (`docs/dev/deploy.md`).
- **The publish record is kept for 400 days** and holds no text (ST-188).
- **An update is the setup program**; the MSI is for management tools.
- **Hardware checks run on a virtual machine without a microphone.** The one check it cannot make is skipped
  by name, and no budget was raised for real hardware (ST-168).
- **The repository is public on purpose.** A pull request reaches the hardware runner only with the
  `run-on-laptop` label, and Dependabot does not update the workflows.
- **ADRs 0001 to 0006 are Accepted.** 0007 (installer), 0008 (auto-update) and 0009 (web admin sign-in) are
  Proposed and wait for the owner.

## 5. Open items for the owner

**Now**

- [ ] **Run #512 on the Windows virtual machine:** read it, label it, start the machine
      (`docs/dev/windows-test-loop.md`).
- [ ] **Decide on #514 and the ten Dependabot pull requests.**
- [ ] **Find a Windows PC with a microphone** for the checks below. The spare laptop that did this is gone.

**Checks by hand on Windows**

- [ ] **One silent, one busy and one narrated session on `main`:** expect no transcript from silence, few
      repeated screenshots, and a narrated session that keeps its screenshots. Owed since November
      (ST-025, ST-027, ST-031).
- [ ] **One full demo rehearsal, Publish included** (`docs/dev/demo.md`).
- [ ] **The December client tickets:** ST-162, ST-163, ST-166, ST-167, ST-171, ST-173 to ST-176, ST-178,
      ST-183, ST-185, ST-187, ST-190 and ST-192. The criterion marked Windows or by hand says what to do.
- [ ] **The design tickets:** ST-126 to ST-144, ST-154 and ST-155, from their Status lines.
- [ ] **The Narrator listening pass and a FastPass report** (ST-084, `docs/ux/a11y-audit.md`).
- [ ] **A real headset**, plugged in and out during a session (ST-080).

**Accounts, purchases and people**

- [ ] **A host, a domain name and a mail provider** (ST-007, ST-010; `docs/dev/deploy.md`).
- [ ] **A code-signing certificate** (ST-112), then the update keys and hosting (ST-113).
- [ ] **A ConnectWise sandbox or API member** (ST-091 to ST-094) and **a Hudu API key** (ST-095 to ST-097).
      The checks to run are in `docs/integrations/`.
- [ ] **A Google OAuth client id** and one real sign-in to the web admin (ST-099).
- [ ] **The website's first deploy** (ST-124, `docs/dev/site.md`): the domain, a Cloudflare account, the pilot
      form's inbox, a read of the copy, and a look at the home page (ST-159, ST-160).
- [ ] **The legal name and the About, Help and Update links** (ST-143), and the five lines marked TO FILL IN
      in the pilot runbook (ST-165).
- [ ] **Billing for drafting**, then a measurement of cost (ST-063).
- [ ] **The ten-minute narration** (ST-027, `research/fixtures/audio/README.md`).
- [ ] **A ScreenConnect trial and a second Windows machine** (ST-030, and ST-001's Remote Desktop check).
- [ ] **A pilot MSP and technicians** (ST-110, ST-116, ST-017, and ST-014's two sessions).
- [ ] **An MSP security lead** to read the privacy pack (ST-114), and **a lawyer** for the privacy policy, the
      DPA and the consent guidance (ST-111).

### Decisions waiting for the owner

Each has a default in place, recorded where it was chosen.

- **ADR-0007, 0008 and 0009**, with the questions each lists.
- **The spec amendments marked "Awaiting owner review"**: 20 rows between v0.5.0 and v0.7.3 in
  `Build Plan/01-UX-Design-Spec.md`, §9.
- **The capture and speech choices of November:** speech does not count towards the capture budget (#366), a
  click on an unchanged screen takes no picture (#367), and whispering is not transcribed (#369).
- **How much masking may cover:** it covers more of an ordinary page since #278.
- **The deployment's open choices:** `docs/dev/deploy.md`, section 10.
- **The local text model** (ST-065): which model, and a download on each PC.

## 6. Known gaps, deliberately left

- **Masking is best effort and its recall on real captures is not measured** (ST-042 waits for ST-030). The
  technician still reads every screenshot before publishing. The limits are stated in
  `docs/security/data-flow.md` and `docs/security/threat-model.md`.
- **ST-006's sample frames are drawn, not captured**: fine for UI work, useless for judging OCR.
- **A 4K frame exceeds ST-025's time budget and no test fails**: about 309 ms against 120 ms, estimated from
  the laptop. Windows.Graphics.Capture is the fix, when a pilot machine has a 4K screen.
- **A session over its processor budget gets fewer screenshots.** Clicks and marked moments are still
  photographed.
- **The microphone label can lag**: a microphone lost or plugged in during a session is followed at once, but
  "No mic" is only asked when a session starts.
- **The deployment is IPv4 only** (#249).

## 7. Next steps

| When | What | Who |
|---|---|---|
| **Now** | #512 (ST-193): one Windows run, then merge | Owner starts the machine; agent runs and reads it |
| **Now** | #514 and the Dependabot pull requests | Agent prepares; owner decides |
| With a Windows PC and a microphone | The three sessions, the demo rehearsal and the ticket checks (§5) | Owner, with the agent's lists |
| When a sandbox and a key exist | The real ConnectWise and Hudu checks | Agent |
| Before a pilot | A host and domain, signing, the runbook's blanks, one walk through the release checklist and the runbook, the legal documents | Owner, with the agent |
| When the inputs exist | ST-030's golden sessions, then the redaction gate, the edit rate and the performance replay | Owner supplies; agent runs |
| Pilot | ST-110, ST-017, ST-116 | Both |

**Why this order.** The code is ahead of the evidence. A real publish and a person on a real Windows PC would
teach more than another feature, and neither needs the pilot MSP.

## 8. Handy commands

| Want to... | Do |
|---|---|
| Run client tests | `dotnet test client/ScreenTrail.sln` |
| Run backend tests | `dotnet test backend/ScreenTrail.Backend.sln` (never calls a model) |
| Run web or site tests | `npm ci && npm test` in `web/` or `site/`; browser tests with `npm run e2e` (`docs/dev/web-admin.md`, `docs/dev/site.md`) |
| Run research tests | `cd research && pytest` |
| Check the deployment stack | `./deploy/smoke.sh` (needs Docker) |
| Deploy to a Linux host | `docs/dev/deploy.md`, from section 1 |
| Install for a company | `ScreenTrail-Setup.exe BACKENDURL=https://<backend> /quiet /norestart` (`docs/dev/installer.md`) |
| Set up, start and stop the demo | `setup.cmd`, `start.cmd` and `stop.cmd` in `scripts\windows\demo\` |
| Make one file to send when the demo fails | `scripts\windows\demo\report.cmd`, before `stop.cmd` |
| Run one session through the loop, unattended | `scripts\windows\e2e\run-e2e.cmd` |
| Get a real note by hand | `docs/dev/first-draft-end-to-end.md` |
| Start the hardware checks on a branch | `gh workflow run hardware-checks.yml --ref <branch>`, after `docs/dev/windows-test-loop.md`, "Before a laptop run" |
| Render the component gallery | on Windows: `dotnet run --project client/ScreenTrail.UI -- --gallery` |
| Regenerate schema or token outputs | `npm run codegen` in `shared/schema` or `shared/design` |
| Release a version | `docs/dev/release.md` |
| Read the closed weakness review | `docs/review/weaknesses.md` |
| See the market and the idea list | `docs/product/2026-09-15-market-scan-and-ideas.md` |
