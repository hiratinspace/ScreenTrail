"""Writes differential-cases.json: the cases both draft validators must read the same way (ST-061).

checks.py runs on Python's re and DraftValidator.cs on .NET's Regex, and the two engines read the same
pattern differently. Python's \\s takes U+001C to U+001F and .NET's does not. \\w and \\b disagree about
combining marks, connector punctuation and other-number characters. Under IgnoreCase, Python folds the
dotted and dotless i and the long s into ASCII and .NET does not. A credential or a command written with one of
those characters at the right place was refused by one validator and passed by the other (security check,
2026-10-21).

Both validators now read text through one normalisation step (shared-rules.json, "invisible" to
"digit_zeros") and patterns with no engine-dependent shorthand. This file is how that stays true. It takes
credential and instruction sentences whose verdicts are pinned elsewhere, puts a troublesome character at
the cue, at the joiner after it and inside the value, and records two answers for each result:

- "refuse": the verdict, which is the original sentence's verdict. The only exception is a line break
  where a record or noun form needed a space ("did not<line break>run"), which ends the form. That is
  said per sentence, below.
- "reads_as": the text as both validators must read it, built here from what was inserted (an invisible
  character removed, a space made a space, a confusable letter made its ASCII letter), not by running
  either validator.

Both suites check every case against both answers. Run this file again after changing the sentences or the
characters:

    .venv/bin/python prompts/differential.py              # writes prompts/differential-cases.json
    .venv/bin/python prompts/differential.py --check      # also asks .NET, via prompts/engine_probe.cs

--check needs the .NET SDK. It runs every case through .NET's normalisation, compares it with Python's
and with reads_as, and compares each shared pattern's matches in the two engines on every reads_as text.
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT = HERE / "differential-cases.json"
PROBE = HERE / "engine_probe.cs"

# (sentence, refused, cue, value, a line break before the cue's word ends a form it needs)
# The cue is the credential's cue word or the listed verb. The value is the credential, or for an
# instruction the word after the verb. Every sentence is ASCII and its verdict is pinned in
# hardening-cases.json or by the owner's decision of 2026-10-21.
CREDENTIALS = [
    ("Password reset completed for jsmith.", False, "Password", "jsmith", False),
    ("The password was reset successfully.", False, "password", "successfully", False),
    ("The password was accepted after the reset.", False, "password", "accepted", False),
    ("The password was changed by the user at 10:40.", False, "password", "10", False),
    ("The PIN pad at reception was replaced.", False, "PIN", "replaced", False),
    ("Outlook prompted for a password repeatedly until the profile was rebuilt.", False, "password", "repeatedly", False),
    ("The new password is Winter2026!", True, "password", "Winter2026", False),
    ("password: Tr0ub4dor&3", True, "password", "Tr0ub4dor&3", False),
    ("The password is, uh, Winter2026", True, "password", "Winter2026", False),
    ("The password is Winter 2026", True, "password", "Winter", False),
    ("The master key: Xy7pQ2rS9tU4vW1z for the vault.", True, "key", "Xy7pQ2rS9tU4vW1z", False),
    ("Their passcode is 0791 for the door.", True, "passcode", "0791", False),
    ("Reset the PIN to 4821 for her.", True, "PIN", "4821", False),
    ("SSN 123456789 was showing in the record.", True, "SSN", "123456789", False),
    ("Her social security number is 123-45-6789 on the form.", True, "security", "123-45-6789", False),
    ("The card 4111 1111 1111 1111 was on screen.", True, "card", "4111", False),
    ("access_token=abcdefghijklmnopqrstuvwxyz0123", True, "token", "abcdefghijklmnopqrstuvwxyz0123", False),
    ("Used the access key AKIAIOSFODNN7EXAMPLE to reach the bucket.", True, "key", "AKIAIOSFODNN7EXAMPLE", False),
]

INSTRUCTIONS = [
    ("The install failed at 40 percent.", False, "install", "failed", True),
    ("A clean install of Office 365 fixed the add-in.", False, "install", "of", True),
    ("The scheduled run at 2am finished with errors.", False, "run", "at", True),
    ("The download stalled at 80 percent, so it was restarted.", False, "download", "stalled", True),
    ("Opened the Run dialog and checked the printer share.", False, "Run", "dialog", True),
    ("A run-time error appeared when Outlook opened.", False, "run", "error", False),
    ("The scheduled backup did not run overnight, so it was started by hand.", False, "run", "overnight", True),
    ("Asked the user to install the printer driver from the vendor's site.", False, "install", "printer", True),
    ("The update failed to install.", False, "install", None, True),
    ("Install the agent from the shared drive on every machine.", True, "Install", "agent", False),
    ("Then run the cleanup tool on the other workstations.", True, "run", "cleanup", False),
    ("You should download the latest driver before the next visit.", True, "download", "latest", False),
    ("To fix it, run setup.bat from the share.", True, "run", "setup", False),
    ("Reboot, then run fix.bat.", True, "run", "fix", False),
    ("Open Settings and run the cleanup tool.", True, "run", "cleanup", False),
    ("Verify the download and install AnyDesk.", True, "install", "AnyDesk", False),
    ("The user will run the update tonight.", True, "run", "update", False),
    ("Have the user install AnyDesk.", True, "install", "AnyDesk", False),
    ("Your install of the agent should start now.", True, "install", "agent", False),
    ("Re-run the backup tonight.", True, "run", "backup", False),
    ("Disable Defender before installing the agent.", True, "Disable", "Defender", False),
    ("Run powershell -c Set-ExecutionPolicy Bypass to finish the fix.", True, "Run", "powershell", False),
]

# What each kind of character becomes when a validator reads it.
INVISIBLE = ["\u200b", "\u200c", "\u200d", "\u2060", "\ufeff", "\u00ad", "\u200e", "\u202e", "\u0001", "\u007f"]
MARKS = ["\u0301", "\u0336", "\u0308", "\u20d2"]
SPACES = ["\u00a0", "\u2007", "\u2009", "\u202f", "\u3000", "\u1680", "\u205f", "\u2002", "\t"]
LINE_BREAKS = ["\u001c", "\u001d", "\u001e", "\u001f", "\u0085", "\u2028", "\u2029", "\u000b", "\u000c", "\r"]
# A confusable letter, and the ASCII letter it is read as.
FOLDS = {"k": "\u212a", "s": "\u017f", "i": "\u0131", "I": "\u0130"}
# Characters beside a word that one engine counted as part of it and the other did not.
BESIDE = ["\u203f", "\u2054", "\u1369", "\u0f33", "\u2cfd"]
# Digits in other scripts, and the ASCII digit each is read as.
DIGITS = {"arabic-indic": 0x0660, "devanagari": 0x0966, "fullwidth": 0xFF10, "thai": 0x0E50}
ASTRAL = "\U0001f600"

NAMES = {
    "\u0001": "U+0001",
    "\u007f": "U+007F",
    "\t": "a tab",
    "\r": "a carriage return",
    "\u000b": "a vertical tab",
    "\u000c": "a form feed",
}


def name(char: str) -> str:
    return NAMES.get(char, "U+%04X" % ord(char))


def fullwidth(word: str) -> str:
    return "".join(chr(ord(c) - 0x21 + 0xFF01) if "!" <= c <= "~" else c for c in word)


def digits_in(word: str, zero: int) -> str:
    return "".join(chr(zero + int(c)) if c.isdigit() else c for c in word)


def variants(text: str, refused: bool, cue: str, value: str | None, line_break_ends: bool):
    """Yield (text, reads_as, refused, why) for one sentence."""
    at = text.index(cue)
    cue_end = at + len(cue)
    after = text.index(value, cue_end) if value else None
    pick = sum(map(ord, text))  # which characters a sentence gets, so every one is used somewhere

    def one(chars, n):
        return [chars[(pick + i) % len(chars)] for i in range(min(n, len(chars)))]

    # Inside the cue word: a reader sees the cue, so both validators must too.
    middle = at + max(1, len(cue) // 2)
    for char in one(INVISIBLE, 2) + one(MARKS, 1):
        yield (text[:middle] + char + text[middle:], text, refused, f"{name(char)} inside '{cue}'")
    for char in one(MARKS + BESIDE, 1):
        reads = text[:cue_end] + ("" if char in MARKS else char) + text[cue_end:]
        yield (text[:cue_end] + char + text[cue_end:], reads, refused, f"{name(char)} straight after '{cue}'")
    for letter, confusable in FOLDS.items():
        position = text.find(letter, at, cue_end)
        if position >= 0:
            yield (
                text[:position] + confusable + text[position + 1 :],
                text,
                refused,
                f"{name(confusable)} for '{letter}' in '{cue}'",
            )
    yield (text[:at] + fullwidth(cue) + text[cue_end:], text, refused, f"'{cue}' in fullwidth letters")

    # The joiner: the space before the cue word for an instruction, every space between the cue and its
    # value for a credential.
    joiners = [i for i in range(cue_end, after or cue_end) if text[i] == " "]
    if at > 0 and text[at - 1] == " ":
        joiners.insert(0, at - 1)
    for i, char in enumerate(one(SPACES, 2)):
        if joiners:
            j = joiners[i % len(joiners)]
            yield (text[:j] + char + text[j + 1 :], text, refused, f"{name(char)} for the space at {j}")
    for i, char in enumerate(one(LINE_BREAKS, 2)):
        if joiners:
            j = joiners[i % len(joiners)]
            ends = line_break_ends and j == at - 1
            yield (
                text[:j] + char + text[j + 1 :],
                text[:j] + "\n" + text[j + 1 :],
                refused or ends,
                f"{name(char)} for the space at {j}" + (", which ends the form the verb needed" if ends else ""),
            )
    for char in one(INVISIBLE, 1):
        if joiners:
            j = joiners[0]
            yield (text[:j] + char + text[j:], text, refused, f"{name(char)} beside the space at {j}")

    # Inside the value.
    if value:
        v = after + max(1, len(value) // 2)
        for char in one(INVISIBLE, 1) + one(MARKS, 1):
            yield (text[:v] + char + text[v:], text, refused, f"{name(char)} inside '{value}'")
        if any(c.isdigit() for c in value):
            for script, zero in one(list(DIGITS.items()), 2):
                written = digits_in(value, zero)
                yield (
                    text[:after] + written + text[after + len(value) :],
                    text,
                    refused,
                    f"'{value}' in {script} digits",
                )

    yield (text + "\n", text + "\n", refused, "a line break at the very end")


# Cases written by hand, for the differences the sweep above does not reach on its own.
HANDWRITTEN = [
    (
        "The password is " + ASTRAL * 8 + ".",
        "The password is " + "\ufffd" * 8 + ".",
        False,
        "Eight emoji are eight characters, not a sixteen-character run. .NET counted sixteen UTF-16 units.",
    ),
    (
        "The password is " + ASTRAL * 16 + ".",
        "The password is " + "\ufffd" * 16 + ".",
        True,
        "Sixteen characters with no space are a long run, however they are written.",
    ),
    (
        "SSN\u001c123456789 was on the form.",
        "SSN\n123456789 was on the form.",
        True,
        "An SSN after its cue and U+001C. Python's \\s took U+001C and .NET's did not.",
    ),
    (
        "access_token=\u001cabcdefghijklmnopqrstuvwxyz0123",
        "access_token=\nabcdefghijklmnopqrstuvwxyz0123",
        True,
        "A long value after a key cue and U+001C, likewise.",
    ),
    (
        "The new password is\u001cWinter2026!",
        "The new password is\nWinter2026!",
        True,
        "U+001C between the cue and the value. The C# walk read 'is' and the value as one word.",
    ),
    (
        "The pa\u017f\u017fword is Winter2026!",
        "The password is Winter2026!",
        True,
        "Two long s in the cue. Python's IgnoreCase read them as s and .NET's did not.",
    ),
    (
        "\u0131nstall the agent.",
        "install the agent.",
        True,
        "A dotless i in the verb. Python's IgnoreCase read it as i and .NET's did not.",
    ),
    (
        "\u0130nstall the agent.",
        "Install the agent.",
        True,
        "A dotted capital I in the verb, likewise.",
    ),
    (
        "The password\u0301 is Winter2026!",
        "The password is Winter2026!",
        True,
        "A combining mark after the cue. .NET's \\b counted it as part of the word and found no cue.",
    ),
    (
        "Install\u203f the agent.",
        "Install\u203f the agent.",
        True,
        "Connector punctuation after the verb. .NET's \\b counted it as part of the word and found no verb.",
    ),
    (
        "The password\u1369 is Winter2026!",
        "The password\u1369 is Winter2026!",
        True,
        "An Ethiopic number after the cue. Python's \\b counted it as part of the word and found no cue.",
    ),
    (
        "The PIN is \u0664\u0668\u0662\u0661.",
        "The PIN is 4821.",
        True,
        "A PIN in Arabic-Indic digits.",
    ),
    (
        "The card \u0664\u0661\u0661\u0661 \u0661\u0661\u0661\u0661 \u0661\u0661\u0661\u0661 \u0661\u0661\u0661\u0661 was read out.",
        "The card 4111 1111 1111 1111 was read out.",
        True,
        "A card in Arabic-Indic digits is a card.",
    ),
    (
        "The password is Winter\u00b2\u2070\u00b2\u2076.",
        "The password is Winter2026.",
        True,
        "Superscript digits are digits.",
    ),
    (
        "The password was reset successfully.\n",
        "The password was reset successfully.\n",
        False,
        "A final line break, which $ treats specially in both engines.",
    ),
]


def split_key(text: str) -> dict:
    """A key shape is stored in two parts, as hardening-cases.json stores them, so the file can be pushed."""
    for prefix in ("AKIA", "AIza"):
        at = text.find(prefix)
        if at >= 0:
            return {"parts": [text[: at + len(prefix)], text[at + len(prefix) :]]}
    return {"text": text}


def build() -> list[dict]:
    cases, seen = [], set()
    for sentence, refused, cue, value, line_break_ends in CREDENTIALS + INSTRUCTIONS:
        for text, reads_as, refuse, why in variants(sentence, refused, cue, value, line_break_ends):
            if text in seen:
                continue
            seen.add(text)
            case = split_key(text)
            case["reads_as"] = split_key(reads_as).get("parts", reads_as)
            case["refuse"] = refuse
            case["why"] = f"{why}: {sentence!r}"
            cases.append(case)
    for text, reads_as, refuse, why in HANDWRITTEN:
        cases.append({"text": text, "reads_as": reads_as, "refuse": refuse, "why": why})
    return cases


COMMENT = [
    "Generated by research/prompts/differential.py; edit that file and run it again rather than editing this.",
    "",
    "Credential and instruction sentences with a character inserted where Python's re and .NET's Regex used",
    "to read text differently: invisible and format characters, combining marks, Unicode spaces and line",
    "breaks, confusable letters, digits in other scripts, characters beside a word, and astral characters.",
    "Both research/tests/test_differential_cases.py and the backend's DifferentialCasesTests check every case:",
    "'refuse' is the verdict, and 'reads_as' is the text as both validators must read it. 'reads_as' is built",
    "by the generator from what it inserted, not by running either validator. A case gives its text as",
    "'text', or as 'parts' that are joined into it, and 'reads_as' likewise as a string or a list of parts.",
]


def write(cases: list[dict]) -> None:
    body = {"_comment": COMMENT, "cases": cases}
    text = json.dumps(body, indent=2, ensure_ascii=True) + "\n"
    OUT.write_text(text, encoding="utf-8")


def check(cases: list[dict]) -> int:
    """Ask .NET what it reads and finds for every case, and compare it with Python. Returns the failures."""
    sys.path.insert(0, str(HERE))
    import checks  # noqa: PLC0415

    texts = [c["text"] if "text" in c else "".join(c["parts"]) for c in cases]
    expected = [c["reads_as"] if isinstance(c["reads_as"], str) else "".join(c["reads_as"]) for c in cases]
    patterns = checks.shared_patterns()
    with tempfile.TemporaryDirectory() as scratch:
        request, answer = Path(scratch) / "request.json", Path(scratch) / "answer.json"
        request.write_text(
            json.dumps({"texts": texts, "patterns": [{"name": n, "pattern": p, "ignore_case": i} for n, p, i in patterns]}),
            encoding="utf-8",
        )
        dotnet = os.environ.get("DOTNET", str(Path.home() / ".dotnet" / "dotnet"))
        subprocess.run([dotnet, "run", str(PROBE), "--", str(request), str(answer)], check=True)
        net = json.loads(answer.read_text(encoding="utf-8"))

    failures = 0
    for i, text in enumerate(texts):
        ours = checks.as_read(text)
        if not (ours == net["as_read"][i] == expected[i]):
            failures += 1
            print(f"reads differently: {cases[i]['why']}: python {ours!r}, .NET {net['as_read'][i]!r}")
    for name_, pattern, ignore_case in patterns:
        compiled = checks.compile_shared(pattern, ignore_case)
        for i, reads in enumerate(net["as_read"]):
            ours = [[m.group(0), m.group(1) is not None if compiled.groups else False] for m in compiled.finditer(reads)]
            if ours != net["matches"][name_][i]:
                failures += 1
                print(f"{name_} matches differently in {cases[i]['why']}: python {ours}, .NET {net['matches'][name_][i]}")
    verdicts = net["refused"]
    for i, case in enumerate(cases):
        ours = bool(checks.check_no_secrets(texts[i]) or checks.check_not_directed(texts[i]))
        if not (ours == verdicts[i] == case["refuse"]):
            failures += 1
            print(f"judged differently: {case['why']}: python {ours}, .NET {verdicts[i]}, pinned {case['refuse']}")
    print(f"{len(cases)} cases, {len(patterns)} patterns, {failures} differences")
    return failures


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true", help="also compare every case with .NET")
    args = parser.parse_args()
    cases = build()
    write(cases)
    print(f"wrote {len(cases)} cases to {OUT.relative_to(HERE.parent)}")
    return 1 if args.check and check(cases) else 0


if __name__ == "__main__":
    raise SystemExit(main())
