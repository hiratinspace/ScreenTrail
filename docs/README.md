# ScreenTrail documentation: where to look

Three kinds of document live in this repository. Knowing which kind you are reading tells you how much
to trust it and where to change it.

## Intent: what we are building (`Build Plan/`)

| File | Read it for | Change it when |
|---|---|---|
| `00-Build-Agent-Guide.md` | Invariants INV-1…12, conventions, how a ticket is executed, milestone gates | A convention or invariant changes (rare; needs an ADR if architectural) |
| `01-UX-Design-Spec.md` | Everything a user sees: tokens, screens, states, copy, shortcuts. Authoritative. | A UI ticket needs a deviation: amend §9 first, then build |
| `02-Backlog-v0.4.md` | The tickets. Each has a **Status** line (the source of truth for its state), dependencies, acceptance criteria and an agent brief. Part C is the ordered plan; Part D logs amendments. | In the PR that changes a ticket's state or dependencies |
| `ScreenTrail-Project-Scope.md` | The original goals, success metrics, non-goals and risks (v0.1, 2026-09-10). Superseded as the working spec; kept unedited. | Never; write a new scope version instead |

## Record: what we decided and where we are (`docs/`)

| File | Read it for |
|---|---|
| `STATUS.md` | One page: what exists, what's decided, what's open, what's next. A summary of the backlog's status lines, refreshed after each stretch, with the decisions still waiting for the owner. Last refreshed 2026-12-26, of `main` at #513; the date and commit it describes are at its top |
| `ipc-contract.md` | The service–UI pipe contract, versioned. Kept at the root because three source files and the backlog cite it by this path |
| `adr/000N-*.md` | Architecture decisions. 0001 to 0006 are Accepted; 0007 (the Windows installer), 0008 (auto-update) and 0009 (owner sign-in to the web admin, with Google) are Proposed. `adr/evidence/` holds the measurements they rest on, with its own README |
| `review/weaknesses.md` | The 2026-09-15 adversarial review, closed 2026-09-22: every finding says what fixed it, and the one still open says where it is tracked. Kept because code comments cite its numbers |
| `security/threat-model.md`, `data-flow.md`, `questionnaire.md` | The privacy pack (ST-114). Brought into line with the code on 2026-09-28 and corrected again with the late-November security fixes (#401). Items marked ⚠ are not yet built or not yet switched on; the pack has not had a security-lead review and says so |
| `security/redteam-01.md` | ST-115's first red-team round on the redaction pipeline at the text level (2026-09-25): every input and finding, each one a test |
| `security/2026-11-hardening.md` | The public summary of the 2026-11-15 security review and its fixes (#321 to #327, #330 to #333): what is true now, area by area. The review itself stays private |
| `security/2026-11-review-and-fixes.md` | The public summary of the second internal review, of late November 2026, and its fixes (#401): what was hardened, area by area. The review itself stays private |
| `security/key-rotation.md` | Rotating the credential vault's master key (ST-009), step by step, the vault upgrade on first deploy, and rotating the token signing key with nobody signed out |
| `integrations/connectwise.md`, `integrations/hudu.md` | How ScreenTrail talks to ConnectWise and Hudu, what a tenant supplies, and the real checks still owed before a pilot |
| `pilot/runbook.md` | For a pilot MSP: installing, connecting technicians, the first session, getting help, uninstalling and leaving (ST-165). The lines marked TO FILL IN at its top wait for the owner |
| `legal/consent-guidance.md` | Technician scripts and the consent-law summary. Not reviewed by a lawyer |
| `product/` | Market scans and idea lists. Reference only; nothing here is a ticket until it is in the backlog |
| `dev/first-draft-end-to-end.md` | Getting one real session to produce one real note: the M1 step list, everything on the laptop |
| `dev/demo.md` | Running the demo on the laptop with `scripts/windows/demo/` (setup, start, stop), in plain words, and the demo story |
| `dev/e2e.md` | The end-to-end run (ST-013): one command takes a session through the whole loop on Windows with a scripted drafting provider, and what each step proves |
| `dev/demo-psa.md` | The demo PSA that stands in for ConnectWise in Development, what the technician sees, and what it does not prove |
| `dev/installer.md` | Building the Windows installer, switching signing on, deploying it silently as an MSP, and what an uninstall removes (ST-112) |
| `dev/release.md` | The checklist for giving a customer a new installer: choose the commit, sign, check, publish, tell them, and take a release back (ST-164) |
| `dev/performance.md` | ST-031's budgets: how each is measured on the laptop, whether CI enforces it, the latest numbers, and what still wakes at idle |
| `dev/windows-test-loop.md` | How Windows-bound work is verified from a Mac dev box, getting the laptop ready for a CI run, the `run-on-laptop` label a pull request needs, and what keeps strangers' code off the laptop |
| `dev/web-admin.md` | Running the web admin locally, creating the Google OAuth client id, and the admin configuration keys (ST-099) |
| `dev/site.md` | The public website in `site/`: why it is built as it is, working on it, and the owner's first deploy (domain, DNS hardening, the form's email, the GitHub environment) (ST-124) |
| `dev/deploy.md` | Running the backend, PostgreSQL and the web admin on one Linux host with Docker from one HTTPS origin: setup, the first tenant, updates, backups, and what not to do (ST-007) |

## Evidence: what was measured (`docs/adr/evidence/`, `docs/ux/`, `research/`, `shared/`)

| Where | What |
|---|---|
| `adr/evidence/0001/` | ST-001 spike runs: hosted runner, laptop, load, legibility. `README.md` there says which folder is which run. The spike's own code is in `spike/` (`spike/README.md`), disposable |
| `ux/wireframes/` | ST-014 low-fi wireframes for S1–S8 with PNG exports; the technician-session sheet is still empty |
| `ux/a11y-audit.md` | ST-084's accessibility audit: what CI holds on every run, what it found and fixed on 2026-11-01, the Narrator checklist that needs a person, and the owner decisions |
| `ux/review-hifi/` | ST-015 hi-fi Review screen, 8 states × 2 themes, contrast report. CI's contrast check reads from here |
| `research/fixtures/` | Hand-drawn session bundles (ST-006) and the empty audio folder that needs a human recording (ST-027) |
| `research/prompts/` | The note prompt, its post-condition checks and the hardening cases both the Python and the C# validators run |
| `research/eval/` | The WER script and the draft-quality harness (`draft_quality.py`, ST-062; its corpus arrives with ST-030), described in `research/eval/README.md` |
| `research/eval/real_speech/RESULTS.md`, `research/eval/voice_gate/RESULTS.md` | Two speech measurements on public recordings: the sized encoder context on and off (#359), and the voicing check that keeps typing and clicks out of the transcript (#369) |
| `research/fixtures/README.md`, `research/prompts/README.md` | What the fixture bundles are and are not, and how the note prompts (`note_v1.md` kept, `note_v2.md` current) and their checks fit together |
| `shared/contracts/` | The wire contracts (summarize request and response, publish request, session metric, tenant policy, invite code), each tested from both the client and the backend |
| `shared/schema/README.md`, `shared/design/README.md`, `shared/design/brand/README.md` | The session schema and its code generation, the design tokens and theirs, and the logo files (Iris) |
| `shared/release/update-trust.json` | The update feed and the public keys a client accepts on an update manifest, one per channel (ST-113). Empty until the owner creates the keys, so no build checks for updates |
| `backend/README.md`, `backend/src/ScreenTrail.Api/Providers/README.md` | Running the backend locally, and how it talks to a PSA and a documentation platform (ST-090) |

## Conventions

- A document that describes something not yet built says so in the sentence that describes it.
- Dates are absolute. A snapshot document carries its date at the top.
- Anything that changes architecture gets an ADR before the code.
- A file ending `.local.md` is a working note and is never committed; that is where unfixed security
  findings live until they are fixed.
