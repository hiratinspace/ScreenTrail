# What ScreenTrail does with your data

For an MSP evaluating ScreenTrail, and for the customer who asks what that tool on the technician's screen
is. Written in plain language on purpose: a data-flow document nobody outside engineering can read is a
document that gets forwarded and never checked.

Everything here is enforced in code and named against the invariant that enforces it. Where something is
not yet built, it says so. **Revised 2026-09-28** against `main` after #168; not yet reviewed by a security
lead. **Corrected 2026-11-27** where it said more than the code does.

---

## The short version

ScreenTrail watches a remote-support session on the **technician's** machine and turns it into a draft ticket
note. To write the draft, the redacted screenshots, the masked text read from them and the masked transcript
are sent to the drafting model when the session ends, about 30 seconds after it and before the technician
opens Review (in local-only mode none of it is sent and the draft is written on the device). In those 30
seconds the technician can discard the session with one press, and then nothing of it is sent. A company can
have each session wait instead until its technician has reviewed it and sent it (ST-193). The technician then
reviews the note and the screenshots, and nothing reaches the ticket until they press Publish: it never
publishes on its own. Review governs what is published, not what the drafting model saw.

```
  Technician's machine                                          Your PSA
  ┌─────────────────────────────────────────────────┐          ┌──────────┐
  │                                                 │          │          │
  │  screenshot ──► redaction ──► encrypted store   │          │ ticket   │
  │  (on click or   (masks what   (redacted         │          │ note     │
  │   scene change)  it finds,     frames only)     │          │          │
  │                  in memory)        │            │          └──────────┘
  │  microphone ───► transcript ───────┤            │               ▲
  │  (technician only)                 │            │               │
  │                                    ▼            │               │
  │                  draft request, sent when the   │               │
  │                  session ends (redacted) ───────┼──► model      │
  │                  (on the device in local-only)  │      │        │
  │                                    ┌────────────┼──────┘        │
  │                                    ▼            │               │
  │                       YOU REVIEW AND PUBLISH ───┼───────────────┘
  │                                                 │   nothing reaches the ticket
  │                                                 │   without this step
  └─────────────────────────────────────────────────┘
```

---

## Captured on the device

**Screenshots** are taken when the technician clicks, or when the screen changes enough to be worth
recording, not continuously, and not on a timer.

**Which windows** is restricted by default to the remote-support tool plus an allowlist of admin tools
(INV-5). "All windows" exists, is opt-in, and warns that it will capture other customers' data if the
technician has anything else open. The Windows desktop, taskbar and Task View are never captured, in
either mode: the desktop's rectangle is every monitor, so a picture of it would be a picture of every
window in front of it. Neither is a shell window whose type cannot be read. File Explorer counts as an
admin tool only in a folder window.

**Keystrokes are never recorded.** The keyboard hook produces categories and counts ("a burst of 14
characters", "a shortcut", "Enter"), and there is no field anywhere in the data format that can hold a
key or a character (INV-2). This is enforced by the schema as well as by the hook, so a future change
cannot quietly add one.

**Only the technician's microphone** is captured (INV-9). ScreenTrail does not record the customer's audio
at all in v1. See [consent guidance](../legal/consent-guidance.md) for why that distinction matters.

**Capture stops by itself** when a password field on the technician's machine has focus, when an
excluded application is in front, when a window is running as administrator, or when the screen looks
sensitive. A password field on the customer's machine, seen through the remote-support tool, is not
detected this way, because the technician's machine sees only the tool's picture of it; there the
sign-in screen check and the masking below are what apply. A local application that does not answer
Windows' accessibility interface (UI Automation) in time can be missed too. Those states **drop the
data rather than hiding it** (INV-6): no screenshot is taken and no typing event is recorded for that
interval. The gap is shown in the review screen so the technician can see that something was deliberately
not captured, rather than wondering what went missing.

**Speech is dropped on the same terms.** What the technician says is kept only while the window in front
could be photographed. While an excluded application, an elevated window or any other window outside the
session's scope is in front, the microphone's audio is thrown away as it arrives: it is never transcribed
and never stored, so a credential read aloud off a password manager does not reach the transcript. A
sentence already under way when such a window comes to the front is dropped with it. *(Until 2026-10-14
speech was gated on the session state alone, and was transcribed and stored with a password manager in
front.)* For an excluded or out-of-scope window the pill still reads Recording, because the session is
still recording clicks; the "What's being captured right now?" panel names the window's scope.

**While any of this is happening, it is visible.** A pill on screen shows the state, always, including
while the technician is sharing their screen (INV-4). It cannot be dismissed mid-session, and it is kept
out of screen-share and recording software so the customer's view never shows it. There is no
silent-capture mode.

> **Status, 2026-09-22.** The UI is connected to the capture service (ST-085): the pill and a tray icon
> show live state. The UI tells the service every two seconds that the pill is on screen and where, and
> the service treats a pill it has not heard from in six seconds as absent, so a UI that has stopped
> painting without closing does not count as an indicator. **While no indicator is reported, the service
> suppresses capture** after a short grace for UI restarts, and writes the interval to the audit log. A
> UI that was never started cannot leave the service recording past that grace. A UI that crashed or was
> quit closes its connection, which withdraws its report at once, so it leaves the service recording for
> about the grace (three seconds) and no longer (since 2026-11-28, security review A-09). A UI that froze
> with its connection open leaves it recording for up to about nine seconds (its last report counts for six
> seconds, then the grace runs). What is captured in either time is kept like the rest of the session. Between 2026-09-15 and 2026-09-16 this
> document said, correctly, that there was no indicator in the shipping build; an earlier version had
> claimed one that did not exist.

---

## Held on the device

The store is an **encrypted SQLite database** (SQLCipher) with a key held in Windows DPAPI under the
technician's own account.

**A screenshot never reaches the store unredacted.** A captured frame waits in a small in-memory queue,
the redaction worker takes it from there, and only the redacted, downscaled result is written
(ADR-0006). Every read path (the review screen, the bundle builder, export) still filters on frames
that have been redacted (INV-1), as a second line and for stores an older build wrote. A frame that
cannot be redacted, or that arrives when the queue is full, is **deleted and counted, not kept**: an
unreadable frame retained is an unredacted frame, and the count reaches the draft so it hedges rather
than claims to have seen everything.

Redaction runs on the device. It reads the text on each screenshot with the local OCR engine and masks
what matches, and then, and only then, the frame becomes readable to the rest of the product. The rules
are written for the United States. What they mask:

- Card numbers (Luhn-checked), United States social security numbers, and ITINs (`9XX-XX-XXXX`, or
  nine digits after "ITIN").
- API keys and tokens, private keys, BitLocker recovery keys (eight groups of six digits with dashes
  between them, groups of six after "recovery key", or eight groups with spaces or a mix of spaces and
  dashes of which at least five are numbers BitLocker can write: multiples of 11 below 720,896), the
  setup key an authenticator app shows when its QR code cannot be scanned (base32 after words such as
  "secret key", "setup key" or "can't scan"), and the secret in an `otpauth://` address.
- Passwords beside a password label in English or in another language the sign-in check knows
  (Kennwort, Passwort, mot de passe, contraseña, senha, wachtwoord, hasło, lösenord); a password inside
  a web address (`https://user:password@host`, also with no user name as `redis://:password@host`
  writes it, and one typed with an `@`, `#` or `?` in it); a Wi-Fi key as `netsh wlan show profile key=clear`
  lists it ("Key Content") or as said ("the wifi key is ..."); every cell of a table's Password column,
  where the header stands as a column of its own with another column beside it; and on a command line
  the password of `net use`, `net user`, `psexec -p`, `cmdkey /pass:`, `-Password`, `--password`,
  `ConvertTo-SecureString`, `curl -u user:password` (and `--user`, `-U` and `--proxy-user`), `sqlcmd -P`,
  `-z` and `-Z`, and `schtasks /rp` and `/p`. After `net use`, `net user` and `psexec -p`, and after a
  space and without quotes on a `sqlcmd` or `schtasks` line that names no account (`-U`, `/ru`), the value is masked only when it looks like a
  password (a digit, a capital inside it, a symbol, or twelve characters or more), so a plain word given
  there is not. `runas` takes no password on its command line; the password it asks for is masked like any
  other beside its label, if the window shows it.

Built and not switched on: Medicare, passport, driver's licence, bank routing (with its checksum) and
bank account numbers, each masked only beside its label. They wait for a measurement of how much
ordinary text each one masks on real screens; until then they are not masked.

What the rules do not recognise, said plainly because a screenshot holding one is sent for drafting
(see What leaves the device) and kept like any other: names, addresses, dates of birth, phone numbers
and other free-form personal data; other countries' national identity numbers (a UK National Insurance
number or a Canadian SIN, for example) and bank account numbers such as IBANs; password hashes and
hexadecimal keys with no label, MFA backup codes and Windows product keys; a card number said as words;
and anything that is a picture rather than text (below). Review's blur and exclude are the control for
these, for what is published.

Pattern masking works on the text the OCR engine read. A frame it could not read at all is deleted, but
one it read only in part is kept, and text it did not read (small or scaled-down text in a remote viewer,
low contrast, a script the installed language does not cover, handwriting) is not in the words the
patterns see. So the worker also looks at the screenshot itself (2026-11-28): it cuts the frame into
16-pixel cells and, on the pixels no word box covers, takes a cell for text when several of its rows
cross many sharp edges, it has edges up and down as well, much of it is one flat shade, and a good share
of its edges have that shade on one side. Cells like that beside one another, grown along the row to a
line's ends, are masked as blocks, and the frame is kept: what was read stays readable. What this still
misses: very faint text, text alone in one small patch, and text
drawn over a photograph, where no shade is the paper; and it masks some things that are not text, such
as dense icons or a sharp picture on a flat background, where no word was read. A frame whose picture
cannot be checked is deleted and counted, like one the engine could not read. How much this masks on
real screens, and what it costs, is measured on the Windows laptop. Pictures are not
read as text, with one exception: a QR code, such as one an authenticator app is set up from, is found
by the three squares in its corners (each a dark ring, a light ring and a dark centre, checked across,
down and at the ring's corners, dark on light and light on dark) and its square is masked on the
screenshot with a margin round it, before the screenshot is stored. A code turned at an angle other
than a right angle, drawn so small that a module is under a pixel, or with a corner square covered or
cut off by the window's edge, is not found and stays readable. How much is read through a remote viewer
is measured below.

The OCR engine is given each frame at twice its captured size (2026-11-11), because it reads small
text badly and long random strings worst: on the hosted runner's probe, of 1,200 secrets drawn at 9
and 11 pt at 100% to 150% display scale, it masked 879 read as captured and 1,053 read at twice the
size. The larger reading is held to the pixels of a full HD frame at twice its size, so a larger frame
is read less enlarged (2560 by 1440 at 1.5 times), and one with that many pixels or more (4K) is read
as it is, as every frame was before. The enlarged size is whole pixels, rounded down, and a frame
that would gain no pixel (3839 by 2160) is read as captured. Each box is brought back to the frame's
own pixels by the enlargement applied on its axis, the enlarged size over the captured one, rounded
outward on all four sides and held to the frame (review of PR #278: divided by the enlargement asked
for, a box on a 2560 by 1600 or 5120 by 1440 frame could come back a pixel short of the glyph, and
nothing pads a mask). That arithmetic is in Core (`OcrScaling`) and tested on every platform,
including 20,000 random frames and glyphs. A frame the engine fails on is discarded, as before;
there is one reading, not two.

These rules match what the engine makes of a secret rather than the secret as written (2026-11-11),
because one character misread in a key's prefix or a password's cue and the exact rules never fired,
however well the rest was read:

- A GitHub, Stripe or npm key's prefix with its underscore read as a space, as nothing or as
  punctuation, and the l of "live" read as 1, I, | or i ("ghp 4WdRau…", "sk_1ive_pqg1…"). An AWS
  access key ID with the I of AKIA or ASIA read as 1, l or |, or a space after the prefix, then exactly
  16 capitals and digits.
- Any run of text between spaces and separators (= : , ; and quotes) that looks random, whatever is
  before it: at least 16 letters and digits, with a capital, a small letter and a digit among them,
  changing between those three at no less than 0.4 of its neighbouring pairs, and between a capital
  and a small letter, digits between letters skipped, at no less than 0.15. Random strings change
  class at about 0.62 and case at about 0.4 ("A1b2C3d4E5f6G7h8" at 0.47); names in code built of words
  and a number ("Office365ProPlusRetail", "Int32.TryParse(value") change class at 0.35 or less, and
  are left alone. The case gate is there because the wrap pass joins a GUID that ends a table's row to
  the device name that starts the next ("5b8e0f1a2c3dAccounts-PC23"), and without it the hosted
  probe's device tables lost 58.6% of their ink, against 15.3% with the gate (10.1% with no random-run
  rule at all, hosted run 43084404887); such a join changes case once or twice. What the gate costs is recall: a random string whose letters rarely change case, mostly
  capitals with digits or mostly small letters with digits, is left to the shape and cue rules. It
  takes 91% of random strings of 16 characters, 98% of 26 and 99% of 36. A GUID, a hash in small letters, a hostname in capitals and digits, a path
  and a number grid are left alone. A key cut by a row's end is read whole by the wrap pass below, so
  a piece too short alone is taken with its continuation. After the review of PR #278, base64's + and
  / and its = padding count toward the 16, and two pieces with one space between (a random run and a
  short piece, or two short pieces, each under 16 with a digit or two changes of case) are one run
  where together they look random, since the engine splits a key with a space. On random strings,
  before and after the review: base64 of 16 characters 51.8% and 87.6%, a base62 key of 16 to 31
  split at one space 0% and 88.1% (96.0% unsplit), a misread AWS key ID 0% and 100%.
- Known gap: a random run of one case with digits and no cue or prefix, that is hexadecimal, small
  letters and digits, capitals and digits, or base32, is not masked (0% of random strings of 16 to 40).
  A rule for them was measured on the hosted runner's pages with no secret (run 43090775651) and not
  taken: it masked every GUID on the device tables, 12.9% of the page against 4.8% (44.3% of the ink
  against 15.4%), and the commit hashes on code pages, 3.0% against 2.6%. Such a value is masked when
  it follows a key cue ("api_key", "secret", "token") or a password cue.
- A card number after a card cue ("card", "visa", "mastercard", "amex", "cc", with "no", "num",
  "number" or "#" after it, joined by a space, "_" or "-") read with a character wrong (2026-11-24;
  "credit" and "debit" alone are not cues, being the column headings of a ledger): four groups of four, each
  character a digit or one the engine reads a digit as, at least 14 of the 16 digits and two in every
  group, masked without the checksum. Through the viewer the engine read "4746 0407 ..." as "47a6
  0407 ...", "4746 e407 ..." and, a digit for a digit, "... 9407 0463" as "... 9407 8463", and the card
  rule, which asks the checksum so that order numbers and asset tags are not masked, let each through.
  With a cue the checksum is not asked, so a test number after "card" is masked too.
- "pass" with its colon misread ("pass. Juniper8749Quiver", "pass Tangerine3327Wobble", and after the
  review "pass - X", "pass| X" and "passi X"), and "pw: X": only the very next word, and only when it
  has six characters or more with a digit or a symbol, so "pass the test", "PASS FAIL" and "pw: none"
  are left alone. It takes its rows as any password does.

What reading at twice the size costs is time and some over-masking. On the hosted runners a full HD
frame dense with text took 168, 272 and 198 ms to read as captured on three runs, and 373, 567 and
422 ms at twice the size; a full HD settings dialog took 52 ms a frame for its whole trip through the
worker before, and 257 ms and 207 ms after. Two readings, as captured and at twice the size, would
cost the sum, 541 to 839 ms, which the 700 ms a frame may take does not hold, so there is one. The
budget is held on the spare laptop (`RedactionThroughputTests`), not on a hosted runner. On pages with
no secret (hosted run 43084404887, share of the page masked, before and after): prose 1.3% and 4.5%,
code 1.0% and 2.2%, number grids 3.6% and 4.6%, device tables 1.8% and 4.8%. Most of it is the
existing key rule on prose read at twice the size: OCR runs a few words together, and a cue it finds
inside one ("account" in "accounting", "app" in "applied") takes the run with it. The random-run
rule's share is on code (1.9% to 2.2%) and tables (3.3% to 4.8%): names in code and table joins whose
letters change case often enough. The review's rules added nothing measurable: code 2.5% to 2.6%
and tables 15.3% to 15.4% of the ink (run 43090775651, whose code pages also carry a commit hash
and a sha256, so its code figures are not the earlier run's).

A match is masked by what is on the screen, not by how the OCR engine split it into words: every word
that touches it with no space between them goes too, so a value the engine read as two words is masked
whole. The space between two words is judged against the height of the row, or of the taller word
where the two sit on one line, so large text beside small is judged by its own size (2026-11-10). A password goes further: its cue's row and every row the match touches on the screen are
masked, the cue included, in the stored text and in the picture alike. The one exception is on the
cue's own row: the words wholly left of the cue stay readable, so the line still says what it was
(ScreenTrail's cues are Latin, read left to right), unless any of what was masked on that row starts
left of the cue's end, and then the row is masked whole. A row with any right-to-left letter on it, Hebrew or
Arabic say, is masked whole. Nothing is inferred: what stays readable is chosen by where it is on the
screen, never by the order the OCR engine listed it. That is the owner's decision of 2026-11-09
(PR #268): more of a technician's line is masked than strictly needed, because a split the engine makes through a remote viewer's
scaling cannot be measured in advance, and a piece of a password left showing is a stored password.

That rule masked too much on a screen of names (owner report, 2026-11-25): on a user's macOS System
Settings seen through a remote session, "Wi-Fi", "Bluetooth", "Network" and most of the sidebar were
masked, and the pane's IP address and router with them, though nothing on the screen was a secret.
Five changes since then, none of them to a secret's own row:

- A key cue is a whole word that says key, token or secret ("api key", "access_token",
  "client-secret", "bearer"), or the end of a camelCase name ("githubToken", "myApiKey"). "account",
  "app" and "auth" alone, or inside a longer word ("accounting", "applied"), are no longer cues:
  "Apple Account" took the wrap pass's join of the sidebar's one-word rows below it for a
  100-character account key.
- A password's value is on its cue's row or the row under it. A match the password rule read on past
  that, four rows down from "Touch ID & Password" to "iCloud", is a word of whatever the page lists
  next and is dropped, uncounted. Where another rule claimed the same span, that rule's mask stands
  without the password's rows.
- A password masks only its own stretch of each row it takes: a row is cut where two words stand
  more than four row heights apart, a gap between columns, so a password in a settings pane no longer
  masks the sidebar item level with it. On the cue's own row everything from the cue rightward is
  masked however far, since a form sets its field well right of its label. A row that may read right
  to left is masked whole, as before.
- The place after a cue whose value was not read is masked only after a label: a cue word with
  punctuation in it ("Password:", "--key", "api_key") or one that starts its column of the row, as
  a form's label does. "Touch ID & Password" in a sidebar is a name, and had a 640-pixel box painted
  after it, into the pane beside it.
- The wrap pass does not join a line's end to a run that sits under another run of the row above,
  on the side the line would wrap back to, when that run stands more than four row heights from the
  next: that is another pane going on, not the line's continuation. A log line's fields, a row
  height or two apart, still wrap to the left edge under the first field and are joined.

A value that a terminal or a text box wrapped onto the next row is found by reading the page a second
time with each line's end joined to the start of each line that may continue it, and masking whatever
matches across a join (2026-11-10). What is joined is decided on the screen:

- A row is cut into runs where two words stand more than one row height apart, and at a word with no
  letter or digit in it (a divider between panes, a gutter's rule), so side-by-side panes and a
  line-number gutter are separate from the text beside them.
- A run's last token is joined to the first token of a run on one of the three rows below, no more
  than two row heights under it, that starts left of where the run above ends and ends no more than
  two row heights past it, since a line that overflowed is as wide as its box and its continuation
  cannot run past it.
- Every such run is tried, up to a bound: the two nearest on the row next below and the nearest one on
  each of the two rows after, taken from the six runs nearest on each row. That is four joins at most
  from one run's end, and eight where either row has a right-to-left letter, because those are joined
  the other way round as well.
- Each join is read twice where the two differ: with the pieces of a token run together, and with the
  page's own spaces, since a narrow real space reads as none and a rule that needs a word to end would
  miss it. It is read once more with a hyphen or backslash dropped from the end of the line above and
  a ">" or "+" from the start of the one below, where either is there.
- A token joined from above is joined on to what is below it, through a row with a right-to-left word
  too, up to 32 tokens in one chain.

The second reading only adds masks; a test holds the engine with it to masking everything the engine
without it masks, on 2,000 random pages. No edge of any box is known and nothing is inferred, so every
run's end over a run no wider is tried, and the cost is more masked than a page needs:

- A key, token or email that ends its row takes the first word of each run tried below it that
  completes its shape, the first word of the pane beside it included.
- A password that ends its row takes the whole of every such row in reach, the second and third down
  as well as the first, because a password takes every row its match touches. This is the largest
  cost.
- Numbers stacked one above the other that joined pass the card checksum are masked, however many
  rows of them, because a card number wrapped over four rows looks the same. On a grid of 1,200 random
  numbers, a cell a column: of four-digit numbers 518 are masked against 231 without this reading; of
  six-digit, 171 against 168; of eight-digit, 434 against none, two of them stacked being sixteen
  digits and each tried against four below it.

Not covered: a continuation that follows another word on its row after an ordinary space, with no gap
or divider before it; panes closer than one row height with no divider between; a continuation more
than three rows or two row heights down, or wider than the row above by more than two row heights; a
continuation that is not among the bound's nearest runs; a token the engine read as more than eight
pieces.

**A cue whose value was not read** (2026-11-24). Through a viewer that resizes and compresses, the
engine often reads a credential cue and returns no word for what follows it: "token:" and nothing over
the token, "--key" and nothing over a wrapped key's first row, or only a scrap of the key's end ("--key
BeF2"). Those were most of what the viewer probe lost: about 150 of 2,400 secrets half masked (the
wrapped key's second row masked by the random-run rule, its first row not read) and most of the 250
missed. No rule can match a word that was never returned, so the screen is asked instead:

- The cues are "password", "passwd", "passphrase", "passcode", "pwd", "pass", "pw", "passi" (a "pass:"
  whose colon read as an i), "token", "secret", "key", "apikey" and "bearer", case ignored, as a whole
  word once leading marks and a trailing colon, equals sign or full stop are trimmed, and as the last
  part of a word joined by hyphens, underscores or full stops ("--key", "api_key=", "x-api-key:",
  "client-secret:"). A word with a digit or another letter in it is not a cue ("keyboard", "key2").
- Where the next word read on the cue's row starts more than 1.2 row heights after the cue's end (a
  space is 0.28 to 0.56), or there is none, the place after the cue is masked: from the cue's end to the
  next word, or 40 row heights at most, and three quarters of a height either side of the cue's middle,
  so a value's capitals and descenders are under it when the cue has none ("pass:").
- Where that next word has a digit, or a capital after its first letter, it is taken for the end of the
  value and masked as well, in the stored text too ("BeF2" becomes "[SECRET]"). A plain word ("Remember"
  across an empty "Password" field) is kept.
- It masks only where nothing was read, so the stored text is unchanged except for such a piece, and it
  is not counted as a find. A row with a right-to-left letter is left alone. It does not depend on what
  the other rules masked, so it only ever adds masks.

What it costs is the blank space, or whatever the engine did not read, after a cue word: "press any key"
at a line's end has the space after it masked, and so does an empty "Password" field. A cue the engine
misread ("togen:") does not fire. `OcrScaledSecretTests` measures it through the viewer from the same
readings, with and without, and prints both. On the hosted runner (run 45551439527): through the viewer,
2,220 of 2,400 secrets masked whole with it against 1,990 without (82.9% to 92.5%), and part showing
157 to 61; at 100% to 150% display scale, 1,196 of 1,200 (99.7%, from 1,165). What the viewer still
loses is mostly at 0.6 and 0.7 of the size: card numbers with a digit misread so the checksum fails
("47a6 0407 ..."), cues the engine misread, and a wrapped key's second row when that is the one not
read.

The reading costs time in proportion to the page: the text it gives the detectors is 1.3 times the
page's on ordinary prose, 4 to 8 times where every cell of a grid is a run of its own, and 15 times
where every row has a right-to-left word. Measured alone in the release build on a development Mac,
frames of 5,000 to 8,000 words built to cost most take 34 to 107 ms against 5 to 35 ms without it,
inside the 700 ms a frame may take. One shape is at risk: 5,000 email addresses, each a column of its
own, with the email rule on, takes 295 ms there (85 ms without) and 753 ms in a debug build. No test
holds a frame that long to the budget (the test holds 2,000 addresses), and it is not measured on the
target laptop.

The rules measure gaps against heights, so they do not depend on the display's scale, but boxes are
whole pixels: a token the engine split with a gap of a quarter of the row's height or less is joined
at 100%, 125% and 150% however its boxes round, while one between that and the cutoff of 0.35 is
within a pixel of rounding of it (`OcrScalingTests`). What the engine does with real text at those
scales, and through a remote viewer's resizing and JPEG compression, is measured by
`OcrScaledSecretTests` in the Windows-only suite, which reports how many secrets were masked whole,
part showing and missed at each scale and quality, and for each secret not masked whole which stage
lost it: the engine read no word on it, read it wrong, read it right and no rule matched, or a rule
matched and its mask stopped short. Before the frame was read at twice its size and the rules for
misreads were added (hosted run, 2026-11-11), of 1,200 drawn secrets at 100% to 150% display scale
879 were masked whole; of the rest 51 were not read, 264 misread (the underscore of a key's prefix in
165 of them, 1 and l and I confused in 168), 6 read right with no rule matching ("pass:" read as
"pass."), and none stopped short. After both, 1,165 of 1,200 (97.1%) were masked whole: 381, 392 and
392 of 400 at 100%, 125% and 150%. What is left is the engine's: 25 secrets with no word read on them,
mostly the first row of a wrapped key, and 10 misread with characters dropped ("--key BeF2" for
"sk_live_Jtb1o1BeF2"). Through a viewer that resizes and compresses, 1,250 of 2,400 secrets were
masked whole across every scale and quality before, and 1,986 after; at 0.6 still under half, at
0.9 and above 94% or more. The masks of a reading as captured and one at twice the size together
would mask 1,183 of 1,200 (98.6%), but two readings cost more than the frame may take (below). The
test holds each kind of secret, at each scale and quality, to what was
measured less a tenth, and part showing to what was measured and two more. These are synthetic pages,
not the labelled corpus ST-042's recall gate needs.

Not covered either is a mirrored layout with a Latin label
and no right-to-left letter, such as "hunter2 Password:", where the pattern takes a word on the next
line as the value: the value left of the cue is kept, because the row rule assumes a Latin cue reads
left to right. Transcripts are scrubbed by the words alone.

**Raw data has a deadline.** Screenshots, transcript and timeline are deleted after a retention period
(default 7 days, configurable 1–30). The note survives; the material it was made from does not (INV-12).

**Remote sessions that were not captured are counted, not recorded** (ST-079, 2026-11-17). For the
coverage banner on All sessions ("Captured 46 of 52 remote sessions"), the service keeps one row for each
remote session it saw and did not capture (auto-start off, the tool switched off, an update installing,
the app not running): the remote tool's kind, when it was in front, and the reason as one word from a
fixed list the database enforces. No window title, process, ticket or anything on screen (INV-10). The
rows are deleted with the raw data at the end of the retention period, and "delete everything" takes them
with the file. A captured session that ended empty is marked so the banner leaves it out; that mark is
the session's id and nothing else, and goes with the session.

**The capture service keeps a short log of its own** (ST-163), in `%LOCALAPPDATA%\ScreenTrail\logs\`: what it
did and when, as counts, states and names of parts of ScreenTrail, written through the scrubbing sink
described below and without the messages of errors. No window title, screen text, transcript, note,
company or ticket (INV-10). It keeps today and yesterday, at most 1 MB a day, and "delete everything" takes
it. Nothing sends it.

"Delete everything" exists as a command the service accepts only with a typed confirmation it issued
moments before, and it removes tokens as well as data: everything under the data directory except the
downloaded speech models (and the program's own folder, if it was installed there), so the device has to
be activated again; Settings → Privacy & Redaction offers it (ST-081), and exports the audit log with its
verification beside it.

---

## What leaves the device

**Two things carrying a session's content leave it: the drafting request, sent by itself when the session
ends, and what the technician publishes.** Publishing happens only when the technician presses Publish (INV-3). There is no automatic
publishing path in v1: not a scheduled one, not a "publish when confident" one. One press is one request: a refused publish is not
sent again to learn why it was refused, and once anything has landed Publish is refused, so Retry (which
sends only what failed) is the one way on.

**Not every screenshot can go.** One that looked like a sign-in screen, or was taken while capture was
paused or suppressed, stays on the device. Review shows it marked "withheld" and it cannot be switched
on. At publish the service attaches only frames of that session that its own store says are included and
not withheld, whatever the request names, so the drafting bundle and the ticket follow the same rule
(ST-078).

For drafting, the note can be produced two ways:

- **On the device.** Local-only mode means **zero egress**, enforced by an allowlist that defaults closed
  and takes the destination's purpose from the calling code rather than guessing it from the URL (INV-8).
  A tenant can lock this on for every machine.
- **By a hosted model.** A redacted bundle is sent for one request, when the session ends: the draft is
  queued as the session finishes and held for 30 seconds before it is sent (a setting on
  the PC, 0 to 120; the company's policy can set the shortest, and the longer of the two applies, ST-190).
  Discard, on the recording pill and in the tray, takes the request out of the queue during that time and
  deletes the session, so no request is made; Send now ends the wait. It
  carries up to 25 of the session's screenshots. So unless the company asks for a review first, a screenshot
  the technician excludes or blurs in Review may already have gone to the drafting model in its redacted form.
  Review then says so: once a session was sent for drafting, every screenshot in it counts as sent, except
  those ScreenTrail withheld and those left out before, and leaving one out, deleting it or blurring it later
  changes the ticket and not what was sent. Where the record does not say which request was for
  drafting, Review says that it may have been sent.

  **After a review, when the company asks for one** (ST-193). With "Review before drafting" on in the policy,
  a finished session stays on the PC until its technician has opened it in Review and pressed Send for
  drafting. The service holds it, not the window: the queue passes it over at every turn, and the sender asks
  the policy again before it reads the session and as the last thing before the request. No timer, restart,
  reconnect or retry sends it. It covers sessions already waiting when the policy arrives, and turned off, those
  that wait go after the usual wait. A stored policy that cannot be read, or a PC activated again whose company
  has not answered yet, holds sessions until it does. A PC follows it from the version it came with on.
  While nothing can be sent for drafting (local-only mode, or no backend) nothing waits: a waiting session's
  draft fails with that reason. Its technician can have the note written on the PC or try again, and trying
  again once sending is possible waits for the review as before.
  A session too large to open in Review cannot be sent while the setting is on. It can be discarded in All
  sessions, and retention removes it as it removes any other.

  **The backend never writes frames to
  storage** (INV-7): they are held in memory for the duration of the request and are not persisted, and
  the backend's tests assert that its storage does not grow. What it writes about a draft is one row for the
  daily spending limit: the time, the company, the PC (by id, ST-189), the session's id, the model's name
  and what the draft cost. The model is the one the deployment's
  `Summarization:Provider` names, and no other: Anthropic's Claude (`api.anthropic.com`, under the
  operator's Anthropic account) when it is `claude`, Google's Gemini Flash when it is `gemini-flash`, the
  default. What either receives is the screenshots after redaction, the masked text read from them and the
  masked transcript (INV-1), inline in the request, plus a second request carrying the reasons when the
  first answer breaks a rule. On Anthropic, a session its safety checks decline may be re-run on a second
  Anthropic model in the same call; Anthropic then keeps a content-hash routing record (not the content)
  for about an hour, except for zero-data-retention organizations.

**The backend keeps a record of each publish, and none of its text** (ST-188). One row for each press of
Publish or Retry that it sends on: the technician and the PC (by id), when, the session's id, the ticket's
id, the note type (internal or discussion), which of the note, the time entry and the article were sent,
the time entry's minutes, and how many of them landed and failed. Not the note, a screenshot, the ticket's
summary or the customer's name: the table has no column for any of them (INV-7, INV-10), and a test
publishes marked text and looks for it in every table. The company's owner reads the list in the web admin,
on the Integrations page; technicians cannot. A row is kept for 400 days. After that it is no longer shown,
and it is deleted within a day or so by a daily task. Deleting a company deletes its rows at once; a
database backup made before either still holds them until the backup expires. "Delete everything" on a PC
does not reach these rows: they are the company's, not the PC's.

**Every call to the backend also carries the ScreenTrail version** (three numbers, in the header
`X-ScreenTrail-Client-Version`), so a deployment can tell an old installation to update. It is not sent to
any other host, and no call is made for it.

**What the backend keeps about a PC** (ST-181) is one row: the machine's name as typed at activation, the
technician it belongs to, when it was activated, when the backend last heard from it, and, if it was
revoked, when and a one-word reason (`owner`, `technician_off`, `idle`, `token_reused`). Since ST-181 the row also holds
**the ScreenTrail version the PC stated at its last sign-in**, as three numbers and nothing else: the
header is parsed, and text that is not three numbers is recorded as no version at all, never as text. It
is there so an owner and support can see which PCs run an older version. Beside the row the backend keeps
the SHA-256 of each refresh token it has issued to the PC and when each was issued, first presented and
replaced; a replaced one is deleted after 90 days. The row holds no address the PC called from, and
nothing about what the PC captured.

**A PC's refresh token is replaced each time it signs in** (ST-181). The answer to a sign-in carries the
next token, which the service stores under DPAPI before it uses the access token; the one it presented
keeps working until the next has been presented, so a lost answer or a week offline changes nothing. A
deployment chooses what happens when a token that was already replaced is presented again: nothing, a
record on the PC's row, or the PC's access revoked. A PC that has not signed in for a set number of days
(60 unless the deployment says otherwise) is signed out and needs a new invite.

**Logs contain no content** (INV-10). Not window titles, not OCR text, not transcript, not note text, not
company or ticket names. The record the diagnostics panel is built from has nowhere to put any of those,
which is a stronger guarantee than filtering them out. The metrics system (ST-098) is built the same
way: `shared/contracts/session-metric.v1.json` is the whole field list (the session id, counts, times,
the edit ratio and whether it was published), and a test on each side fails if the type ever grows a
string field other than the id. Nothing is sent unless telemetry is on.

Since ST-011 (2026-09-25) that guarantee has a belt as well as a brace. Every process (service, UI,
backend) writes through one scrubbing log sink and no other: a value logged under a content-carrying
key (`Title`, `Text`, `Transcript`, `Note`, `Company`, `Ticket`, a secret) is written as `[redacted]`,
and every line and every exception passes through a path and address scrubber (`[path]`, `[email]`)
before it is written. A test scans every log template in the client for a placeholder that would carry
content. On the backend the framework's own lines count as well: the request line is logged without its
path or query string (a ticket search's typed text, a company in a route), a call to a tenant's PSA
without its address (the tenant's site, a ticket id), and the HTTPS redirect without the address it
sends a request to. A request Kestrel cannot parse is logged with its connection id and the status it
was refused with, never the request line or header it quotes, and the message of a bad-request
exception is not written wherever it is logged. The backend builds each line from its template and
writes `[redacted]` in place of a sensitive value, so the value is never written, however it overlaps
another or is formatted. A line with no template has each value cut out of it, and is withheld whole
when that cannot be done cleanly. Tests drive real requests through the API at Information, Debug and
Trace, in the Development pipeline and in the Production one (which adds the HTTPS redirect), send
malformed requests to Kestrel itself at Debug and Trace, and fail if any of that text reaches the log.
Another fails if a second log sink is added beside the scrubbing one in either environment. The level
is `SCREENTRAIL_LOG_LEVEL` on the client (`Logging:LogLevel:Default` on the backend) and Information
unless said otherwise.

**A support file is saved by the technician and sent by nobody but them** (ST-163). Diagnostics, Save a
support file, lists what the file will hold and then asks where to put it. It is a ZIP of four text files:
what is in it, the diagnostics panel as shown, the versions of ScreenTrail, Windows and .NET, and the last 24 hours of the
service's log. The Windows user name and the PC's name are taken out, and a log line ScreenTrail's logger
did not write is left out and counted. The store, the settings and the credentials are not read, and a
test plants marker words in each kind of content and fails if one reaches the file.

**ScreenTrail's own crash report is a stack trace and nothing else.** With `SCREENTRAIL_CRASH_REPORTS=1` a
crash writes the exception types and frames (never the message, which is where a path or a title ends up)
to `%LOCALAPPDATA%\ScreenTrail\crashes\`. Nothing reads that folder yet; sending is ST-098's. Without the
opt-in ScreenTrail writes no crash report. Left to itself, the .NET runtime would go on to write an entry
to the Application event log with the error's message and stack (other users of the machine can read that
log by default, and an MSP's log forwarder may collect it), and Windows Error Reporting would take the
crash. So once the report is written, ScreenTrail ends its own process, before the runtime writes that
entry; it tells Windows Error Reporting at start to take no copy of its memory and show nothing; and the
installer lists both programs as Windows Error Reporting's excluded applications. None of that covers a
stack overflow or a fault in native code, which end the process before any of ScreenTrail's code runs:
those can still leave the runtime's entry, and where an administrator has turned crash dumps on for the
machine, a copy of the process's memory, which can hold what ScreenTrail was working on at that moment.

**A local-only session is drafted on the device** (ST-065 AC3). When the egress guard would refuse the
drafting request (local-only mode, or no backend at all), nothing is queued and the note is written
here from the transcript and the screenshots: one step per thing said, low confidence, marked local.
No model runs, so no model is contacted; the note says what it is.

**What the technician changes about drafts is learned as signals, not text** (ST-067). At publish the
service compares the draft as written with the draft as published and keeps only structural ids
(`past_tense`, `shorter_steps`, `no_full_stops`, `sentence_case`, `fewer_steps`) for the last ten
sessions, in `style.json` beside the store. The next drafting request carries the ids a technician has
earned; the backend turns the ones it knows into sentences of its own and refuses any other id, so
nothing a client sends can become a line of the prompt.

**The tenant's policy is the one thing fetched in local-only mode** (ST-047). It is a handful of
settings (retention days, local-only and whether the admin locked it, capture scope, which masking rules
are required) with no content, fetched from the configured backend host under its own egress purpose, at start and hourly. It has to
be, because the policy that turns local-only on is the only thing that can turn it off. The last copy
that arrived is kept on disk and applies when the backend does not answer.

**The device signs in under its own purpose, `DeviceAuth`** (2026-11-15). Activation and renewing the
access token carry no content and go only to the backend host, and each says what the sign-in is for.
In local-only mode a sign-in goes only on behalf of a publish the technician asked for (activation
included) or of the policy fetch; the background renewal every fifty minutes does not run. So under
local-only the client's requests on its own are the policy fetch and the sign-in it needs, at start and
hourly, and a publish after a long idle signs in first. A first sign-in that fails is tried again on the
policy fetch's own failure schedule (ten minutes), so it goes no more often than the fetch it is for.

**The lock is held by the backend too** (2026-11-15). The drafting endpoint refuses a tenant whose policy
locks local-only (`403 local_only`), before any model is asked, whatever the device believes; the device
then drafts the session on its own, and the drafts queued behind it, for the hour its policy fetch takes
to bring the lock. And an installed client reads its backend address only from the machine-wide setting
an administrator writes (`HKLM\SOFTWARE\ScreenTrail`, the installer's `BACKENDURL`), never from a per-user
environment variable, because that address decides where the allowlist points and where the policy
comes from. The speech model is not
fetched in local-only mode either (ST-046): it carries no customer data, but it is a request the
technician did not make. A machine that has no model when local-only is turned on records sessions
without narration until the model is present or the policy is lifted, and the recogniser says so.

The diagnostics panel is filled from the service's own counters and policy over the pipe (ST-085); the UI
holds no value of its own to show, so the panel cannot say one thing while the service does another.

---

## What gets written down about what happened

Every session keeps an audit log: when it started, paused, resumed and stopped, and who started and
stopped it; frames captured, frames lost because they could not be redacted, suppressed intervals and
why, redactions by kind, bytes sent and to which host, a draft or a count that was sent and got no answer,
where a publish landed, and every deletion,
including a screenshot blurred in Review. A change to a privacy or capture-scope setting saved in
Settings, and each tenant policy that takes effect, is recorded too, by the setting's name and never its
value. A frame turned away before it was captured, because redaction had fallen behind, is counted as
lost and not as captured, so the lost count can be larger than the captured one. A session sent for drafting
has a row of its own, with the number of screenshots and whether the backend answered (ST-193). "Delete everything"
removes the log along with the rest of the store. Review and the receipt show each session's share of it
in one line, "Sent from this PC", which opens to the hosts, the bytes and the counts.

It is **hash-chained** (each row carries the hash of the one before it), so a row removed or altered
breaks every row after it unless the chain is rewritten too. That matters most for the rows recording
that data was *destroyed*, which are the ones somebody would want gone. The export says whether the chain
verified, and contains no content. The chain is checked on the device, against the device's own file: it
shows a careless edit, not a rewrite by the technician's own Windows account, which holds the store's key,
nor an earlier copy of the store put back. Nothing off the device keeps the chain's head yet.

---

## What ScreenTrail cannot protect you from

Said plainly, because a document that claims everything is covered is not one a security lead should
trust:

- **Anyone with the technician's Windows account.** They can read the store, because the technician can.
  The answer is your own account security and disk encryption, not ours.
- **Anyone running as SYSTEM** on that machine. Likewise, more so.
- **A compromised remote-support tool.** If the tool ScreenTrail is watching is itself hostile, it controls
  the screen being captured. Worth saying aloud, since watching one is the product's entire premise.
- **A technician who opens the wrong window.** Scope defaults and suppression reduce this; they do not
  eliminate it. The review step exists partly for this reason: the technician sees every screenshot
  before anything is published to the ticket, and can exclude or blur any of them. A blur deletes the
  text read from that screenshot as well as the pixels. Review comes after the drafting request,
  though: the redacted screenshots have already been sent to the drafting model by then, unless the
  device is in local-only mode.

The full threat model, with mitigations mapped to tickets, is in [threat-model.md](threat-model.md).

---

## Not yet built

This document describes what is enforced today. These are named here rather than implied:

- **Publishing is built and untested against a real PSA.** A note, a time entry and a knowledge-base
  article go through the service to the backend, which holds the tenant's credentials in its vault; the
  client never learns which PSA. The backend calls a tenant's provider only at a public internet
  address: a site on its own machine or a private network is refused when stored and again when the
  call connects. The ConnectWise sandbox check and a Hudu key are the owner's.
- **The hosted backend** is built and runs locally on Postgres; it is not deployed (ST-007; `deploy/` is ready for a host, with TLS at the proxy and the database on an internal network). INV-7 is
  asserted by its tests, which count every row in every table before and after a draft.
- **Enrolment is built on both sides** (ST-010): an invite code, issued by the operator or by the owner
  in the web admin, activates the device; the service keeps the refresh token under DPAPI and renews
  access tokens, storing the next refresh token each time (ST-181); Settings → This device takes the code. Owner sign-up and sign-in with Google are built
  in the web admin (ST-099) and not yet switched on: they stay off until the deployment is given a
  Google client id. The invite email is not built; it waits for a mail provider, so a code is handed on
  by the person who issued it.
- **Tenant policy sync is built** (ST-047; see the questionnaire's 3.4), the masking rules a company
  requires included (ST-192). Exclusions, custom redaction patterns and telemetry are not yet fields of the
  policy.
- **The egress allowlist** (INV-8) is in the path: every HTTP client the service builds goes through it,
  it refuses anything that is not HTTPS, and the list holds only the speech-model host and the backend
  address an operator configured. The UI process makes no HTTP calls.
- **"Delete everything"** is offered in Settings → Privacy & Redaction behind the service's typed
  confirmation (ST-081).
- **Audio capture is built** (ST-027). The service opens the technician's microphone while a session is
  recording, and otherwise only for Settings' level meter (below); there is no code path for system or
  remote audio, so INV-9 is enforced by there being no other source to open. The microphone is the one
  chosen in Settings, Capture when it is connected and Windows' default communications device otherwise
  (ST-080 AC3); a chosen device that is not connected never stops a session. The choice is read each
  time the microphone opens, so within a session it can apply after a pause or a moment of
  suppression. The service's log says only how the choice went (chosen, default, fallback, none),
  never a device's name. Each stretch of speech is stamped with the session it
  was heard in and is written into that session or nowhere, so a segment the model finishes after one
  session ends cannot land in the next customer's transcript; discarding a session drops what was still
  queued for it. Stop waits, within the same grace as the last screenshots, for speech still being
  transcribed, so the note includes the last things said. Nothing said during a pause or a
  suppression is heard. A sentence said while recording and finished by the model after a pause or a
  suppression began is still written (scrubbed like any other), as a screenshot taken before a pause
  is redacted and written during it. A sentence still being said when the session pauses or stops is
  cut at that moment and kept the same way, and Stop waits for it; nothing heard after the moment is
  joined on to it. One still being said when capture is suppressed (a password field, a sign-in
  screen, no indicator on screen) or when a window outside the scope comes to the front is dropped,
  never kept, even when the session stops at the same moment or the suppression is over before the
  next piece of audio arrives. Speech with no pause in it that runs past the longest segment (20
  seconds) is held back from the model in the meantime, so the part already cut is dropped with it;
  only parts a whole longest segment older go ahead. The speech model is released after five minutes with nothing to
  transcribe and loaded again by the next sentence.
- **The level meter in Settings, Capture opens the microphone outside a session** (ST-080 AC3, 2026-10-31),
  and only this way: while the microphone card is on screen, scrolled into view, with the window in
  front and not minimised, and the desktop unlocked and awake (Win+L, a user switch, a Remote Desktop
  disconnect and sleep each close it). The UI asks for the level about ten times a second, each request
  after a round trip through its own UI thread; each request keeps the device open for a moment, so it
  closes by itself within a few seconds when the card is hidden, the window goes behind another, or the
  UI hangs or stops. It is open five minutes at most at a stretch, then stays closed until the card is
  put away and looked at again (a session in between does not reset it). A window brought to the
  front never counts as the technician being back at a locked desktop; only an unlock or a resume does. It never opens while a session is recording, paused, suppressed or
  finishing, and a session that starts closes it; the pill and the tray are not involved, because
  nothing is captured. It opens the device as plain capture, not as a call, so Windows does not turn
  other sound down. Each frame of audio becomes one number and is dropped: nothing heard is kept, transcribed,
  written, sent or logged, and the meter has no field that could hold a sample. Windows' own
  microphone-in-use indicator lights while it runs, which the technician sees beside the card.
- **The on-device model is not built** (ST-065). A local-only session is drafted on the device from
  its transcript and screenshots instead (a plainer note, marked local), so nothing leaves and
  nothing is lost.
- **Drafting does not wait for Review unless the company says so.** Without "Review before drafting" (ST-193)
  a session's redacted screenshots, text and transcript go to the drafting model shortly after it ends, before
  the technician opens Review. The setting is off to begin with. Local-only mode keeps a session's screenshots
  on the device altogether.
- **Binaries are not signed** (ST-112). The peer check falls back to the same-directory rule on
  development builds, and the spare laptop's Application Control policy has blocked fresh service
  builds more than once.
