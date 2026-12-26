# ScreenTrail: Engineering Backlog v0.4 (agent-executable)

**Read first:** `00-Build-Agent-Guide.md` (invariants INV-1…INV-12, conventions) and `01-UX-Design-Spec.md` (referenced below as **Spec §x**).
**Format:** every ticket has an ID, epic, priority, estimate, dependencies by ID, acceptance criteria, and an *Agent brief* (Read / Write / Verify).
**Totals:** 85 tickets · 314 pts (v0.4 listed 81 and 293; ST-018, ST-048, ST-049 and ST-085 were added 2026-09-15). Since then ST-124 (2026-11-18) and ST-125 to ST-144 (2026-11-26 and 27) were added: 106 tickets on 2026-11-29, points not recounted. Ordered plan in Part C, amendments in Part D.
**State:** each ticket's **Status** line is the source of truth for whether it is done, partial or open. Update it in the PR that changes it. `docs/STATUS.md` summarises; it does not decide.

Priority: `Urgent` = critical path to M1 or upstream of it · `High` = M2/M3 · `Medium` = M3 polish · `Low` = v1.1+

---

## Phase 0: Foundation & Infrastructure (Epic: INFRA)

---
### **ST-001 · Spike: validate .NET client stack (hooks + UIA + WPF + whisper.net + OCR)**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-12. AC2 (RDP opacity) still needs a second Windows machine; see `docs/STATUS.md` §5.

**Description:**
Throwaway solution proving a .NET background process can run low-level hooks, query UI Automation (FlaUI), capture/downscale screenshots and run whisper.net concurrently with no perceptible input lag, while a separate WPF process shows a tray icon and a capture-excluded overlay. Produces ADR-0001.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-002, ST-003, ST-004
- ⛓️ **Blocked By:** None

**Acceptance Criteria:**
- [ ] GIVEN hooks, UIA polling and whisper.net are active, WHEN a user types for 5 minutes, THEN added input latency < 5 ms and no hook is unhooked by the OS
- [ ] GIVEN an RDP window is focused, WHEN FlaUI queries the focused element, THEN it reports an opaque subtree
- [ ] GIVEN the overlay uses `WDA_EXCLUDEFROMCAPTURE`, WHEN the service captures, THEN the overlay is absent from the frame
- [ ] GIVEN a 4K frame downscaled to ≤ 1600 px JPEG, THEN size < 400 KB with legible 9-pt UI text
- [ ] ADR at `/docs/adr/0001-client-stack.md` records decision and Python fallback assessment

**Agent brief**
- Read: `00-Build-Agent-Guide.md` §2, §5
- Write: `/spike/**` (disposable), `/docs/adr/0001-client-stack.md`
- Verify: manual latency log attached to PR; screenshot proving overlay exclusion
---

---
### **ST-002 · Bootstrap monorepo, CI and code-quality gates**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-12. Branch protection on since 2026-09-12.

**Description:**
Repository layout per Guide §2, with analyzers, formatting, unit tests, Windows client build and backend container build on every PR.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-005, ST-007, ST-013
- ⛓️ **Blocked By:** ST-001

**Acceptance Criteria:**
- [ ] GIVEN a PR, WHEN CI runs, THEN lint, analyzers, unit tests, Windows build and backend container build must pass before merge
- [ ] `main` branch-protected with required checks; conventional-commit lint enabled
- [ ] README documents local setup in ≤ 10 steps for client and backend

**Agent brief**
- Read: Guide §2, §5
- Write: `/.github/workflows/*`, `/client/*.sln`, `/backend/*`, `/web/*` skeletons, `/README.md`, `.editorconfig`
- Verify: green CI on a PR touching each of client, backend, web
---

---
### **ST-003 · Define shared session schema and event contracts**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-12.

**Description:**
`session.v1.json`: events, frames (`redaction_pending`, `ocr_text`, `masked_regions`, `sensitive_context`), transcript segments, draft note; generated C# and TS types in CI.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-006, ST-020, ST-060, ST-074
- ⛓️ **Blocked By:** ST-001

**Acceptance Criteria:**
- [ ] Schema validates fixtures; codegen produces C# (`ScreenTrail.Shared`) and TS (`/web/src/generated`) in CI
- [ ] Every event/frame carries monotonic `ts_ms`; frames carry `redaction_pending`, `redacted_at`, `masked_regions[]`, `sensitive_context`
- [ ] Transcript segments carry `speaker` (`tech`; `end_user` reserved); draft steps carry `confidence`, `frame_refs[]`

**Agent brief**
- Read: Guide §3 (INV-1, INV-2), Spec §5 S3 (fields the Review needs)
- Write: `/shared/schema/session.v1.json`, codegen config, `/client/ScreenTrail.Shared/Generated`, `/web/src/generated`
- Verify: `npm run codegen && dotnet build`; schema tests in `ScreenTrail.Tests/Schema`
---

---
### **ST-004 · Client process architecture: capture service + UI + authenticated IPC**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-12.

**Description:**
Per-user background capture service and separate WPF UI process connected by a named pipe with per-session tokens; UI can crash and restart without losing a recording.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-012, ST-020, ST-070
- ⛓️ **Blocked By:** ST-001

**Acceptance Criteria:**
- [ ] GIVEN a recording session, WHEN the UI process is killed, THEN capture continues and the restarted UI reattaches within 2 s
- [ ] GIVEN an unsigned process connects, WHEN it sends `start`, THEN it is rejected and audit-logged
- [ ] IPC contract versioned and documented; round-trip < 10 ms
- [ ] Service starts at login; UI on demand or at login per settings

**Agent brief**
- Read: Guide §5 (IPC), INV-4
- Write: `/client/ScreenTrail.Service/Host/*`, `/client/ScreenTrail.Shared/Ipc/*`, `/client/ScreenTrail.UI/Ipc/*`, `/docs/ipc-contract.md`
- Verify: `ScreenTrail.Tests/Ipc/*` (auth rejection, reattach), manual kill/restart demo
---

---
### **ST-005 · Encrypted local store with two-stage frame lifecycle**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-12.

**Description:**
SQLite + SQLCipher keyed via DPAPI (user scope). Frames written encrypted with `redaction_pending: true`; the read API used by Review, bundle builder and export returns only redacted frames; cleanup deletes frames still pending after finalize grace.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-020, ST-041, ST-044, ST-045, ST-064
- ⛓️ **Blocked By:** ST-002

**Acceptance Criteria:**
- [ ] GIVEN a saved session, WHEN the DB is opened outside the app, THEN contents are ciphertext; a different Windows user cannot decrypt a copied DB
- [ ] GIVEN a frame with `redaction_pending: true`, WHEN Review/bundle/export query frames, THEN it is not returned (INV-1)
- [ ] GIVEN 3 frames still pending after grace at finalize, WHEN cleanup runs, THEN they are deleted and an audit row records the count
- [ ] ≥ 10 frame writes/s without blocking capture; 20-minute session < 40 MB

**Agent brief**
- Read: INV-1, INV-12; Spec §5 S3 banners ("Frames purged")
- Write: `/client/ScreenTrail.Service/Store/*`, `/client/ScreenTrail.Service/Migrations/*.sql`
- Verify: `ScreenTrail.Tests/Store/*` including `PendingFramesNeverReadable` and `DifferentUserCannotDecrypt`
---

---
### **ST-006 · Author hand-crafted fixture bundles (UI and prompt v1)**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 2
- **Status:** Done 2026-09-12. Frames are drawn, not captured (`research/fixtures/README.md`); ST-030 supplies real ones.

**Description:**
Five schema-valid bundles assembled from staged VM screenshots, written transcripts and click lists, plus 20 frames with seeded secrets. Unblocks Review UI and prompt work before the capture engine exists.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-042, ST-061, ST-074
- ⛓️ **Blocked By:** ST-003

**Acceptance Criteria:**
- [ ] 5 bundles validate and load in Review with no backend
- [ ] Fixtures include RDP and ScreenConnect chrome, one error dialog, one login prompt
- [ ] 20 labeled secret frames in `/research/fixtures/redaction-seed/`

**Agent brief**
- Read: ST-003 schema; Spec §5 S3
- Write: `/research/fixtures/handcrafted/*`, `/research/fixtures/redaction-seed/*`, `/research/fixtures/README.md`
- Verify: `pytest research/tests/test_fixtures.py`
---

---
### **ST-007 · Provision cloud infrastructure and environments (IaC)**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** **Partial 2026-11-01: a host-agnostic deployment is built and smoke-tested; no host is chosen.** `deploy/` runs the API, PostgreSQL and the web admin on any Linux host with Docker, from one HTTPS origin: Caddy (automatic HTTPS) serves the built page with the headers generated from `web/security-headers.ts` and forwards only `/v1` and `/health`, setting `X-Forwarded-For` itself and listed by its fixed address in `ForwardedHeaders:KnownProxies`. Secrets are Docker secret files (`SCREENTRAIL_SECRETS_DIR`, `make-secrets.sh`); every container is non-root, read-only and capability-free; Postgres is on an internal network with no host port; the API connects as a rows-only role; migrations are an explicit one-shot `migrate` service (`--migrate`); images are pinned by digest. `deploy/smoke.sh` builds and checks the whole stack in the Backend job of CI. The guide is `docs/dev/deploy.md`. **Still open, needing the owner:** the host and the name, the mail provider, and the ticket's cloud half (Terraform, managed Postgres, a KMS, the release-feed bucket, staging and a deploy with manual approval, the cost estimate). No longer blocks ST-008 (Part D, D-2). When the cloud is chosen, add its platform addresses that sit in public ranges (metadata, DNS, health probes) to `PublicNetwork.NotPublicV4`, so provider calls cannot reach them. **2026-11-29:** the kit gained what needs no host: `deploy/backup.sh` (one `pg_dump` on a schedule, readable by its owner only, read back before it is kept), `deploy/restore-check.sh` (the newest dump restored into a scratch database, checked and removed) and `deploy/health-check.sh` (the health address, the containers and the newest backup's age, with the owner's alert command run when the result changes), all three run by `deploy/smoke.sh` in CI. Where copies go off the host, the schedule and how an alert is sent are the owner's.

**Description:**
Terraform for staging/production: API hosting, managed Postgres, KMS, secrets manager, TLS, release-feed bucket. No object storage for frames (INV-7).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-008, ST-113
- ⛓️ **Blocked By:** ST-002

**Acceptance Criteria:**
- [ ] `terraform apply` on a clean account yields a staging health endpoint over HTTPS
- [ ] Production deploy requires manual approval in CI
- [ ] Cost estimate documented; target < $150/month at pilot scale

**Agent brief**
- Read: INV-7
- Write: `/infra/**`, `/.github/workflows/deploy.yml`, `/docs/infra.md`
- Verify: plan/apply logs in PR; health check URL
---

---
### **ST-008 · Backend API scaffold with auth and Postgres**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** **Done 2026-09-18 (#63).** EF model and migrations for all six tables, JWT device tokens pinned to HS256 with no default signing key, `GET /v1/me`, and a summarization endpoint that exists so INV-7 can be tested against it. 20 tests. Runs on local Docker Postgres; ST-007 remains a deployment gate (Part D, D-2). Since the 2026-10-12 review (T-183) the host refuses to start without a signing key of at least 32 bytes, where before it started and failed at the first token.

**Description:**
ASP.NET Core minimal API; Postgres via EF Core for tenants/users/devices/integrations/policies/metrics; JWT tenant and device tokens; never persists raw captures.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-009, ST-010, ST-047, ST-063, ST-090, ST-098
- ⛓️ **Blocked By:** ST-002 (ST-007 is a deployment gate, not a build dependency: runs locally on Docker Postgres until then; Part D, D-2)

**Acceptance Criteria:**
- [ ] GIVEN a valid device token, WHEN `GET /v1/me`, THEN tenant/user/device info; invalid → 401
- [ ] Migrations for tenants, users, devices, integrations, policies, session_metrics
- [ ] Test asserts DB/storage size unchanged after a summarization request (INV-7)

**Agent brief**
- Read: INV-7, INV-10
- Write: `/backend/src/**`, `/backend/migrations/**`, `/backend/tests/**`
- Verify: `dotnet test backend`; OpenAPI served at `/swagger`
---

---
### **ST-009 · Encrypted integration-credential vault**
- **Epic/Feature:** INFRA
- **Priority:** High
- **Estimate:** 3
- **Status:** **Done 2026-09-25.** Envelope encryption with AES-GCM at both layers: a per-row data key seals the secret, the deployment's master key (`Vault:MasterKey`, configuration standing where a KMS key will stand once there is a cloud) seals the data key. `PUT`/`GET`/`DELETE /v1/integrations[/{provider}]`; the list shows the last four characters and nothing over HTTP ever returns a credential; provider workers read through `IIntegrationVault`. Rotation is a rewrap (`--rotate-vault-keys`), documented in `docs/security/key-rotation.md` and exercised by `KeyRotationTests`. Without a master key the service starts and refuses to store with `501 not_configured`. Any device of the tenant may manage credentials until ST-010 brings roles. **Owner-only since 2026-11-15** (security review, owner decision): only the tenant's owner stores, replaces or removes a credential, from the web admin (`/v1/admin/integrations/{provider}`), only for `connectwise` and `hudu`, with the secret, site and body capped; a device's store or remove answers `403 owner_only`. Each sealed secret is bound to its row (tenant, provider, site host); legacy rows are upgraded at startup (`docs/security/key-rotation.md`). Credential and mapping changes are recorded (`integration_changes`) and shown to the owner. Since the security check of 2026-10-14, a plainly internal site (localhost, a private or loopback IP) is refused with `400 private_site_url`, and ConnectWise and Hudu calls connect only to public addresses, follow no redirects and use no proxy.

**Description:**
Envelope encryption (KMS key + per-record data key) for PSA/doc credentials; readable only by provider workers; masked in API responses.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-091, ST-095
- ⛓️ **Blocked By:** ST-008

**Acceptance Criteria:**
- [ ] Stored credential rows are ciphertext
- [ ] `GET /v1/integrations` returns last-4 masked values only
- [ ] Rotation procedure documented and exercised once

**Agent brief**
- Read: ST-008 data model
- Write: `/backend/src/Vault/*`, `/docs/security/key-rotation.md`
- Verify: `backend/tests/Vault/*`
---

---
### **ST-010 · Tenant signup, technician invites, device activation, seats, offboarding**
- **Epic/Feature:** INFRA
- **Priority:** High
- **Estimate:** 5
- **Status:** **Device side done 2026-09-25.** Invites are 72-hour, one-device codes stored hashed (`invites` table), issued by the operator with `--invite <tenant-id | new:Name:seats> <email> [name]` and printed once; no mail provider yet, so the code is handed on (AC1's binding, not its email). `POST /v1/devices/activate` takes the code and a device name, counts a seat per active device and refuses the one past the limit with 409 "Seat limit reached. Ask your ScreenTrail owner for another seat." (AC2), creates the user on first activation, and returns a refresh token (shown once, stored hashed) with an access token; `POST /v1/devices/token` exchanges the refresh token until the device is revoked or the tenant disabled. `--offboard-tenant <id>` deletes every row of the tenant in one transaction and prints the count (AC4's deletion; the receipt email waits for mail). **Client half the same day:** `DeviceSession` in the service: `activate_device` over the pipe, the refresh token under DPAPI (`device.cred`), an access token renewed every fifty minutes and dropped five minutes before expiry, the environment's token as the fallback the M1 runbook uses; a refused refresh means revoked and the standing says so; the days since the backend last answered are counted and past seven is named (AC3: `OfflineGraceKeepsCapturingTests`, the machine never consults the backend). **The card followed:** Settings → This device takes the invite code, sends it with the machine's name, shows the tenant's name or the backend's refusal, and reads the device's standing (activated with whom, days since the backend answered, revoked), S8 step 2 here until the wizard (ST-083) exists. **Owner signup and sign-in followed 2026-10-31 with ST-099** (Google, ADR-0009): the first sign-in of an allowed Google account creates the tenant with its owner, and the owner invites, revokes and sees seats from the web admin; offboarding deletes the owner row too. **Invite-code guessing answered 2026-11-01** (ADR-0009 decision 16, "Guessing invite codes"): the old ten-character code (49.5 bits, drawn with a modulo bias) gave a guesser with 100,000 addresses, or one and a half IPv6 /48s, up to a 12 per cent chance of a hit in one code's 72 hours against 10,000 live invites, since a guess is checked against every tenant's at once. Codes are now 20 characters drawn uniformly from the same 31 (about 99 bits, `XXXXX-XXXXX-XXXXX-XXXXX`), so no lockout is needed and none exists for an attacker to use; old ten-character codes were accepted until they expired, and since 2026-11-04 are refused like any malformed code (decision 23, the owner's call: nothing was deployed). A malformed code gets the same 400 and bytes as an unknown one without a lookup (an empty code used to answer 500), no refusal names a tenant, invite or person, the activation body is capped at 16 KB, and refused codes across all addresses log one content-free warning per window (`ActivationWatch`, 50 in 10 minutes) while refusing nobody. A per-invite lockout behind a split code, a cap across addresses and a delay on failures were weighed and not built. The card takes the new code (an old one is a wrong length), counts its characters, names a look-alike and sends it grouped; no IPC change; both sides read typed codes by one table (`shared/contracts/invite-code.v1.json`). A client built before this (the #224 MSI, the demo branches) refuses a twenty-character code, so client and backend ship from one build. The same change closes a race: two activations with one code could both enrol a device, and two for the last seat could both take it; the invite is now claimed by a conditional update inside a transaction that locks the tenant's row first (`TenantLock`, which offboarding now also takes first), the tenant is read under that lock, and a seat refusal rolls the claim back (`ActivationRaceTests`, and `PostgresActivationRaceTests` on CI's Postgres). **Owed:** the mail provider (ST-007), so invites and the offboarding receipt are still handed on by hand; the owner's decisions 21 and 22 in ADR-0009 (code length, warning threshold).

**Description:**
Owner signup (email/password or Microsoft SSO), invites, device activation by code, seat counting, 7-day offline licence grace, tenant offboarding with full deletion.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-047, ST-083, ST-099, ST-120
- ⛓️ **Blocked By:** ST-008

**Acceptance Criteria:**
- [ ] Invite email with 72 h code; activation binds device to tenant
- [ ] 6th device on a 5-seat tenant is refused: "Seat limit reached. Ask your ScreenTrail owner for another seat."
- [ ] Backend unreachable 7 days → local-only drafts; capture never stops mid-session
- [ ] Offboarding deletes all tenant rows, credentials and metrics within 24 h and emails a receipt

**Agent brief**
- Read: Spec §5 S9 (web copy), Spec §5 S8 step 2
- Write: `/backend/src/Tenancy/*`, `/backend/src/Licensing/*`, client licence check in `/client/ScreenTrail.Service/Licensing/*`
- Verify: `backend/tests/Tenancy/*`, client test `OfflineGraceKeepsCapturing`
---

---
### **ST-011 · Structured logging, crash reporting, PII scrubber**
- **Epic/Feature:** INFRA
- **Priority:** High
- **Estimate:** 2
- **Status:** **Done 2026-09-25.** One scrubbing log sink per process in place of the framework's providers (service, UI, backend): a value under a content-carrying key is `[redacted]`, paths are `[path]`, addresses `[email]`, exceptions written with type, scrubbed message and scrubbed trace (AC1); a source scan fails the build on a log template whose placeholder would carry content. A crash writes a stack-only report (types and frames, never the message) to `%LOCALAPPDATA%\ScreenTrail\crashes\` when `SCREENTRAIL_CRASH_REPORTS=1`, and nothing otherwise (AC2; sending is ST-098's). `SCREENTRAIL_LOG_LEVEL` sets the level, Information by default (AC3). The scrubber is duplicated on the backend by hand, the way the wire contracts are. 2026-10-14 (review 2026-10-12, S-67, S-152): the backend also redacts the framework's `QueryString` and `Uri` values, so a request line or a PSA call no longer carries search text, a tenant's site or a ticket id; the HTTPS redirect's target is redacted too, and the backend now builds each line from its template, so a sensitive value is never written whatever it overlaps or however it is formatted. A request Kestrel refuses is logged without the line or header it quotes. `RequestLoggingTests` pins that in Development and Production and over Kestrel, and that the scrubbing provider is the only sink in both.

**Description:**
Structured logs across service, UI, backend with a scrubber removing paths, window titles, transcript/OCR/note text; opt-in crash reports (stack traces only).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-112
- ⛓️ **Blocked By:** ST-008

**Acceptance Criteria:**
- [ ] Log lines with window title or transcript show `[redacted]` (INV-10)
- [ ] Crash → stack-trace-only report queued if opted in
- [ ] Log level configurable; default INFO

**Agent brief**
- Read: INV-10
- Write: `/client/ScreenTrail.Shared/Logging/*`, `/backend/src/Logging/*`
- Verify: `ScreenTrail.Tests/Logging/ScrubberTests`
---

---
### **ST-012 · Threat model and client hardening**
- **Epic/Feature:** INFRA
- **Priority:** High
- **Estimate:** 3
- **Status:** Done 2026-09-14 (#45).

**Description:**
STRIDE threat model with mitigations: signed binaries, authenticated IPC, no debug endpoints in release, service-binary integrity check, hash-chained audit log.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-114
- ⛓️ **Blocked By:** ST-004

**Acceptance Criteria:**
- [ ] `/docs/security/threat-model.md` with STRIDE table mapped to tickets
- [ ] Release build: no listening TCP ports, no debug flags
- [ ] Modified service binary → UI refuses to connect and alerts

**Agent brief**
- Read: Guide §3 all invariants
- Write: `/docs/security/threat-model.md`, integrity check in `/client/ScreenTrail.UI/Ipc/*`
- Verify: `netstat` proof in PR; `IntegrityCheckTests`
---

---
### **ST-013 · Windows VM end-to-end test harness in CI**
- **Epic/Feature:** INFRA
- **Priority:** High
- **Estimate:** 3
- **Status:** **Partial, 2026-10-28.** The loop harness is built and green on the hosted Windows VM:
  `scripts/windows/e2e/run-e2e.ps1` with the driver `client/ScreenTrail.E2E` runs PostgreSQL, the backend
  (Development, demo PSA, the new Development-only scripted drafting provider), a development device, the
  capture service and the UI, and takes one session from the pill's indicator report to the note on demo
  ticket #48213, checking the stored frames are redacted, the PSA received the masked note, the audit rows
  and a clean shutdown, one PASS or FAIL line per step (`docs/dev/e2e.md`). CI's `End to end (Windows)`
  job is a required check (one of `ci-ok`'s needs) since 2026-11-17; the laptop's input job runs it with
  real hotkeys and clicks, still report-only. Its first runs found three product bugs, fixed with regression tests:
  a queued draft reported as failed and never reaching draft_ready, the "Draft ready" notification's
  missing title, and `SCREENTRAIL_LOG_LEVEL` having no effect on the service. **Still owed:** the golden
  replay with its event-count and redaction-count criteria (needs ST-030's sessions), CPU, RAM and disk per
  run, and the nightly schedule with a team-channel notification. Also owed: a passing laptop run with real
  hotkeys and clicks (its first stopped at setup because a ScreenTrail UI was already running). On `main`
  the CI job failed once, at `20d2471` (run 42524521759, 2026-11-08), at `loop-13 frame-text`: a
  real leak in on-screen redaction, which the harness had caught now and then and #268 fixed (ST-042). It
  has passed on every `main` run that ran it since, and on 2026-11-17 it was made required.

**Description:**
Windows 11 VM job installing the built client, replaying golden sessions through the real service and asserting bundle contents, redaction results and performance budgets. Nightly and on release branches.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-031, ST-115
- ⛓️ **Blocked By:** ST-002, ST-018, ST-030

**Acceptance Criteria:**
- [ ] Golden replay produces a bundle within ±5% event count and exact redaction count
- [ ] Reports CPU/RAM/disk per run
- [ ] Nightly failure notifies the team channel

**Agent brief**
- Read: ST-030 recorder format
- Write: `/tests/e2e/**`, `/.github/workflows/nightly-e2e.yml`
- Verify: nightly run link in PR
---

---
### **ST-018 · Hardware-suite skip gate and required check**
- **Epic/Feature:** INFRA
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** **Done 2026-09-16 (#58), with a follow-up in #61.** The bridge job ran on pushes as well as pull requests and waited for laptop jobs that a merge never creates, so three merge commits went red with nothing wrong in them; it is now pull-requests-only and fails in five minutes rather than thirty-five when a job never starts. Budgets measured, not guessed: hosted 10, laptop-capabilities 4, laptop-input 0. Proved by deliberately skipping a test (the gate failed all three jobs and named it), then removing it and watching them go green. Also fixed three things the laptop's return exposed: its execution policy blocked every step, Windows PowerShell mis-parsed a non-ASCII script, and `dotnet test` rejects the TRX option so the apps are run directly.

**Description:**
Make hardware evidence count. Today 18 of 46 hardware facts always skip on the hosted runner and up to 29 can skip; `dotnet test` exits 0 when everything skips; `hardware-checks` is not in `ci-ok`'s required set; its `paths:` filter omits `Store/**` and `Ipc/**`; and the `NO-DESKTOP` canary misses tests that return from the capability probe before constructing a window. INV-2's only end-to-end proof (`TypingAPasswordRecordsOnlyHowManyKeys`) runs in that optional job.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-013, ST-048 (its Windows evidence), ST-116
- ⛓️ **Blocked By:** ST-002

**Acceptance Criteria:**
- [ ] The Windows test jobs emit a TRX report; a step parses it and fails the job when the skip count exceeds a committed baseline file, and the baseline can only go down
- [ ] `hardware-checks` is required by `ci-ok` whenever a PR touches `client/**` and `HW_RUNNER` is `true`; when `HW_RUNNER` is `false` the PR is labelled `needs-hardware-evidence` and `ci-ok` says so in its summary
- [ ] The `paths:` filter covers `Store/**`, `Ipc/**` and `Privacy/**`
- [ ] The `NO-DESKTOP` canary marks a test as "skipped, no desktop" from inside the capability probe, so early-return tests are counted
- [ ] A deliberately skipping PR (a test attributed to skip) fails CI, and the run log names the test

**Agent brief**
- Read: `docs/review/weaknesses.md` P1-4; `docs/dev/windows-test-loop.md`; `.github/workflows/hardware-checks.yml`, `ci.yml`
- Write: `.github/workflows/*`, `client/ScreenTrail.Tests.Windows/Support/*`, `docs/dev/windows-test-loop.md`
- Verify: one PR that skips on purpose goes red; the baseline PR goes green with the count in the summary
---

## Phase 1: Design & UX (Epic: DESIGN), parallel with Phase 2

---
### **ST-014 · Low-fidelity wireframes for all v1 screens**
- **Epic/Feature:** DESIGN
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Partial. Wireframes and Q1–Q6 done 2026-09-11; the two technician sessions have not happened (needs technicians: owner).

**Description:**
Wireframes for S1–S8 from Spec §5 with annotated flows (happy path, sensitive moment, bad draft, missed start, discard); reviewed with two technicians.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-015, ST-016
- ⛓️ **Blocked By:** None

**Acceptance Criteria:**
- [ ] Wireframes for S1–S8 exported to `/docs/ux/wireframes/`
- [ ] Two technicians complete "accept this note" on the Review wireframe unprompted
- [ ] Open questions in Spec (HUD visibility during screen-share, default note type) answered and written into Spec

**Agent brief**
- Read: Spec §1, §4, §5
- Write: `/docs/ux/wireframes/*`, Spec amendments via PR
- Verify: reviewer notes attached
---

---
### **ST-015 · Hi-fi design and clickable prototype for the Review screen**
- **Epic/Feature:** DESIGN
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-13.

**Description:**
Pixel-level Review (Spec §5 S3) in both themes; clickable prototype covering ≥ 8 states.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-017, ST-074
- ⛓️ **Blocked By:** ST-014

**Acceptance Criteria:**
- [ ] States: low-confidence step, suppressed marker, partial-capture banner, purged-frames banner, offline, draft failed, publish partial failure, published
- [ ] Both themes pass AA contrast
- [ ] Shortcut map matches Spec §5 S3

**Agent brief**
- Read: Spec §2, §3, §5 S3
- Write: `/docs/ux/review-hifi/*`, prototype link in README
- Verify: contrast report attached
---

---
### **ST-016 · Design system tokens and WPF component library**
- **Epic/Feature:** DESIGN
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-12. **Restyled 2026-10-29 (#228)** with no change in behaviour: tokens v0.5.0 (layered neutral surfaces, a Fluent blue accent, Segoe UI Variable, six new state tints held to the same contrast tests) and every control and screen redrawn to a Windows 11 look, rendered by CI in both themes and high contrast. **2026-11-11 (#281):** a Mac test holds every keyed style to its TargetType across the views, and inputs are outlined in a new `border.control` token held to 3:1 (WCAG 1.4.11) with the other control edges (spec v0.5.4). The two dialogs (Shell/ConfirmWindow, Review/ConfirmTypedDialog) did the same job; they are one dialog since spec v0.6.11. **Render harness widened 2026-11-11 (#282):** high contrast is now rendered as Windows Night sky (`hcblack`) and Desert (`hcwhite`) from palettes held to Windows' own theme files rather than the runner's system colours; CI also renders every Settings section at full height, keyboard focus on a button, input, check box and list row, Review, History and Settings at 150%, both typed-confirmation dialogs in all four themes, the expanded pill and the enlarged frame, with an `index.html` in the artifact. **Settings to the Outbox design 2026-11-12 (spec v0.6.3):** a section nav beside one scrolling page and one Save bar for the whole page (owner decision); Save writes each changed section through its own save path and keeps a failing section's changes pending while the others commit (`SettingsPageTests`); the harness renders every section with changes pending and the bar after a failed save, in all four themes; not yet seen on a real screen. Still owed: the owner accepting spec amendment v0.5.0, the brand colour and logo (the blue and the text wordmark are placeholders), and a look on Windows at what no render shows: dropdowns, tool tips, hover and pressed states and a Narrator pass. **2026-11-12:** a Mac ratchet (`ScreenTrail.Tests/Theme/XamlLiteralRatchetTests`) fails when a view gains a literal colour, an off-scale margin or padding, a literal radius or font size, a border over 1 px, or a width or height that a `Layout.*` or `Icon.*` token spells; the 206 literals on main are in a checked-in baseline that only shrinks. Still owed: the owner accepting spec amendment v0.5.0, the brand colour and logo (the blue and the text wordmark are placeholders), and a look on Windows at what no render shows: dropdowns, tool tips, hover and pressed states and a Narrator pass. **2026-11-12 (Outbox inbox rail):** the workspace frame (the rail on `shell.bg` headed by the status chip in the frame's colours, the session pane on `bg.base`, no title band inside the window) and S4's inbox rail are built (spec v0.6.4), with the `layout.rail-width` token, a 3 px `shell.accent` focus ring on the frame, and renders of the rail populated, empty, with no search match, with a Not confirmed session open, at 150%, and of All sessions with Bulk discard held while capturing. **2026-11-12 (spec v0.6.11):** the diagnostics panel, the confirm dialogs and the shortcut sheet are on the Outbox tokens: every question the client asks (Discard, bulk discard, Delete everything, Mark as published, Quit while capturing, a refused tray discard) goes through one dialog whose buttons say what happens, never OK; Remove on an integration asks first, inline on its card; the panel shows its state with a glyph and the Local-only badge; the sheet draws keys as key caps. Rendered in all four themes and at 150%, with the mouse taken off the shell first; awaiting owner review. **2026-11-17 (spec v0.7.1, Settings copy pass):** an integration whose last check failed shows a "Check failed" warning badge instead of "Connected", and Settings' lines no longer repeat Connected, show a policy id or a model file name, and say "Set by your ScreenTrail owner" for every locked setting; awaiting owner review.

**Description:**
Implement Spec §2 tokens as `/shared/design/tokens.json` consumed by WPF resource dictionaries and web CSS variables; base components from Spec §3 with a gallery window.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-070, ST-099
- ⛓️ **Blocked By:** ST-014

**Acceptance Criteria:**
- [ ] Single token source; theme switch requires no per-component changes; high-contrast mapping present
- [ ] Token test asserts every text/background pair ≥ 4.5:1
- [ ] Gallery renders every Spec §3 component in both themes with focus rings

**Agent brief**
- Read: Spec §2, §3, §7
- Write: `/shared/design/tokens.json`, `/client/ScreenTrail.UI/Theme/*`, `/client/ScreenTrail.UI/Controls/*`, `/client/ScreenTrail.UI/Gallery/*`
- Verify: `ScreenTrail.Tests/Theme/ContrastTests`; gallery screenshots both themes
---

---
### **ST-017 · Usability test round 1 (Review flow, 5 technicians)**
- **Epic/Feature:** DESIGN
- **Priority:** High
- **Estimate:** 3
- **Status:** Open. Needs five technicians (owner). Gates M3, not ST-078 (Part D, D-3).

**Description:**
Moderated sessions on the prototype measuring time-to-publish, errors and confusion against Spec §8 metrics.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-078
- ⛓️ **Blocked By:** ST-015

**Acceptance Criteria:**
- [ ] ≥ 4/5 publish a corrected note in < 60 s
- [ ] Findings filed as Spec changes or tickets with owners
- [ ] HUD visibility policy decided and written to Spec §5 S2

**Agent brief**
- Read: Spec §8
- Write: `/docs/ux/usability-round-1.md`, Spec amendments
- Verify: report merged
---

## Phase 2: Capture Engine (Epic: CAPTURE)

---
### **ST-020 · Session state machine**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-12.

**Description:**
`idle → recording[/suppressed] → paused → finalizing → draft_ready|draft_failed`; coordinates hooks/screenshots/STT; persists transitions; streams state over IPC; recovers orphans; enforces 20 s redaction grace at finalize.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-021, ST-022, ST-024, ST-027, ST-029, ST-066, ST-071
- ⛓️ **Blocked By:** ST-003, ST-004, ST-005

**Acceptance Criteria:**
- [ ] `start()` → session row + `recording` within 200 ms with IPC event
- [ ] `pause()` and `suppressed` write no events/frames/transcript (INV-6). Amended 2026-10-14 (ST-027): nothing heard during them is kept, but a segment heard while recording and finished by the model after they began is still written, as a frame staged before a pause is.
- [ ] `stop()` → `finalizing`, waits ≤ 20 s for pending redactions, deletes stragglers, then `draft_ready`/`draft_failed(reason)`. Amended 2026-11-17 (ST-023's correction): a session with nothing in it is discarded instead of drafted, and the machine goes to `idle`.
- [ ] Crash mid-session → recovered as `finalizing` with `partial_capture: true`

**Agent brief**
- Read: INV-4, INV-6; Spec §5 S1/S2 state names
- Write: `/client/ScreenTrail.Service/Session/*`
- Verify: `ScreenTrail.Tests/Session/StateMachineTests` (all transitions, crash recovery)
---

---
### **ST-021 · Windows permission and capability checks**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 2
- **Status:** Done 2026-09-12 (#44 follow-up 2026-09-14).

**Description:**
Verify mic privacy permission, capture ability, hook installation, elevated-window blindness; report with fix hints via IPC.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-072, ST-083
- ⛓️ **Blocked By:** ST-020

**Acceptance Criteria:**
- [ ] Mic privacy off → HUD "Microphone is blocked by Windows privacy settings" with deep link
- [ ] Elevated window focused → HUD "Elevated window: screen not captured"; interval audit-logged
- [ ] Capability report exposed via IPC

**Agent brief**
- Read: Spec §5 S2, §6 capability copy
- Write: `/client/ScreenTrail.Service/Capabilities/*`
- Verify: `CapabilityTests`; manual screenshot of HUD messages
---

---
### **ST-022 · Foreground-window detection service**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-12. Corrected 2026-10-25 (2026-10-12 review, client P2 group c8): elevation is read from the process token's integrity level rather than from failing to open the process, and a window is elevated when its level is above the service's own (High while the service runs at Medium; with UAC off a High window is captured); a level that cannot be read, the window's or the service's, is treated as elevated. WSLg's copy of msrdc is reported as `wslg`. A same-window retitle the change filter holds is offered again once the settle time is up rather than at the next poll. The capturer reads the foreground window and its rectangle inside its lock, just before the copy, and skips a sample while another application's window, topmost or not, lies over the window in front (`WindowCover`, the interim until the grab is of the window itself). The click drain loop survives an unexpected cancellation. `CaptureTargetTests` (any OS); `ForegroundWatcherTests`, `ScreenshotTests` (Windows).

**Description:**
`EVENT_SYSTEM_FOREGROUND` (fallback polling); resolve PID/process/title/class; read active browser tab title via UIA.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-023, ST-040, ST-043, ST-077
- ⛓️ **Blocked By:** ST-020

**Acceptance Criteria:**
- [ ] Focus change → event with correct process and title within 100 ms
- [ ] Chrome/Edge focused → active tab title included
- [ ] Idle CPU < 0.5%; elevated windows degrade gracefully

**Agent brief**
- Read: ST-023 needs (title patterns)
- Write: `/client/ScreenTrail.Service/Detection/ForegroundWatcher.cs`
- Verify: `ForegroundWatcherTests` with synthetic windows
---

---
### **ST-023 · Remote-tool registry, browser patterns and capture-scope policy**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-12. Corrected 2026-10-14 (2026-10-12 review, S-2): File Explorer was an admin tool by process name alone, so the desktop, taskbar and Task View were in scope, and a frame of the desktop held every window on screen. Admin-tool entries can now name window classes (explorer is `CabinetWClass` only), the shell's own surfaces (and any shell window whose class cannot be read) are refused before any match and in "all windows" mode too, and the registry refuses the shell's process as a remote tool. Corrected 2026-10-25 (2026-10-12 review, client P2 group c8): the trigger follows the session machine whoever moves it, so a stop from the tray leaves auto-start armed, a start that did not begin is retried on the next focus, and a stop that fails starts the grace over. The grace runs from when the remote tool loses focus: each auto-stop tick with a remote tool in front starts it over, so a technician working in one window is not stopped, and a session started by hand is kept while the window it was started in is in front and runs out its grace once neither that window nor a remote tool is. A policy change re-decides the window already in front at the next look at the scope. Remote Desktop's RemoteApp windows are matched by process rather than by window class, so a WSLg Linux app is not a remote session, and the registry refuses any pattern that matches arbitrary text. `ScopePolicyTests` (any OS); `AutoSessionScopeTests` including `ASessionInTheToolPastTheGraceKeepsRunning` (Windows). Corrected 2026-11-17 (M1, 2026-11-13): a brief AnyDesk focus started a session, as it should, and it ended as a draft about nothing (a "Draft ready" toast, a row to check, a request to the backend). Starting stays immediate, with the pill from the first moment (INV-4); a session is judged when it ends instead (`EmptySession`). One with no screenshot kept or lost, no transcript segment kept or still owed, no click, typing, shortcut, Enter or marked moment in a captured window, never paused or suppressed, not recovered after a crash, and a captured window in front for under 60 s is discarded rather than drafted: History keeps a quiet discarded row under Earlier, the audit log has its line, nothing is notified, queued or sent, and the log says so in counts and durations. A click outside scope does not count; anything else is kept as before. `EmptySessionTests` (any OS); `ABriefPassThroughTheToolEndsWithNoDraftAndAQuietRowInHistory` (Windows). Since 2026-11-17 (ST-079, spec v0.7.3) the coordinator also counts the remote sessions it sees and does not capture, for the coverage banner's denominator: one per visit (a remote tool in front, a return within the grace being the same visit), kept when no session ran during it, with the first reason (auto-start off, tool switched off, update installing, app not running, last session still finishing). Tool kind, times and the reason word only (INV-10, store migration 0016), purged with raw data (INV-12). A visit under a minute in front is not counted, and a session discarded as empty is marked a pass-through and left out of the captured count. Starting and stopping are unchanged. `RemoteVisitsTests` (any OS); `CoverageCountingTests` (Windows).

**Description:**
JSON registry of remote-tool processes and browser title/URL patterns; auto-start on focus, stop after grace; capture scope default = remote-tool windows + admin-tool allowlist (INV-5); records client versions.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-025, ST-080
- ⛓️ **Blocked By:** ST-022

**Acceptance Criteria:**
- [ ] ScreenConnect window or AVD web tab focused → session starts within 1 s
- [ ] Default scope: switching to Outlook logs clicks but captures no frames; HUD "Not capturing: Outlook"
- [ ] PowerShell (allowlisted) → frames captured
- [ ] Grace 90 s default; registry/allowlist editable and policy-syncable; fixtures for 5 tools + 3 browser patterns; client version logged

**Agent brief**
- Read: INV-5; Spec §5 S2 scope pill, S5 scope copy
- Write: `/client/ScreenTrail.Service/Detection/Registry/*`, `/client/ScreenTrail.Service/Detection/ScopePolicy.cs`, `/shared/registry/remote-tools.json`
- Verify: `RegistryTests`, `ScopePolicyTests`
---

---
### **ST-024 · Low-level mouse/keyboard hooks with event buffer**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-12. Corrected 2026-10-14 (T-33): once the hooks followed the session (#129), every session after the first in a service lifetime recorded no clicks and no typing, because the loop kept the first session's stop signal. Each start is now a fresh run (`RestartablePump`) with its own stop signal and window class, and a start succeeds only when both hooks are in. `HooksComeBackForEverySessionInOneServiceLifetime` (any OS) and `HooksComeBackForTheSecondSession` (laptop).

**Description:**
`WH_MOUSE_LL`/`WH_KEYBOARD_LL` on a dedicated thread; lock-free buffer; clicks record position/button/hwnd; keys record categories only (INV-2).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-025, ST-060
- ⛓️ **Blocked By:** ST-020

**Acceptance Criteria:**
- [ ] Click → `{x,y,button,hwnd,ts_ms}` buffered within 2 ms; callback returns < 1 ms
- [ ] Typing a password stores only `{type:"typing_burst", char_count, ts_ms}`
- [ ] Hooks re-install after sleep/resume and lock/unlock

**Agent brief**
- Read: INV-2
- Write: `/client/ScreenTrail.Service/Input/*`
- Verify: `HookTests` (no character capture assertion), latency log
---

---
### **ST-025 · Screenshot-on-click with debounce and downscale**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-13. **One picture per change (2026-11-23, `LastFrame`):** the owner found one-minute laptop sessions kept 15 to 19 frames and asked for screenshots of the relevant moments only, one per step. A click frame is now skipped when the window looks practically the same as the last frame kept by either path (within 5 bits of the 256-bit scene hash, half the sampler's medium threshold, so a ticked box or a highlighted row still counts), and the scene sampler compares against the last frame kept, click or scene, so a dialog a click photographed is not photographed again. The click is still recorded; marked moments are never skipped; a session's first click is always photographed. Mac: `LastFrameTests`.

**Description:**
On in-scope click: capture active window at native res with per-monitor DPI, debounce 400 ms, cursor marker, downscale ≤ 1600 px JPEG, write encrypted with `redaction_pending: true`.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-026, ST-030, ST-041
- ⛓️ **Blocked By:** ST-023, ST-024

**Acceptance Criteria:**
- [ ] In-scope click → staged frame with cursor marker, correct DPI, `redaction_pending: true`
- [ ] Out-of-scope click → no frame
- [ ] 5 clicks in 400 ms → one frame; 4K capture-to-staged-write < 120 ms; HUD pixels absent

**Agent brief**
- Read: INV-1, INV-5
- Write: `/client/ScreenTrail.Service/Capture/ScreenshotCapturer.cs`
- Verify: `ScreenshotTests`; frame sample in PR
---

---
### **ST-026 · Scene-change frame sampling**
- **Epic/Feature:** CAPTURE
- **Priority:** High
- **Estimate:** 3
- **Status:** Done 2026-09-13. On 2026-10-14 the scope gates for scene frames and mark-moment frames moved from the Windows service into Core (`SceneRecorder`, `ScopedCaptureSources`, beside `SessionRecorder`), and Mac tests now fail if either is removed (2026-10-12 review, T-10). All three frame paths also refuse a decision that names no window, and `ScopeGlueTests` on Windows pins the service glue that hands work to them.

**Description:**
1 fps sampling of the in-scope window; keep frames when perceptual-hash distance exceeds threshold.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-031, ST-060
- ⛓️ **Blocked By:** ST-025

**Acceptance Criteria:**
- [ ] Static screen 60 s → zero frames
- [ ] Error dialog appears → frame within 2 s
- [ ] ≤ 60 scene frames on a 20-minute golden session

**Agent brief**
- Read: ST-025
- Write: `/client/ScreenTrail.Service/Capture/SceneSampler.cs`
- Verify: `SceneSamplerTests` with recorded frame sequences
---

---
### **ST-027 · Local speech-to-text pipeline (whisper.net)**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 8
- **Status:** Partial. The pipeline is complete as of 2026-09-16 (#60): microphone capture, voice-activity detection, the gate, local transcription with hash-checked models, the hallucination filter, and the whole of it wired into the capture service. **AC1 (WER) and AC4 (lag) are unmeasured** and both are one command away: `--transcribe` runs a recording through the real pipeline and prints the transcript and the real-time ratio. They need the owner's ten-minute narration (`research/fixtures/audio/README.md`). The ticket closes when that number exists. Since 2026-10-14 speech is dropped while the window in front may not be photographed. **Not built:** the pill still reads Recording then; an excluded-window suppress hold or a HUD hint needs its own ticket (2026-10-12 review, S-24). **2026-11-05, owner's decision:** a segment still with the model when the service stops is abandoned, not waited for (the stop has a four-second budget and a segment can take ten); it is dropped, never half-kept, and counted in the service log. See ST-112 (#262). **Only voiced stretches go to the model (2026-11-24, `Voicing`):** on the laptop sessions nobody spoke in kept 12 and 19 segments of typing and clicks, each costing whisper about five seconds of a processor. A stretch now goes to the model only if it has a pitch in it, and a segment that only describes a sound ("(keyboard clicking)") is rejected. Measured (`research/eval/voice_gate/RESULTS.md`): typing and clicks 122 segments to none and 665 to 73 model seconds; word error down on every AMI headset (35.1% to 30.4% over the meeting) and unchanged on LibriSpeech (3.8%). Mac: `VoicingTests`, `TranscriptAssemblerTests`.

**Description:**
NAudio mic capture, VAD, local transcription (base/small CPU, larger GPU), timestamped `speaker: "tech"` segments (INV-9); lazy resumable model download.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-028, ST-030, ST-080, ST-123
- ⛓️ **Blocked By:** ST-020

**Acceptance Criteria:**
- [ ] 10-minute narrated test → WER ≤ 15% default model
- [ ] Mic muted/missing → capture continues; HUD "No microphone"
- [ ] Model absent → progress shown, app responsive
- [ ] Lag ≤ 5 s on 4-core laptop

**Agent brief**
- Read: INV-9; Spec §5 S2 mic states, S5 model-size copy
- Write: `/client/ScreenTrail.Service/Speech/*`
- Verify: `SpeechTests` against `/research/fixtures/audio/*`; WER script `research/eval/wer.py`
---

---
### **ST-028 · Transcript-to-timeline alignment**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** **Done 2026-09-13** (`97e7b31`), corrected 2026-09-18 (#62): the status line said Open while all three criteria had been tested since it merged. It had no caller until ST-060, which is what made it look unfinished: `docs/review/weaknesses.md` listed `Core/Timeline` among the namespaces written, tested and called by nothing.

**Description:**
Merge transcript, click, frame and marker events; attach segments to nearest preceding frame within ±8 s else standalone narration.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-030, ST-060, ST-076
- ⛓️ **Blocked By:** ST-027

**Acceptance Criteria:**
- [ ] Click at 12.0 s + segment 10.5–14.2 s → linked
- [ ] No frame within ±8 s → `narration` event
- [ ] Output validates against schema

**Agent brief**
- Read: ST-003
- Write: `/client/ScreenTrail.Service/Timeline/Aligner.cs`
- Verify: `AlignerTests`
---

---
### **ST-029 · Global hotkeys (start / pause / stop / discard / mark moment)**
- **Epic/Feature:** CAPTURE
- **Priority:** High
- **Estimate:** 2
- **Status:** Done 2026-09-13.

**Description:**
Configurable chords per Spec §5 S1 defaults; "mark moment" forces a frame and marker.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-072
- ⛓️ **Blocked By:** ST-020

**Acceptance Criteria:**
- [ ] Pause chord → `paused` and HUD update within 200 ms
- [ ] Conflict → Settings warning with suggested alternative
- [ ] Mark moment stores frame + `marker` regardless of debounce

**Agent brief**
- Read: Spec §5 S1 chords
- Write: `/client/ScreenTrail.Service/Input/Hotkeys.cs`
- Verify: `HotkeyTests`
---

---
### **ST-030 · Dev-mode session recorder and real golden dataset**
- **Epic/Feature:** CAPTURE
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Open. Needs a ScreenConnect trial and a second Windows machine (owner).

**Description:**
Developer flag exporting full bundles from scripted VM scenarios against real RDP and ScreenConnect; produces 10 golden sessions and ≥ 50 labeled redaction frames.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-013, ST-042, ST-062
- ⛓️ **Blocked By:** ST-025, ST-027, ST-028

**Acceptance Criteria:**
- [ ] 10 golden bundles across RDP and ScreenConnect, 5 fix types
- [ ] ≥ 50 corpus frames with labeled secret boxes
- [ ] Recorder compiled out of release builds

**Agent brief**
- Read: ST-006 layout
- Write: `/client/ScreenTrail.Service/Dev/Recorder.cs` (DEBUG only), `/research/fixtures/golden/*`, `/research/fixtures/redaction-corpus/*`
- Verify: `pytest research/tests/test_golden.py`
---

---
### **ST-031 · Performance budget and idle behavior**
- **Epic/Feature:** CAPTURE
- **Priority:** High
- **Estimate:** 3
- **Status:** **Partial, 2026-10-29.** The budgets are measured on the laptop in `hardware-checks` and written to the job summary (`docs/dev/performance.md`): idle CPU for the service and the UI, a ceiling on the idle service's wakeups, recording CPU and disk are enforced there, and memory is reported. The idle service woke 129 times a second and used 2.5% of a core with no session; six loops now wait for an event instead (`SessionLoop`), and laptop run 40626688381 measures 17 wakeups a second (14 to 17 across four runs) and 0.41% of one core. Recording without speech is 4.7% of one core, a stored frame 70 KB, and the speech model's idle unload gives back all 150 MB it took. **AC2 is built (2026-10-29, `CaptureThrottle`):** while a session is under way the service reads its own processor time once a second against 15% of a four-core machine (`CpuBudget`: 60% of one core on a bigger machine, 15% of a smaller one). Ten seconds over and capture gives up one step, and one more after each further ten: the scene sampler looks every other tick, then every fourth, then OCR reads one frame at a time instead of two while the session records, then the sampler stops looking so OCR reads only click and marked-moment frames. Thirty seconds under 80% of the budget and it takes one step back; the session ending, or a new session the loop has not seen, puts it back to full. The input hooks and speech are never throttled, click screenshots are never paused or skipped (from the third step they are read one at a time with the rest), finalize is never slowed, and every frame taken is redacted exactly as before (INV-1). The laptop recording measurement fails if the throttle moves during it. The Mac suite proves it on a fake clock; seeing it trip on a real overload is an owner step on the laptop (`docs/dev/performance.md`). **Idle cost no longer follows the desktop (2026-11-01):** the laptop's idle figure swung between 17 and 52 wakeups a second on the same code, because both idle WinEvent hooks heard every thread on the desktop. The name-change hook now follows the foreground window's thread (`ForegroundNameHook`), and the focus hook is in only while a session is under way or a hold is kept (`FocusInterest`). `ServiceCostTests.WithNoSessionABusyDesktopDoesNotWakeTheService` and `IdleHookTests` hold each watcher's pump under 10 a second with a printing console in front and a window behind renaming itself, on the hosted runner too. The laptop confirmed it on the pull request's final head (#252, hardware-checks run 41363089926): 21.9 wakeups a second at a quiet idle and 23.2 on the busy desktop against the ceiling of 40, the watcher pumps at 2.4 and 0.0 a second at most. **The name hook's refusals are shown (2026-11-04, contract v8):** "What's being captured right now?" and its copied text carry the watcher's count as "Hook fallbacks", unknown before the watcher starts (`NameHookRefusalsTests` on Windows, `IpcServerTests` on the Mac). **Over budget while narrating (M1, 2026-11-13; measured 2026-11-17, PR #334):** M1 saw the capture service at about 25% of the laptop during a six-minute narrated AnyDesk session. The budget arithmetic: 60% of one core is 7.5% of this 8-logical-processor laptop (15% of a four-core machine, as the description puts it), so 25% of the machine is about 200% of one core. The units did not match: the 4.7% recorded above for recording without speech is of one core, 0.6% of the machine, so it never said the narrated session would fit. The 25% was most likely one of the throttle's one-second readings (two whisper threads busy are 25% of eight processors); a session's mean is lower. Laptop run 44014246194 found speech about 80% of a narrated session's processor time, because whisper.cpp encodes a full 30-second window for every segment (5.3 to 7.1 s of processor a segment whatever its length), and OCR at twice the size most of the rest; and its recording measurement had been running on a 420x220 window. Fixed (run 44027063937): whisper runs on one thread (a 10-second segment took 6.7 s of processor on two, 5.2 s on one); the demo publishes Release; the recording measurement fills the screen (now 12.9% of one core without speech, 1.6% of the machine); and a narrated recording is enforced under 120% of one core (15% of the machine). Narrated, the composed service went from 105.2% of one core (13.1% of the machine, one-second peak 33.8%) to 95.9% (12.0%, peak 20.9%). It still trips the throttle: 37 of 45 one-second readings over budget, and acting, the throttle stepped from Full to OcrOneAtATime inside 51 s. A segment-sized encoder context (`AudioContext`, 512 or 1024 positions instead of 1500) is built and switched off: set `SCREENTRAIL_SPEECH_SIZED_CONTEXT=1` to turn it on. It cuts speech to 2.2 s of processor a segment and a narrated session to 42.1% of one core (5.3% of the machine, 13 of 45 readings over, the throttle never moving), with word error unchanged on synthetic speech (1.1% both ways over 270 words, three voices) and no extra memory (147 MB loaded against 149 MB). Whether it stays unchanged on real speech is for ST-027's recorded narration, and the owner decides the default after that. The throttle's accounting is unchanged. Still owed: AC1 (the 30-minute golden replay needs ST-030), the laptop sighting of AC2, AC3 (the nightly harness), and whole-process memory with somebody speaking (`scripts/windows/measure-idle.ps1`, by hand). Live CPU and memory in "What's being captured" are built (2026-11-21, below). **2026-11-19 (the sized context on real speech):** `research/eval/real_speech/measure.py` runs the service's own pipeline over public recordings with the context full and sized (`research/eval/real_speech/RESULTS.md`; a Mac in a Linux container, not the laptop). A meeting's main speaker goes from 14.5% word error to 14.9% and read-aloud speech from 3.8% to 4.5%, but the meeting's other three speakers go from 49.3% to 65.8%: nearly all of it inserted words, repeated sentences and quiet stretches that the full window calls blank. The switch stays off as built; the default is still the owner's, ST-027's recording is still owed, and narration still trips the throttle. **2026-11-21 (the scene floor, #232):** the deepest level no longer stops the scene sampler, which had left M1's narrated session without scene frames for long stretches. It looks every thirtieth tick (30 s by default, never more often than every fourth: `CaptureThrottleOptions.FloorLookEvery`) and keeps a look only if the screen changed, under the sampler's usual threshold. Bounded: two looks and at most two frames a minute, about 1.4 s of processor at worst on the laptop's per-stage figures, 2.3% of one core and under 4% of the budget, inside the 20% of headroom recovery waits for; the hysteresis is unchanged, and every floor frame is staged waiting for redaction (INV-1). Only `Core/Perf` changed, so the spare laptop's evidence was not needed; a 15-second look with a one-minute frame gap would be better and needs the sampler changed (`docs/dev/performance.md`). `ThrottledSamplingTests` and `CaptureThrottleTests` prove it on a fake clock; the laptop sighting of a narrated session keeping its floor frames is still owed. **2026-11-21 (live figures, contract v15):** "What's being captured right now?" showed CPU as 0.0% on every answer (the service hard-coded it) and was read once when opened. It now shows the service's real share of this PC (Task Manager's units; while a session records, the reading the throttle last acted on, through `ProcessorShareGauge`; between sessions, the share since the panel last asked, so the idle service gains no timer), "measuring" before there is a reading, the working set in MB, and asks again every two seconds while open. When the throttle has stepped down, a Capture row under Scope says so in plain words ("Taking fewer screenshots between clicks to keep your PC responsive"). `ProcessorShareGaugeTests` and `DiagnosticsPanelLiveFiguresTests` on the Mac; seeing the figures beside Task Manager during a real session is a laptop step (`docs/dev/performance.md`). **2026-11-22 (one decode per frame):** the redaction worker decodes each frame once (`IFrameDecoder`, WIC at the captured size) and the recogniser and the masker share it: a frame read as captured is the decoded picture itself, a frame read larger is scaled from the decoded pixels by the same cubic transform, and the masker paints those pixels in place. The decoded frame is held only while its frame is redacted and let go of before the store write on every path; the queue still holds the JPEG (ADR-0006, amended). Saving estimated at 8 to 15 ms a full HD frame (the GDI+ decode inside the mask stage's 34.9 ms in run 44027063937; 8.2 ms on the hosted runner) and lower peak memory at 4K; `SharedDecodeRedactionTests` prove the lifetime and INV-1 on the Mac, `SharedDecodeTests` that the engine reads the same pixels (no channel value differed on the hosted runner) and words and that the paint is in place. The laptop's breakdown measures the saving. **Speech is left out of the throttle's reading (2026-11-23, `CaptureWorkTime`; chosen under the owner's rule to take the friendliest option, for the owner to confirm in review):** AC2 says sampling and OCR degrade before hooks and STT, and they did, but for speech's cost: whisper's one busy thread is 12.5% of the laptop against a 7.5% budget, so every narrated session walked capture down to clicks only within a minute and screenshots were given up for nothing (laptop, 2026-11-22). The recogniser now times each segment (`SpeechTime`, counted as it goes) and the throttle weighs the service's processor time without it; the panel still shows the whole service, and the laptop's narrated recording measurement still holds the whole service under 120% of one core. Mac: `CaptureWorkTimeTests.ANarratedSessionNoLongerWalksCaptureDown`.

**Description:**
Budgets: idle CPU < 1%, recording CPU < 15% (4-core), RAM < 600 MB with STT, disk < 40 MB per 20 min; self-throttle sampling/OCR first; live figures in "What's being captured".

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116
- ⛓️ **Blocked By:** ST-013, ST-026, ST-027, ST-041

**Acceptance Criteria:**
- [ ] 30-minute golden replay on reference laptop holds all budgets
- [ ] CPU over budget 10 s → sampling and OCR degrade before hooks/STT
- [ ] Nightly harness asserts budgets

**Agent brief**
- Read: Spec §5 S1 diagnostics panel
- Write: `/client/ScreenTrail.Service/Perf/*`, e2e budget assertions
- Verify: nightly run report
---

## Phase 3: Privacy & Redaction (Epic: PRIVACY)

---
### **ST-040 · Password-field suppression via UI Automation**
- **Epic/Feature:** PRIVACY
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-14 (#22).

**Description:**
On UIA focus change read `IsPassword` (fallback `EM_GETPASSWORDCHAR`); enter `suppressed`, drop frames/typing, notify HUD, audit interval (INV-6).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-045, ST-072, ST-115
- ⛓️ **Blocked By:** ST-022

**Acceptance Criteria:**
- [ ] Local password field focused → zero frames and typing events stored
- [ ] Focus leaves → capture resumes on next click
- [ ] Intervals audit-logged

**Agent brief**
- Read: INV-6; Spec §5 S2 "Paused: sensitive field"
- Write: `/client/ScreenTrail.Service/Privacy/PasswordFieldGuard.cs`
- Verify: `PasswordFieldGuardTests` against a WPF test app with a PasswordBox
---

---
### **ST-041 · OCR and redaction worker (staged → redacted frames)**
- **Epic/Feature:** PRIVACY
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-13. Fixed 2026-11-21 (STATUS §6, #251's gap): a frame the worker cannot write or count (a full disk, a failed write) and frames still waiting when Windows closes the service are now counted in `frames_purged_unredacted` exactly once (held per session in `PendingFrames` until the store takes the count, written at the stop by `RecordUnwrittenAsync`, at finalize, or on the next failure). Not asserted on Windows: `StopTimeTests` stops the real host with a frame waiting but does not check the count.

**Description:**
Background worker pulls `redaction_pending` frames, runs OCR (Tesseract .NET) for text + boxes, applies login-screen heuristic, hands to pattern engine, flips flag; bounded concurrency; backlog depth exposed via IPC.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-031, ST-042, ST-060
- ⛓️ **Blocked By:** ST-005, ST-025

**Acceptance Criteria:**
- [ ] 1080p settings dialog → ≥ 90% labels recognized; frame becomes readable by Review
- [ ] Remote-canvas login prompt → `sensitive_context` and 10 s suppression
- [ ] 200 staged frames → median < 700 ms/frame; backlog depth reported every second
- [ ] Per-session isolation test passes

**Agent brief**
- Read: INV-1; Spec §5 S1 "redaction backlog" field
- Write: `/client/ScreenTrail.Service/Privacy/RedactionWorker.cs`, `/client/ScreenTrail.Service/Privacy/Ocr/*`
- Verify: `RedactionWorkerTests`, isolation test
---

---
### **ST-042 · Pattern-based redaction engine (regex + OCR mask + transcript scrub)**
- **Epic/Feature:** PRIVACY
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Partial. Engine and unit tests merged 2026-09-12. The ≥ 98% recall / ≤ 2% false-positive gate needs ST-030's labelled frames and closes in Phase C (Part D, D-1). **2026-11-09 (#268), a real leak found by the loop harness (ST-013) and fixed:** Windows OCR sometimes reads one on-screen token as several words, and only the words a match touched were masked, so a piece of a password stayed in the stored text and unpainted in the stored frame (INV-1). A match now takes every word on its row that is closer than a space (`OcrPage`; `RedactionEngine.TokenGap`, 0.35 of the row's height), and a match with a password cue masks every row it touches, the cue included, keeping only the words wholly left of the cue (the owner's decision, 2026-11-09). `OcrSplitSecretTests` (Windows tests) renders 1,000 secrets at each of four sizes on every run and requires none left showing in the text or the frame. **2026-11-11 (#275):** a secret that wraps onto the next row is masked on both, the rules are held at 125% and 150% display scaling and through a scaled, lossy viewer, and #269's two fixes (a row of zero-height boxes, a very tall box beside a row) landed here; #269 was closed. **2026-11-11 (#278):** recall was measured stage by stage and almost all of the loss was OCR not reading the text, not the rules. Frames are now read at up to twice their size within a pixel budget, with rules for misread key prefixes, random-looking runs and "pass" without its colon. On the hosted runner's synthetic pages, secrets masked whole went from 73.3% to 97.2% at display scales (1,166 of 1,200) and from 52.1% to 82.9% through the viewer (1,990 of 2,400), with floors held in CI; a dense full HD frame takes 725 ms at 1x and 1,465 ms at 2x on the laptop. Still not covered: a run with no cue and one class of character (hex, base32, capitals with digits), a mirrored layout with the value before a Latin label, and a split between a quarter and 0.35 of a row's height at 125% (`docs/security/data-flow.md`). **2026-11-24 (a cue whose value was not read):** through the viewer most of what was lost was the engine reading a credential cue and returning no word for its value ("token:" and nothing, "--key" and nothing over a wrapped key's first row, or a scrap such as "BeF2"). Such a cue now has the place after it on its row masked, up to the next word read or 40 row heights, and a next word that looks like a piece of a secret with it (`RedactionEngine.UnreadValueSlots`, `OcrUnreadValueTests`); from the same readings on the hosted runner (run 45551439527) secrets masked whole through the viewer went from 1,990 to 2,220 of 2,400 (82.9% to 92.5%) and at display scales to 1,196 of 1,200 (99.7%), with the floors raised to match. Then a card after a card cue read with a character wrong ("47a6 0407 ...", "... 9407 8463") is masked without the checksum (`MisreadRules.CardCue`, `CardCueTests`). The corpus gate still needs ST-030. **2026-11-25, over-masking on a screen of names (owner report):** a macOS Settings sidebar seen through a remote session was masked nearly whole. The key cue is now a whole word, or a camelCase name's end, saying key, token or secret; a password match more than a row under its cue is dropped; a password masks only its column of each row (cut at 4 row heights, the cue's row kept masked rightward); the wrap pass does not join into the run under another pane (4 row heights away); the slot after an unread value follows a label only. `SettingsScreenMaskingTests` holds it; see docs/security/data-flow.md.

**Description:**
Pattern library (SSN, Luhn cards, API keys, password pairs, optional emails) masks matching boxes in stored frames and scrubs OCR/transcript text; tenant-custom regex.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-060, ST-081, ST-115
- ⛓️ **Blocked By:** ST-006, ST-030, ST-041

**Acceptance Criteria:**
- [ ] Luhn-valid 16-digit → masked; OCR text `[CARD]`
- [ ] Transcript "the password is Winter2026" → `[REDACTED]`
- [ ] Real corpus: ≥ 98% recall, ≤ 2% false-positive masks
- [ ] Custom regex per tenant, policy-syncable

**Agent brief**
- Read: INV-1; Spec §5 S6 pattern toggles
- Write: `/client/ScreenTrail.Service/Privacy/Patterns/*`
- Verify: `pytest research/eval/redaction_recall.py` gate in CI; `PatternEngineTests`
---

---
### **ST-043 · App/window exclusion list**
- **Epic/Feature:** PRIVACY
- **Priority:** High
- **Estimate:** 2
- **Status:** Done 2026-09-13.

**Description:**
Processes/title substrings/URL fragments that trigger `suppressed`; defaults for password managers and banking; policy-syncable.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-081, ST-115
- ⛓️ **Blocked By:** ST-022

**Acceptance Criteria:**
- [ ] `1Password.exe` focused → no frames; HUD "Paused: excluded app"
- [ ] Tab title containing "bank" → suppression
- [ ] ≥ 10 password managers in defaults

**Agent brief**
- Read: Spec §5 S6 "Excluded apps"
- Write: `/client/ScreenTrail.Service/Privacy/ExclusionList.cs`, `/shared/registry/exclusions-default.json`
- Verify: `ExclusionListTests`
---

---
### **ST-044 · Retention purge job**
- **Epic/Feature:** PRIVACY
- **Priority:** High
- **Estimate:** 2
- **Status:** Done 2026-09-12. **Delete everything fixed 2026-10-14** (2026-10-12 review, S-16 and T-57): it had been leaving the device's refresh token (`device.cred`), the settings, the cached policy, the UI's preferences and the crash reports, so the device restarted still activated. It now empties the data directory except the downloaded speech models and a folder the program itself runs from, removes the key and then the refresh token before anything else, and the running service forgets its tokens at once so a renewal in flight cannot write one back. The tests name the files the producers write rather than reading the eraser's own list.

**Description:**
Delete raw frames/OCR/transcripts/outbox older than retention (default 7 d); keep note text and audit; "Delete everything now" also removes tokens (INV-12).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-081
- ⛓️ **Blocked By:** ST-005

**Acceptance Criteria:**
- [ ] Session older than retention → raw rows deleted, DB vacuumed
- [ ] Retention 1 day → after 25 h raw gone, note remains
- [ ] Delete everything wipes data and tokens

**Agent brief**
- Read: INV-12; Spec §5 S6 retention copy
- Write: `/client/ScreenTrail.Service/Store/RetentionJob.cs`
- Verify: `RetentionJobTests` with clock injection
---

---
### **ST-045 · Capture audit log**
- **Epic/Feature:** PRIVACY
- **Priority:** High
- **Estimate:** 3
- **Status:** Done 2026-09-15 (#47). 2026-10-14: the export is written to a file in one verified pass and only its place and verdict cross the pipe, which it had outgrown (2026-10-12 review, E-2).

**Description:**
Append-only hash-chained log of captured/suppressed/redacted/purged/sent/published events; export JSON/CSV without content.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-079, ST-114
- ⛓️ **Blocked By:** ST-005, ST-040

**Acceptance Criteria:**
- [ ] Completed session log lists frames captured, purged-unredacted, suppressed intervals, redactions by type, bytes sent, destinations
- [ ] Export contains no OCR/transcript
- [ ] Hash chain verifies

**Agent brief**
- Read: INV-10; Spec §5 S4 export
- Write: `/client/ScreenTrail.Service/Audit/*`
- Verify: `AuditLogTests` (chain tamper detection)
---

---
### **ST-046 · Local-only mode switch and data-egress guard**
- **Epic/Feature:** PRIVACY
- **Priority:** High
- **Estimate:** 3
- **Status:** Done 2026-09-13. Since the 2026-10-12 review the deployment's egress shape is `EgressSettings.ForBackend` (the backend host on the backend and publish lists both), and `LocalOnlyEgressTests` holds every draft and metric in under local-only on that shape while a publish still goes out.

**Description:**
Global/admin-enforceable setting routing summarization on-device and blocking all egress except user-initiated publish, via HTTP allowlist (INV-8).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-065, ST-081, ST-114
- ⛓️ **Blocked By:** ST-005

**Acceptance Criteria:**
- [ ] Local-only on → zero requests to backend/LLM at finalize (network capture)
- [ ] Publish → only PSA/Hudu hosts contacted
- [ ] Shown in tray tooltip and HUD; not disable-able locally when policy-enforced

**Agent brief**
- Read: INV-8, INV-11
- Write: `/client/ScreenTrail.Service/Net/EgressGuard.cs`
- Verify: `EgressGuardTests` with fake HTTP handler
---

---
### **ST-047 · Tenant policy sync (admin-enforced settings)**
- **Epic/Feature:** PRIVACY
- **Priority:** High
- **Estimate:** 3
- **Status:** **Done 2026-09-25, for the fields the model has.** `GET /v1/policy` answers a device with its tenant's latest policy row (retention days, local-only and whether it is locked, capture scope) or the defaults; the operator sets one with `--set-policy <tenant-id> retention=3 local-only=true locked=true all-windows=false` (a new versioned row each time; since 2026-10-31 the owner also sets it from the web admin, ST-099). The service fetches at start and hourly under its own egress purpose, allowed in local-only mode so the policy that turns local-only on can turn it off; the last synced copy (`policy.json`) stands when the backend does not answer (AC2). Applied in place: the egress guard (locked local-only overrides the technician's own, AC1's "field locked" through `CanChangeLocally`), the retention job, the scope policy; every session starts with the policy's version, which the session and the diagnostics carry (AC3). **Not in the model yet:** exclusions, redaction patterns and telemetry as policy fields; the Settings screen showing "Set by your admin" waits for ST-081. **2026-10-14:** the wire shape is `shared/contracts/tenant-policy.v1.json`, tested against the backend's response and the client's reading of it; the client refuses a policy with a field missing or of the wrong type and keeps the last synced one, so a renamed field cannot unlock a locked one (INV-11). Since the 2026-10-12 review the applying is `PolicyApplier` in Core, one apply at a time with the last saved settings kept in memory, and `PolicyApplierTests` drives it from a fetch or a save to a refused request.

**Description:**
Backend policy (retention, Local-only enforce, exclusions, patterns, scope, telemetry) fetched at start and hourly; enforced fields read-only with "Set by your admin" (INV-11).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-081, ST-099, ST-120
- ⛓️ **Blocked By:** ST-008, ST-010

**Acceptance Criteria:**
- [ ] Admin retention 3 d → client retention 3 d, field locked
- [ ] Backend unreachable → last synced policy applied
- [ ] Policy version in every session's audit log

**Agent brief**
- Read: INV-11; Spec §3 Toggle locked variant, §5 S9 Policy page
- Write: `/backend/src/Policy/*`, `/client/ScreenTrail.Service/Policy/*`
- Verify: `PolicySyncTests` both sides
---

---
### **ST-048 · Enforcement fixes from the 2026-09-15 review (P0)**
- **Epic/Feature:** PRIVACY
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** **Done 2026-09-16 (#57).** Five fixes and ADR-0004; 745 Core tests green. Verified on SCREENTRAIL during ST-018's runs: the moving-window assertion passes, the watcher costs 0.000-0.078% of a core with a window moving a hundred times a second (budget 0.5%), and redaction's worst frame fell from 2012 ms to 256-335 ms with the median at 171-173 ms (budget 700 ms). Each fix was also proved to have teeth by removing it.

**Description:**
The review found that the decision classes are right and the places that apply them are not. Five fixes, four of them under ten lines each: (P0-1) a frame the OCR engine reads nothing from is stored as redacted with nothing masked; (P0-3) the HUD hides itself when the UI does not know whether capture is running; (P0-5) the foreground watcher subscribes to an inclusive range of ~20 WinEvent types and publishes background windows as the foreground; (P2-1) the pattern library runs twice per frame; (P0-4) the excluded-app and out-of-scope drops live in the Windows loop layer where no test can reach them.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-060, ST-085 (the HUD it shows must be right), ST-116
- ⛓️ **Blocked By:** none (ST-018 supplies the Windows evidence for P0-5's re-measurement)

**Acceptance Criteria:**
- [ ] P0-1: empty OCR is treated as unreadable and the frame is discarded; "read nothing" and "nothing on screen" are counted separately; a test stages a frame whose recogniser returns no words and asserts it is not stored
- [ ] P0-1 (design): decide and document whether a frame with genuinely no text is kept (the open question from ST-041) in `docs/adr/0001-client-stack.md` findings or a new ADR
- [ ] P0-3: `HudState.For(capture: null, hidden: true)` is visible; hidden takes effect only when the state is known idle; the test covers `null`
- [ ] P0-5: two hooks (`EVENT_SYSTEM_FOREGROUND` and `EVENT_OBJECT_NAMECHANGE`) or an allow-list at the top of `OnWinEvent`; the CPU test measures on a busy desktop (a window redrawing at ≥ 30 fps under the cursor), not an idle one
- [ ] P2-1: the pattern library resolves matches once per frame and `ScrubText` reuses them; `RedactionThroughputTests` asserts against a fixed budget rather than one that self-disarms
- [ ] P0-4: the scope decision loop is lifted into `ScreenTrail.Core` behind an interface (the `IForegroundWatcher` pattern); a store-level test proves recording + excluded scope → exactly one `ClickEvent`, zero typing-derived events, zero frames; deleting the drop lines makes it fail
- [ ] `docs/review/weaknesses.md` marks each finding fixed with the PR number

**Agent brief**
- Read: `docs/review/weaknesses.md` P0-1, P0-3, P0-4, P0-5, P2-1; INV-1, INV-4, INV-5, INV-6
- Write: `client/ScreenTrail.Core/Privacy/RedactionWorker.cs`, `Core/Hud/HudState.cs`, `Service/Detection/WindowsForegroundWatcher.cs`, `Core/Privacy/RedactionEngine.cs`, `Core/Capture/*` (new decision loop), `Service/Capture/ClickCaptureLoop.cs`, `SceneSampleLoop.cs`, tests
- Verify: `dotnet test client/ScreenTrail.sln`; the Windows suite on the laptop with ST-018's gate green
---

---
### **ST-049 · Hardening from the 2026-09-15 review (P1 and scheduled P2)**
- **Epic/Feature:** PRIVACY
- **Priority:** High
- **Estimate:** 5
- **Status:** **Done 2026-09-25.** P1-3, P1-5, P1-8, P1-9 were closed by earlier PRs (#128, #85, docs, #128); P1-7 by #135 (the key reaches SQLCipher as bytes); P2-4 and P2-12 by #136 (rebuild at most daily; `secure_delete` was already on and is now pinned); #137 gave every remaining P2 and P3 item a fix or a dated line in `docs/review/weaknesses.md`; P2-9 closed with #138 (the service paints the blur, `FrameBlurrer` deleted); P2-3 with the thumbnail PR (decode at 320 px, full image only while enlarged, 150 frames measured under 150 MB on Windows). The AC's process-memory scan for the key is the one item not done as written; the source scan in `StoreKeyTests` is its enforceable form.

**Description:**
The P1 findings that are not resolved by wiring the UI (ST-085 closes P1-1, P1-2 and P1-6), plus the P2 items with the best cost-to-fix ratio.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-115, ST-116
- ⛓️ **Blocked By:** ST-048, ST-085

**Acceptance Criteria:**
- [ ] P1-3: a masker fake that mutates, and a test asserting the stored bytes differ from the staged bytes; replacing `masked.Image` with `frame.Image` fails the suite
- [ ] P1-5: the audit chain has a head anchor and a row count (or a signed high-water mark) so truncation from the tail is detected; the row id is part of the hash input; the tamper tests cover tail truncation and renumbering
- [ ] P1-7: the SQLCipher key is passed as bytes (`sqlite3_key` via SQLitePCLRaw), never interpolated into a managed string; a test scans the process for the hex form after open (best effort) and the code has no `PRAGMA key` string
- [ ] P1-8: `docs/security/threat-model.md` T8, T10 and T12 say what the code does (token on disk under a user ACL; egress guard wired in ST-085; any number of authenticated clients with per-peer limits from ST-085)
- [ ] P1-9: `_givenUp` is bounded (size and age) and a tenant pattern that fails to compile is rejected at load with an audit row, not retried forever
- [ ] P2-3: the filmstrip decodes thumbnails at `DecodePixelWidth`, the panel virtualises, and 150 frames stay under 150 MB
- [ ] P2-4: `VACUUM` runs off the capture path (idle, no session, at most daily) and `PRAGMA secure_delete` is on (P2-12)
- [ ] P2-9: blurring keeps the frame's encoding and runs off the UI thread
- [ ] Every remaining P2 and P3 item in `docs/review/weaknesses.md` has either a fix in this PR or a line saying when it is scheduled

**Agent brief**
- Read: `docs/review/weaknesses.md` P1-3, P1-5, P1-7, P1-8, P1-9, P2-3, P2-4, P2-9, P2-12; INV-1, INV-12; T4, T11
- Write: `client/ScreenTrail.Core/Store/*`, `Core/Audit/*`, `Core/Privacy/*`, `UI/Review/Filmstrip*`, `docs/security/threat-model.md`, `docs/review/weaknesses.md`
- Verify: `dotnet test client/ScreenTrail.sln`; the audit tamper tests; a 150-frame session opened in Review on the laptop with memory recorded
---

## Phase 4: Intelligence Layer (Epic: INTEL)

---
### **ST-060 · Session bundle builder**
- **Epic/Feature:** INTEL
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** **Done 2026-09-18 (#62).** 21 tests, including the adversarial store test the ticket names. Four kinds of frame are excluded and each has a test that fails when its filter is deleted: pending, sensitive-context, captured while paused or suppressed, and removed by the technician in Review. `BundlingDrafter` assembles the bundle on every real session and logs its size and token estimate (AC3); the only missing step is a provider to send it to, which is ST-063 and needs the owner's API key.

**Description:**
From redacted frames only, select ≤ 25 informative frames; assemble timeline, OCR, transcript, metadata, style hints; set `ocr_partial` and `frames_purged_unredacted`.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-063, ST-064, ST-065
- ⛓️ **Blocked By:** ST-003, ST-024, ST-026, ST-028, ST-041, ST-042 (engine only; its recall gate is a release gate, Part D, D-1), ST-048

**Acceptance Criteria:**
- [ ] 200 redacted frames → ≤ 25 selected; payload < 4 MB
- [ ] Any `redaction_pending`, `suppressed` or `sensitive_context` frame never included (adversarial store test)
- [ ] Token estimate logged per bundle

**Agent brief**
- Read: INV-1
- Write: `/client/ScreenTrail.Service/Intel/BundleBuilder.cs`
- Verify: `BundleBuilderTests` incl. `NeverIncludesPendingFrames`
---

---
### **ST-061 · Note-generation prompt and output schema (versioned)**
- **Epic/Feature:** INTEL
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-12. 2026-11-13: `note_v2` replaces `note_v1` (kept as the prompt that wrote earlier notes): no em dashes in the prompt or in any field it asks for, and titles as `<symptom>: <cause or fix>`, after the first real run (owner: no unnecessary em dashes).

**Description:**
System prompt and strict JSON output (`problem`, `steps[]{text,confidence,frame_refs}`, `result`, `follow_ups`, `suggested_title`, `suggested_time_minutes`, `kb_candidate`); versioned files; first on fixtures then golden set.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-062, ST-063, ST-065
- ⛓️ **Blocked By:** ST-003, ST-006

**Acceptance Criteria:**
- [ ] 100% fixture outputs validate
- [ ] Screen-only steps → `confidence: low`
- [ ] Adversarial unrelated frame → no invented step

**Agent brief**
- Read: Spec §5 S3 (how fields render), §4 copy voice for note text
- Write: `/research/prompts/note_v2.md` (was `note_v1.md`), `/research/prompts/schema.json`
- Verify: `pytest research/tests/test_prompt_schema.py`
---

---
### **ST-062 · Draft-quality evaluation harness**
- **Epic/Feature:** INTEL
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** **Harness built 2026-09-26, corpus owed** (`research/eval/draft_quality.py`, ten tests). Edit ratio is words changed over words drafted, from the Levenshtein alignment of the steps with case and punctuation folded; word level, because rewriting three words of a twelve-word step is not rewriting the step. A hallucination is a step whose `frame_refs` or `transcript_refs` name something the session does not contain; a step citing nothing is unsupported and counted apart, since narration without a screenshot is ordinary. `--baseline` is AC2's gate: more than 10% worse on edit ratio, or one more invented step, exits 1. Runs over any corpus directory, so **AC1 and AC3 need ST-030's ten labelled sessions with reference notes and rubric scores**, the owner's to record; today it runs over the four handcrafted fixtures, which score themselves and prove the harness rather than the model.

**Description:**
Human rubric (accuracy, completeness, no hallucination, tone) plus automated edit-distance proxy against reference notes; runs on prompt/model changes; regression gate.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-063 (release gate), ST-065
- ⛓️ **Blocked By:** ST-030, ST-061

**Acceptance Criteria:**
- [ ] Golden set has reference notes and rubric scores committed
- [ ] Prompt change → CI reports edit distance and hallucination count; > 10% regression fails
- [ ] Cloud baseline recorded (target mean edit ratio < 25%)

**Agent brief**
- Read: Spec §8 metrics
- Write: `/research/eval/*`, `/research/fixtures/golden/references/*`, CI job
- Verify: harness run output in PR
---

---
### **ST-063 · Summarization endpoint with provider abstraction, fallback and cost cap**
- **Epic/Feature:** INTEL
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** **Done 2026-09-19 (#68), and measured against the real model.** Gemini Flash by default; **Claude added 2026-10-28** as the other provider (`Summarization__Provider=claude`, `claude-opus-5-5` through Anthropic's C# SDK, refusal fallback on, its own cost-cap defaults), built and tested against recorded wire shapes but not yet measured against the real model. Provider abstraction, fallback on an outage only, one repair retry with the reasons, per-tenant daily cost cap checked before the call, and C# post-conditions that refuse an invented frame reference, an unspoken quotation, a leaked credential or a note that reads as an instruction. 85 backend tests. 2026-10-12 review follow-up: a billed answer with nothing usable in it is charged what its usage says, a draft with nulls where the schema has lists is repaired rather than a 500, frame and segment ids are identifiers and counted against the text budget, a provider's retry delay reaches the client as the 503's Retry-After, at most two drafts per device and ten per tenant run at once (429 busy before the body is read), and `shared/contracts/summarize-response.v1.json` pins every answer on both ends. A provider that refuses this deployment's key, account or model is answered not_configured, which the client queues; only an answer that cannot be shown, or a request refused for what was in it, is the 422 the client fails. A repair call that has an outage or is refused for this deployment is answered the same way as a first call that was, so a 429 on the repair queues the session rather than failing it.

  The owner's key arrived on 2026-09-19 and the first live call found four defects no stub could have caught, each now covered by a test that fails when its fix is removed:

  1. **The model name was a constant, and Google had retired it.** `gemini-2.0-flash` answered 404 to every draft. The name is now `Summarization__Model`, defaulting to `gemini-3.6-flash`, and a 404 says which setting to change instead of "this is a bug in ScreenTrail".
  2. **Thinking tokens were not being counted.** Gemini 3.x reasons before it answers, bills that at the output rate, and reports it separately from the answer's own tokens. A one-word question was charged 92 thinking tokens against 1 token of answer, so the daily cost cap was reading a fraction of the real spend.
  3. **The token rates were a retired model's.** $0.075/$0.30 per million against an actual $0.75/$3.75, out by a factor of ten, in the direction that makes a cap useless. Rates are now settings, dated in the README, with the scheduled 2027-01-01 doubling noted.
  4. **Every picture was labelled JPEG** because the Windows client encodes JPEG. The frame now says what it is.

  **AC1 and AC4 are now measured**, on the heaviest bundle a client may send (25 frames, `BundleOptions.MaxFrames`): **12.2 s and $0.0167** end to end through the service. That took a fifth defect to reach: at the provider's default media resolution the same bundle took **39.9 s**, missing the thirty-second budget outright. Sending pictures at `MEDIA_RESOLUTION_LOW` costs a seventh as much and is defensible because the redaction worker's OCR travels beside every frame; the picture is for layout, not for reading.

  `LiveDraftingBudgetTests` is the measurement, kept and re-runnable with `SCREENTRAIL_LIVE_LLM=1`, skipped otherwise. **Sample size is thin:** the owner's key is free tier, capped at 20 requests a day for this model, so the budget figures rest on single-digit successful runs rather than a real percentile. Re-run it on a billed key before the pilot.

  Two things the live run also showed, neither a ScreenTrail defect: `gemini-3.6-flash` answered 503 "experiencing high demand" to roughly a third of calls, which is exactly what ST-064's outbox exists to absorb; and the free tier rate-limits at 5 requests a minute.

**Description:**
`POST /v1/sessions/summarize` behind a provider interface (Gemini Flash default; OpenAI/Anthropic swappable) with fallback provider, schema validation + one repair retry, per-tenant daily cost cap; frames in memory only (INV-7).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-067
- ⛓️ **Blocked By:** ST-008, ST-060, ST-061

**Acceptance Criteria:**
- [x] Valid bundle → schema-valid draft within 30 s p95: 12.2 s on the heaviest bundle, 6.5–7.8 s on the everyday one. Thin sample; see Status.
- [x] Primary 5xx/timeout → fallback used and logged
- [x] Cap exceeded → `cost_cap_reached`; client produces local text-only draft
- [x] Cost stored per request; golden average ≤ $0.10; memory profiler shows frames released: $0.0167 heaviest, $0.0092–$0.0104 everyday. Frames released is asserted structurally rather than by profiler: the service has no field able to hold a bundle.

**Agent brief**
- Read: INV-7; Spec §6 "Cost cap reached" toast
- Write: `/backend/src/Summarize/*`, `/backend/src/Providers/Llm/*`
- Verify: `backend/tests/Summarize/*`, storage-size test, cost report
---

---
### **ST-064 · Offline queue for summarization and publish (outbox)**
- **Epic/Feature:** INTEL
- **Priority:** High
- **Estimate:** 3
- **Status:** **Done 2026-09-18 (#65).** Durable queue in the encrypted store, backoff to an hour, and an `uncertain` state for an attempt whose outcome nobody knows; nothing retries those, and they leave only by asking the provider. 19 tests, and removing the retention deletes fails two of them. The sender is a stub until ST-063 supplies a provider; the queue is real from today, so a draft owed while offline survives a restart.

  **Follow-up left deliberately (2026-09-19):** the Gemini provider now reads Google's own retry hint out of a rate-limit body, where it is the only place the number exists: Google sends no `Retry-After` header. `ProviderError.RetryAfter` carries it and nothing reads it yet. Carrying it to the client means a field on `SummarizeResult`, a `Retry-After` header on the endpoint's 503, and this queue preferring it over its own backoff. That belongs here rather than in ST-063, because this is the only thing that would consume it, and it needs an endpoint test, which needs the LLM provider to be substitutable in DI, since the suite is now forbidden from configuring a real one. Done under ST-063 (2026-10-12 review): the 503 carries `Retry-After` in whole seconds, rounded up and capped at a day, and this queue waits for the later of its own backoff and that time.

  **Changed 2026-10-25 (ST-046 client P2 fixes, 2026-10-12 review):** a retryable item is now failed after a day from when it was queued and at least eight attempts, rather than after eight attempts (about an hour), so a draft owed through an offline afternoon or a spent daily budget is still sent. A send that never left the machine (the device is not enrolled, or drafting is held after a 402 or 501) says so (`SendOutcome.NotSent`) and is not counted as an attempt, so it never fails an item on its own; the store's retention still bounds how long it waits. The drafting hold is timed on the monotonic clock, bounded to a day when set and when read; a `Retry-After` of zero or a date already past means the default hold (UTC midnight for a 402, an hour for a 501), and the refusal that starts the hold already carries it as its retry time. Left as it was for the owner to decide: with no backend configured, the service's router answers a plain retry, so an item queued before the backend was removed is failed after a day and can be retried by hand.

**Description:**
Local outbox with idempotency keys; retry with backoff; "Draft pending: offline" state.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-073
- ⛓️ **Blocked By:** ST-005, ST-060

**Acceptance Criteria:**
- [ ] Network down at finalize → completes on reconnect; user notified
- [ ] Publish timeout after server acceptance → no duplicate note
- [ ] Outbox payloads respect retention

**Agent brief**
- Read: Spec §5 S2 offline pill, §6 offline toast
- Write: `/client/ScreenTrail.Service/Outbox/*`
- Verify: `OutboxTests` with fake network
---

---
### **ST-065 · On-device summarization fallback (text-first Local-only)**
- **Epic/Feature:** INTEL
- **Priority:** High
- **Estimate:** 8
- **Status:** **AC3 done 2026-09-28; the model is owed.** When no drafting request can leave the machine (local-only mode, or no backend configured; the egress guard's own decision is asked), the session is drafted on the device from what it holds (`FallbackDraft`): one low-confidence step per thing said, each pointing at the screenshot the aligner tied it to, or one per screenshot when nothing was said; marked `local` so Review shows its "Drafted on this device only" banner; nothing queued. Every reference names something the session holds, so ST-062's hallucination count is zero by construction. **Owed:** the local text model itself (AC1: a schema-valid draft under 90 s on a 16 GB laptop; AC2: the harness's edit ratio), which needs llama.cpp and a model download and is a decision about size and licence for the owner.

**Description:**
OCR text + transcript + click log → small local text model (Llama 3.2 3B / Phi-3.5-mini via llama.cpp Q4); optional vision when GPU present; flagged lower confidence.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-046, ST-060, ST-061, ST-062

**Acceptance Criteria:**
- [ ] 16 GB laptop, no GPU → schema-valid draft < 90 s
- [ ] Harness reports edit ratio (target < 40%), no hallucinated steps
- [ ] Model load failure → structured transcript + click-list draft with clear message
- [ ] Model download opt-in with size; stored under encrypted app data

**Agent brief**
- Read: INV-8; Spec §5 S3 "Local draft" banner
- Write: `/client/ScreenTrail.Service/Intel/LocalSummarizer/*`, `/research/prompts/note_local_v1.md`
- Verify: harness run on local model; `LocalSummarizerTests`
---

---
### **ST-066 · Suggested time-entry calculation**
- **Epic/Feature:** INTEL
- **Priority:** High
- **Estimate:** 2
- **Status:** Done 2026-09-12.

**Description:**
Active duration minus pauses with tenant rounding (6/15) and minimum increment.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-078
- ⛓️ **Blocked By:** ST-020

**Acceptance Criteria:**
- [ ] 23 active min, 15-min rounding → 30
- [ ] 6 paused min excluded
- [ ] Rounding/minimum configurable per tenant

**Agent brief**
- Read: Spec §5 S3 time entry field
- Write: `/client/ScreenTrail.Service/Intel/TimeEntryCalculator.cs`
- Verify: `TimeEntryCalculatorTests`
---

---
### **ST-067 · Style-feedback store (learn from edits)**
- **Epic/Feature:** INTEL
- **Priority:** Medium
- **Estimate:** 3
- **Status:** **Done 2026-09-26.** At publish the service diffs the draft as first written against the draft as published and records structural signals only (steps rewritten into the past tense, cut short, stripped of full stops, capitalised, merged) as ids in `style.json` beside the store, never a word of the note (AC2). A signal seen in five of the last ten sessions becomes a hint on the next draft (AC1): the bundle's `style_hints` carries ids from a fixed list, the backend turns the ones it knows into its own sentences after the system prompt and refuses any other, so a client steers the shape and never the prompt. Edit rate per tenant is ST-098's view (AC3).

**Description:**
Diff draft vs final on publish; store structural style signals only; inject top signals as prompt hints.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-063, ST-074

**Acceptance Criteria:**
- [ ] Consistent past-tense rewrites over 5 sessions → tense hint on 6th
- [ ] No client names, ticket content or PII stored
- [ ] Edit rate per tenant tracked

**Agent brief**
- Read: INV-10
- Write: `/backend/src/Style/*`, client diff in `/client/ScreenTrail.Service/Intel/StyleDiff.cs`
- Verify: `StyleDiffTests`, PII-absence test
---

## Phase 5: Client UI (Epic: UI)

---
### **ST-070 · Client app shell (window manager, navigation, MVVM state, IPC client, theming)**
- **Epic/Feature:** UI
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-13. Renders sample data until ST-085 wires it to the service. 2026-11-13: the theme now persists, as its acceptance asked; it had always started dark. Settings, Appearance offers Use my Windows setting (the default, followed live), Light or Dark (Spec v0.6.13).

**Description:**
WPF host with navigation (Review, History, Settings), MVVM store fed by IPC events, theme switching, global shortcut routing (incl. `?` sheet), service-connection status.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-071, ST-072, ST-073, ST-074, ST-079, ST-080, ST-083
- ⛓️ **Blocked By:** ST-004, ST-016

**Acceptance Criteria:**
- [ ] Service state event → all open views update within 100 ms
- [ ] Service not running → banner "Capture service not running: Start" works
- [ ] Navigation, window size, theme persist; `?` opens shortcut sheet; reduce-motion honored

**Agent brief**
- Read: Spec §2.3 motion, §4 global behaviors, §7
- Write: `/client/ScreenTrail.UI/App/*`, `/client/ScreenTrail.UI/Shell/*`, `/client/ScreenTrail.UI/State/*`
- Verify: `ShellTests`; screenshots both themes
---

---
### **ST-071 · Tray icon, quick menu and "What's being captured" panel**
- **Epic/Feature:** UI
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** Done 2026-09-13. No production tray icon until ST-085. **2026-11-12 (Spec v0.6.10):** the menu brought to S1's order, words, disabled states and access keys and drawn in the Outbox tokens; Resume from the tray; the pill row only between sessions (INV-4); the drafts count in words; Discard while capturing stops first. **2026-11-17 (Spec v0.7.2, IPC contract v13):** Start capture from the tray is built. Between sessions the first block is `Start capture   Ctrl+Alt+R`; the service starts the session Ctrl+Alt+R would have started in the remote tool window most recently in front (within five minutes, still open, still a remote tool under the policy in force), through the hotkey's own start and its rules (an update's hold, a session under way, INV-4's pill, ST-047's policy), and kept by ST-023's rule for a session started by hand; with none it starts nothing and a balloon says to open the remote session first. `RecentRemoteToolTests`, `HandStartTests`, `TrayMenuTests` (any OS); `AutoSessionScopeTests` (the tray's start), `CaptureControllerTests`, `TrayIconHostTests` (Windows). Clicking the real tray on Windows is on the manual list. Still open, for the owner: a warning glyph for service stopped and a numbered draft badge (brand artwork).

**Description:**
Implements Spec §5 S1 exactly: five icon states, menu order and chords, diagnostics panel with Copy diagnostics (states only).

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-112
- ⛓️ **Blocked By:** ST-020, ST-070

**Acceptance Criteria:**
- [ ] `recording` → icon within 200 ms; tooltip "Recording: <tool> · mm:ss"
- [ ] Draft ready → badge count; click opens Review to that draft
- [ ] Panel shows active window + scope, mic, suppression, backlog, Local-only, policy version, CPU/RAM; Copy diagnostics contains no content

**Agent brief**
- Read: Spec §5 S1, §2.4 tray icons, INV-4
- Write: `/client/ScreenTrail.UI/Tray/*`, `/client/ScreenTrail.UI/Diagnostics/*`, icon assets
- Verify: screenshots of each tray state and the panel
---

---
### **ST-072 · Recording HUD overlay**
- **Epic/Feature:** UI
- **Priority:** Urgent
- **Estimate:** 5
- **Status:** Done 2026-09-15 (#46, #48). Shown only by the screenshot harness until ST-085. **2026-11-05, from the owner's real run:** the pill's timer (and the tray's and the shell's) never moved during a session, because the service sends a snapshot only when its state changes; the UI now counts on locally while recording (#262), and the redaction count is sent when it moves. Since 2026-11-09 (#263) a state change the service cannot write to a client within five seconds closes that connection, so a UI that missed one reconnects and is told the current state rather than counting on as Recording. Still open: the expanded pill's last three events are never filled (no message carries them), and the no-mic segment is asked once per session.

**Description:**
Implements Spec §5 S2: pill with timer, mic meter, redaction count, pause/stop; all state variants; expand/double-click/right-click behaviors; capture-excluded; non-focus-stealing.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-021, ST-029, ST-040, ST-070

**Acceptance Criteria:**
- [ ] HUD appears without taking focus from the remote window
- [ ] Each variant (recording, paused, suppressed ×3, out-of-scope, no mic, offline) renders per Spec with correct token colors
- [ ] HUD pixels absent from frames; position and hidden-state persist; "Mark moment" works from expanded view

**Agent brief**
- Read: Spec §5 S2, §2 tokens, INV-4
- Write: `/client/ScreenTrail.UI/Hud/*`
- Verify: screenshots of all variants; capture-exclusion test
---

---
### **ST-073 · Notifications and draft-failure UX**
- **Epic/Feature:** UI
- **Priority:** High
- **Estimate:** 2
- **Status:** **Done on the Mac side 2026-09-18 (#66).** Spec §6's messages verbatim and asserted verbatim, raised once each, silent during a session (§4). A failed draft always leaves the timeline, frames and transcript reachable. 14 tests. **One spec question decided here and worth a veto:** Retry is disabled when the failure is permanent, following v0.4.3's own reasoning about the offline case; see the PR. Screenshots of each toast (AC3) need a Windows session and are not done.

**Description:**
Toasts and banners per Spec §6; failure paths always expose the raw timeline.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-064, ST-070, ST-085

**Acceptance Criteria:**
- [ ] Draft ready toast → Review opens within 1 s
- [ ] `draft_failed` → Review shows timeline/frames/transcript and Retry
- [ ] All Spec §6 messages implemented verbatim; Focus Assist respected

**Agent brief**
- Read: Spec §6
- Write: `/client/ScreenTrail.UI/Notifications/*`
- Verify: screenshot of each toast
---

---
### **ST-074 · Review screen: note editor (left pane)**
- **Epic/Feature:** UI
- **Priority:** Urgent
- **Estimate:** 8
- **Status:** Done 2026-09-13 (#42). Since 2026-10-25 the step box acts on its keys before the TextBox does, so Enter at the end of a step starts the next one, Backspace removes an empty one and Alt+C and Alt+arrows fire under Alt, and the pane writes what was typed when it is unloaded rather than losing the autosave's last pause (ST-075 review fixes). Since 2026-10-31 the Discard is wired (AC4 had no caller and no button): Review's header has a ghost Discard that turns danger on hover and focus, opens the typed DISCARD dialog and asks the service by name over contract v6, with a token bound to that session; the session's frames, transcript, events, note and queued draft go, an audit row with a count is written, and Review goes to History. Nothing is asked while the session is still being captured. Owner decisions recorded in the PR: a published session is refused, Review goes to History afterwards, and a session discarded while it is the machine's current one leaves History as the tray's discard does, where any other is kept as Discarded. Since 2026-11-11 Discard asks nothing while any session is being captured, not only the one Review shows (Spec §4), and reads the capture state again once DISCARD is typed, so a session that began meanwhile stops it with the reason beside the button and the note goes on saving. **2026-11-12 (Outbox, the note as it lands, spec v0.6.5):** the note pane is the screen, edited in place in the ticket's plain-text form; each step row carries its number, time, quote and the strip's own frame (masks drawn over it, Space to include or exclude, Enter to enlarge), an inferred step has Looks right (`Alt+C`) and Edit, and under the note are the masking count and the save state. The screenshot column goes; the whole strip opens over the note (`Alt+2`, All screenshots). Editing rules, autosave and what is published are unchanged. Owner to check the renders and the keyboard path on Windows.

**Description:**
Implements Spec §5 S3 left pane: sections, inline editing, reorder, confidence markers with confirm, frame chips, transcript snippets, autosave, banners (partial, purged, local), Discard with typed confirmation. Built against fixtures.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-067, ST-075, ST-078
- ⛓️ **Blocked By:** ST-003, ST-006, ST-015, ST-070

**Acceptance Criteria:**
- [ ] Low-confidence step shows ⚠ with Spec tooltip; clears on edit or `Alt+C`
- [ ] Edits persist within 1 s and survive restart; "Saved/Saving…" indicator
- [ ] Banners render for `partial_capture`, purged frames, local draft
- [ ] Discard requires typing DISCARD; deletes raw data immediately; audit row written
- [ ] Renders fixture with no backend; all Spec §5 S3 shortcuts for this pane work

**Agent brief**
- Read: Spec §5 S3 left pane + shortcuts, §4 undo-over-confirm
- Write: `/client/ScreenTrail.UI/Review/NoteEditor/*`
- Verify: `NoteEditorTests`; keyboard-only demo video/screens
---

---
### **ST-075 · Review screen: screenshot strip (center pane)**
- **Epic/Feature:** UI
- **Priority:** High
- **Estimate:** 5
- **Status:** Done 2026-09-13 (#43). Since 2026-10-14 a frame that looked like a sign-in screen, or was taken while capture was off, shows as withheld and cannot be switched on, and the service attaches only the session's frames that pass the bundle builder's rule, whatever ids it is sent (ST-078). Also since 2026-10-14 a blur is drawn in the capture's pixels but the stored image is downscaled, so the service now scales it into the stored image (rounded outward with a one-pixel margin for the bilinear downscale, refused if the sizes disagree), and the frame's OCR text is deleted with the pixels (S-18, S-38, T-134). Blurs made before this fix on captures wider or taller than 1600 px were painted unscaled and may not cover what their `user_blur` region records; sessions reviewed that way before 2026-10-14 should be reviewed again or deleted (retention ages them out). Since 2026-10-25 Space excludes a frame, Del writes the exclusion at once so a frame inside its undo window does not go out if the UI or the pipe goes, a delete or exclusion the service did not record is said under the strip header, and the strip draws thumbnails the service scales instead of pulling every full image.

**Description:**
Implements Spec §5 S3 center pane: filmstrip, include/exclude, destructive blur with undo window, delete with undo toast, enlarge with OCR toggle, suppression/scope gap markers.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-078
- ⛓️ **Blocked By:** ST-074

**Acceptance Criteria:**
- [ ] Blur saved → original bytes unrecoverable after undo window
- [ ] Excluded frame never attached on publish
- [ ] Delete → 5 s undo toast then permanent; audit `frame_deleted_by_user`
- [ ] Enlarged view shows cursor marker and OCR text toggle (`T`)

**Agent brief**
- Read: Spec §5 S3 center pane, §3 Filmstrip
- Write: `/client/ScreenTrail.UI/Review/Filmstrip/*`
- Verify: `FilmstripTests`; screenshots
---

---
### **ST-076 · Review screen: timeline and transcript panel**
- **Epic/Feature:** UI
- **Priority:** Medium
- **Estimate:** 3
- **Status:** **Done on the Mac side 2026-09-18 (#67).** The model in Core: markers for every kind Spec §5 S3 lists, wall-clock transcript lines, click-to-frame from ST-028's alignment, and a panel state that persists. 16 tests. **The view followed on 2026-09-25:** the row below the three panes, 40 px collapsed and 220 px open, the track drawn from the model's fractions (dots, squares, a flag, bands, ticks), the monospace transcript, `Alt+T` with the choice saved in the shell's preferences (AC3), and a line's click selecting its frame in the filmstrip (AC1), which also made a note's frame chips reach the filmstrip for the first time. Redacted speech is `[REDACTED]` as the transcript carries it (AC2). Five view-model tests run on the Windows job; the harness renders `shell-review-timeline-*`. Not yet seen on a real screen.

**Description:**
Implements Spec §5 S3 bottom panel: collapsible scrubber, markers, monospace transcript with click-to-jump.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-028, ST-074, ST-085

**Acceptance Criteria:**
- [ ] Transcript line click → filmstrip highlights frame
- [ ] Redacted text shows `[REDACTED]`
- [ ] `Alt+T` toggles; state persists; markers per Spec

**Agent brief**
- Read: Spec §5 S3 bottom panel, §3 Timeline
- Write: `/client/ScreenTrail.UI/Review/Timeline/*`
- Verify: `TimelineTests`
---

---
### **ST-077 · Infer ticket from remote-session window title and clipboard**
- **Epic/Feature:** UI
- **Priority:** Medium
- **Estimate:** 3
- **Status:** **Done on the Mac side 2026-09-25.** `TicketHint` reads a number introduced as a ticket (`#48213`, `Ticket 48213`, `SR 48213`) off the window's title (the browser tab's first) and, only when the title says nothing, off the clipboard, which the coordinator reads once as the session starts and keeps nothing of (AC3, INV-10). The digits travel as `suggested_ticket` on the session (schema, column 0009) and Review asks the PSA for that id and pre-selects it with the Suggested badge (AC1); a number the PSA does not know, or none, leaves the picker as before (AC2: there is no "recent tickets" list yet; the picker waits for typing). Three Windows tests on the coordinator, eleven on the extractor. Not yet seen on a real screen.

**Description:**
Parse title and clipboard at session start for a ticket-ID pattern; pre-select in picker with "Suggested" badge.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-022, ST-092

**Acceptance Criteria:**
- [ ] Title "#48213" → ticket pre-selected with Suggested badge
- [ ] No match → recent tickets as before
- [ ] Clipboard read once at start, never stored

**Agent brief**
- Read: Spec §5 S3 ticket picker
- Write: `/client/ScreenTrail.Service/Detection/TicketInference.cs`, picker binding
- Verify: `TicketInferenceTests`
---

---
### **ST-078 · Review screen: ticket picker and publish panel (right pane)**
- **Epic/Feature:** UI
- **Priority:** High
- **Estimate:** 5
- **Status:** **Done on the Mac side 2026-09-25, against fakes.** `PublishPanel` in Core holds every rule (14 tests): a search needs three characters or a number; a match reads `#id · summary · company`; Publish is blocked with "Choose a ticket first", "Connect a PSA to publish", the failed-draft and offline sentences, or "Choose at least one destination"; the time entry starts from the draft's minutes rounded the tenant's way (ST-066); the KB toggle follows `kb_candidate` with its reason; a partial failure keeps the successes and Retry sends only what failed; the §6 summary lines are its. The pane is the Review screen's third column, `Ctrl+Enter` publishes, and CI renders it over the fixture in four states. **The running application's pane is real as of the client path (ST-093)**: it asks the service what is connected, searches through it, and publishes through it; with no credential stored it shows "Connect a PSA to publish", which is the truth. AC1's one-second figure is the provider's to meet. **2026-10-14 (review S-36, T-129):** a publish is asked once, its refusal's words read off the same reply rather than by sending it again (activation and "Test connection" likewise); once anything has landed, Publish is refused, `Ctrl+Enter` included, and Retry sends only what failed; "Open in ConnectWise" and the onboarding "Fix" open only what `ExternalLinks` allows (https with no user name, or a Windows Settings page). **2026-10-25:** more than 25 included frames block Publish in the pane and are refused by the service before any image is read, and a Minutes field that is not a whole number blocks a publish with a time entry instead of sending the previous value. **2026-11-11 (Outbox envelope and receipt, spec v0.6.1):** the right pane becomes the envelope over the note (To with Change and `Ctrl+T`, As as a segmented control, Time, Also as chips, Publish the one filled button with its reason beside it, "Connect a PSA to publish" opening Settings) and, after publishing, the receipt in the session pane's place (one row per destination with its state word and provider-named link, Retry, the mapping prompt and the not-confirmed check, the session's facts, and Next to check with Open next on `Enter`). Rules and guards unchanged; the wording is `PublishPanel`'s and `NextToCheck`'s, tested on the Mac. Owner to check the renders and the keyboard path on Windows.

**Description:**
Implements Spec §5 S3 right pane: searchable ticket combo, note type, time entry, destinations, Publish with disabled reasons, result list with links and retry.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-093, ST-094, ST-096
- ⛓️ **Blocked By:** ST-066, ST-074, ST-075, ST-085, ST-092 (ST-017 gates M3, not this ticket; Part D, D-3)

**Acceptance Criteria:**
- [ ] 3+ chars → matches within 1 s showing `#id · summary · company`
- [ ] No ticket → Publish disabled with tooltip "Choose a ticket first"
- [ ] Success → `published` badge, links, "Open in ConnectWise"; partial failure keeps successes and offers Retry
- [ ] No integrations → "Connect a PSA to publish" replaces Publish

**Agent brief**
- Read: Spec §5 S3 right pane and edge states, §6 published toasts
- Write: `/client/ScreenTrail.UI/Review/Publish/*`
- Verify: `PublishPanelTests` with fake providers; screenshots of all states
---

---
### **ST-079 · Session history screen**
- **Epic/Feature:** UI
- **Priority:** High
- **Estimate:** 3
- **Status:** Done 2026-09-15 (#50). Since 2026-10-31 bulk discard is built (AC3's half had a rule, `SessionHistory.Discardable`, and no caller): the table takes an extended selection, Bulk discard names only the selected sessions that qualify, the technician types the count the service gives (v0.4.1 Q6), and the list is read again. All or nothing: an unknown, already discarded or published session refuses the whole selection with the reason. Published sessions are kept (owner decision, fail closed); a publish that lands any destination now marks the session Published, which nothing wrote before. A bulk discard marks its sessions under the machine's gate and deletes their screenshots afterwards in chunks, so the password and login guards are not held up, and nothing reads or writes a discarded session's content once it is marked. Since 2026-11-11 Bulk discard asks nothing while any session is being captured, not only one in the selection (Spec §4), reads the capture state again once the count is typed, and asks one question at a time: a second invoke while the dialog is up does nothing and the button stays off (review of #274). Since 2026-11-12 History is the inbox rail (spec v0.6.4, S4 as built): grouped To check, Not confirmed, Published today and Earlier, searched with Ctrl+F, a row opening its session in the pane. The v0.5 table stays as All sessions, opened from the rail's foot, and keeps bulk discard and Mark as published. The rows still carry no company, ticket or title; putting the title and ticket number on `list_sessions` is an owner decision. The All sessions table is on the design tokens since spec v0.6.6 (S4 as built): a selected row's tint and its keyboard focus outline are the row's and run the table's width, and the columns fit the 1024 minimum; nothing it does changed. **Since spec v0.6.9 (2026-11-12, awaiting owner review):** the rail's rows say the company, the note's title and the ticket (IPC contract 11: optional `title`, `ticket`, `company` on a `sessions` row; the company kept by the store from a publish that may have landed, migration 0015; nothing for a discarded session; never logged), and leave out what is not known. One status badge (word, glyph, hue) serves the rail and All sessions. All sessions has the Status, Tool and When filters with Clear filters, and its count says "3 of 12 sessions" while one is on (AC "Coverage banner reflects filters": the banner is placed above the table but not drawn until the device counts the remote sessions it did not capture, since without that count it would always say 100%). `Enter` opens a row on the rail and in the table. Below a 1180 px frame the rail is 232 px. `RailLabelsTests`, `SessionLabelsStoreTests`, `PublishCommandsTests` (any OS); `HistoryFiltersTests`, `RailRowsTests` (Windows). **Since spec v0.7.3 (2026-11-17, awaiting owner review), the coverage banner is built (AC "Coverage banner reflects filters"):** on All sessions under the filters, "Captured 46 of 52 remote sessions in the last 7 days (88%)." with the misses' reasons under it ("6 not captured: auto-start off 4, tool switched off 2."), over the When period and the Tool the filters chose, counted by the service (`get_coverage`, IPC contract 14) against a true denominator: the remote sessions it saw and did not capture (ST-023, store migration 0016). Hidden under a status filter (a missed session has no status) and when there is nothing to count; "Captured all 12 ..." when nothing was missed; a period longer than the device can count says "since" the day counting starts. Brief pass-throughs (under a minute in the tool, and the empty sessions #338 discards) are in neither number. `RemoteVisitsTests`, `CoverageBannerTests`, `CoverageStoreTests`, `IpcServerTests` (any OS); `CoverageCountingTests`, `HistoryCoverageTests` (Windows); the banner is in the shell's History renders.

**Description:**
Implements Spec §5 S4: virtualized table, filters, coverage banner, bulk discard, audit export, empty state.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-045, ST-070

**Acceptance Criteria:**
- [ ] 200 sessions render < 500 ms
- [ ] Coverage banner reflects filters
- [ ] Bulk discard confirms with count; export contains no content

**Agent brief**
- Read: Spec §5 S4, §3 Table
- Write: `/client/ScreenTrail.UI/History/*`
- Verify: `HistoryTests`; screenshots incl. empty state
---

---
### **ST-080 · Settings: Capture**
- **Epic/Feature:** UI
- **Priority:** High
- **Estimate:** 3
- **Status:** **Built 2026-09-26, not yet seen on a real screen.** The capture settings are a document the service keeps beside the store (`capture.json`) and applies in place: a toggle per remote tool in the registry (a tool switched off is out of scope and starts nothing, AC1); the scope radio with the inline warning about other customers' data and a confirming click before "All windows" saves (AC2, INV-5), read-only when the admin's policy set it; auto-start off means the hotkey only; the grace period 30–300 s changes the trigger in place; hotkeys checked as typed with a clash's alternative inline (ST-029) and re-registered on save; scene-change sensitivity Low/Medium/High mapped to the sampler's threshold; the speech model chosen with its size and accuracy hint, applying at the next start and saying so; start at login through the technician's Run key. **AC3 built 2026-10-31, not yet seen on a real screen or heard on a real headset:** the microphone is chosen in the card by Windows' endpoint id, kept in `capture.json` as `microphone_id` (null is Windows' default communications device) and used from the next pause in speech when a session is recording (2026-11-18), otherwise at the next session. A chosen device that is not connected falls back to the default, the card says which device is used instead, and the choice is kept for when it is back; a session never fails over it. The live level meter reads levels only, only while the card is on screen with the window in front and the desktop unlocked and awake, through a short lease the service ends by itself within a few seconds, five minutes at most at a stretch, never while a session holds the microphone, and not in communications mode (IPC contract 7). The service's log says how the choice went, never a device's name. Changes apply without a restart except the model. `MicrophoneMeterTests`, `MicrophoneLevelWatchTests`, `MicrophoneChoiceTests`, `CapturePanelTests`, `CaptureSettingsCommandsTests` (any OS); `CardWatchTests`, `CaptureMicrophoneViewModelTests`, `WindowsMicrophoneTests` (Windows). **Owner:** the meter opening the microphone outside a session is a new capture surface to accept; its five-minute cap is a chosen number; a mid-session unplug no longer ends narration (2026-11-18): the recorder opens whatever is connected two seconds later, a service that started with no microphone uses one plugged in later, and a headset plugged in, a new Windows default or a new choice in Settings moves a session's listen at the next pause in speech, never mid-sentence (`MicrophoneComesAndGoesTests`; the device notifications are Windows-only and not yet tried on a real headset).

**Description:**
Implements Spec §5 S5 sections and copy, including scope warning and hotkey conflict UI.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-083
- ⛓️ **Blocked By:** ST-023, ST-027, ST-070, ST-085

**Acceptance Criteria:**
- [ ] Tool toggled off → no session starts for it
- [ ] Scope "All windows" → inline warning shown; confirmed before save
- [ ] Live mic meter; changes apply without restart

**Agent brief**
- Read: Spec §5 S5
- Write: `/client/ScreenTrail.UI/Settings/Capture/*`
- Verify: screenshots; `SettingsCaptureTests`
---

---
### **ST-081 · Settings: Privacy & Redaction**
- **Epic/Feature:** UI
- **Priority:** High
- **Estimate:** 3
- **Status:** **Built 2026-09-26, not yet seen on a real screen.** The technician's settings are a document the service keeps beside the store (`settings.json`) and applies in place: local-only (read-only with "Set by your admin (policy …)" when the policy locked it, AC3), excluded apps by process name, the redaction toggles and custom patterns (checked as typed, tried in a test box, an invalid one anywhere blocking Save with the reason, AC1), retention 1–30 days with what is deleted spelled out (locked under an admin policy), usage telemetry with the exact field list read off the metric's wire type (off means nothing is queued, AC2), export of the audit log with its verification, and Delete everything through the service's typed confirmation (AC4). The data-flow explainer matches `docs/security/data-flow.md`. **Fixed 2026-10-14:** a locked field is shown at the value in force (the admin's local-only, the admin's retention up to 365 days), not the technician's own value under "Set by your admin"; the technician's own stays on disk for when the policy lets go (IPC contract 3). Since 2026-11-11 Delete everything asks nothing while a session is being captured (Spec §4) and reads the capture state again once the phrase is typed; that refusal, and any other, is said under the buttons instead of in a message box.

**Description:**
Implements Spec §5 S6: data-flow explainer, Local-only, exclusions, patterns with live regex validator and test box, retention, telemetry with field list, export/delete; admin-locked variants.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-083
- ⛓️ **Blocked By:** ST-042, ST-043, ST-044, ST-046, ST-047, ST-085

**Acceptance Criteria:**
- [ ] Invalid regex → inline error blocks save
- [ ] Telemetry off → no metrics request on publish (network test)
- [ ] Locked field → read-only with "Set by your admin"
- [ ] Delete everything requires typing DELETE

**Agent brief**
- Read: Spec §5 S6, §3 Toggle locked, INV-11, INV-12
- Write: `/client/ScreenTrail.UI/Settings/Privacy/*`
- Verify: screenshots; `SettingsPrivacyTests`
---

---
### **ST-082 · Settings: Integrations**
- **Epic/Feature:** UI
- **Priority:** High
- **Estimate:** 3
- **Status:** **Built 2026-09-25, not yet seen on a real screen.** A card per provider: ConnectWise takes the company ID and the two keys and joins them the way its Basic auth wants (the clientId is the deployment's, and the card says so); Hudu takes the site and key. Secrets are masked as their last four once saved and Change reveals the fields (AC3); Test connection is `POST /v1/integrations/{provider}/check`, answered in words either way and recorded on the row (AC2 through the provider's own message when the clientId is missing). The company mapping table lists what the backend decided with its confidence, forgets a row, and maps one by hand. **Not built:** the member and company shown after a ConnectWise check (AC1 wants them; `system/info` does not carry them, and the sandbox check decides which call does), the optional per-technician API member (the vault holds one credential per tenant), default note type and time rounding as settings. **Read-only since 2026-11-15** (security review): the cards show status, site, last four and Test connection with "Your owner manages this connection in the web admin."; connect, replace and remove moved to the owner's web admin Integrations page (ST-099). The company mapping card is unchanged.

**Description:**
Implements Spec §5 S7 cards with Test connection, masked secrets, per-tech member, company mapping editor.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-083
- ⛓️ **Blocked By:** ST-091, ST-095

**Acceptance Criteria:**
- [ ] Valid ConnectWise creds → member and company shown within 3 s
- [ ] Missing clientId → Spec §4 error pattern message naming the fix
- [ ] Secrets masked after save; "Change" reveals

**Agent brief**
- Read: Spec §5 S7, §4 error pattern
- Write: `/client/ScreenTrail.UI/Settings/Integrations/*`
- Verify: screenshots; `SettingsIntegrationsTests`
---

---
### **ST-083 · Onboarding wizard**
- **Epic/Feature:** UI
- **Priority:** Medium
- **Estimate:** 5
- **Status:** **Built 2026-09-26, not yet seen on a real screen.** Spec §5 S8's seven steps with progress dots, composed from Settings' own panels: Welcome; Activate (the invite code, the tenant's name); Permissions (each check ✓ or a fix: a blocked microphone shows its Windows Settings deep link and "Check again" and lets setup continue with the consequence stated, blocked screen capture stops it; AC3); Your remote tools (the toggles); Connect (Integrations, skippable: drafts are produced regardless and Publish says "Connect a PSA", AC2; Activate is skippable too, since a device enrolled from the environment has no code to enter); Try it (a real sixty-second session started and stopped through the service, drafted the real way; the sample fixture does not ship, so the sample is the technician's own first draft); Done. Finishing is remembered in the shell's preferences and the wizard runs at the first start; "Set up ScreenTrail…" in the tray runs it again. **AC1** (three test users in five minutes) is ST-017's usability round. **To the Outbox design 2026-11-12 (spec v0.6.7):** the dots are a step list by name on a frame with the horizontal lockup, each row spoken with its number and state; the window opens at 960 by 640 and its literals are tokens; rendered by CI for every step in four themes, at 150% and at the window's minimum; rules, steps and copy unchanged; not yet seen on a real screen.

**Description:**
Implements Spec §5 S8 seven steps; ≤ 5 minutes; re-runnable.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-112
- ⛓️ **Blocked By:** ST-010, ST-021, ST-080, ST-081, ST-082, ST-085

**Acceptance Criteria:**
- [ ] 3/3 test users reach sample draft ≤ 5 min
- [ ] Skipped integrations → drafts still produced; Publish shows "Connect a PSA"
- [ ] Blocked mic → deep link and re-check

**Agent brief**
- Read: Spec §5 S8
- Write: `/client/ScreenTrail.UI/Onboarding/*`
- Verify: screenshots of all 7 steps; timed run log
---

---
### **ST-084 · Accessibility and keyboard audit**
- **Epic/Feature:** UI
- **Priority:** Medium
- **Estimate:** 2
- **Status:** **Automated pass done 2026-11-01; the Narrator listening pass is owed** (`docs/ux/a11y-audit.md`). The static half (2026-09-26) is still held on the Mac: names in the XAML, contrast, and now that every live region is one that is announced and that no view lays out rows with a plain ItemsControl. The Windows suite (`client/ScreenTrail.Tests.Windows/Accessibility`, hosted runner and laptop) opens every technician-facing screen with sample data (Review in eight states, the blur box out among them, History, Settings, the service-down banner, the seven onboarding steps, the diagnostics panel twice, the three typed confirmations, the shortcut sheet, the pill in ten states, the tray menu) and checks names, roles and label-in-name through the automation peers; 28 px hit targets (32 on the pill); Tab reach, no trap, reading order, focus never on a covered control, Shift+Tab retracing, and a visible focus change with 3:1 contrast in all three palettes; every documented shortcut and Esc on every dialog; live-region announcements; reduce motion and high contrast simulated through `ThemeManager` seams; and Accessibility Insights' automated rules (axe-windows, in its own process), zero errors (AC2's automated part). It found and this change fixed: Review's Tab order (the timeline first), Ctrl+S, Alt+1/2/3 and the `?` sheet documented and missing, the enlarged screenshot leaving the strip it covers in the Tab order, every live region silent (WPF never announces one), the pill and badge read as "Capture state", list items, rows and combo items read as type names, every layout list a Tab stop, icon glyphs read as private-use characters, repeated button names, 12 px splitters, 26 px transcript rows, 22 px tray items, History sortable only by mouse, clipped focus rings, the erase confirmation opening without the caret in its box, a disabled Publish with no spoken reason. **Owed:** the Narrator listening pass in the audit's checklist (what each control, list position and live region actually sounds like, the tray menu opened from the keyboard, a real Windows contrast theme), and the Accessibility Insights FastPass report to attach (AC2): the laptop or the owner. **Owner decisions taken as defaults:** `?` opens the sheet only outside a text box and the sheet is not modal; scroll bars stay 12 px; History's headers are Tab stops. **Keyboard blur added 2026-11-04** (the first pass had left blurring to the mouse): on an enlarged screenshot B brings out a box with focus on it, the arrows move it, Shift with them resizes it, Ctrl takes bigger steps, Enter blurs through the drag's own path and Esc puts it away; its position is announced in percent, numbers only. The keys are an owner decision to confirm (Spec v0.5.1, `docs/ux/a11y-audit.md`); the Narrator pass gains the box.

**Description:**
Narrator and keyboard-only audit of all screens against Spec §7; fix findings.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116
- ⛓️ **Blocked By:** ST-078, ST-079, ST-083

**Acceptance Criteria:**
- [ ] Every interactive element has an automation name; logical focus order
- [ ] Accessibility Insights: zero critical findings
- [ ] High-contrast theme mapping verified

**Agent brief**
- Read: Spec §7
- Write: fixes across `/client/ScreenTrail.UI/**`, `/docs/ux/a11y-audit.md`
- Verify: Accessibility Insights report attached
---

---
### **ST-085 · Wire the UI process to the capture service**
- **Epic/Feature:** UI
- **Priority:** Urgent
- **Estimate:** 8
- **Status:** **Done on the Mac side 2026-09-16 (#59)**: the UI connects, a real tray icon exists, the pill follows live state, diagnostics and the session list are answered by the service, `erase_all_local_data` reaches the eraser, the egress guard is at the composition root, and the connection flood no longer locks the UI out. 771 Core tests green. ADR-0005 adds `ScreenTrail.Platform` so the UI can verify the service without referencing it. **Not yet seen running:** the tray and pill following a real session on a machine with the service up, and the screenshots over a remote window. Both need the laptop, so the ticket closes when the hardware run has produced them. **Review and History are in the live shell as of 2026-09-25** (#138 the pipe messages, #140 the panes): the shell opens the draft that just became ready, History opens any session, and the note, the screenshots and the three frame edits go over the pipe. Found 2026-09-24 that until then the content area showed the pane's name and the views were rendered only by the harness. Still not seen on a real screen; M1 is that.

  **Corrected 2026-09-19.** The 2026-09-19 review found that the running application never reconnected. `CaptureConnection` took an optional retry schedule whose documentation said it defaulted to the built-in one; it defaulted to never, `LiveShell` passed nothing, and every test passed a schedule of its own, so no test ran the wiring that shipped. A UI that started before the service, or outlived a service restart, sat on a grey tray icon while the service went on starting sessions by itself. Beside it, the pill and the shell read the *last* capture state as the present one, so after a lost pipe a hidden pill stayed hidden and read "Not recording" through a live session, the unfinished half of weaknesses P0-3. Fixed: the default is the schedule and giving up has to be asked for by name; a rejected token is treated as a restart race up to three times, because the token is rotated on every service start; and everything that tells a technician whether they are being recorded reads `KnownCapture`, which is null whenever nobody is answering. Six tests, each failing when its fix is removed. Still owed from the same review and not in this change: capture continuing with no UI attached at all, and tray Quit leaving capture running.

  **Follow-up left deliberately (2026-10-14, review E-20).** A long, text-heavy session no longer drops the pipe when it opens in Review: the `session` reply leaves out every frame's OCR text, which `get_frame_text` fetches for the enlarged frame, and a reply that still would not fit in one 1 MiB message is refused with its size. That refusal is a ceiling, not a fix. At the review's sizing (600 frames, 4,000 events, 800 transcript segments come to about 0.69 MB without OCR text), a session of the same density is refused at roughly 2 to 3 hours of busy capture; that figure is reasoned, not measured. Such a session cannot be reviewed or published from the UI, and the technician sees only the generic hand-over sentence until E-17 carries the reason through. Owed: page events and transcript (and frames, if needed) into Review over several messages, so no session has a size limit.

**Description:**
Today `ScreenTrail.UI` never opens the pipe. `IpcClient`, `WindowsServerVerifier`, `TrayPresence`, `LocalDataEraser`, `ReviewSession` and seven `ISessionStore` read methods have no production caller; the shell, HUD, history and diagnostics render literal sample data. This ticket connects the UI to the service over the authenticated pipe (ADR-0003) and makes every screen show live state. It also installs the egress guard at the composition root and adds the IPC command that ST-081's "delete everything" will call.

**Architecture (holds for every later UI ticket):**
- The UI references `ScreenTrail.Shared` and `ScreenTrail.Core` only. It never references `ScreenTrail.Service`; everything crosses the pipe. Store reads the UI needs go through service commands, so INV-1's read-path filtering has one owner.
- One `CaptureConnection` object owns the pipe, reconnects with backoff, and exposes an observable `CaptureSnapshot?` where `null` means unknown. View models bind to that, never to the pipe.
- Unknown is a first-class state: the tray, the HUD and Review all render "Capture state unknown: it may still be recording" from `null`, and nothing hides on `null` (ST-048 P0-3).
- All HTTP in the client is built through `EgressRequest.For(purpose)`; a `ReleaseSurfaceTests` scan bans bare `new HttpClient(` in client source.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-049, ST-073, ST-076, ST-078, ST-080, ST-081, ST-083
- ⛓️ **Blocked By:** ST-004, ST-048, ST-070, ST-071, ST-072

**Acceptance Criteria:**
- [ ] Start the service and the UI; focus a remote-tool window; a real tray icon and the HUD show Recording within 500 ms; stop the session and both show Idle
- [ ] Kill the service: within 5 s the HUD and tray show unknown and stay visible; restart it: they recover without restarting the UI
- [ ] The diagnostics panel's values come from the service (a test asserts no literal sample remains); Local-only and egress counts are live
- [ ] Session history lists real sessions from the store via a service command, filtered to `redaction_pending = false` frames (INV-1)
- [ ] The pipe handshake in the UI uses `WindowsServerVerifier`; a same-user impostor server is refused (test)
- [ ] `IpcServer` enforces a per-peer connection limit and fairness so sixteen idle connections cannot lock the UI out (weaknesses P1-6)
- [ ] `EgressGuard` is registered at the composition root; `ModelDownload` builds its request with a purpose; the bare-`HttpClient` scan passes (weaknesses P1-1)
- [ ] An IPC command `EraseAllLocalData` exists, is authenticated, and calls `LocalDataEraser` (UI in ST-081)
- [ ] `ScreenTrail.UI` has no `ProjectReference` to `ScreenTrail.Service` (test in `ReleaseSurfaceTests`)
- [ ] Screenshots in both themes at 1366×768 and 1920×1080 with the live HUD over a remote window

**Agent brief**
- Read: ADR-0003; `docs/ipc-contract.md`; `docs/review/weaknesses.md` P0-2, P1-1, P1-2, P1-6; Spec §5 S1, S2, S4; INV-1, INV-4, INV-8
- Write: `client/ScreenTrail.UI/App.xaml.cs`, `UI/Shell/*`, `UI/Tray/*` (new), `UI/Hud/*`, `UI/Diagnostics/*`, `UI/History/*`, `Core/Ipc/IpcClient.cs`, `Service/Ipc/IpcServer.cs`, `Service/Host/*`, `docs/ipc-contract.md`, tests
- Verify: `dotnet test client/ScreenTrail.sln`; the laptop run with ST-018's gate green; the screenshots
---

## Phase 6: Integrations (Epic: INTEG)

---
### **ST-090 · PSA and documentation-provider interfaces**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 3
- **Status:** **Done 2026-09-18 (#64).** `IPsaProvider`, `IDocProvider`, a five-kind error taxonomy written to Spec §4's two-sentence pattern, and a contract harness the fakes pass. 38 backend tests. The interfaces live in `backend/src/ScreenTrail.Api/Providers/` rather than a separate project; the README the ticket asks for is there. ST-091 and ST-095 derive from the harness. 2026-10-19 (2026-10-12 review): a sixth kind, `Unknown`, for a write that may have been saved; a write is retried only when none of it left or the answer was a 429, a Retry-After up to five seconds is waited out, an answer that is not JSON or over 4 MB is a typed error, and a publish answers each destination on its own when a provider throws. Owed to the owner: whether the client's Retry is hidden, relabelled or confirmed on an `unknown` row (it is still offered, under a message that says to check first), and a time budget for the whole publish, so a request that reaches its 90 s limit partway still answers the destinations already written. 2026-10-27: a demo PSA and knowledge base for live demonstrations without a ConnectWise sandbox, behind `Providers:Demo`, which the service refuses outside Development; it keeps published notes in memory, never touches a tenant's company mappings or credentials while on, and shows them at `/dev/demo-psa` to the same machine only (loopback at both ends, no proxy headers, a local Host name), and the client names it "Demo PSA (not ConnectWise)" in Settings and the publish pane (`docs/dev/demo-psa.md`).

**Description:**
`IPsaProvider` / `IDocProvider`, shared DTOs, error taxonomy mapped to Spec §4 messages, contract-test harness with a fake provider.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-091, ST-095, ST-121
- ⛓️ **Blocked By:** ST-008

**Acceptance Criteria:**
- [ ] Interfaces and DTOs documented in `/backend/src/Providers/README.md`
- [ ] Fake provider passes the contract harness in CI
- [ ] Client never references a concrete provider

**Agent brief**
- Read: Spec §4 error pattern
- Write: `/backend/src/Providers/Abstractions/*`, `/backend/tests/Providers/Contract/*`
- Verify: contract tests green with fake
---

---
### **ST-091 · ConnectWise Manage API client**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 5
- **Status:** **Done against recorded shapes 2026-09-25; the sandbox check is owed.** `ConnectWiseProvider` speaks Basic `companyId+publicKey:privateKey` with the vendor `clientId` header, backs off a 429 or an outage with exponential jitter three attempts at most, never retries a wrong key, and turns every refusal into a kind and two sentences carrying ConnectWise's own words. Built per tenant from the vault by `IPsaProviderFactory`, never registered as a bare `IPsaProvider`. Passes `PsaProviderContract`; 20 tests of its own. AC1 and AC3's sandbox half wait for a ConnectWise sandbox (owner); `docs/integrations/connectwise.md` says what to run.

**Description:**
`IPsaProvider` for ConnectWise PSA REST: Basic auth `companyId+publicKey:privateKey`, `clientId` header, region base URL, backoff, error mapping.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-082, ST-092, ST-093, ST-094
- ⛓️ **Blocked By:** ST-009, ST-090

**Acceptance Criteria:**
- [ ] `GET /system/info` succeeds with valid creds
- [ ] 429 → exponential backoff with jitter, max 3
- [ ] Contract tests pass against recorded mocks; sandbox test documented in `/docs/integrations/connectwise.md`

**Agent brief**
- Read: ST-090 abstractions
- Write: `/backend/src/Providers/ConnectWise/*`, `/docs/integrations/connectwise.md`
- Verify: `backend/tests/Providers/ConnectWise/*`
---

---
### **ST-092 · ConnectWise ticket search**: **Done against recorded shapes 2026-09-25** with ST-091 (the default, the recent tickets on focus, followed the same day: open tickets by `_info/lastUpdated`, ten of them, for `GET /v1/psa/tickets` with no query; the API member is the tenant's, so the list is the tenant's recent activity, not the technician's): a number is looked up as an id first and keyword matches follow; a word searches open tickets' summaries newest first, 25 a page; `GET /v1/psa/tickets?q=` is the client's route, answering `501 no_psa` without a credential and `502 psa_<kind>` with the provider's words. The one-second figure is the sandbox's to show.
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 2
- **Status:** **Done against recorded shapes 2026-09-25** (see the heading above). The sandbox check is the owner's (`docs/integrations/connectwise.md`).

**Description:**
Search by ID/summary/company via `conditions`; default "recently touched by this API member".

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-077, ST-078
- ⛓️ **Blocked By:** ST-091

**Acceptance Criteria:**
- [ ] "printer" → open tickets newest-first within 1 s p95
- [ ] Numeric → exact ID first
- [ ] Limit 25 with pagination

**Agent brief**
- Read: Spec §5 S3 picker format
- Write: `/backend/src/Providers/ConnectWise/TicketSearch.cs`, endpoint `GET /v1/psa/tickets`
- Verify: provider tests
---

---
### **ST-093 · ConnectWise ticket note push (with screenshots)**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 3
- **Status:** **Server half done 2026-09-25 (#145).** `POST /v1/sessions/publish` renders the note as the editor lays it out (Problem, numbered Steps with "(screenshot n)" by place among the ones sent, Result, Follow-ups), leaves `[REDACTED]` alone, adds the configurable "Drafted with ScreenTrail, reviewed by …" footer, posts the note with the internal/discussion flag and each included frame as a document on the ticket, and answers every destination on its own so a retry sends only what failed. INV-7 asserted: a publish leaves every table as it was. `shared/contracts/publish-request.v1.json` is the wire shape. **Client path done the same day:** `publish_session`, `search_tickets` and `get_integrations` on the pipe; the service reads the named frames' bytes from the store and posts through the egress guard under the user-initiated purpose; the publish pane's three delegates are real. The one thing left is the sandbox check with ST-091, which is the owner's. **2026-10-19 (2026-10-12 review):** a note that landed but lost a screenshot is ok with its id and `kind: partial`, so Retry does not post it again; destinations go together and screenshots four at a time under a 75 s publish deadline counted from the request's arrival, which answers every destination (`timed_out` for one still on its way, `unconfirmed` for an answer that could not be read) instead of an empty 504 or a 500; an Internal note's documents carry `privateFlag`. **2026-11-08 (no duplicate note after a lost answer):** a pipe that drops after `publish_session` went out is "not confirmed" per destination rather than failed, and so are the backend's `unknown` and `timed_out` rows: Publish, `Ctrl+Enter`, Retry and the mapping retry wait for an "I checked ticket #..." checkbox, spent on one send. The service refuses a plain send of a destination it holds as landed or unknown (`publish_again` is the technician's tick), and a second publish while the first is still on its way; contract v9. The backend stays stateless (INV-7). The outbox-key idempotency in the description is still not built. **Owner decisions O2 to O4 (same PR):** the service keeps what the last publish left per destination (`landed` or `unknown`) and an unconfirmed mark in two nullable columns (migration 0013, not a session state), written ahead of the backend call, and refuses a destination held as unknown without `publish_again`, across a service restart; discard is not blocked by it. Reopened Review offers each destination as the record left it, landed and unknown ones unticked behind the check. The gateway turns a publish that failed after the request may have left (timeout, a mid-request `HttpRequestException`, a 5xx other than the backend's nothing-connected 501, a 202 or 204, an unreadable answer) into `unknown` rows, and writes `bundle_sent` for it. **Re-review (MJ1):** the service checks each destination sent against the record, so `publish_again` is the technician's tick alone (the earlier silent flag on Retry is withdrawn: a plainly failed destination is not held, so its Retry needs none), and Retry waits for the tick while a failed destination has an earlier landed or unknown outcome. A crash between saving the outcomes and marking the session published still refuses a plain resend, and the next publish marks the session published. A session published before 0013 is refused for every destination, and its first new publish writes every destination as unknown, so one publish of the article does not clear the doubt about the note.

**Description:**
`POST /service/tickets/{id}/notes` + document uploads of selected redacted frames; idempotent via outbox key; configurable footer.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116
- ⛓️ **Blocked By:** ST-078, ST-091

**Acceptance Criteria:**
- [ ] Note text/formatting match editor
- [ ] 3 selected frames → 3 attachments
- [ ] `[REDACTED]` preserved; footer "Drafted with ScreenTrail, reviewed by <tech>" configurable

**Agent brief**
- Read: INV-3, INV-1
- Write: `/backend/src/Providers/ConnectWise/Notes.cs`, endpoint `POST /v1/publish/note`
- Verify: provider tests incl. idempotency
---

---
### **ST-094 · ConnectWise time-entry push**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 3
- **Status:** **Server half done 2026-09-25 (#145)** with ST-093: minutes become a start and an end on the ticket with the note as description (as internal notes for an Internal note since 2026-10-19, with the copy and email flags off) and the billing choice; the time entry is its own destination in the publish response, so a failed entry is retried without a second note (AC3, tested). Per-member attribution (AC2) is the API member the tenant's key belongs to; a per-technician member arrives with ST-010's identities. Client path done with ST-093.

**Description:**
`POST /time/entries` with reviewed duration, work type, member; optional per-tech members; attribution limitation documented.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116
- ⛓️ **Blocked By:** ST-078, ST-091

**Acceptance Criteria:**
- [ ] 30 min → 0.5 h entry with note as description
- [ ] Per-tech member → attributed to that member
- [ ] Failure retries without duplicating the note

**Agent brief**
- Read: ST-093
- Write: `/backend/src/Providers/ConnectWise/TimeEntries.cs`, endpoint `POST /v1/publish/time`
- Verify: provider tests
---

---
### **ST-095 · Hudu API client (with image-upload verification)**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 3
- **Status:** **Done against recorded shapes 2026-09-25; the real check is owed.** `HuduProvider`: the key as a header, companies paged at 25 and cached ten minutes per tenant (AC1), each list tied to the site it came from and forgotten when the Hudu credential is stored or removed (2026-10-12 review, T-214), "Hudu rejected the API key." for a 401 (AC2), a draft article under its company with each attachment uploaded against it, a company the tenant does not have refused before anything is sent; passes `DocProviderContract`. AC3's document, `docs/integrations/hudu.md`, says what to verify first against a real Hudu: that `draft` is honoured, and how uploads appear. Needs a Hudu key (owner).

**Description:**
`IDocProvider` for Hudu: companies, connection check, create/update articles, self-hosted URLs; verify image upload support and record approach.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-082, ST-096, ST-097
- ⛓️ **Blocked By:** ST-009, ST-090

**Acceptance Criteria:**
- [ ] `GET /companies` works; cached 10 min
- [ ] Invalid key → "Hudu rejected the API key"
- [ ] Image-upload capability documented in `/docs/integrations/hudu.md`

**Agent brief**
- Read: ST-090
- Write: `/backend/src/Providers/Hudu/*`, `/docs/integrations/hudu.md`
- Verify: provider tests
---

---
### **ST-096 · Hudu KB article publish (draft, company-scoped)**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 3
- **Status:** **Done against recorded shapes 2026-09-25 (#148).** The `kb_article` destination of `POST /v1/sessions/publish`: the ticket's company mapped to a Hudu company (ST-097), the article created as a draft under it with the note as escaped HTML, the ticket named at the foot and each included screenshot uploaded against the article (AC1, AC3's fallback); `kb_candidate: false` keeps the pane's toggle off with the reason (AC2, ST-078). The real check with a Hudu key is the owner's (`docs/integrations/hudu.md`).

**Description:**
Note → draft article scoped to mapped company/central KB; images inline if supported else link to ticket attachments.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116, ST-122
- ⛓️ **Blocked By:** ST-078, ST-095

**Acceptance Criteria:**
- [ ] KB on → draft article exists under correct company
- [ ] `kb_candidate: false` → toggle default off with reason
- [ ] Article links to ticket; images render or fallback link works

**Agent brief**
- Read: INV-1
- Write: `/backend/src/Providers/Hudu/Articles.cs`, endpoint `POST /v1/publish/article`
- Verify: provider tests
---

---
### **ST-097 · Map ConnectWise companies to Hudu companies**
- **Epic/Feature:** INTEG
- **Priority:** Medium
- **Estimate:** 3
- **Status:** **Server half done 2026-09-25 (#148).** `CompanyMapper`: an identical name (case and spacing aside) is `exact` and remembered without asking (AC1); a name that differs only in punctuation or a legal suffix is `likely` and offered, never assumed; two candidates are none. An unmapped company fails the article with `needs_mapping` and the offer, and `PUT/GET/DELETE /v1/integrations/hudu/companies` remember, list and forget a mapping by hand (AC2's memory, AC3's data). Since the 2026-10-12 review (S-71) a tenant's mappings are forgotten when Hudu is removed or connected to another site, since a company id names a customer only on its own site; a new key for the same site keeps them. A remembered mapping is used only while Hudu's list still has its id under the name it was made with; otherwise it is forgotten and the publish asks again, so a mapping saved during a move cannot file an article under the new site's holder of that number. **Client half done 2026-09-25:** the publish pane acts on `needs_mapping`: the platform's companies in a picker beside the result, the choice sent with `map_company` and remembered, the article sent again on its own (AC2: unmatched → prompt once at publish). **Owed:** the Settings screen (AC3, ST-081), which reads the same endpoints. **PSA company checked 2026-11-16:** `PUT /v1/integrations/hudu/companies` looks the PSA company up in the tenant's PSA before saving (`IPsaProvider.FindCompanyAsync`; ConnectWise `GET /company/companies` by exact name, a number being a name too), saves it under the PSA's own spelling and forgets a row kept under the spelling sent, refuses a company the PSA does not have with `400 no_such_psa_company`, and refuses with the provider's words when the PSA cannot answer; nothing is cached. A publish's exact match is remembered only under the spelling of a company the PSA confirms; otherwise the article is filed and nothing is remembered. The per-device limit of 500 new PSA companies a day it replaces is gone; the 30 changes per device in ten minutes and the owner's `device_slowed` row stay. The ConnectWise condition syntax is to be seen working in the sandbox check (`docs/integrations/connectwise.md`).

**Description:**
Per-tenant mapping auto-matched by name with confidence, user-correctable in Settings.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-092, ST-095

**Acceptance Criteria:**
- [ ] Identical names → `confidence: exact`
- [ ] Unmatched → prompt once at publish, remembered
- [ ] Editable in Settings → Integrations

**Agent brief**
- Read: Spec §5 S7 mapping table
- Write: `/backend/src/Mapping/*`, Settings binding
- Verify: `MappingTests`
---

---
### **ST-098 · Metrics ingestion for pilot KPIs**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 2
- **Status:** **Done 2026-09-25.** `shared/contracts/session-metric.v1.json` is the field list (the session id, counts and times, the edit ratio, published) with no string but the id, checked by reflection on both sides (AC1, INV-10). The service queues one metric when a draft lands and again when a publish lands, through the outbox so an offline afternoon queues it, and only when telemetry is on (`SCREENTRAIL_TELEMETRY=1` until ST-081's toggle; off means nothing is queued, AC2). The edit ratio is the share of the draft's steps changed, added or removed between the draft as first written (`original_draft_json`, store migration 0010) and as published. `POST /v1/metrics/sessions` replaces the row on a retry; the Postgres view `weekly_tenant_metrics` gives sessions, published sessions, edit rate, session minutes and minutes saved per tenant per ISO week (AC3), with "five minutes per published note" as the working assumption named in the migration until ST-110 measures it.

**Description:**
Anonymized per-session metrics to `session_metrics`; respects telemetry off; offline queue.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116, ST-120
- ⛓️ **Blocked By:** ST-008

**Acceptance Criteria:**
- [ ] No note text, ticket summary, company or transcript in payload (INV-10)
- [ ] Telemetry off → nothing posted
- [ ] SQL view: edit rate and minutes saved per tenant per week

**Agent brief**
- Read: INV-10; Spec §5 S6 telemetry field list
- Write: `/backend/src/Metrics/*`, client `/client/ScreenTrail.Service/Metrics/*`
- Verify: schema test rejecting content fields
---

---
### **ST-099 · Web frontend scaffold (tenant onboarding + admin shell)**
- **Epic/Feature:** INTEG
- **Priority:** High
- **Estimate:** 5
- **Status:** **Built 2026-10-31, not yet run against a real Google account** (ADR-0009 Proposed). Owners sign in with Google, the owner's choice: Google Identity Services in the page hands an ID token to `POST /v1/admin/session`, which checks it server-side (RS256 against Google's published keys, cached 5 minutes to a day and fetched at most once per five minutes for an unknown key, failing closed; issuer, audience equal to `Admin:GoogleClientId`, expiry with no grace, verified address) and answers with an admin session: a ScreenTrail token with its own audience in an HttpOnly, Secure, SameSite=Strict `__Host-` cookie, a double-submit CSRF header on every change, and a session version that sign-out moves on so a copied cookie stops at once. No client id, no sign-in (501). The first sign-in of an address on `Admin:SignupAllowlist` (empty by default: nobody) asks for the organisation's name and creates the tenant with `Admin:NewTenantSeats` (5) and that person as its one owner. Owner routes under `/v1/admin`, every query scoped by the session's tenant: technicians, devices and seats used of total, invites (ST-010's hashed 72-hour code, returned once to hand on), revoke a device, the policy read and set (every field required, ranges refused rather than clamped, every-window capture confirmed, INV-5), integration status for ConnectWise and Hudu (connected, last test, never a credential), and the client download link (`Admin:ClientDownloadUrl`, empty says so). The web app (`web/src/admin/*`) has the sign-in page with a "not configured" state, the first-run screen, and the shell with Technicians and seats (code shown once with Copy, revoke on a second click, the list read again every fifteen seconds so an activation shows up), Policy, Integrations and Download client, light by default on the shared tokens. AC1 is `TheOwnerSignsUpInvitesATechSetsAPolicyAndSeesTheDeviceActivate` over HTTP; AC3: Lighthouse accessibility 100 on every page in both themes (2026-10-31, `docs/dev/web-admin.md`). Device tokens never open an admin route and admin sessions never act as a device (`AdminAccessTests`, every route enumerated). **Hardened 2026-11-01** (ADR-0009 "Hardening"): the sign-in nonce, sign-in, signup and device activation are rate limited per client address (10 a minute by default, 429 with Retry-After and no body, before the token verifier; a call another site's page started refused before it is counted; sign-out never counted; forwarded headers read only from proxies listed in `ForwardedHeaders:KnownProxies`/`KnownNetworks`, empty by default, whatever `ASPNETCORE_FORWARDEDHEADERS_ENABLED` says); every Google ID token must carry a single-use nonce the page asked for (`POST /v1/admin/session/nonce`, 10 minutes, HMAC-signed so handing one out stores nothing, its hash written as a primary key in the same save as the session or the tenant so a replay is a key conflict); every API answer, unhandled errors included, carries a closed CSP and the related headers unless the route set its own (the demo PSA page keeps its styles); the device client says a 429 in words, and the page's headers (`web/security-headers.ts`) are sent by `vite preview` and, since 2026-11-01, by the deployment's Caddy, which generates them from that file (ST-007, `deploy/`), with a CSP that is Google's GIS list plus inline styles, which the GIS client needs. Lighthouse accessibility stayed 100 on every page with the CSP on. **Browser tests 2026-11-04** (ADR-0009 "Testing in a real browser"): a Playwright suite (`web/e2e`, Chromium, `@playwright/test` 1.64.1, `@axe-core/playwright` 4.14.0) drives the built page with the deployment's headers against the real backend on Postgres in the Web job, from sign-in through first-run signup, the invite code shown once, a device activating, the two-click revoke, the policy editor with INV-5's confirmation, integrations without a credential and the download link to sign-out ending a copied cookie, with the page's headers, zero CSP violations and axe-core (no serious or critical) on every page; Google is a stand-in signed with a key made per run, which the backend trusts only through `Testing:GoogleSigningKeys`, refused at startup outside Development. **Owed:** the owner's OAuth client id and a run with a real Google account under the CSP; a host and a name for `deploy/`, which already lists its proxy in `ForwardedHeaders:KnownProxies` (ST-007); the owner's decisions listed in ADR-0009; the mail provider for invites (ST-007); the v1.1 dashboard. **2026-11-15** (security review, owner decision): the Integrations page connects, replaces, tests and disconnects ConnectWise and Hudu (`/v1/admin/integrations/{provider}`, CSRF on every change), shows who connected each and the last 20 credential and mapping changes with who made them, and never any part of a secret; ADR-0009 decision 6 is superseded.

**Description:**
React + TS on shared tokens per Spec §5 S9: sign up/in, technicians and seats, policy editor, integration status, client download.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116, ST-120
- ⛓️ **Blocked By:** ST-010, ST-016, ST-047

**Acceptance Criteria:**
- [ ] Owner can sign up, invite a tech, set a policy, see device activate
- [ ] Uses `tokens.json`; light default; matches client
- [ ] Lighthouse accessibility ≥ 95

**Agent brief**
- Read: Spec §5 S9, §2, §7
- Write: `/web/src/**`
- Verify: `npm test`; Lighthouse report; screenshots
---

## Phase 7: Release, Deployment & Pilot (Epic: RELEASE)

---
### **ST-110 · Stage 0 baseline measurement at the pilot MSP**
- **Epic/Feature:** RELEASE
- **Priority:** Urgent
- **Estimate:** 2
- **Status:** Open. Needs the pilot MSP (owner).

**Description:**
Two-week measurement of documentation minutes per ticket (≥ 3 techs, ≥ 40 tickets) plus 5 interviews; go/no-go and detection priority.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116
- ⛓️ **Blocked By:** None

**Acceptance Criteria:**
- [ ] Baseline recorded
- [ ] Remote-tool usage split recorded
- [ ] Go/no-go note (baseline < 3 min/ticket escalates)

**Agent brief**
- Read: Spec §8
- Write: `/docs/pilot/stage0-baseline.md`
- Verify: doc merged
---

---
### **ST-111 · Pilot agreement, privacy policy, DPA template**
- **Epic/Feature:** RELEASE
- **Priority:** Medium
- **Estimate:** 2
- **Status:** Open. Needs the pilot MSP and a lawyer's read of `docs/legal/consent-guidance.md` (owner).

**Description:**
Lightweight pilot agreement, plain-language privacy policy, DPA template based on the data-flow doc.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116
- ⛓️ **Blocked By:** ST-114

**Acceptance Criteria:**
- [ ] Reviewed once by a lawyer or reputable template service
- [ ] Privacy policy at a public URL linked from installer and web
- [ ] First external MSP signs before install

**Agent brief**
- Read: ST-114 output
- Write: `/docs/legal/*`
- Verify: URL live
---

---
### **ST-112 · Signed Windows installer (silent install, auto-start, clean uninstall)**
- **Epic/Feature:** RELEASE
- **Priority:** High
- **Estimate:** 5
- **Status:** **Partial 2026-10-27, updated 2026-11-04: built and smoke-tested unsigned; signing waits for the certificate.** ADR-0007 (Proposed) chooses a per-machine MSI built with WiX 5 plus `ScreenTrail-Setup.exe`, which installs the Visual C++ runtime Whisper's natives need and then the MSI. Both processes are published self-contained and single-file for the installer only (`client/Packaging.props`), natives beside them in Program Files, the service as a Windows program; the service starts at every sign-in from the machine Run key. `installer/build.ps1` builds both, `installer/sign.ps1` is the one signing step (Azure Artifact Signing or a store certificate, SHA-256, RFC 3161 timestamp, one signer), skipped with a notice when not configured. CI's **Installer (Windows)** job, on the hosted runner, runs `installer/smoke-test.ps1` on every client change: silent install, the installed service starting and the installed UI rendering, an upgrade that keeps user data while the service runs, silent uninstall leaving no files, Run value, shortcut, process or Programs entry, and the setup program round with a link planted where the data folder was. **AC2 and AC3 pass there** (`/qn` exits 0 with no restart; MSI 94 MB, setup program 112 MB). **Uninstall, by design:** a user's data folder is deleted only while that user is signed in, with their own rights; for anybody else only the store's key and the device's credentials are removed, file by file through handles that refuse links, so the store left behind cannot be read; everything left is counted in the uninstall log, and "Delete everything" in Settings stays the full erase while ScreenTrail is installed (INV-12; `docs/dev/installer.md`; the owner confirms this default in ADR-0007). The install folder cannot be moved out of Program Files, and CI's signing credential (OIDC, no secret) reaches only its signing steps. **AC1** (no SmartScreen or antivirus warning on a fresh Windows 11) needs the certificate: switching it on is `docs/dev/installer.md`, and the signed job runs on main once `SCREENTRAIL_SIGNING` is true. **No restart for a held file:** the uninstall step waits until no other program has an installed file open (#247), and so, since this follow-up, does the old version's removal during an upgrade, through the installed service's `--upgrade-release` mode (stops running copies and waits, nothing else); the smoke test upgrades three ways (msiexec `/qn`, the update installer's `/passive`, the setup program) with another process holding the service executable and requires exit 0 and nothing left for a restart. Upgrades from builds without that mode can still end in 3010 once (ADR-0007). **2026-11-01:** the capture service answers Windows' requests to close (sign-out, shutdown, Restart Manager, `WM_CLOSE`) through a hidden window and exits by itself with its store closed; a recording in progress is left for recovery as partial, as after a crash (ST-020). It and the UI register for Restart Manager's restart, so another program's installer that closes it starts it again, watching, not recording, and it never runs elevated, as another user, or in session 0 (INV-6). The smoke test checks Restart Manager's request to the service and the UI, the restart, and that an uninstall's step finds no running copy left to end. **2026-11-04: the stop time mid-recording is measured automatically.** `StopTimeTests` (Windows tests) runs the real `CaptureHost`, composed as `Program.cs` composes it, over a throwaway folder and a pipe of its own (`CaptureHostPaths`, which keeps the key, the device credential and the IPC token inside the data folder so Delete everything always reaches them; the service itself always uses the product's), with no backend address or device token. It records with the input hooks in and a synthetic window of a remote-tool class in front, marks a burst of moments, and asks it to close by sign-out, Restart Manager and `WM_CLOSE`. It requires a frame still waiting for OCR and redaction at the ask, the store closed within the 4 s budget (WM_ENDSESSION answered only then), no `-wal` or `-shm` left, the next start of the real service recovering the session as partial, and every kept frame's OCR text carrying a word from the test window, with the session still recording at the ask; it refuses to run while a visible window on its desktop looks like a real remote-support session (a remote tool's window, or a browser titled with one), counted, never named. It runs on the hosted runner and in the laptop's capabilities job, where the sign-out case also requires the microphone and the speech model in memory. Hosted: 38 to 115 ms with one frame in flight; laptop: 98 to 191 ms (run 41927796271, 2026-11-04). A quiet room gives Whisper nothing to transcribe, so a stop in the middle of a transcription is not what it measures. **2026-11-05:** with sound at the laptop's microphone the sign-out ran past the budget twice (runs 42031407710, 42051212812), the speech model's disposal waiting for a native call. **Owner's decision: the stop does not wait for a transcription in flight.** It is told to abort, the segment is dropped (never half-kept), and the recogniser's disposal waits at most 500 ms before leaving the call to end by itself or with the process; a count is logged (#262). `SpeechUnloadTests.AStopDoesNotWaitForATranscriptionInFlight` holds it on the laptop, since #263 with ten minutes of audio in flight: the disposal must return within 500 ms plus 150 ms and the abort be answered within 3 s. `StopTimeTests.TheProcessEndsWithATranscriptionStillInFlight` (laptop only) requires a process left with a call still running to exit with code 0 within 5 s. On #263's final head (run 42526106737): disposal 505 ms, process exit 140 ms, the sign-out stop 168 ms. Owed: on the laptop with UAC on, an elevated third-party installer closing the service, and the copy Restart Manager starts again running at medium integrity or refused by the start guard (#251); the owner's choice of whether to refuse Restart Manager while recording, and whether the UI stays registered for restart (ADR-0007).

**Description:**
EV-signed MSI/EXE; per-user/per-machine; `/quiet`; service at login; uninstall removes binaries, store, tokens, models, tasks.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-113, ST-116
- ⛓️ **Blocked By:** ST-011, ST-071, ST-083

**Acceptance Criteria:**
- [ ] Fresh Win 11 + Defender: no SmartScreen/AV warning
- [ ] `/quiet` completes silently; service starts next login
- [ ] Uninstall leaves nothing; installer < 250 MB excl. models

**Agent brief**
- Read: INV-12
- Write: `/installer/**`, CI release job
- Verify: VM install/uninstall log
---

---
### **ST-113 · Auto-update channel**
- **Epic/Feature:** RELEASE
- **Priority:** Medium
- **Estimate:** 3
- **Status:** **Partial 2026-10-29: built and tested; switched off until the owner creates the key and the hosting.** ADR-0008 (Proposed). The capture service checks `<feed><channel>/win-x64.json`, an ECDSA P-256 signed manifest it believes only after the signature verifies with a key compiled into the client (`shared/release/update-trust.json`, empty until the owner fills it in, so no build makes an update request yet), under its own egress purpose to the compiled-in hosts only, never under local-only unless the tenant's admin allows it, with no credential or device in the request, and only after this run's first policy fetch. It refuses and logs a bad signature, another channel or architecture, a downgrade or a replayed older release, an installation older than the minimum, a package host it does not trust, and a malformed hash or size (**AC2**). A newer release downloads while no session is recording and is kept only if its size and SHA-256 match; the tray announces it once, only when no session is running, and Settings → Updates offers Install only then (**AC1**). Install re-checks the package through a write-locked handle (hash, Authenticode, timestamp, publisher by identity rather than leaf certificate), holds every session start, and starts `msiexec /i /passive /norestart`, which asks for an administrator's approval; no privileged ScreenTrail process is added. The channel (stable or pilot) is chosen in Settings unless the admin's policy locks it, and the admin sets the interval and the local-only exception (**AC3**; INV-11; backend and contract carry the four fields). CI signs every build on main for pilot only, through Key Vault and the signing job's OIDC token, skipped until configured; stable is signed only by the hand-started `promote-stable` workflow in the owner's `release-stable` environment, which fails closed until it exists. Since the 2026-11-15 security review each signing key is trusted for one channel only (pilot or stable), checked by the client. Still owner: the two Key Vault keys and their two app registrations (one per channel), the hosting (ST-007), the two environments' settings, and the UAC prompt checked on the laptop with the first signed build (`docs/dev/installer.md`, "Updates").

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-007, ST-112

**Acceptance Criteria:**
- [ ] Background download; prompt only when idle
- [ ] Signature mismatch rejected and logged
- [ ] Channel selectable in Settings

**Agent brief**
- Read: ST-112
- Write: `/client/ScreenTrail.UI/Update/*`, release feed manifest (also `/client/ScreenTrail.Core/Update/*`, `/installer/update-manifest.ps1`, `.github/workflows/promote-stable.yml`, `/shared/release/*`)
- Verify: `UpdateTests`
---

---
### **ST-114 · Privacy & data-flow documentation and security questionnaire pack**
- **Epic/Feature:** RELEASE
- **Priority:** High
- **Estimate:** 3
- **Status:** Partial. Three documents merged 2026-09-15 (#51, #52); AC1 security-lead review outstanding (needs an MSP security lead: owner).

**Description:**
Plain-language data-flow doc with diagram (two-stage frames, scope), technician consent guidance, ≥ 40 pre-filled questionnaire answers referencing the threat model.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-111, ST-116, ST-123
- ⛓️ **Blocked By:** ST-012, ST-045, ST-046

**Acceptance Criteria:**
- [ ] Reviewed by an MSP security lead
- [ ] Consent sheet lists all-party states and script
- [ ] ≥ 40 answers

**Agent brief**
- Read: Guide §3 invariants; Spec §5 S6 data-flow explainer (keep consistent)
- Write: `/docs/security/data-flow.md`, `/docs/security/questionnaire.md`, `/docs/legal/consent-guidance.md`
- Verify: reviewer sign-off noted
---

---
### **ST-115 · Red-team the redaction pipeline**
- **Epic/Feature:** RELEASE
- **Priority:** Urgent
- **Estimate:** 3
- **Status:** **Round one done 2026-09-25** (`docs/security/redteam-01.md`): 41 adversarial inputs at the text level (the path every frame's OCR and every transcript segment take) with the default policy. Twelve findings: ten secrets that survived (dotted SSNs and cards, GitHub fine-grained tokens, Azure account keys, Google OAuth and API keys, SendGrid keys, Slack webhook URLs, PGP key blocks, `pass:`) and two ordinary sentences that lost a word to the spoken-password rule; every one fixed in the pattern library with its regression in `RedTeamTests`, and the accepted gaps written down with their reasons. **Round two** (real screenshots through the VM harness and the speech model's own output) waits for ST-013.

**Description:**
≥ 30 adversarial scenarios through the VM harness; fix or document every finding.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-116
- ⛓️ **Blocked By:** ST-013, ST-040, ST-042, ST-043

**Acceptance Criteria:**
- [ ] Zero secrets in any readable frame, transcript or draft
- [ ] Every failure fixed or added to defaults with regression test
- [ ] `/docs/security/redteam-01.md`

**Agent brief**
- Read: INV-1, INV-6
- Write: `/tests/e2e/redteam/*`, report
- Verify: harness run green
---

---
### **ST-116 · End-to-end pilot at partner MSP (M2/M3 exit)**
- **Epic/Feature:** RELEASE
- **Priority:** High
- **Estimate:** 5
- **Status:** Open.

**Description:**
3+ techs, ≥ 50 sessions; compare to Stage 0; weekly feedback into backlog.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-120, ST-121
- ⛓️ **Blocked By:** ST-031, ST-084, ST-093, ST-094, ST-096, ST-098, ST-099, ST-110, ST-111, ST-112, ST-114, ST-115

**Acceptance Criteria:**
- [ ] Median documentation time reduced ≥ 60% vs baseline
- [ ] Median edit ratio < 25%
- [ ] Zero credential/PII incidents
- [ ] ≥ 80% of observed remote sessions captured

**Agent brief**
- Read: Spec §8
- Write: `/docs/pilot/weekly-*.md`
- Verify: metrics view export
---

---
### **ST-120 · Admin dashboard (web), v1.1**
- **Epic/Feature:** RELEASE
- **Priority:** Low
- **Estimate:** 8
- **Status:** Open.

**Description:**
Per Spec §5 S9 dashboard section; no session content.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-010, ST-047, ST-098, ST-099, ST-116

**Acceptance Criteria:**
- [ ] 8-week charts of minutes saved and edit rate
- [ ] Drafts > 24 h highlighted per tech
- [ ] Seat/policy changes reflect in clients within 5 minutes

**Agent brief**
- Read: Spec §5 S9
- Write: `/web/src/dashboard/**`
- Verify: screenshots; tests
---

---
### **ST-121 · Second PSA connector (HaloPSA), v1.1**
- **Epic/Feature:** RELEASE
- **Priority:** Low
- **Estimate:** 5
- **Status:** Open.

**Description:**
HaloPSA `IPsaProvider` passing contract harness; no Review UI changes.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-090, ST-116

**Acceptance Criteria:**
- [ ] Note and time entry on a HaloPSA ticket
- [ ] Contract harness passes
- [ ] Only Settings PSA type changes

**Agent brief**
- Read: ST-090, ST-091
- Write: `/backend/src/Providers/HaloPsa/*`
- Verify: contract tests
---

---
### **ST-122 · Duplicate-fix detection and KB linking, v1.1**
- **Epic/Feature:** RELEASE
- **Priority:** Low
- **Estimate:** 3
- **Status:** Open.

**Description:**
Embed redacted note; search existing Hudu articles; offer "link existing" above threshold.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-096

**Acceptance Criteria:**
- [ ] ≥ 0.85 similarity → "Similar article found" with link option
- [ ] Linking appends ticket reference
- [ ] Embeddings from redacted text only

**Agent brief**
- Read: INV-1
- Write: `/backend/src/Kb/Dedupe/*`, Review KB toggle binding
- Verify: `DedupeTests`
---

---
### **ST-123 · End-user call-audio consent workflow, v1.2**
- **Epic/Feature:** RELEASE
- **Priority:** Low
- **Estimate:** 5
- **Status:** Open. v1.2; needs legal review of the consent flow before it starts.

**Description:**
Implements Spec §5 S10; `end_user` diarization; redaction extended; off by default.

**Dependencies & Blockers:**
- 🛑 **Blocks:** None
- ⛓️ **Blocked By:** ST-027, ST-114

**Acceptance Criteria:**
- [ ] No end-user audio until consent confirmed
- [ ] Consent timestamp and script version in audit log
- [ ] Diarization ≥ 90% correct on test call

**Agent brief**
- Read: Spec §5 S10, INV-9 (this ticket amends it under consent)
- Write: `/client/ScreenTrail.Service/Speech/EndUserAudio/*`, `/client/ScreenTrail.UI/Consent/*`
- Verify: `ConsentTests`
---

### **ST-124 · The public website**
- **Epic/Feature:** RELEASE
- **Priority:** Medium
- **Estimate:** 3
- **Status:** Built (2026-11-18): `site/`, Astro static pages on Cloudflare Workers with static assets, the
  pilot form as the one Worker route (`docs/dev/site.md`). Not yet deployed: needs the domain and a
  Cloudflare account (ST-007), the pilot inbox, and the owner's read of the copy.

**Description:**
The draft landing page (artifact 740bacdb, the owner's direction of 2026-11-13) as the real public site,
with the pages a security lead looks for (security and privacy, vulnerability disclosure and
`security.txt`, privacy notice, accessibility statement) and a pilot form. Decided 2026-11-18 after a
weakness review: no cookies, analytics or third-party requests; a Content-Security-Policy with no inline
code and Trusted Types; the copy held to the product as built.

**Dependencies & Blockers:**
- 🛑 **Blocks:** ST-110 (pilot recruiting has a page to point at)
- ⛓️ **Blocked By:** ST-007 (domain, Cloudflare account) for deployment only

**Acceptance Criteria:**
- [x] Every page passes axe for WCAG 2.2 AA, reflows at 400% zoom and works without JavaScript
- [x] The build fails if a page needs an inline script or style or loads anything from another site
- [x] The pilot form sends one plain-text email to a fixed inbox, stores nothing and logs no content
- [x] No claim on the site goes beyond `docs/STATUS.md` (no redaction guarantee, no results before the pilot)
- [ ] Deployed on the owner's domain from `main` only, with DNSSEC, CAA and DMARC records (`docs/dev/site.md`)

**Agent brief**
- Read: `docs/dev/site.md`, `docs/STATUS.md`, Spec §2.0 (brand)
- Write: `/site/*`, `/.github/workflows/site-deploy.yml`
- Verify: the Site job in CI (`npm test`, `npm run build`, `npm run e2e` in `site/`)
---

## Phase 8: Premium review (Epic: POLISH), 2026-11-26

The no-code review of the client and installer against a Linear, Raycast and 1Password bar. Evidence, findings (ids A-xx to E-xx, C-xx, D-xx, R-xx), the design system ("Quiet instrument") and the build order are in `reports/2026-11-26-premium-review/` (git-ignored; REPORT.md section 5 is this list). Each ticket below is one row of that build order; the finding ids carry the exact change. "Laptop" means the ticket cannot close without the Windows laptop (`windows-checklist.md`). Owner decisions are REPORT.md section 6.

### **ST-125 · Review bug fixes that need no design work**
- **Epic/Feature:** POLISH
- **Priority:** High
- **Estimate:** 2
- **Status:** Built (2026-11-26), merged (#379). C-O1 (the onboarding wordmark spelt "ScreenTail"), E-04 (diagnostics labelled dropped keystrokes "held"), B-33 (the inferred-step line clipped mid word), C-O5/E-09 (Continue on Remote tools dropped unsaved choices), X1 and R-04 (Privacy said notes were deleted and promised "minutes saved"), D-22 (All sessions rebuilt on every service event), D-23 (the coverage banner pushed the table down), D-24 (the strip toast moved the thumbnails), B-01 pressed label only (the Danger button went grey when pressed). Left for ST-139: restoring the All sessions selection across the reads that remain.

**Acceptance Criteria:**
- [x] Each finding has a test that fails on the old code where the Mac can run one (C-O1, E-04, B-33, C-O5, X1, D-22, D-24, B-01)
- [ ] CI renders show the wordmark, the inferred line, Diagnostics and Privacy as described (Windows CI)

**Agent brief**
- Read: `reports/2026-11-26-premium-review/REPORT.md`, the findings files named above
- Write: `client/`, Spec §9, this section
- Verify: `dotnet test` (Mac), the Windows CI screenshots

### **ST-126 · Window lifecycle bugs**
- **Findings:** D-01, D-02, D-03, D-05, D-07, D-08, D-09, D-13, C-H1/D-16, D-04 (D-06 moved to ST-127)
- **Blocked By:** none
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#380, landed on main by #393), laptop checks owed (`windows-checklist.md`: second monitor at another scale, Start while running, tray Open on a minimised window, sheet at 1080p 150%, a tray confirm with the shell closed, a dark open, the pill's paused words at the top right, the window's place across a dock and undock). Left: the diagnostics ring after 300 ms waits for ProgressRing (ST-130); the pill's card opening upward is ST-134; the onboarding window's saved place.

### **ST-127 · Tokens: design-system change log, generator emits `Radius.pill` 999, elevation, `Icons.xaml`, line heights, HC keys**
- **Findings:** A-29, A-30, A-31/B-57, design-system §13, D-06 (from ST-126: `layout.pane-padding-narrow` 16 under `rail-narrow-below`, then the shell's `MinWidth` 960; at 960 with the 24 padding All sessions' columns need 656 px of 646)
- **Blocked By:** none
- **Laptop:** Yes (fonts, round ends, icon coverage)
- **Status:** Built (2026-11-26), merged (#381, landed on main by #393). Tokens v0.7.0 with the "client" overrides (web and site layouts unchanged; their colours follow), Icons.xaml (A-29), the spacing scale in the frame, rail, banners and strip (A-30), the type roles with line heights (A-31), banner and chip colours, D-06 (MinWidth 960). Laptop: Segoe UI Variable faces, Radius.pill 999 corners, Fluent and MDL2 coverage (design system 15). Left for their tickets: `layout.hud-height` 40 (ST-134, with the pill), the rest of the text-role sweep, the motion helper (ST-128 onward).

### **ST-128 · Buttons and focus rings: seven styles, compact size, states, shortcut hint pattern**
- **Findings:** A-13, A-32/B-02, B-01, B-03 to B-07, B-53, A-14/B-08/E-22, B-32
- **Blocked By:** ST-127
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#382, landed on main by #393). All findings: the shared base with the pressed and disabled states (A-13 for buttons, A-32/B-02, B-01), the compact size at Looks right, Edit, Undo, Remove, Forget and the capture banner (B-03), Install update Secondary (B-04), DangerSolid in destructive dialogs (B-05), the leading delete icon (B-06), Link (B-07), Close Secondary on the sheet and the panel (B-53), the shortcut pattern and names (A-14/B-08/E-22, the pill's names included), focus ring radii (B-32), and `Button.Icon`. Laptop: hover and pressed of every style, the link underline, the rings at 100% and 150%, Narrator reading "Save" with its shortcut. Left for their tickets: Open disabled until a row is selected (A-13, ST-139), the loading ring (ST-130), `Chip`, `Nav.Item`, `Pill.Control`, `Rail.Link` and `Rail.FootItem` retired with their rows (ST-130, ST-131, ST-134).

### **ST-129 · Inputs and choices: fields, error and placeholder, combo, check box, radio, chip, segmented, slider, meter**
- **Findings:** B-09 to B-15, B-17 to B-19, A-18/B-20, A-19/B-21, B-23, B-30, B-13/E-26
- **Blocked By:** ST-127
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#383, landed on main by #393). All findings: the focus edge (B-09), the hover edge (B-10), minimum heights (B-11), `theme:Field` error and placeholder (B-12, B-13), labels and examples on the Privacy and Integrations fields (B-13/E-26), the 4 px label gap (B-14), three field widths (B-15), the combo (B-17), check box and radio states (B-18) and width (B-19), the check chip (A-18/B-20), the segments (A-19/B-21), the slider (B-23) and the meter with a new clipping signal (B-30). Laptop: the combo popup's shadow and ClearType, rings hugging the choices on Capture, the Also line wrapping at 960, the As line in high contrast, the retention slider drag, the meter clipping. Left for their tickets: moving each Settings error line into its field with `theme:Field.Error` (B-12, ST-140).

### **ST-130 · Feedback and surfaces: Badge, Banner, EmptyState, Toast, Tooltip, KeyCap, scroll bar, ProgressRing, Skeleton, Save bar; dead styles removed**
- **Findings:** A-02/B-24, B-25, A-11/A-12/B-26, A-08, A-28/B-27/D-18, B-28, B-31, A-33/B-29, B-46, B-16, B-22
- **Blocked By:** ST-127
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#384, landed on main by #393). All findings: one Badge with a tone and glyph (A-02/B-24), the grey changed mark (B-25), one Banner with a tone, title and glyph (A-11/A-12/B-26), the card-free empty state (A-08), the undo toast with its shadow behind the words (A-28/B-27/D-18), the tooltip and its timing (B-28), the one key cap (B-31), the thin scroll thumb (A-33/B-29), the Save bar and its Saving state (B-46), and the unused styles deleted (B-16) with the toggle switch (B-22); the new Skeleton, shown by the rail while it first asks (the rest of A-08). Laptop: the rail and table badges side by side in light and dark, the service-down bar and receipt banners, the toast and tooltip text for ClearType and the tooltip's corners and shadow, the tooltip delay and keyboard focus, the scroll thumb growing over a list, a slow save showing the ring, the rail's skeleton rows while the service starts. Left for their tickets: the skeleton in All sessions, the draft being written and the ticket picker (ST-139, ST-138, ST-136); Divider and Card.Group with the first screens that use them (ST-140); the toast's countdown bar, the skeleton's fade into content and holding the ring still under reduced motion (the motion helper, ST-144).

### **ST-131 · One selection treatment and rows: rail, foot nav, Settings nav, onboarding steps, table, thumbnails, HC**
- **Findings:** A-01, B-44, C-O3, A-03/D-25/E-27, A-04 to A-07, A-34, A-35/E-28, R-01
- **Blocked By:** ST-127, ST-130
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#385, landed on main by #393). All findings: one selection treatment, the fill and the 3 x 16 bar (A-01), Settings' nav rows (B-44), the onboarding steps (C-O3), the status chip on one line with its time apart, and full text for trimmed titles and cells (A-03/D-25/E-27), the rail search (A-04), rail row geometry and a pressed state (A-05), the group headings' x (A-06), the foot nav (A-07), the compact age (A-34), the token-driven high-contrast edge (A-35/E-28), and the Review render's selected row (R-01). Laptop: the rail, foot and Settings nav in light and dark with an open row; hover and press on rail and Settings rows; the chip at 1024 wide and at 150% while recording; the narrow rail's titles; real high contrast on the rail, table, Settings and onboarding (does a focused selected table row still show its focus outline over the edge?); the render job and shell-review's selected row. Left: adding selection to `Audit.TabAsync`'s high-contrast pass.

### **ST-132 · Gallery state matrix and the missing renders**
- **Findings:** B-56, C-H13, inventory gaps
- **Blocked By:** ST-128 to ST-131
- **Laptop:** No
- **Status:** Built (2026-11-26), merged (#386, landed on main by #393). The gallery is a state matrix (B-56): a plain catalogue of rows and states, `ForcedState` running each control's own hover, pressed and focus triggers, focus rings drawn as the shell's focus renders draw them, every badge and banner tone, the feedback pieces and a tooltip drawn on its own. focus-input scrolls its field into view or fails (B-56). The pill renders every state it has words for, its buttons hovered, pressed and focused, and at 150% and 200% (C-H13); CI expects 100 HUD shots. From the inventory: publish Failed and Not confirmed, Service connecting, the Save bar saving, the diagnostics panel paused and not capturing, and the note drafting. Laptop: the gallery, HUD, shell and note render jobs. Check that the forced states look like real hover, press and focus, that the tooltip image draws, and that the long out-of-scope name trims before the pill's buttons. Left from the inventory: the open combo's list and the pill docked right (C-H1), which a window render cannot show; Settings' Activation form and problem, Privacy editable and problem, Integrations checking and mapping problem, Updates checking and downloading; outbox rows; History's DiscardFailed; the two other Not discarded reasons; onboarding Try it running and the blocker; the strip's undo toast and the blur and OCR drawing.

### **ST-133 · Words: one vocabulary, live hotkey text, durations helper**
- **Findings:** E-01 to E-03, E-05 to E-08, E-11 to E-13, E-16 to E-18, glossary
- **Blocked By:** none
- **Laptop:** No
- **Status:** Built (2026-11-26), merged (#387). One commit per finding, spec v0.7.13. State words from one table (E-01, E-02: `SuppressionWords`). Chords as bound, from `HotkeyText`, set by the service's HotkeyHost and the UI's PipeCapture; the shortcut sheet lists the bound chords (E-03, owner decision 11). "Masking" and the sync glyph (E-05), "screenshot" (E-06), "All sessions" (E-07), `Durations` (E-08), "From the screen only" (E-11), no internal words, sizes and status codes to the log (E-12), the tray's names and one reason when the service is down (E-13, words part), empty screens by state (E-16), nav and heading alike (E-17), small copy (E-18), and the glossary: "your ScreenTrail admin" (owner decision 7), "this PC", "Mark a moment", "Screen text", "knowledge base". Left for ST-135: the tray's "Start the capture service" row and the banner's Start, which is wired to nothing yet (the not-discarded notice already points at it). Left for a backend ticket: the backend's own sentences still say "ScreenTrail owner". Laptop (optional): rebind Pause, then check the pill's tooltip, the tray and the shortcut sheet.

### **ST-134 · Recording pill**
- **Findings:** C-H2 to C-H12, D-17
- **Blocked By:** ST-127, ST-128, ST-130, ST-133
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#388). All findings but the C-H6 shadow: no ribbon cap (C-H5), word and clock apart (C-H4), vector and icon state marks (C-H3), finishing up in no hue (C-H12), word trimmed with min 240 (C-H2), shield and "Masking 3" (C-H11), ringless buttons (C-H8) with muted glyphs (C-H7), Stop 8 from Pause (C-H9), the card (C-H10), 40 tall with a border.strong edge, 2 px in high contrast (C-H6), ClearType (D-17), unknown in the paused hue (amendment 21). Owner decisions taken: amendments 20, 21 and 24 as written (Stop stays one click). Left: the level 3 shadow (needs a click-through margin on the layered window), the send-delay countdown after Stop (outbox flow), the card opening upward in the bottom third (optional). Laptop: Lock and Hide on Windows 10 (MDL2), ClearType fringes on the pill and an open combo (check C2), the button states over a busy desktop in light, dark and high contrast, the pill at 40 with a long app name.

### **ST-135 · Tray menu and balloon wording**
- **Findings:** C-T1 to C-T5, C-T7, D-31, E-13, E-14
- **Blocked By:** ST-127, ST-133
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#389). All findings: the rounded hover fill (C-T1), Windows 11 corners and 4 px padding (C-T2), the state row's undimmed glyph and semibold face (C-T3), 32 px rows with a quiet chord and a red Discard (C-T4), the header split into state and counts with a 360 px cap (C-T5), #FF6363 and the note badge (C-T7), icons reloaded on a scale change (D-31), "Start the capture service" in the tray and a working banner Start (E-13; ST-133 had renamed the rows and dropped the repeated reason), balloon titles, bodies and icons (E-14). Left: the taskbar monitor's DPI for the icon size waits for D-01. Laptop: the menu on Windows 11 and 10 at 100% and 150% (corners, shadow, hover, header glyph in colour, semibold family names), each balloon, the icons at 16 and 24 px in a real tray, a scale change and a dock, and Start from the banner and the tray with the service quit.

### **ST-136 · Review: envelope and receipt**
- **Findings:** A-15 to A-17, A-20, E-27, A-23 to A-25
- **Blocked By:** ST-128 to ST-131
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#390). All findings: the All sessions count as a Caption on the title's line (A-15; titles were 20/28 since ST-127), one reasons line under Discard and Publish that keeps its height (A-16), the bound ticket as words, not a box (A-17), 16 px pane gaps, a 176 px open timeline and the note's bar hidden while the form scrolls (A-20), the tooltips for trimmed text held by a test (E-27; the chip and rounding hint were built in ST-131 and ST-133), the receipt heading in its card with a tinted state disc and the mark on its own frame plate (A-23), icon marks and shared badge and link columns in 48 px rows (A-24), Display figures and one side card (A-25). Laptop: the Review pane at 1280 x 800 with the timeline open and at 1024 x 680 (one scroll bar), the envelope at 150% (the subject not cut by a reason), and the receipt in light, dark and high contrast.

### **ST-137 · Review: timeline, enlarged frame, strip**
- **Findings:** A-21/E-23/E-24, A-22, A-26, A-27, D-21, D-27
- **Blocked By:** ST-128 to ST-131
- **Laptop:** Yes
- **Status:** Built (2026-11-26), merged (#391). All findings: the timeline as a quiet baseline with named, reachable frame markers that follow the strip's selection (A-21, E-23), a disclosure toggle heard as expanded or collapsed (E-24), transcript lines as a time and words (A-22), the enlarged frame's one toolbar row (A-26), the flat strip on the grid with an Excluded badge and a dashed gap tile, plus the shell-review-strip render (A-27), an enlarged frame that opens at once and decodes off the UI thread (D-21), and thumbnails four at a time over skeletons with a 120 ms fade (D-27). Laptop checks: the Windows suite, the new and changed renders, and the open and load timing.

### **ST-138 · Note pane**
- **Findings:** B-34/E-11, B-35, R-02, B-36 to B-38, E-10
- **Blocked By:** ST-128 to ST-130, ST-133
- **Laptop:** Yes
- **Status:** Built (2026-11-27), merged (#392, landed on main by #400). All findings: a failed draft says why in plain words, with "Try drafting again" only when it can help and the reason carried over the pipe (E-10, IPC contract v16); E-11's words were in since ST-133; an inferred step is one badge line with no side stripe (B-34); a step stacks under a 560 px note with a 96 x 60 frame and no "screenshot N" line (B-35, R-02); quotes as Captions (B-36); a draft on its way as a ring and the note's shape (B-37); the footer in one size at 44 high (B-38). Follow-up: a `retry_draft` command so the live pane can offer Try drafting again. Laptop checks: the Windows suite and the note renders (default, narrow, pending, failed).

### **ST-139 · All sessions (including restoring the selection across reads, the rest of D-22)**
- **Findings:** A-09, A-10, R-03, A-13 (Open), D-22 (rest)
- **Blocked By:** ST-130, ST-131, ST-133
- **Laptop:** No
- **Status:** Built (2026-11-27), merged (#394, landed on main by #400). D-22 (the rest): the list is reconciled by id and the selection kept by id across a read and a filter change; A-10 and R-03: a Session column from the rail's fields, the numbers right aligned at the end, the left-out count a caption (the tool moved onto the Session line, since a Tool column no longer fitted 960 wide); A-09: the table is a rounded card ending under its last row with the actions under it; A-13: Open off until a row is selected (the shared disabled state was ST-128's). Laptop checks: the Windows suite (HistorySelectionTests) and the History renders.

### **ST-140 · Settings**
- **Findings:** B-12, B-39 to B-43, B-45, B-47 to B-49, E-15
- **Blocked By:** ST-129, ST-130
- **Laptop:** No
- **Status:** Built (2026-11-27), merged (#395, landed on main by #400). All findings: field errors as an edge and a glyph line under the field (B-12); the Microphone tile and a heading on every tile (B-39); tiles radius 8 (B-40); Your data not in red (B-41); list rows with Remove at the right and the mapping columns aligned (B-42); the check result's glyph (B-43); heading rhythm 32/12 (B-45; the title was already 20/28); the lock line (B-47); the data flow as five rows (B-48); Choice.Hint (B-49); the mapping table's headers and words (E-15). Left: section problems stay after their section (a refused save is the section's). Laptop checks: the Windows suite and the Settings renders.

### **ST-141 · Dialogs, shortcut sheet, diagnostics, access keys**
- **Findings:** B-50 to B-52, B-54, B-55, D-12, E-20, E-21, E-25
- **Blocked By:** ST-128, ST-130
- **Laptop:** Yes
- **Status:** Built (2026-11-27), merged (#396, landed on main by #400). All findings: the dialog as a surface over a footer (B-50); the hanging 20 px glyph and Secondary consequence (B-51); a notice without a banner (B-52); diagnostics values in Body, tabular and mono, the drawn dot (B-54); one line for an unanswered panel (B-55); surface captions on small windows and a border.strong edge on every window (D-12); access keys on buttons and Settings field labels (E-20); the Keyboard shortcuts rail row and F1 (E-21); the consequence as help text (E-25). Left: the dialog's service error and loading state (it closes before the service is asked); onboarding keeps the frame caption. Laptop checks: the Windows suite (title bar, dialog focus, save bar tests) and the renders.

### **ST-142 · Onboarding and first run**
- **Findings:** C-O2, C-O4, C-O6 to C-O8, D-30, C-T8, C-I4, C-I7
- **Blocked By:** ST-130, ST-131, ST-134
- **Laptop:** Yes
- **Status:** Built 2026-11-27, merged (#397, landed on main by #400; spec v0.7.22), one commit per finding; owner decision 4 decided "on". Waiting on the laptop: renders of every step, the Try it states, a hand install from Start, a silent install then sign-in. Not done: diagnostics' tray-pinned line (C-T8), the setup EXE's Launch (C-I4 b, ST-143).

### **ST-143 · Identity, installer, toasts**
- **Findings:** C-I1, C-I2/D-11, C-I3, C-I5, C-I6, C-T6/D-10
- **Blocked By:** ST-126; owner: legal name and signing certificate
- **Laptop:** Yes
- **Status:** Built 2026-11-27, merged (#398, landed on main by #400; spec v0.7.23) as far as it goes without the owner: C-I2/D-11, C-I1 (comments), C-T6/D-10 (real toasts, balloon fallback), C-I5 (standard setup window with Launch), C-I6 (owner decision 9 as recommended). Waiting on the owner: the legal name (`ScreenTrailPublisher` and both Manufacturer values), the About, Help and Update links and support contact (needs the domain), the code-signing certificate (C-I3). Waiting on the laptop: the bundle build, setup pages, toasts, names in Task Manager and Settings, the icon at 100% and 150%.

### **ST-144 · Speed, motion, text size**
- **Findings:** D-19, D-20, D-26, D-28, D-29, D-32, D-14, D-15
- **Blocked By:** ST-128 to ST-131
- **Laptop:** Yes
- **Status:** Built (2026-11-27), merged (#399, landed on main by #400). All eight findings: ReadyToRun and one theme at start (D-28), idle timers and cached preferences (D-29), the session opening before the PSA answers (D-19), the pane kept while the next loads (D-20 a), persistent pane hosts with a fade (D-26), the motion helper and DS 9.5 reduce motion (D-32), Text size (D-14), the taskbar overlay (D-15). Not done: the jump list, the draft filled in place (D-20 b), hiding the window on close, the per-template hover and popup motion, rows as minimums. Laptop: the Windows checks in spec v0.7.24.

---

### **ST-148 · Backend: package restore passes its audit again**
- **Why:** Restore checks every package against the published advisories and stops the build on a match. Since 2026-12-10 it stops on a package no project names (it arrives through the sign-in library), so the Backend, End to end and Web checks fail on every pull request before any code is built.
- **Acceptance criteria:**
  - AC1 `dotnet restore` of the backend solution passes with the audit on and no switch that turns it off.
  - AC2 The backend builds with no warnings and the 1830 existing tests pass, same names.
  - AC3 The hosted Backend, End to end and Web checks are green on the pull request.
  - AC4 No other package version changes; no audit, warning or analyzer setting is loosened.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#454). `backend/Directory.Packages.props` holds `Microsoft.Bcl.Cryptography` at 10.0.16 through central transitive pinning; restore passes with the audit on, 1830 tests pass, and the hosted Backend, End to end and Web checks are green (the Backend job's deploy step needed one re-run: the runner's port 443 was taken).

---

### **ST-153 · Installer: the pinned .NET runtime moves to 10.0.16**
- **Why:** The hosted build machine now ships the December .NET patch, so the Installer (Windows) check stops on every client pull request with "carries 10.0.16, not the 10.0.15 pinned". This is the monthly routine in `docs/dev/installer.md`, "The pinned .NET runtime".
- **Acceptance criteria:**
  - AC1 `installer/tools.json` pins both runtime packages at 10.0.16 with the SHA-256 of each, hashed from NuGet without running anything from them.
  - AC2 The Installer (Windows) check passes and its log prints both runtime lines with those hashes.
  - AC3 The installer checker's self-test still rejects every bad sample.
  - AC4 Nothing else in the installer changes.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#458). `installer/tools.json` pins both runtime packages at 10.0.16 with their SHA-256 (hashed from NuGet); the checker's self-test passes (246 bad samples rejected). The hosted Installer (Windows) check passes and its log prints the same two hashes.

---

### **ST-145 · Client tests: share the helpers that are exact copies**
- **Why:** Several test files in `client/ScreenTrail.Tests` carry private copies of the same small fake or helper. One shared copy each is less code to keep in step. No product code changes.
- **Acceptance criteria:**
  - AC1 Each helper that existed as exact copies exists once; the private copies are gone.
  - AC2 The Mac test run reports the same 5807 tests, all passing; the list of test names is unchanged.
  - AC3 No assertion is removed or weakened; a guard test file changes nothing but the shared fake it uses.
  - AC4 No new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-13), merged (#442). Eleven helpers shared (26 test files, 430 lines removed, 109 added; the idle timer tests keep their own clock, which one of their tests needs); the Mac run is 5807 tests before and after with the same names. Left alone because the copies differ: the three Diagnostics builders and the contrast parser in `RenderHarnessTests`.

---

### **ST-146 · Backend tests: one seed helper, one host wrapper, one sample publish body**
- **Why:** Many test classes in `backend/tests/ScreenTrail.Api.Tests` carry private copies of the same seeding method, the same test host wrapper and the same sample publish body. One shared copy each is less code to keep in step. No product code changes.
- **Acceptance criteria:**
  - AC1 Each of the three helpers exists once where the copies were identical; the private copies are gone.
  - AC2 The backend test run reports the same 1830 tests with the same names, all passing (the ten that need a real database stay skipped on a machine without one).
  - AC3 No assertion is removed or weakened; no file changed by an open pull request is touched.
  - AC4 No new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-13), merged (#443). Nine seeding copies now call `ApiFixture.SeedTechnicianAsync()`, one `WebApplicationFactoryHost`, two shared sample notes in `Publish/PublishNotes.cs` (17 test files, 299 lines removed, 142 added); 1830 tests before and after with the same names. Copies that differ were left alone.

---

### **ST-147 · Backend: one in-flight gate behind the publish and drafting limits**
- **Why:** The limit on publishes in flight and the limit on drafts in flight are the same counting logic written twice. One shared gate, with each limiter keeping its own numbers and words, is less code to keep in step. No behavior changes.
- **Acceptance criteria:**
  - AC1 Both limiters keep their own limits, wait times, codes and sentences, each pinned by a test.
  - AC2 A refused request gets exactly the same status, headers and body as before (test).
  - AC3 The backend test run reports the 1830 existing tests, same names, all passing, plus any added.
  - AC4 No new warnings; no route, setting name or response shape changes.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-13), merged (#444). The counting, the lease and the middleware live once in `Endpoints/InFlightGate.cs`; `PublishConcurrency` and `DraftingConcurrency` keep their names, limits, wait time, codes and sentences (364 product lines became 301). Seven tests written first in `InFlightLimitsTests` pin the exact sentences, the limits, the drafting refusal over HTTP, that the two count apart, and that a draft gives its place back after a failure or a cancel; 1830 tests became 1837, all passing.

---

### **ST-149 · Backend: remove unused members and repeated small blocks**
- **Why:** A few members nothing reads, and one error answer built by hand in several endpoint files, are code to keep in step for no gain. No behavior changes.
- **Acceptance criteria:**
  - AC1 Each removed member has no reference in the repository (search recorded in the pull request).
  - AC2 The operator commands `--rotate-vault-keys` and `--upgrade-vault-rows` behave as before (test written first).
  - AC3 Error answers and `Retry-After` headers are unchanged (tests).
  - AC4 The backend test run reports the 1830 existing tests, same names, all passing, plus any added; no new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#455). `ClaudePricing.Knows` and the unused `RateLimitOptions` registration are gone; both 16 KB limits come from `BodyLimits.Default`; the two vault commands live in `Vault/VaultCommands.cs` with one shared report; the mapping routes share one refusal helper. Twelve tests added (four limit rows, six vault command tests, two refusal bodies): 1830 became 1842, all passing. Not built: a shared `Retry-After` writer (each place rounds differently).

---

### **ST-150 · Client: remove unused History helpers and repeated status checks**
- **Why:** A few History helpers nothing calls, and a status check written out in more than one place, are code to keep in step for no gain. No behavior changes.
- **Acceptance criteria:**
  - AC1 Removed members have no reference left in the repository.
  - AC2 The History list, filters and rail show the same text (existing tests).
  - AC3 The test count changes only by the tests of removed code, each named in the pull request.
  - AC4 Hosted Windows CI green; no new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#456). The unused history filter, the rail's unused second-line helper and its duration pass-through are gone; one `SessionHistory.KnownStatus` replaces three copies of the status check; the rail's two age forms share their common part; `HistoryRow` has no unused defaults. 5807 tests became 5805 (five deleted with their dead code, three added), all passing on the Mac.

---

### **ST-151 · Client: one definition of busy and of the confirmed-action results**
- **Why:** "A session is being captured" and the results of the confirmed actions (mark as published, discard, delete everything) are each written out in more than one place. One definition each is less to keep in step. No behavior changes.
- **Acceptance criteria:**
  - AC1 Mark as published, discard and delete everything refuse and block in the same cases with the same words (tests).
  - AC2 Retention code is not changed by this ticket.
  - AC3 The test count changes only by tests named in the pull request.
  - AC4 No new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#457). The three confirmed actions share `ConfirmedResult.Blocked` and `ConfirmedResult.RefusedBy`; mark as published and the notices ask `SessionDiscard.Capturing`; `ShellState.Connected` calls `Observe`; the unused `MarkAsPublished.QuestionFor` and `ShellState.Capture` are gone. 5807 tests became 5816 (ten added first, one deleted with its dead code). Left alone: the retention job (hardware-checked folder), the tray menu and the update notices.

---

### **ST-152 · Client: remove unused Review, Settings and Timeline members**
- **Why:** Members nothing reads in the Review, Settings and Timeline logic are code to keep in step for no gain. No behavior changes.
- **Acceptance criteria:**
  - AC1 Removed members have no reference left in the repository (`research/` included).
  - AC2 `FilmstripTests`, `TimelineTests`, `CapturePanelTests`, `PrivacyPanelTests` and `TimelineAlignerTests` pass unchanged.
  - AC3 The test count changes only by tests named in the pull request.
  - AC4 No new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#459). `TranscriptLine.Display`, `IntegrationCard.IsConnectWise` and `AlignmentOptions` (with its unused parameter) are gone; the eight-second window is a private constant. 5807 tests, unchanged. Not done: a filmstrip helper (two lines saved) and a shared base for the Capture and Privacy panels (left alone).

---

### **ST-154 · Client UI: remove view-model members no screen binds (Review, Settings, Shell)**
- **Why:** View-model properties and methods that no screen, code or test names are code to keep in step for no gain. No behavior changes.
- **Acceptance criteria:**
  - AC1 Each removed member is named in no XAML, code or test.
  - AC2 Hosted Windows CI: the view-model tests pass and the render steps report 0 binding errors.
  - AC3 By hand (owner): Review, Settings and the shell look and behave as before.
  - AC4 No new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#460). Unbound members removed from the note editor, the publish pane, the Capture, Privacy and Integrations settings view models and `LiveShell`; 75 lines shorter. Mac: builds with 0 warnings, 5807 tests unchanged. Waiting on hosted Windows CI (view-model tests, renders with 0 binding errors) and the owner's look at Review and Settings (AC3).

---

### **ST-155 · Client UI: remove unused members and exact copies in Render, Gallery, Diagnostics, Onboarding**
- **Why:** Members nothing names and blocks written twice in the render code, the gallery, the Diagnostics panel and the first-run wizard are code to keep in step for no gain. No behavior changes.
- **Acceptance criteria:**
  - AC1 Each removed member is named in no XAML, code or test.
  - AC2 Hosted Windows CI: the view-model tests pass and the render steps report 0 binding errors.
  - AC3 By hand (owner): the Diagnostics panel, the gallery and the first-run wizard look and behave as before.
  - AC4 No new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#462). One visual tree walk and one hex colour parser instead of two each; the Diagnostics view model shows Core's rows directly and asks the service in one place; unused gallery names, wizard properties and a palette name are gone; 53 lines shorter. Mac: 0 warnings, 5808 tests (one added). Waiting on hosted Windows CI (view-model tests, renders with 0 binding errors) and the owner's look at Diagnostics, the gallery and the wizard (AC3).

---

### **ST-156 · Backend: prove the caller with one query**
- **Why:** Every signed-in device request asks the database twice to prove the caller: once for the device with its technician, once for the tenant. One question answers both, which takes one round trip off every request. Who is let in and who is refused does not change.
- **Acceptance criteria:**
  - AC1 Every refusal case answers exactly as today: an unknown or revoked device, a disabled technician, a technician of another tenant, a token naming another tenant or technician, a missing or disabled tenant, a token without its claims (tests written first against today's code).
  - AC2 The caller check sends one database command per request (test; two before).
  - AC3 Tenant isolation and revocation tests pass unchanged.
  - AC4 No migration, no route or response change.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#461). `CallerCheck.ReadAsync` reads the device, its technician and the tenant in one query (two before; a test counts the commands). Fourteen tests in `CallerCheckTests`, written first and passing against the old code, pin who is let in and every refusal. 1830 tests became 1844, all passing on the Mac. Waiting on the hosted Backend job's run against a real Postgres.

---

### **ST-157 · Windows tests: share exact-copy fakes**
- **Why:** A few fakes and fixed clocks in the Windows-only test project are written out, identically, in more than one test file. One copy each is less to keep in step. No test changes what it checks.
- **Acceptance criteria:**
  - AC1 Hosted Windows CI reports the same 667 tests with the same names and the same skips.
  - AC2 No assertion is removed or changed.
  - AC3 The measurement tests under `Performance/` are not touched by this ticket.
  - AC4 No new warnings.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#463). One shared `SameImageForEveryFrame`, `OneSnapshotService` and `FixedTime` replace seven identical copies in the Windows-only tests; no assertion, test name or attribute changed. The Mac compiles them; waiting on hosted Windows CI for the same 667 tests. Not done: the two measurement-test findings under `Performance/` (they need a Windows test machine).

---

### **ST-158 · Web: one error banner component; remove unused parameters and exports**
- **Why:** The admin pages write the same error banner markup out page by page, and a few parameters and exports are used by nothing. One component and less dead code is less to keep in step. No behavior changes.
- **Acceptance criteria:**
  - AC1 Every error banner renders the same element, role and class as before (tests find it by role).
  - AC2 Unit tests and end-to-end tests pass with the same counts.
  - AC3 The built bundle is not larger (both sizes in the pull request).
  - AC4 `package.json` and the lock file are not changed.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#464). One `ErrorBanner` component replaces eleven copies of the same markup (pinned by tests written first); revoke, switch off and withdraw share one helper; an unused parameter, three exports and an end-to-end setting are gone. Unit tests 70 became 85, end-to-end 5 of 5. AC3 is open for the owner: the script is 763 bytes smaller as built and 23 bytes larger compressed.

---

### **ST-159 · Site: remove style rules nothing uses and markup written twice**
- **Why:** The marketing site carries style rules no page uses, a few rules written twice, and one block of page source written twice. Removing them makes the pages slightly smaller and leaves less to keep in step. Nothing a visitor sees changes.
- **Acceptance criteria:**
  - AC1 Screenshots of all pages, desktop and phone, are identical before and after.
  - AC2 End-to-end tests and accessibility scans pass.
  - AC3 The built CSS size before and after is in the pull request.
  - AC4 By hand (owner): the home page looks the same.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#465). The home page's repeated screenshot block and window bar are two components; unused and doubled style rules are gone (built CSS 82,369 to 81,025 bytes). All 16 page screenshots (8 pages, desktop and phone) are byte-identical before and after; end-to-end 78 passed, 4 skipped, unchanged. Waiting on the owner's look at the home page (AC4).

---

### **ST-160 · Site: the home page script does less work per scroll frame**
- **Why:** While a visitor scrolls the home page, the script writes values that have not changed, every frame. Writing only what changed is less work for the browser. Nothing a visitor sees changes.
- **Acceptance criteria:**
  - AC1 Screenshots at ten fixed scroll positions, desktop and phone, are identical before and after.
  - AC2 Script time per scroll frame, measured the same way before and after on a recorded scroll, is lower (both numbers in the pull request). No measured gain: the change is dropped.
  - AC3 End-to-end tests pass with the same counts, the reduced-motion path included.
  - AC4 By hand (owner): the animated scene looks the same.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-20), merged (#466). The pinned scene writes nothing on a scroll frame whose progress has not changed, and reads each day's transform once: script time per scroll frame went from a median of 200.3 to 151.3 microseconds (about 24% lower), with 32 screenshots byte-identical before and after and two new end-to-end tests. One further idea showed no measured gain and was dropped. Waiting on the owner's look at the animated scene (AC4).

### **ST-169 · Site: update both lock files together**
- **Why:** The site has two lock files, `site/` and `site/deploy/`, and a check that they agree. An automatic update changes one at a time, so its pull request can never pass. One change moves both.
- **Acceptance criteria:**
  - AC1 `scripts/ci/check_site_deploy.py` passes: every package of the deploy lock is in the site lock at the same version, address and integrity.
  - AC2 Unit tests, end-to-end tests, lint, typecheck and build pass with the same counts.
  - AC3 No package in either lock was published less than a week before the change, and none comes from outside the npm registry.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-24), merged (#472). Both lock files moved together; every changed package was at least 8 days old. Unit 62, end-to-end 82 passed and 4 skipped, unchanged.

---

### **ST-161 · Change a company's seats**
- **Why:** How many technicians a company may enrol is set once, when the company is created. An operator can now raise or lower it with one switch, `--set-seats <tenant-id> <seats>`, held to the same 1 to 1000 range. Lowering it below the number in use switches nobody off: the command says how far over the limit the company is, and new activations are refused until the count is back under it.
- **Acceptance criteria:**
  - AC1 For a company with 5 seats, `--set-seats <tenant-id> 8` gives it 8, prints the old number, the new number and the seats in use, and exits 0.
  - AC2 Seats of 0, 1001, a negative number or text write nothing, print the usage and exit 2.
  - AC3 A company id that does not exist is said not to exist, and the command exits 1.
  - AC4 With 5 devices in use, setting 3 seats revokes no device, says "5 in use, over the new limit by 2", and the next activation gets the existing seat-limit answer.
  - AC5 A change and an activation at the same time never let the seats be exceeded: the change takes the tenant's row lock, and the Postgres race tests cover it.
  - AC6 The web admin's Technicians page shows the new total on its next load, with no web change.
  - AC7 `docs/dev/deploy.md` section 6 documents the switch.
- **Not in this ticket:** a seat control in the web admin; seats counted per person; billing; revoking devices when seats are lowered.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-24), merged (#471). `OperatorCommands.SetSeatsAsync` reads the old seats, counts the devices in use and writes the new number in one transaction that takes the tenant's row lock first, as activation does. No migration, no route and no web change. 20 new tests: 1883 in all, 1871 passing on the Mac and 12 skipped. Two of the skipped ones are the new Postgres races (an activation during a change, and a change during an activation); waiting on the hosted Backend job to run them.

### **ST-170 · Client tests: the bulk-discard test does not time the machine**
- **Why:** `APasswordFieldIsSuppressedPromptlyDuringALargeBulkDiscard` asked for under 100 ms of real time. On a busy hosted runner it took 329 ms once and failed a pull request that had changed nothing near it. The test holds the deleting itself, so finishing before the deleting is released already proves the rule.
- **Acceptance criteria:**
  - AC1 The test still fails when a suppression waits for the deleting (INV-6): the deleting is held until after the suppression has answered.
  - AC2 It holds no figure that depends on how busy the machine is, beyond the 2 second bound that stops a hang.
  - AC3 The client suite passes with the same number of tests.
- **Blocked By:** Nothing
- **Laptop:** No
- **Status:** Built (2026-12-24), merged (#474). The 100 ms figure is gone; the test holds the deleting until the suppression has answered, which is the rule itself. 5815 client tests pass, three runs.

### **ST-164 · The release checklist**
- **Why:** The steps that give a customer a new installer are spread over several pages. One list, followed each time, makes a release the same careful steps every time.
- **Acceptance criteria:**
  - AC1 `docs/dev/release.md` names who does each step and what shows it was done, and is linked from `docs/README.md` and `docs/dev/installer.md`.
  - AC2 It links to the installer and deployment pages instead of repeating them.
  - AC3 It states the version scheme as CI has it, that a signing run is never re-run, and that the update trust file stays empty for the first pilot build.
  - AC4 It says how to take a release back.
  - AC5 (owner, once signing is on) The list is followed once end to end and corrected.
- **Blocked By:** AC5 needs the signing identity and a download address
- **Laptop:** No
- **Status:** Written (2026-12-24), merged (#475). Read against the workflows, not yet followed: AC5 waits for the signing identity and a download address.

### **ST-162 · A minimum client version**
- **Why:** A deployment needs a way to retire an old installation, and the technician needs to be told to update rather than watch drafts wait.
- **Acceptance criteria:**
  - AC1 Every call the client makes to its backend carries its version in one header. No call, host or purpose is added (INV-8), and a redirect to another host does not carry it.
  - AC2 `Clients:MinimumVersion` is empty by default, and then nothing is refused for its version. A value that is not three numbers stops the API at startup and names the setting.
  - AC3 With a minimum set, a lower version or none gets 426 with `client_too_old` on every route a device calls. Versions are compared as numbers. The web admin and `/health` are not affected, and a revoked device is told no more than before.
  - AC4 The PC says "This version of ScreenTrail is too old to connect. Ask your ScreenTrail admin to install the current version." in Settings, on activation, on a ticket search and on Publish. It keeps its enrolment.
  - AC5 Drafts and metrics wait without using up their attempts, and go after the update with no new invite.
  - AC6 One log line per refused call, with the device id and the version only (INV-10).
  - AC7 `docs/dev/deploy.md` and `docs/security/data-flow.md` describe it.
  - AC8 (by hand) One look at the sentence in Settings in both themes.
- **Blocked By:** Nothing
- **Laptop:** AC8 only
- **Status:** Built (2026-12-24), merged (#476). No minimum is set. The tray and the rail do not show the PC's standing, so the sentence is in Settings, activation, ticket search and Publish. AC8, one look by hand, is open.

### **ST-163 · Save a support file from Diagnostics**
- **Why:** When a session did not record, support needs to see what happened without seeing a screenshot, a note or a customer's name. An installed copy also needs a log to look at.
- **Acceptance criteria:**
  - AC1 Diagnostics, Save a support file, lists what the file will hold, then asks where to save it, then says where it is. Nothing modal opens before the Save dialog, and capture is not paused.
  - AC2 The file is a ZIP of four fixed entries: what is in it, the diagnostics as shown, versions, and the last 24 hours of the service's log.
  - AC3 Marker words planted as a window title, screen text, transcript, note, company, ticket, token, path, address, user name, PC name and in an error's message do not reach it (INV-1, INV-10).
  - AC4 A log line ScreenTrail's logger did not write is left out and counted.
  - AC5 The service keeps its scrubbed log on the PC: today and yesterday, at most 1 MB a day, without errors' messages. "Delete everything" takes it and that run writes no more (INV-12).
  - AC6 Saving is local: no request is made (INV-8). It works with the service not answering.
  - AC7 `docs/security/data-flow.md` and the UX spec describe both.
  - AC8 (Windows) The card in both themes, the Save dialog, and one real file read entry by entry.
- **Blocked By:** Nothing
- **Laptop:** AC8
- **Status:** Built (2026-12-24), merged (#477). The service also keeps two days of its scrubbed log on the PC, since an installed copy kept none. AC8 needs Windows.

### **ST-167 · Settings, About**
- **Why:** "Which version are you on, and which backend?" is the first question support asks, and the answer should be one glance and one copy away. An approver should be one click from the pages that say where data goes.
- **Acceptance criteria:**
  - AC1 Settings ends with About: the version, the update channel and the backend's host name, with Copy these details.
  - AC2 The version is the one Updates and Diagnostics show, from the same answer. The window's own shows while the service is not answering.
  - AC3 No backend address reads "Not set"; a value the service has not given reads as unknown.
  - AC4 The service gives the host name alone, never the whole address (`device`, contract v20).
  - AC5 Links to the published security pages show in About and in Privacy only once an address is set in the build, and only a plain https one. None is set yet, so no card shows.
  - AC6 About asks nothing of its own (INV-8), and holds nothing from a session (INV-10).
  - AC7 (Windows) The section in both themes and high contrast.
- **Blocked By:** Nothing. The links wait for the pages to be published.
- **Laptop:** AC7
- **Status:** Built (2026-12-24), merged (#478). Contract v20. No security page is published, so no link shows. AC7 needs Windows.

### **ST-166 · What left this PC**
- **Why:** A technician, and the person who approves the tool, should see for each session what was sent and where, without exporting the audit log.
- **Acceptance criteria:**
  - AC1 Review's last line, and the receipt's, says how much was sent for the session and to which host. It opens to each host's bytes, items masked, screenshots left out by the technician, and screenshots not kept because masking could not finish.
  - AC2 The receipt's line is read again after a publish or a retry.
  - AC3 A local-only session that sent nothing reads "Nothing left this PC". Any other that sent nothing says which parts did not leave, because a suggested ticket number may have been looked up.
  - AC4 A draft or a count that went out and got no answer has its own audit row (`send_unanswered`) and is said, never added to the total. A connection that never opened is no row.
  - AC5 An audit log that cannot be read, or that has no row for a session with a note or a publish, is said as that, never as nothing sent.
  - AC6 Every figure comes from the audit rows or the session's own counts. No path, title, note or ticket text (INV-10), and no new request (INV-8).
  - AC7 `session` gains `sent` (contract v21).
  - AC8 (Windows) The line in both themes and high contrast, at 1024 wide and 150%, and one real session compared with its audit export.
- **Blocked By:** ST-167 (the same contract file).
- **Laptop:** AC8
- **Status:** Built (2026-12-24), merged (#479). Contract v21. AC8 needs Windows.

### **ST-165 · The pilot runbook**
- **Why:** A pilot MSP's admin and technicians need one page that takes them from the installer to the day they stop, and the people answering their questions need the same page.
- **Acceptance criteria:**
  - AC1 `docs/pilot/runbook.md` covers install, connecting a technician, the first session, getting help, uninstall and leaving, and is linked from `docs/README.md`.
  - AC2 Every command is the one in `docs/dev/installer.md` or `docs/dev/deploy.md`, and the section names its source.
  - AC3 It says that nothing publishes without a click, that recording always shows, and how to delete everything.
  - AC4 It claims nothing the product does not do.
  - AC5 What waits for the owner is a marked line at the top: the backend address, the download address, the support address, the response time and the update notice.
  - AC6 A person who did not build it follows it alone on a clean Windows PC, installs, connects and records one session without asking. Every place they stopped is fixed.
- **Blocked By:** ST-162 and ST-163 (part 4 describes them). AC6 needs a signed installer and a real backend address.
- **Laptop:** AC6
- **Status:** Drafted (2026-12-24), merged (#480). Five lines wait for the owner. AC6, the walk-through on a clean Windows PC, is not done.

### **ST-171 · Pause a company and bring it back**
- **Why:** A customer sometimes has to be paused, for non-payment or for cause, and brought back without setting every PC up again. The technician should read why nothing is being sent.
- **Acceptance criteria:**
  - AC1 `--suspend-tenant <id> --confirm <name>` pauses a tenant. Without its exact name nothing changes. `--resume-tenant <id>` ends the pause. Neither deletes or revokes anything, and both say when there was nothing to do.
  - AC2 While paused, every route under /v1 answers a PC in good standing with 403 and the code `tenant_suspended`. A revoked PC or a switched-off technician still gets the refusal that gives no reason.
  - AC3 The PC shows one fixed sentence in Settings, on activation, on a ticket search and on Publish, never the backend's text, and keeps its activation.
  - AC4 While paused, a draft and a count wait on the PC and spend no attempt. Retention and "Delete everything" are unchanged (INV-12).
  - AC5 Once resumed, the PC signs in with the same activation and waiting drafts go.
  - AC6 The commands are in `docs/dev/deploy.md`.
  - AC7 (Windows) The sentence in Settings in both themes.
- **Blocked By:** ST-161 and ST-162 (the same files).
- **Laptop:** AC7
- **Status:** Built (2026-12-24), merged (#481). AC7 needs Windows.

### **ST-172 · Switch a technician back on**
- **Why:** Switching a technician off by mistake, or one who comes back, could only be undone in the database.
- **Acceptance criteria:**
  - AC1 A technician who is switched off has a Switch on button in the web admin.
  - AC2 It gives back the person only. Their old devices stay revoked and take no seat, and the page says so.
  - AC3 They can then be invited again, and a new device is theirs, not a second person's.
  - AC4 Another company's technician answers as one that does not exist. The route is the owner's only, like every other.
  - AC5 Inviting someone who is switched off is still refused, and the message says where to switch them on.
- **Blocked By:** Nothing.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-24), merged (#482).

### **ST-177 · Web admin: the lock file has no package with a known problem**
- **Why:** The audit named five packages the web admin's build and tests use.
- **Acceptance criteria:**
  - AC1 `npm audit` finds nothing in `web/`.
  - AC2 Every release taken is at least a week old.
  - AC3 `package.json` does not change, and the web admin builds and passes its tests.
- **Blocked By:** Nothing.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-24), merged (#490). The site's remaining notices come through Astro's image tool and wait for an Astro release.

### **ST-178 · A Discussion note says in the open that the customer reads it**
- **Why:** A draft is written for the technician's own team. Posting it as Discussion shows it to the customer, and only a tooltip asked for a second look.
- **Acceptance criteria:**
  - AC1 While As is Discussion, one line under the envelope says the customer will see the note and to read it as the customer would. An internal note shows nothing and takes no room.
  - AC2 During the demo the line does not say that a customer will see it.
  - AC3 The line wraps and is announced when the choice changes.
  - AC4 On Windows: the line at the smallest window and in both themes.
- **Blocked By:** Nothing.
- **Laptop:** One look (AC4).
- **Status:** Built (2026-12-24), merged (#491). AC4 waits for a look on Windows. The same branch lets three test files wait longer for a pipe server they have just started.

### **ST-179 · A sign-in answered late does not replace a newer one**
- **Why:** A PC renews its sign-in in the background. When it is activated again while a renewal waits, the late answer belongs to the credential it had before.
- **Acceptance criteria:**
  - AC1 GIVEN a renewal in flight, WHEN another credential is saved and then the answer arrives, THEN the stored credential and the token in use do not change.
  - AC2 GIVEN the same, WHEN the late answer is a refusal, THEN the PC is not shown as revoked.
  - AC3 A renewal nobody overtook behaves as before.
- **Blocked By:** Nothing.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-24), merged (#494).

### **ST-173 · A 30-second hold with Discard before a session is sent for drafting**
- **Why:** A technician who pressed Stop by mistake, or whose session caught something private, gets a moment to throw it away before anything leaves the PC.
- **Acceptance criteria:**
  - AC1 After Stop no draft request is made for 30 seconds. The pill and the tray count down.
  - AC2 Discard during the hold is one press. The session and its queued request are deleted, the audit log gets one row with no content, and no request is ever made.
  - AC3 Send now sends at once.
  - AC4 Once the hold has ended, discarding needs the typed word, and the dialog says the request has left the PC. Before that it does not.
  - AC5 A restart of the service during the hold neither shortens it nor loses the session.
  - AC6 A new session during the hold is what the pill shows (INV-4). The countdown stays in the tray.
  - AC7 A local-only session has no hold (INV-8).
  - AC8 The length is a setting, 0 to 120 seconds. 0 sends at once. Anything else is refused.
  - AC9 The pipe contract and the UX specification describe it.
  - AC10 (Windows) On a real remote session: Stop, the countdown, Discard, then the audit export shows nothing sent. The two buttons by keyboard and with Narrator.
- **Blocked By:** ST-166 (it adds the record of what was sent, and both change the pipe contract).
- **Laptop:** AC10
- **Status:** Built (2026-12-24), merged (#483). AC10 needs Windows.

### **ST-174 · Two ways on from a draft that failed**
- **Why:** Review said a session could not be drafted and offered nothing to do about it, so the technician wrote the note from memory.
- **Acceptance criteria:**
  - AC1 "Try drafting again" sends the session again at once, with no hold. The pill, the tray and Review follow it as they did the first time.
  - AC2 It shows only when a second try could work: not without a provider, and not once the session's content has been removed.
  - AC3 "Draft it on this PC" writes the same note local-only mode writes, marked as drafted here, and sends nothing.
  - AC4 An earlier session's failed draft can be tried again too. While another session is recorded or drafted, sending again is refused in words; drafting here is not.
  - AC5 Only a session whose draft has failed is touched. A refusal is said under the buttons.
  - AC6 The pipe contract (v23) and the UX specification describe it.
  - AC7 (Windows) On a real failed draft: both buttons, by keyboard and with Narrator, and in a narrow window.
- **Blocked By:** ST-173 (both change the pipe contract, and a second try skips the hold it adds).
- **Laptop:** AC7
- **Status:** Built (2026-12-24), merged (#484). AC7 needs Windows.

### **ST-175 · Say it when notes wait because the PC is not activated**
- **Why:** Activation can be skipped at setup. The PC then records as usual, every note waits, and nothing says why.
- **Acceptance criteria:**
  - AC1 The window's banner says notes are not drafted and why, with Activate, which opens Settings at Activation. A stopped capture service is said first.
  - AC2 Between sessions the tray says it and offers Activate this PC. While a session is captured neither the tray nor the pill mentions it (INV-4).
  - AC3 The pill, the tray and Review do not say the note is being drafted while it cannot be. Review says why, with no ring.
  - AC4 A PC whose access was revoked is told to ask the admin.
  - AC5 Activating clears it at once, and Review is read again.
  - AC6 Nothing is said under local-only or with no backend: notes are written on the PC there.
  - AC7 The pipe contract (v24) and the UX specification describe it.
  - AC8 (Windows) Skip activation, record a session, then activate from the banner and from the tray. The note arrives. By keyboard and with Narrator.
- **Blocked By:** ST-174 (both change the pipe contract and the same Review pane).
- **Laptop:** AC8
- **Status:** Built (2026-12-24), merged (#485). AC8 needs Windows.

### **ST-176 · Say it when a publish out of sight did not wholly work**
- **Why:** Only the receipt in Review said that a time entry had failed. A technician who had moved on was told nothing.
- **Acceptance criteria:**
  - AC1 When a publish or a retry ends without wholly working and its receipt is not in front, a notice names what went, what failed and what is not confirmed.
  - AC2 Pressing it opens that session in Review.
  - AC3 Nothing is said while a session is captured. The notice waits, and comes once.
  - AC4 Nothing is said for a publish that wholly worked, or when the receipt is on screen. A retry that works takes back a waiting notice.
  - AC5 The notice has the ticket's number and no customer, title or provider message.
  - AC6 The UX specification describes it.
  - AC7 (Windows) Publish with one destination failing, switch to another program, and press the notice.
- **Blocked By:** ST-175 (both change the shell and the UX specification).
- **Laptop:** AC7
- **Status:** Built (2026-12-24), merged (#486). AC7 needs Windows.

---

### **ST-168 · Windows tests: hold on the virtual test machine**
- **Why:** The spare laptop that ran the hardware checks is gone. A Windows 11 Arm virtual machine with four cores, 8 GB and, on purpose, no microphone runs them now. On it 658 of the 667 Windows tests pass, the four input-injection tests skip as they should, and five fail: the idle service's two wake-up ceilings, a classic console's retitles reaching the foreground watcher, one accessibility rule on the review timeline, and the sign-out stop that asks for a microphone. Each failure is either something the product should do better or something only this machine differs in, and the run has to say which, so that a red run means a regression again.
- **Acceptance criteria:**
  - AC1 Each of the five has a cause written down with the measurement that shows it.
  - AC2 Where the product was at fault it is fixed, with a test written first, platform-neutral where the rule can be.
  - AC3 Where only the machine differs, the test says so precisely and keeps enforcing everything that still means something there: the processor budgets and the per-thread ceilings stay enforced on every machine, the measurement is still recorded, and no budget is raised for real hardware.
  - AC4 A check a virtual machine without a microphone cannot make is reported as skipped by name, with its reason, in the skip gate; `skip-baseline.json` names it, and a real laptop cannot use the allowance.
  - AC5 No assertion is deleted, and the skip budgets' numbers do not go up.
  - AC6 A full hardware-checks run on the virtual machine is green.
- **Blocked By:** Nothing
- **Laptop:** Yes (the virtual test machine)
- **Status:** Built (2026-12-24), merged (#489). No product fault was found. Idle wake-ups: on the virtual machine one piece of thread pool work that does nothing costs the pool's workers 30 to 57 counted switches, so there the pool is held by the work it finished (ceiling 12 pieces a second, measured 3.4 to 4.0) and every other thread by the same ceiling of 40; any machine that is not virtual keeps the whole-process ceiling. Console: Windows named the console as the window in front without raising a foreground event when the test brought it forward with its input attached, so the test now makes sure the event was raised and fails by name when it was not. Accessibility: the scanner read a scrolled-away row's missing clickable point as the desktop's corner; exactly that reading is passed over and counted. Microphone: the sign-out case holds everything else and is reported as skipped by name, listed by the skip gate outside the budget, whose numbers are unchanged. A test holds that list to this one entry. The processor budgets on the virtual machine move with how busy the Mac under it is.

### **ST-180 · Every row in the database belongs to a company that exists, and room for the next company settings**
- **Why:** Which company a row belongs to was the program's to get right. The database now holds the same line. The tables and columns that the next tickets need come in the same change, so that stored data is migrated once.
- **Acceptance criteria:**
  - AC1 GIVEN a row that names a company that is not there, or a device with a technician of another company, WHEN it is written, THEN the database refuses it. Deleting a company's row removes everything of the company.
  - AC2 GIVEN a database with rows in it, WHEN the migration runs, THEN every stored value is as it was, except one unused column that is emptied. Rows that would be refused today are kept and do not stop it.
  - AC3 Each active device has its token in `device_tokens` as its current one, and the database allows one current token per device.
  - AC4 WHEN the migration fails or waits 5 seconds for a lock, THEN the database is as it was before that migration. An activation under way finishes first. A second run changes nothing.
  - AC5 The build before this one works on the new schema: its inserts, its device sign-in and its offboarding.
  - AC6 Offboarding deletes and counts the new tables too.
  - AC7 `deploy/checks/pre-migration.sql` says what a database holds before the migration, and only reads. `docs/dev/deploy.md` says how to run it and what to look for.
  - AC8 No behaviour changes: the policy a PC is sent, the policy an owner saves and the web admin are the same, and the new columns hold their defaults (INV-11).
- **Blocked By:** Nothing.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-25), merged (#495). Has not run on a deployed server.

### **ST-186 · The vault opens only credentials sealed to their own row**
- **Why:** Every credential is stored sealed to its tenant, provider and site. That is now the only form the vault opens unless an operator says otherwise, so a new deployment has no setting to remember.
- **Acceptance criteria:**
  - AC1 `Vault:AllowLegacyRows` is `false` when nothing sets it.
  - AC2 GIVEN an empty database and only a master key, WHEN the service starts for the first and the second time, THEN the vault logs no warning and there is no extra step.
  - AC3 GIVEN a database with a row in the older form, WHEN the service starts without the setting, THEN the row is left as it is, a warning names its row id and tenant id and the page that helps, and the vault is not recorded clear.
  - AC4 GIVEN the same, WHEN the service starts once with the setting on, THEN the row is sealed again, `--upgrade-vault-rows` prints `upgraded 0` and `legacy rows left: 0`, and the row opens with the setting off again.
  - AC5 `docs/security/key-rotation.md` gives those steps, and no document tells a new deployment to change the setting.
- **Blocked By:** Nothing.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-25), merged (#499).

### **ST-181 · A PC gets a new sign-in token each time it signs in, and is signed out after long silence**
- **Why:** Each sign-in hands a PC its next sign-in token, so the token a PC holds is always a recent one, and a PC nobody uses any more is signed out. The rule that shapes it: the token a PC presented stays good until it has presented the next, so a lost answer, a week offline or a ScreenTrail version that does not store the new token never signs an honest PC out.
- **Acceptance criteria:**
  - AC1 WHEN a PC signs in with its current token, THEN the answer carries its next token (`refreshToken`) and the one it presented still works. WHEN it presents the next token, THEN that one is its current token and the earlier ones are replaced. There is no time limit on the token it holds.
  - AC2 `Devices:TokenRotation` is `off`, `report` (the default) or `revoke`. A token the PC had already replaced: under `revoke` the device is revoked with the reason `token_reused`; under `report` it signs in and the device's row records when; under `off` it signs in, nothing is recorded and no new token is issued. A token replaced less than two minutes ago is answered 409 `token_replaced` and changes nothing.
  - AC3 `Devices:IdleSignOutDays` (0, or 7 to 365; 60 by default): a device that has not signed in for that long is revoked at its next sign-in with the reason `idle`. 0 never does. A PC in local-only mode that is in use is not idle. A PC of a suspended tenant is told of the suspension, gets no new token and counts as seen.
  - AC4 Both settings are checked when the API starts; a value it cannot read stops the start. The mode can be changed in any direction at any time, and a PC that only ever presents the token it has stored is never signed out and never marked by the change.
  - AC5 Two sign-ins of one PC at the same moment take turns (the device's row is locked first in one transaction). A sign-in against a revocation, against an offboarding and at the idle limit is decided on what was committed before it; offboarding leaves no row.
  - AC6 Activation writes the device's first token row. Every revocation records its reason (`owner`, `technician_off`, `token_reused`, `idle`). One device may sign in 12 times in ten minutes; then 429 with `Retry-After`.
  - AC7 The device's row still names its newest token, so the release before this one signs PCs in on the same database, and a device that release activates gets its first token row at its first sign-in here.
  - AC8 The device's row records the ScreenTrail version the PC stated at sign-in and at activation, as three parsed numbers; anything else is recorded as nothing, never as text (INV-10). No token and no hash is logged.
  - AC9 `docs/dev/deploy.md` says what the two settings do, when to move from `report` to `revoke`, and how to go back a release. `docs/security/data-flow.md` says what the backend keeps about a PC, the version included.
- **Blocked By:** ST-180.
- **Laptop:** Nothing. No client change: the Windows client already stores the token an answer carries (ST-179).
- **Status:** Built (2026-12-25), merged (#503). Runs in `report` mode by default. Has not run on a deployed server or against an installed client. The web admin shows the reason, the record and the version with ST-191.

### **ST-191 · The Technicians page shows each PC's version and what happened to its sign-in**
- **Why:** The server records which ScreenTrail version a PC runs, why it was signed out and when a sign-in it had already replaced was used. The owner is the person who can act on that, so the owner sees it, in plain words.
- **Acceptance criteria:**
  - AC1 The owner's device list carries, per PC, `clientVersion`, `revokedReason`, `tokenReuseSeenAt` and `needsUpdate`. Another tenant's owner and a device's token get none of it. No token, hash or header text is in the answer.
  - AC2 Each PC shows the version it last signed in with, or "Version not reported yet". A signed-out PC with no version shows nothing about it.
  - AC3 "Needs an update" shows only when `Clients:MinimumVersion` is set and the version last seen is below it, never for a signed-out PC or an unknown version.
  - AC4 A signed-out PC says why in a sentence. One with no recorded reason, or a reason the page does not know, shows Revoked alone. No code is ever shown.
  - AC5 GIVEN a replaced sign-in was used, THEN the PC's status has a closed line with the time, which opens to say what it can be (a restore, a snapshot, a copy) and what to do. The words are true with `Devices:TokenRotation` at `off`, `report` and `revoke`.
  - AC6 An opened line stays open when the list refreshes. The page says when it is loading and when the list could not be read.
  - AC7 GIVEN an older page or an older API, THEN the page works and says nothing about what it was not given.
  - AC8 Everything is text, reachable by keyboard, and the page passes the accessibility check. On a narrow window the tables scroll inside their cards.
  - AC9 `docs/dev/web-admin.md` and `docs/dev/deploy.md` describe it.
- **Blocked By:** ST-181.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-25), merged (#506). Has not run on a deployed server.

### **ST-187 · A company chooses how time entries are rounded**
- **Why:** Companies bill in different steps, a tenth of an hour or a quarter, and some have a minimum charge. The minutes Review suggests follow the company's own rule.
- **Acceptance criteria:**
  - AC1 The policy carries `timeIncrementMinutes` (1 to 60) and `timeMinimumMinutes` (0 to 240, 0 or a multiple of the increment), 15 and 15 by default. The owner's save and `--set-policy` refuse anything else, in words that name the nearest values that fit.
  - AC2 Review suggests the session's active minutes rounded up to the increment and never less than the shortest entry (INV-11).
  - AC3 GIVEN a policy without the two fields, from a backend or from the file on the PC, THEN 15 and 15 apply. GIVEN a pair out of range, THEN 15 and 15 apply, Review opens, and the rest of the policy is in force.
  - AC4 GIVEN an open draft, WHEN another policy arrives, THEN the minutes on screen, edited or not, do not change. The next session opened uses the new policy.
  - AC5 GIVEN a policy page opened before this setting existed, WHEN it saves, THEN nothing is saved and it says to reload the page.
  - AC6 A new policy row keeps every column its writer was not asked to change.
  - AC7 The web admin's Policy page has both fields, with an example that follows the numbers, and passes the browser test's accessibility check.
  - AC8 The pipe contract and the documents describe it.
  - AC9 (Windows) With 6 and 12 set in the web admin, a short session opens in Review with 12 minutes and "Rounded up from" its own time.
- **Blocked By:** ST-180 (it adds the two columns).
- **Laptop:** AC9
- **Status:** Built (2026-12-25), merged (#500). The hardware checks passed on the Windows test machine; the checks by hand are open.

### **ST-190 · A company sets the shortest wait before a session is sent for drafting**
- **Why:** After a session ends its technician has a moment to discard it with nothing sent. A company can say how long that moment is at the least, and a technician can still take longer.
- **Acceptance criteria:**
  - AC1 The policy carries `sendHoldSeconds`, 0 to 120, 30 by default, 0 for no shortest wait. The owner's save and `--set-policy send-wait=` refuse anything else, in words.
  - AC2 GIVEN a saved policy, WHEN a session ends, THEN it waits the technician's own wait or the company's shortest, whichever is longer (INV-11). Send now still ends the wait for one session.
  - AC3 GIVEN no saved policy, THEN the technician's own wait applies unchanged, as with retention.
  - AC4 GIVEN a saved policy without the field or with one out of range, from a backend or from the file on the PC, THEN 30 applies and the rest of the policy is in force. GIVEN no network, THEN the last synced policy applies.
  - AC5 GIVEN a session that is waiting, WHEN a policy with a shorter or a longer wait arrives, or the service restarts, THEN its wait does not change. The next session uses the new policy.
  - AC6 Settings, Privacy has the wait. It offers nothing under the company's shortest, says what that is, and shows a technician's shorter choice raised, with the reason. That choice is kept and applies again if the company's allows it.
  - AC7 A change to the technician's own wait leaves a row in the audit log.
  - AC8 GIVEN a policy page opened before this setting existed, WHEN it saves, THEN nothing is saved and it says to reload the page. A save that does not name the wait keeps it.
  - AC9 The web admin's Policy page has the field and passes the browser test's accessibility check.
  - AC10 The pipe contract (v26) and the documents describe it.
  - AC11 (Windows) With 60 set in the web admin, a session that ends counts down from 60 on the pill, and Settings, Privacy offers 60, 90 and 120. The picker by keyboard and with Narrator, in both themes.
- **Blocked By:** ST-187 (both change the policy and the pipe contract), ST-173 (the wait itself).
- **Laptop:** AC11
- **Status:** Built (2026-12-25), merged (#502). AC11 needs Windows.

### **ST-192 · A company decides which masking rules are always on**
- **Why:** An installed copy keeps four masking rules on by itself. Email addresses are each technician's choice. A company that has to mask them everywhere can now say so once, and nobody can switch a required rule off on their PC.
- **Acceptance criteria:**
  - AC1 The policy carries the five rules: social security numbers, cards, API keys, passwords, email addresses. The owner's save and `--set-policy mask-ssn|mask-cards|mask-api-keys|mask-passwords|mask-emails=true|false` set them. With nothing set, the first four are required and email addresses are not.
  - AC2 GIVEN a frame or something said, WHEN the service masks it, THEN a rule applies if the technician switched it on, or the company requires it, or the installed copy keeps it on (INV-11). A policy never turns a rule off.
  - AC3 GIVEN no network, a failed or refused answer, or an answer that leaves a rule out, THEN the last requirement stands, after a restart too. GIVEN a kept policy that is damaged, or is gone from a PC that is activated, THEN all five are required until the next answer.
  - AC4 GIVEN a running session, WHEN a policy that requires more arrives, THEN it masks more from then on. WHEN one that requires less arrives, THEN the session goes on as it was, through a pause and until its last frame is read, and the next session follows the new policy.
  - AC5 Settings, Privacy shows a required rule on and read-only with "Set by your ScreenTrail admin". The technician's own choice is kept and applies again when the company lets go of the rule.
  - AC6 GIVEN any program on the pipe, WHEN a save turns a required rule from on to off, THEN the service refuses it by name and saves nothing.
  - AC7 GIVEN a policy page opened before this setting existed, WHEN it saves, THEN nothing is saved and it says to reload the page. A save that does not name a rule keeps it.
  - AC8 The web admin's Policy page has the one rule an owner decides, email addresses. It says that installed copies always mask the other four, and what a running session does. A save keeps the other four as they were. It passes the browser test's accessibility check.
  - AC9 The pipe contract (v27) and the documents describe it.
  - AC10 (Windows) With email addresses required in the web admin, an installed copy shows the switch on and read-only after the next sync, and an address on screen and one said aloud are masked in Review. The five switches by keyboard and with Narrator, in both themes.
- **Blocked By:** ST-187 and ST-190 (all three change the policy and the pipe contract).
- **Laptop:** AC10
- **Status:** Built (2026-12-25), merged (#507). AC10 needs Windows.

### **ST-188 · A record of each publish, for the owner**
- **Why:** An owner can answer "who posted this to the ticket, and when" from the web admin.
- **Acceptance criteria:**
  - AC1 Each publish the backend sends on to the PSA is one row: technician, PC, time, session id, ticket id, note type, destinations, minutes, how many landed and failed. A retry is a row of its own, with the same session id. A request that is refused sends nothing and is no row.
  - AC2 No text: not the note, the ticket's summary, a company's name or a screenshot (INV-7, INV-10). A test publishes marked text and looks for it in every table.
  - AC3 A row that cannot be written, or a database that does not answer, changes nothing about the publish: it is sent once and the technician gets its result. The server's log says so, with ids only.
  - AC4 Every value in the row is checked before anything is sent. A session id that is not an identifier is refused with 400.
  - AC5 A destination that never answered counts as neither landed nor failed, and the list says "not confirmed". A publish whose caller went away is recorded the same way.
  - AC6 The owner sees the list on the Integrations page, newest first, a page at a time, with loading, empty and error states. A technician's sign-in cannot read it, and an owner reads only their own company's rows.
  - AC7 A row is kept for 400 days, then not shown and deleted by a daily task, also for a company that publishes nothing more. Deleting a company deletes its rows.
  - AC8 The data-flow document, the questionnaire, the threat model and the pilot runbook say what is kept and for how long.
- **Blocked By:** ST-180 (the table).
- **Laptop:** Nothing.
- **Status:** Built (2026-12-25), merged (#504). No database migration.

### **ST-189 · A PC's share of the drafting budget holds across a restart**
- **Why:** One PC may spend at most its share of the company's daily drafting budget, and that share holds for the whole day.
- **Acceptance criteria:**
  - AC1 The cost row of a draft names the device that asked for it, from the moment the budget is claimed.
  - AC2 The first time a device drafts in a UTC day, what it has already spent that day is read from the rows, so its share holds after a restart. It is read once per device and day, not for each draft.
  - AC3 A row without a device counts for the company's budget and for no device's share.
  - AC4 Drafts that arrive together, also as the first after a restart, count the rows once and stay within the share.
  - AC5 If the rows cannot be read, nothing is claimed and the next draft reads them again.
  - AC6 A draft that was under way when the service stopped counts at its full estimate until the day ends, for the device as for the company.
  - AC7 The data-flow document and the pilot runbook say the row names the PC.
- **Blocked By:** ST-180 (the column).
- **Laptop:** Nothing.
- **Status:** Built (2026-12-25), merged (#505). No database migration.

### **ST-182 · The sign-in survives a power loss while it is being written**
- **Why:** A PC that loses power while its sign-in is saved should come back signed in, not ask for a new invite.
- **Acceptance criteria:**
  - AC1 The new file is flushed to the disk before it replaces the old one. The credential it replaces is kept beside it, protected the same way.
  - AC2 GIVEN a power loss between any two steps of a save, WHEN ScreenTrail starts again, THEN the PC signs in with a credential the backend still accepts.
  - AC3 A damaged file falls back to the one before it, and the next sign-in mends it. A file that opens always wins. One that another program is holding is waited for, not answered from the backup.
  - AC4 A file that is missing was removed: the PC is not activated, and the backup is removed as well.
  - AC5 An activation for another company, device or person removes the earlier backup before it writes anything.
  - AC6 "Delete everything", the uninstall of a signed-in technician and the uninstall of one who is not signed in all remove the backup, and a start is blocked while an erasure still owes it (INV-12).
  - AC7 (Windows) The same with real DPAPI and a file held open by another program, and the installer's smoke test finds no backup after the uninstall.
- **Blocked By:** ST-179.
- **Laptop:** Nothing. AC7 runs on hosted Windows CI.
- **Status:** Built (2026-12-25), merged (#496). The hardware checks passed on the Windows test machine; the checks by hand are open.

### **ST-183 · Say why ScreenTrail will not start as administrator or as another user**
- **Why:** A person who opens ScreenTrail with "Run as administrator" saw nothing happen. Only the Windows Application log said why.
- **Acceptance criteria:**
  - AC1 GIVEN a person opens ScreenTrail as administrator, or as another Windows user, WHEN it will not run that way, THEN one message box says why in one sentence and what to do in another, and closing it ends the process.
  - AC2 A start nobody asked to see shows nothing: at sign-in, by Restart Manager, or any start with `--background`. Neither does a start in session 0.
  - AC3 The Application log entry is written in every case.
  - AC4 While the box is up nothing else has started: no settings read, no tray icon, no pipe, no registration for restart.
  - AC5 The screenshot harnesses CI starts are never asked.
  - AC6 The UX specification has the words.
  - AC7 (Windows) Open it with "Run as administrator" and with "Run as different user", then normally. By keyboard and with Narrator.
- **Blocked By:** Nothing.
- **Laptop:** AC7
- **Status:** Built (2026-12-25), merged (#497). The hardware checks passed on the Windows test machine; the checks by hand are open.

### **ST-184 · The capture service starts clean when a runtime setting is in the way**
- **Why:** The installed service does not run with an environment setting that makes .NET load another program's code. A setting left on a PC by a developer's tool would keep capture from ever starting, with nothing said.
- **Acceptance criteria:**
  - AC1 GIVEN the installer's build and one of the settings it refuses, WHEN the service starts, THEN it starts one copy of itself without them and with the runtime's diagnostics off, and ends with exit code 0.
  - AC2 An ordinary start is one process, as before.
  - AC3 The copy never starts another. One that still finds such a setting refuses with exit code 4, and the mark it carries lifts no refusal.
  - AC4 The copy gets the same arguments, runs from the program's own folder, and is the one that takes the single-instance name and registers for restart.
  - AC5 `--capabilities`, `--transcribe`, the installer's two steps and a development build behave as before, exit codes included.
  - AC6 When no copy can be started, the service refuses as before.
  - AC7 (Windows) The installer's smoke test starts the installed service with such a setting and finds one running copy.
- **Blocked By:** Nothing.
- **Laptop:** Nothing. AC7 runs on hosted Windows CI.
- **Status:** Built (2026-12-25), merged (#498). The hardware checks passed on the Windows test machine; the checks by hand are open.

### **ST-185 · The password of a curl, sqlcmd or schtasks command, and a recovery key written with spaces, are masked**
- **Why:** Technicians type a password on these command lines, and read a BitLocker recovery key from a page that sets its groups apart with spaces.
- **Acceptance criteria:**
  - AC1 `curl -u user:password`, `-uuser:password` and `--user user:password`, and the same for a proxy (`-U`, `--proxy-user`), quoted or not and anywhere on the line: the password is masked in the stored text and in the picture. The command and the options stay. In a screenshot the user name goes with the password, since the two are one word there.
  - AC2 `sqlcmd -P password` and `-Ppassword`, and the new password after `-z` or `-Z`, quoted or not, are masked. A small `-p` is read as `-P` only on a command that names a login.
  - AC3 `schtasks /rp password`, and `/p password` where the command has `/u`, in any case, quoted or not, are masked. `/rp *` and `/p *` are left alone. For AC2 and AC3 a plain word counts too where the command names the account (`-U`, `/u`, `/ru`); where it names none, the value is masked when it looks like a password.
  - AC4 Eight groups of six digits with spaces, or spaces and dashes, are masked when at least five different ones are multiples of 11 below 720,896, so a key with up to three groups misread is masked whole.
  - AC5 Smart quotes, a long dash for a hyphen, wide spaces, a prompt before the command and a command wrapped over two rows do not change AC1 to AC4.
  - AC5a A quote or an escaped space inside the password does not end it: all of the password is masked, also after `-Password`, `--password` and `ConvertTo-SecureString`.
  - AC6 Text about these commands, the same options of other tools (`scp -P 2222`, `docker run -P`, `docker run -u 1000:1000`) on a line of their own, after a prompt or after a separator, and tables of ticket numbers, dates, phone and serial numbers are left as they are. Another command's name inside an argument does not stop the masking, and where it is unclear which command an option belongs to its value is masked.
  - AC7 Text made to be slow for each new rule is searched within the 700 ms a frame may take, and the existing cases stay within it.
  - AC8 The data-flow document and the security questionnaire say what is masked.
  - AC9 (Windows) Each form typed in a real console and in a remote session, at 100% and 150% scale: the value is painted over and is not in the stored text. The laptop's masking speed run is no slower than before.
- **Blocked By:** Nothing.
- **Laptop:** AC9
- **Status:** Built (2026-12-25), merged (#501). AC9 needs Windows.

### **ST-194 · The database has checked every stored row against its company**
- **Why:** Since ST-180 the database refuses a new row that belongs to no company, or a device with a technician of another. The rows stored before that were not read. Now they are, once, and the eight keys cover every row.
- **Acceptance criteria:**
  - AC1 GIVEN an empty database, or one at the ST-180 migration whose rows all have their company, WHEN `migrate` runs, THEN all eight keys are marked validated and not one stored value has changed.
  - AC2 GIVEN a stored row that a key would refuse, in any of the seven tables, WHEN `migrate` runs, THEN it stops. Its message says which tables and how many rows, and nothing from the rows. No row, key or migration record has changed.
  - AC3 GIVEN AC2, WHEN the rows have been dealt with and `migrate` runs again, THEN it succeeds.
  - AC4 Reads, activations, inserts, updates and the offboarding of a company go on while it runs. It waits at most 5 seconds for a lock, then gives up and changes nothing.
  - AC5 Going down one migration and up again works, and so does going back past ST-180 and up again. The model has no change without a migration.
  - AC6 `docs/dev/deploy.md` says what to check first, what to expect and what to do when it stops.
  - AC7 Nothing else changes: no other schema change, and `Devices:TokenRotation` stays `report`.
- **Blocked By:** ST-180.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-25), merged (#510). Has not run on a deployed server.

### **ST-193 · A company can have technicians review a session before it is sent for drafting**
- **Why:** A finished session is sent for drafting by itself after a short wait. A company can now ask that its technician looks at it first, so what goes for drafting is what a person chose to send.
- **Acceptance criteria:**
  - AC1 The policy carries `reviewBeforeDrafting`, off by default. The owner sets it on the web admin's Policy page or with `--set-policy review-before-drafting=true|false`. No database migration: the column exists.
  - AC2 GIVEN it is on, WHEN a session ends, THEN it is not sent for drafting until its technician has opened it in Review and pressed Send for drafting. No timer, restart, reconnect, retry or "Send now" sends it. The service holds it, in the queue and again as the last thing before the request (INV-11).
  - AC3 GIVEN sessions already waiting on a PC, WHEN the setting arrives, THEN they are held too. WHEN it is turned off, THEN those that wait go after the usual wait.
  - AC4 GIVEN no network, a failed or refused answer, or an answer that leaves the setting out, THEN what was last said stands, after a restart too. GIVEN a kept policy that is damaged or gone from a PC that is activated, or a PC activated again whose company has not answered yet, THEN sessions are held until the next answer.
  - AC5 Until it is sent the technician can look at every screenshot, leave out, blur or delete any, and discard the session. What is sent is what was left in: a delete still in its undo time is made first, a blur still being applied is waited for, and the service refuses when it has an included screenshot that Review did not show.
  - AC6 The pill, the tray, the window, one notice per session and the session lists say that it waits for a review. Several can wait, and the tray counts them. Nothing is said during a recording. A session that waits holds up nothing else: recording, an update, a discard, or trying another session's failed draft again.
  - AC7 Once sent, Review's record says that every screenshot counts as sent, except those ScreenTrail withheld and those left out before. Leaving out, deleting or blurring a screenshot after that says it counts as sent if it was in the session then. Where the record does not say which request was for drafting, Review says "may". A row in the audit log says the session went, with a count and no content.
  - AC8 GIVEN local-only mode or no backend, THEN the note is drafted on the PC as before and nothing waits: a session already waiting fails with the reason, as any queued draft does then, and can be drafted on the PC or tried again. Tried again once sending is possible, it waits for its review. Retention treats a waiting session as any other.
  - AC8b A session too large to open in Review cannot be sent while the setting is on. It says so, and that it can be discarded in All sessions.
  - AC9 GIVEN a policy page opened before this setting existed, WHEN it saves, THEN nothing is saved and it says to reload the page. A save that does not name it keeps it.
  - AC10 The web admin's card passes the browser test's accessibility check, and says that a PC needs the version that came with the setting to follow it.
  - AC11 The pipe contract (v28) and the documents describe it. The store has no migration, and an earlier build opens it.
  - AC12 (Windows) With it on in the web admin, a recorded session ends with "waiting for your review" on the pill and one toast. The pane, the screenshots, leaving one out, Send for drafting, then the note, in both themes, by keyboard and with Narrator. The same after a restart of the PC and offline.
- **Blocked By:** ST-180 (the column), ST-173, ST-190 and ST-192 (the wait, the policy and the pipe contract).
- **Laptop:** AC12
- **Status:** Built (2026-12-25), draft pull request #512, not merged. AC12 needs Windows.

### **ST-196 · The web admin fits a phone whatever the company is called**
- **Why:** The bar at the top did not wrap, so a long company name or address made every page wider than a phone's screen.
- **Acceptance criteria:**
  - AC1 At 390 pixels wide, with a long company name and address, no page is wider than the screen. The browser test checks the Policy page.
  - AC2 The sections stay directly above the page, however short the page is.
  - AC3 At 1280 pixels nothing changes.
- **Blocked By:** Nothing.
- **Laptop:** Nothing.
- **Status:** Built (2026-12-25), merged (#513).

---

## Part C: Ordered plan (replaces the sprint plan, 2026-09-15)

The v0.4 sprint plan stopped describing the build once tickets were taken out of order (ST-079 in "Sprint 14"
merged before anything in Sprints 7–13). This part replaces it. It is a **dependency order with phases and
milestone exits**, not a calendar. Work the list top to bottom within a phase; start the next phase's
unblocked tickets when the current one is waiting on the owner.

**The rule that shapes it:** after 35 tickets the product has never produced a draft from a real session.
Phase A makes it safe to run; Phase B is the thinnest thread from a real session to a real draft (M1);
nothing else is added ahead of that.

### Phase A: Safe to run against a real screen

| Order | Ticket | Why here | Needs from owner |
|---|---|---|---|
| A1 | **ST-048** | Two invariant breaches and a correctness bug feeding scope the wrong window. ~20 lines for four of the five. | Nothing |
| A2 | **ST-018** | Until the skip gate exists, no Windows evidence, including A1's, means anything. | Laptop on, `HW_RUNNER=true`, run interactively |

### Phase B: Close the loop (exit: **M1**, a real Review shows a real draft from a real session, and the eval harness reports edit rate)

| Order | Ticket | Why here | Needs from owner |
|---|---|---|---|
| B1 | **ST-085** | Wires the UI to the service; makes INV-4 true; closes four review findings and gives everything after it a live screen to be checked on. | Nothing |
| B2 | **ST-027** (finish) | Microphone capture is buildable now. AC1 (WER) waits for the recording; the ticket stays Partial until it lands. | The ten-minute narration (`research/fixtures/audio/README.md`) |
| B3 | **ST-028** | Pure Core logic; testable with synthetic transcripts before B2's WER number exists. | Nothing |
| B4 | **ST-060** | The bundle. Blocked on ST-042's engine (merged), not its recall gate (Part D, D-1). | Nothing |
| B5 | **ST-008** | Backend scaffold, run locally on Docker Postgres. ST-007 is a deployment gate (Part D, D-2). | Nothing |
| B6 | **ST-090** | Provider interfaces and the fake provider; needed for ST-063's contract tests and Phase C. | Nothing |
| B7 | **ST-063** | The one model call per session. Provider abstraction from the ticket as written; default provider is whatever the owner supplies a key for. | **Model provider, API key, monthly cap** (no workaround) |
| B8 | **ST-064**, **ST-073** | Offline outbox and the draft-failure UX; the draft path has to fail honestly before it is used. | Nothing |
| B9 | **ST-030** | Ten golden sessions across RDP and ScreenConnect. Turns "it drafted something" into a number. | ScreenConnect trial, a second Windows machine |
| B10 | **ST-062** | The eval harness on B9's sessions; M1's < 25% edit-rate criterion lives here. | Nothing |
| B11 | **ST-076** | Timeline and transcript panel; the evidence-link principle from `docs/product/2026-09-15-market-scan-and-ideas.md` §4.1 #4 applies here. | Nothing |

### Phase C: Publish (exit: **M2**, ticket note, time entry and Hudu article land from one review behind a human click)

| Order | Ticket | Why here | Needs from owner |
|---|---|---|---|
| C1 | **ST-009** | Credential vault before any real PSA key is stored. | Nothing |
| C2 | **ST-091**, **ST-092** | ConnectWise client and ticket search. | ConnectWise API member at the pilot MSP (a sandbox works until then) |
| C3 | **ST-077** | Ticket inference from the window title; cheap once ST-092 exists. | Nothing |
| C4 | **ST-078** | The publish panel. ST-017 no longer blocks it (Part D, D-3). | Nothing |
| C5 | **ST-093**, **ST-094** | Note and time-entry push, field-level not blob (`docs/product/…` §4.4). | Nothing |
| C6 | **ST-095**, **ST-096**, **ST-097** | Hudu client, KB publish, company mapping. | Hudu API key |
| C7 | **ST-049** | The P1 hardening, before anyone outside the team runs it. | Nothing |
| C8 | **ST-042** (close) | The recall gate on ST-030's labelled frames. | Nothing |

### Phase D: Pilot-ready (exit: **M3**, signed installer, onboarding, policy, docs reviewed; pilot begins)

In dependency order: ST-007 (cloud account, hosting decision), ST-010, ST-011, ST-013, ST-031, ST-047,
ST-080, ST-081, ST-082, ST-083, ST-084, ST-098, ST-099, ST-111, ST-112, ST-113, ST-114 (the security-lead
review), ST-115, ST-065, ST-067, ST-017 and ST-014's two technician sessions, ST-110, then ST-116.
Owner inputs: cloud account and hosting; pilot MSP; technicians; an MSP security lead; a lawyer's read of
the consent guidance; a code-signing certificate (ST-112).

### Phase E: v1.1 and later

ST-120, ST-121, ST-122, ST-123, then the ideas in `docs/product/2026-09-15-market-scan-and-ideas.md` §4,
in the order the pilot's answer to its §6 question dictates. None becomes a ticket before M1.

### What the owner can do now, in the order it unblocks work

1. Laptop on, `HW_RUNNER=true`, runner interactive (A2, and every Windows check after it).
2. Choose the model provider; supply the key and a monthly cap (B7).
3. Record the ten-minute narration (B2's WER, then ST-080 and ST-123).
4. ScreenConnect trial and a second Windows machine (B9, and ST-001 AC2).
5. Decide hosting, or leave B5 on Docker until Phase D.
6. Find the pilot MSP, five technicians and a security lead (Phase D; the earlier the baseline starts, the better the ROI number).

---

## Part D: Amendments to v0.4

| # | Date | Change | Why |
|---|---|---|---|
| D-1 | 2026-09-15 | ST-060 depends on ST-042's engine, not its recall gate. The ≥ 98% / ≤ 2% criterion closes in Phase C (C8) on ST-030's frames. | The gate needs real captured frames that need ST-030 that needs owner hardware. Treating a release gate as a build dependency stalls M1 on a purchase. INV-1 is unaffected: every frame in a bundle is still redacted and reviewed. |
| D-2 | 2026-09-15 | ST-008 is blocked by ST-002 only. ST-007 becomes a deployment gate for ST-113 and ST-116. The backend runs on Docker Postgres locally until then. | The summarisation endpoint is on the M1 path and a cloud account is not. Nothing in ST-008's acceptance criteria needs a hosted environment. |
| D-3 | 2026-09-15 | ST-017 (usability round) gates M3, not ST-078. ST-078 is blocked by ST-085 instead. | Five technicians are an owner input with no date. The publish panel can be built to the spec and corrected by the round, as the Review screen was. |
| D-4 | 2026-09-15 | Four tickets added: ST-018 (skip gate), ST-048 (P0 fixes), ST-049 (P1 hardening), ST-085 (wire UI to service). ST-073, ST-076, ST-080, ST-081, ST-083 gain ST-085 as a blocker; ST-013 gains ST-018. | `docs/review/weaknesses.md` found enforcement gaps with no ticket, and the UI wiring was named the highest-leverage work with no ticket. |
| D-5 | 2026-09-15 | Every ticket carries a **Status** line, which is the source of truth for its state. Part C is an ordered plan, not sprints. | The backlog recorded no completion at all; state lived only in `docs/STATUS.md` prose, and the sprint plan no longer matched the order tickets were actually taken. |
| D-6 | 2026-09-15 | Spec amendments v0.4.2 and v0.4.3 accepted (they were pending owner veto). | Both were made because the spec's own rules or the CI contrast test required them, and both are already implemented in tokens and code. |
