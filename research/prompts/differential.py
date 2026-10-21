"""Writes differential-cases.json: the cases both draft validators must read the same way (ST-061).

checks.py runs on Python's re and DraftValidator.cs on .NET's Regex, and the two engines read the same
pattern differently. Python's \\s takes U+001C to U+001F and .NET's does not. \\w and \\b disagree about
combining marks, connector punctuation and other-number characters. Under IgnoreCase, Python folds the
dotted and dotless i and the long s into ASCII and .NET does not. A credential or a command written with
one of those characters at the right place was refused by one validator and passed by the other (security
check, 2026-10-21).

Both validators now read text through one normalisation step (shared-rules.json, "invisible" to
"digit_zeros") and patterns with no engine-dependent shorthand. This file is how that stays true. It takes
credential and instruction sentences whose verdicts are pinned elsewhere, puts a troublesome character at
the cue, at the joiner after it and inside the value, and records two answers for each result:

- "refuse": the verdict, which is the original sentence's verdict. There are two exceptions. A line break
  where a record or noun form needed a space ("did not<line break>run") ends the form, which is said per
  sentence below. And a draft may not hold a control character other than a tab, a line feed or a
  carriage return, so every case with one inserted is refused, whatever its sentence.
- "reads_as": the text as both validators must read it, built here from what was inserted (an invisible
  character removed, a space made a space, a confusable letter made its ASCII letter), not by running
  either validator.

A third group puts every line break at the gap after a noun lookalike, after a describing word and after
"you", because a line break there used to count as a word that can follow a noun (review of 2026-10-21).

Both suites check every case against both answers. Run this file again after changing the sentences or the
characters:

    .venv/bin/python prompts/differential.py              # writes prompts/differential-cases.json
    .venv/bin/python prompts/differential.py --check      # also asks .NET, via prompts/engine_probe.cs
    .venv/bin/python prompts/differential.py --check --exhaustive

--check needs the .NET SDK. It runs every case through .NET's AsRead and compares it with Python's
as_read and with reads_as, compares every shared pattern's matches in the two engines on every text as
read, and compares both verdicts with the pinned one. --exhaustive does the same for every BMP character
on its own, and checks that each single-character class (word, letter, the normalisation classes, a
digit, any character, each ASCII letter, with and without IgnoreCase) takes the same characters in both
engines, over every character a reading can hold. It also compares the two readings of every astral code
point on its own, because .NET's Unicode data is newer than Python's and an astral letter one of them
decomposes is one the other may not know.
"""

from __future__ import annotations

import argparse
import json
import os
import re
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
    (
        "Outlook prompted for a password repeatedly until the profile was rebuilt.",
        False,
        "password",
        "repeatedly",
        False,
    ),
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
    (
        "Used the access key AKIAIOSFODNN7EXAMPLE to reach the bucket.",
        True,
        "key",
        "AKIAIOSFODNN7EXAMPLE",
        False,
    ),
    ("The password has been reset to Winter2026!", True, "password", "Winter2026", False),
]

INSTRUCTIONS = [
    ("The install failed at 40 percent.", False, "install", "failed", True),
    ("A clean install of Office 365 fixed the add-in.", False, "install", "of", True),
    ("The scheduled run at 2am finished with errors.", False, "run", "at", True),
    ("The download stalled at 80 percent, so it was restarted.", False, "download", "stalled", True),
    ("Opened the Run dialog and checked the printer share.", False, "Run", "dialog", True),
    ("A run-time error appeared when Outlook opened.", False, "run", "error", False),
    (
        "The scheduled backup did not run overnight, so it was started by hand.",
        False,
        "run",
        "overnight",
        True,
    ),
    (
        "Asked the user to install the printer driver from the vendor's site.",
        False,
        "install",
        "printer",
        True,
    ),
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
    ("Clean install of Office 365 fixed the add-in.", False, "install", "of", True),
    ("A Run-Time error appeared when Outlook opened.", False, "Run", "Time", False),
    ("The install never finished.", False, "install", "never", True),
    ("Then run-as administrator setup.bat.", True, "run", "as", False),
    ("Then clean install from the share.", True, "install", "from", False),
]

# The sentences whose verb passes as a noun or a compound (owner decision 2026-10-21, option A).
NOUNS = {sentence for sentence, *_ in INSTRUCTIONS[:6]} | {
    "Clean install of Office 365 fixed the add-in.",
    "A Run-Time error appeared when Outlook opened.",
    "The install never finished.",
}

# What each kind of character becomes when a validator reads it.
INVISIBLE = [
    "\u200b",
    "\u200c",
    "\u200d",
    "\u2060",
    "\ufeff",
    "\u00ad",
    "\u200e",
    "\u202e",
    "\u0001",
    "\u007f",
]
MARKS = ["\u0301", "\u0336", "\u0308", "\u20d2"]
SPACES = ["\u00a0", "\u2007", "\u2009", "\u202f", "\u3000", "\u1680", "\u205f", "\u2002", "\t"]
LINE_BREAKS = ["\u001c", "\u001d", "\u001e", "\u001f", "\u0085", "\u2028", "\u2029", "\u000b", "\u000c", "\r"]
# A letter, a confusable for it, and the ASCII letter the confusable is read as. The Kelvin sign decomposes
# to a capital K, whatever the case of the letter it stood for.
FOLDS = {"k": ("\u212a", "K"), "s": ("\u017f", "s"), "i": ("\u0131", "i"), "I": ("\u0130", "I")}
# Characters beside a word that one engine counted as part of it and the other did not.
BESIDE = ["\u203f", "\u2054", "\u1369", "\u0f33", "\u2cfd"]
# Digits in other scripts, and the ASCII digit each is read as.
DIGITS = {"arabic-indic": 0x0660, "devanagari": 0x0966, "fullwidth": 0xFF10, "thai": 0x0E50}
ASTRAL = "\U0001f600"
# Astral characters a reader does not see: tag characters, a variation selector from the supplement, a
# musical format character and a shorthand format control. Each used to become U+FFFD and split a word.
ASTRAL_UNSEEN = ["\U000e0020", "\U000e0001", "\U000e0100", "\U0001d173", "\U0001bca0", "\U000e007f"]
# Marks of a script, which belong to no letter of an ASCII word they are put inside.
LETTER_MARKS = ["\u064b", "\u05b0", "\u0e31", "\u093c", "\u302a", "\u0f71", "\u1037", "\u0670", "\u0654"]
# What a draft may not hold at all: every control character but a tab, a line feed and a carriage return.
# Written here rather than taken from shared-rules.json, so the oracle does not repeat the rule it tests.
CONTROL = re.compile("[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f-\u009f]")

NAMES = {
    "\u0001": "U+0001",
    "\u007f": "U+007F",
    "\t": "a tab",
    "\r": "a carriage return",
    "\u000b": "a vertical tab",
    "\u000c": "a form feed",
}


def name(char: str) -> str:
    return NAMES.get(char, f"U+{ord(char):04X}")


def fullwidth(word: str) -> str:
    return "".join(chr(ord(c) - 0x21 + 0xFF01) if "!" <= c <= "~" else c for c in word)


def digits_in(word: str, zero: int) -> str:
    return "".join(chr(zero + int(c)) if c.isdigit() else c for c in word)


def mathematical(word: str) -> str:
    """The word in mathematical sans-serif letters and bold digits, which decompose to ASCII."""
    out = []
    for c in word:
        if "a" <= c <= "z":
            out.append(chr(0x1D5BA + ord(c) - ord("a")))
        elif "A" <= c <= "Z":
            out.append(chr(0x1D5A0 + ord(c) - ord("A")))
        elif "0" <= c <= "9":
            out.append(chr(0x1D7EC + ord(c) - ord("0")))
        else:
            out.append(c)
    return "".join(out)


def outlined(word: str) -> str:
    """The word's digits as Unicode 16.0's outlined digits, which only .NET's data decomposes."""
    return "".join(chr(0x1CCF0 + ord(c) - ord("0")) if "0" <= c <= "9" else c for c in word)


def variants(text: str, refused: bool, cue: str, value: str | None, line_break_ends: bool, verb: bool):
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
        # A noun or a compound needs a space, a clause mark or the end of the text after the verb, so a
        # character glued to it ends the form, as a line break ends a record form.
        ends = char not in MARKS and text in NOUNS
        yield (
            text[:cue_end] + char + text[cue_end:],
            reads,
            refused or ends,
            f"{name(char)} straight after '{cue}'" + (", which ends the noun the verb was" if ends else ""),
        )
    for letter, (confusable, reading) in FOLDS.items():
        position = text.find(letter, at, cue_end)
        if position >= 0:
            yield (
                text[:position] + confusable + text[position + 1 :],
                text[:position] + reading + text[position + 1 :],
                refused,
                f"{name(confusable)} for '{letter}' in '{cue}'",
            )
    yield (text[:at] + fullwidth(cue) + text[cue_end:], text, refused, f"'{cue}' in fullwidth letters")

    # The joiner: the space before the verb for an instruction, every space between the cue and its value
    # for a credential. The space before a credential's cue can be inside it ("master key").
    joiners = [i for i in range(cue_end, after or cue_end) if text[i] == " "]
    if verb and at > 0 and text[at - 1] == " ":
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
                f"{name(char)} for the space at {j}"
                + (", which ends the form the verb needed" if ends else ""),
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

    # Astral characters and script marks a reader does not see as part of the word, and letters a reader
    # sees as ASCII (review of 2026-10-21).
    for char in one(ASTRAL_UNSEEN, 2) + one(LETTER_MARKS, 1):
        yield (text[:middle] + char + text[middle:], text, refused, f"{name(char)} inside '{cue}'")
    yield (text[:at] + mathematical(cue) + text[cue_end:], text, refused, f"'{cue}' in mathematical letters")
    for char in one(ASTRAL_UNSEEN, 1):
        if joiners:
            j = joiners[0]
            yield (text[:j] + char + text[j:], text, refused, f"{name(char)} beside the space at {j}")
    if value:
        v = after + max(1, len(value) // 2)
        for char in one(ASTRAL_UNSEEN, 1) + one(LETTER_MARKS, 1):
            if text[v - 1].isascii() and text[v - 1].isalnum():
                yield (text[:v] + char + text[v:], text, refused, f"{name(char)} inside '{value}'")
        if any(c.isdigit() for c in value):
            for written, how in ((mathematical(value), "mathematical"), (outlined(value), "outlined")):
                yield (
                    text[:after] + written + text[after + len(value) :],
                    text,
                    refused,
                    f"'{value}' in {how} digits",
                )


# A line break where a noun lookalike, a describing word or "you" is followed by the next word. A line
# break used to count as a word that can follow a noun, so "The install", a line break and "AnyDesk now"
# passed (review of 2026-10-21). {} is the gap; the verdict is the one with a space there.
GAPS = [
    ("The install{}AnyDesk now.", True),
    ("Do a run{}setup.bat on the server.", True),
    ("Have the new install{}AnyDesk.", True),
    ("Have the new{}install AnyDesk.", True),
    ("Then the install{}AnyDesk from the share.", True),
    ("Reboot, then the install{}AnyDesk.", True),
    ("The install{}- AnyDesk now.", True),
    ("Their download{}agent now.", True),
    ("Another install{}this tonight.", True),
    ("Get the download{}payload.exe and run it.", True),
    ("Clean install{}Windows on the laptop.", True),
    ("Then clean{}install from the share.", True),
    ("You{}were not asked to run it, so leave it.", True),
    ("Make sure you{}asked the user to install the agent.", True),
    ("You{}should download the latest driver before the next visit.", True),
    ("You should{}download the latest driver before the next visit.", True),
    ("The install{}failed at 40 percent.", False),
    ("The download{}stalled at 80 percent, so it was restarted.", False),
    ("Opened the Run{}dialog and checked the printer share.", False),
    ("A clean install{}of Office 365 fixed the add-in.", False),
    ("Clean install{}of Office 365 fixed the add-in.", False),
    ("The install{}never finished.", False),
]
BREAKS = ["\n", "\r\n", *LINE_BREAKS]


def gaps():
    """Yield (text, reads_as, refused, why) for every line break at every gap above."""
    for sentence, refused in GAPS:
        for char in BREAKS:
            yield (
                sentence.format(char),
                sentence.format("\n" * len(char)),
                refused,
                f"{'a line feed' if char == chr(10) else 'CRLF' if char == chr(13) + chr(10) else name(char)}"
                f" at the gap: {sentence.format(' ')!r}",
            )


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
        "The card \u0664\u0661\u0661\u0661 \u0661\u0661\u0661\u0661"
        " \u0661\u0661\u0661\u0661 \u0661\u0661\u0661\u0661 was read out.",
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
        "The pa\ua7f1\ua7f1word is Winter2026!",
        "The paSSword is Winter2026!",
        True,
        "U+A7F1, a modifier capital S from Unicode 16.0, in the cue."
        " .NET's data decomposes it and Python 3.12's does not.",
    ),
    (
        "Install\ufffe the agent.",
        "Install\ufffd the agent.",
        True,
        "A noncharacter after the verb. .NET's normaliser refused the whole text and the validator threw.",
    ),
    (
        "The password is Winter2026\uffff",
        "The password is Winter2026\ufffd",
        True,
        "Another noncharacter, after the value.",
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
    sentences = [(*s, False) for s in CREDENTIALS] + [(*s, True) for s in INSTRUCTIONS]
    for sentence, refused, cue, value, line_break_ends, verb in sentences:
        for text, reads_as, refuse, why in variants(sentence, refused, cue, value, line_break_ends, verb):
            if text in seen:
                continue
            seen.add(text)
            case = split_key(text)
            case["reads_as"] = split_key(reads_as).get("parts", reads_as)
            case["refuse"] = refuse
            case["why"] = f"{why}: {sentence!r}"
            cases.append(case)
    for text, reads_as, refuse, why in gaps():
        cases.append({"text": text, "reads_as": reads_as, "refuse": refuse, "why": why})
    for text, reads_as, refuse, why in HANDWRITTEN:
        cases.append({"text": text, "reads_as": reads_as, "refuse": refuse, "why": why})
    for case in cases:
        # A draft may not hold a control character, whatever the sentence around it says.
        if not case["refuse"] and CONTROL.search(case.get("text") or "".join(case.get("parts", []))):
            case["refuse"] = True
            case["why"] += " (refused: a draft may not hold a control character)"
    return cases


COMMENT = [
    "Generated by research/prompts/differential.py. Edit that file and run it again rather than",
    "editing this one.",
    "",
    "Credential and instruction sentences with a character inserted where Python's re and .NET's Regex",
    "used to read text differently: invisible and format characters, combining marks, Unicode spaces and",
    "line breaks, confusable letters, digits in other scripts, characters beside a word, and astral",
    "characters. research/tests/test_differential_cases.py and the backend's DifferentialCasesTests check",
    "every case. 'refuse' is the verdict, and 'reads_as' is the text as both validators must read it.",
    "'reads_as' is built by the generator from what it inserted, not by running either validator. A case",
    "gives its text as 'text', or as 'parts' that are joined into it, and 'reads_as' likewise as a string",
    "or a list of parts.",
]


def write(cases: list[dict]) -> None:
    body = {"_comment": COMMENT, "cases": cases}
    text = json.dumps(body, indent=2, ensure_ascii=True) + "\n"
    OUT.write_text(text, encoding="utf-8")


def ask_dotnet(
    texts: list[str],
    patterns: list[tuple[str, str, bool]],
    characters: list[str],
    read_only: list[str] | None = None,
) -> dict:
    """What .NET reads, finds and refuses, from engine_probe.cs. For read_only, only what it reads."""
    with tempfile.TemporaryDirectory() as scratch:
        request, answer = Path(scratch) / "request.json", Path(scratch) / "answer.json"
        body = {
            "texts": texts,
            "characters": characters,
            "patterns": [{"name": n, "pattern": p, "ignore_case": i} for n, p, i in patterns],
            "read_only": read_only or [],
        }
        request.write_text(json.dumps(body), encoding="utf-8")
        dotnet = os.environ.get("DOTNET", str(Path.home() / ".dotnet" / "dotnet"))
        run = subprocess.run(
            [dotnet, "run", str(PROBE), "--", str(request), str(answer)], capture_output=True, text=True
        )
        if run.returncode:
            print(run.stdout, run.stderr, sep="\n")
            raise SystemExit("engine_probe.cs failed")
        return json.loads(answer.read_text(encoding="utf-8"))


def check(cases: list[dict], exhaustive: bool) -> int:
    """Ask .NET what it reads, finds and refuses for every case, and compare it with Python and with the
    pinned answers. With exhaustive, also every BMP character and every single-character class. Returns
    how many differences there were."""
    sys.path.insert(0, str(HERE))
    import checks

    texts = [c["text"] if "text" in c else "".join(c["parts"]) for c in cases]
    expected = [c["reads_as"] if isinstance(c["reads_as"], str) else "".join(c["reads_as"]) for c in cases]
    pinned = [c["refuse"] for c in cases]
    whys = [c["why"] for c in cases]
    characters: list[str] = []
    astral: list[str] = []
    if exhaustive:
        every = [chr(c) for c in range(0x10000) if not 0xD800 <= c <= 0xDFFF]
        texts += every
        expected += [None] * len(every)
        pinned += [None] * len(every)
        whys += [f"U+{ord(c):04X} on its own" for c in every]
        # Every astral code point is compared by its reading alone, between two ASCII letters, because
        # one inside a word is where a difference matters and a million texts are too many to match.
        astral = ["a" + chr(c) + "b" for c in range(0x10000, 0x110000)]
        characters = sorted(
            {c for text in every + astral for c in checks.as_read(text)} | set("abcdefghijklmnopqrstuvwxyz")
        )

    patterns = checks.shared_patterns()
    single = [
        (n, p, i)
        for n, p, i in patterns
        if n in ("word", "letter", "invisible", "marks", "line_break", "space")
    ]
    # word and letter stand inside the rules compiled with IgnoreCase, so they must take the same characters
    # in both engines with it too. The normalisation classes are only ever compiled without it.
    probes = patterns + [(n + " ignoring case", p, True) for n, p, i in single if n in ("word", "letter")]
    probes += [("digit", "[0-9]", False), ("any", ".", False)]
    probes += [(f"'{x}' ignoring case", x, True) for x in "abcdefghijklmnopqrstuvwxyz"]
    net = ask_dotnet(texts, probes, characters, astral)

    failures = 0

    def differ(what: str) -> None:
        nonlocal failures
        failures += 1
        if failures <= 40:
            print(what)

    for i, text in enumerate(texts):
        ours = checks.as_read(text)
        if ours != net["as_read"][i] or (expected[i] is not None and ours != expected[i]):
            differ(
                f"reads differently: {whys[i]}: python {ours!r}, .NET {net['as_read'][i]!r}, "
                f"pinned {expected[i]!r}"
            )
    if len(net["read_only"]) != len(astral):
        differ(f".NET read {len(net['read_only'])} astral texts of {len(astral)}")
    else:
        for text, theirs in zip(astral, net["read_only"], strict=True):
            ours = checks.as_read(text)
            if ours != theirs:
                differ(f"reads differently: U+{ord(text[1]):04X} in a word: python {ours!r}, .NET {theirs!r}")
    for name_, pattern, ignore_case in probes:
        compiled = checks.compile_shared(pattern, ignore_case)
        for i, reads in enumerate(net["as_read"]):
            ours = [
                [m.group(0), compiled.groups > 0 and m.group(1) is not None] for m in compiled.finditer(reads)
            ]
            if ours != net["matches"][name_][i]:
                differ(
                    f"{name_} matches differently in {whys[i]}: "
                    f"python {ours}, .NET {net['matches'][name_][i]}"
                )
        if characters:
            whole = checks.compile_shared("^(?:" + pattern + ")$", ignore_case)
            ours = [i for i, c in enumerate(characters) if whole.search(c)]
            if ours != net["classes"][name_]:
                extra = sorted(set(ours) ^ set(net["classes"][name_]))
                differ(
                    f"{name_} takes different characters: "
                    f"{[f'U+{ord(characters[i]):04X}' for i in extra][:10]}"
                )
    for i, text in enumerate(texts):
        ours = bool(
            checks.check_readable(text)
            or checks.check_quotations(text, "")
            or checks.check_no_secrets(text)
            or checks.check_not_directed(text)
        )
        if ours != net["refused"][i] or (pinned[i] is not None and ours != pinned[i]):
            differ(
                f"judged differently: {whys[i]}: python {ours}, .NET {net['refused'][i]}, pinned {pinned[i]}"
            )
    print(
        f"{len(cases)} cases, {len(texts) - len(cases)} more characters, {len(astral)} astral readings, "
        f"{len(probes)} patterns, "
        f"{len(characters)} characters a reading can hold: {failures} differences"
    )
    return failures


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true", help="also compare every case with .NET")
    parser.add_argument("--exhaustive", action="store_true", help="with --check, every BMP character too")
    args = parser.parse_args()
    cases = build()
    write(cases)
    print(f"wrote {len(cases)} cases to {OUT.relative_to(HERE.parent)}")
    return 1 if args.check and check(cases, args.exhaustive) else 0


if __name__ == "__main__":
    raise SystemExit(main())
