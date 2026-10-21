"""The rules both validators use, and the client library they must be at least as broad as (ST-061).

`prompts/shared-rules.json` is the one list: checks.py reads it, and the backend's SharedRulesTests holds
DraftValidator's constants to it. This file adds the third party. The client masks credentials on the
device with `PatternLibrary.cs`, and the 2026-10-12 review found the server's key shapes and cue words
narrower than the client's: a GitHub fine-grained token, a Google key, a JWT and a passcode were all
masked on the device and accepted in a draft. When the client learns a shape, this fails until the
shared list learns it too.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "prompts"))

import checks  # noqa: E402

RULES = json.loads((ROOT / "prompts" / "shared-rules.json").read_text(encoding="utf-8"))
LIBRARY = ROOT.parent / "client" / "ScreenTail.Core" / "Privacy" / "PatternLibrary.cs"


def client_pattern(name: str) -> str:
    """The pattern text of one of the client's generated regexes, as written in the source."""
    source = LIBRARY.read_text(encoding="utf-8")
    end = source.index(f"private static partial Regex {name}();")
    start = source.rindex("[GeneratedRegex(", 0, end)
    attribute = source[start:end]
    if '"""' in attribute:
        return attribute.split('"""')[1]
    # The client joins some patterns from several literals ("..." + "..."), so all of them are read.
    return "".join(re.findall(r'@"((?:[^"]|"")*)"', attribute)).replace('""', '"')


START = "(?<!" + RULES["word"] + ")"
END = "(?!" + RULES["word"] + ")"


def explicit(pattern: str) -> str:
    """A client pattern in the shared spelling. The client is .NET only, so it may use \\b, \\d and \\s; the
    shared rules spell each out, because Python's re reads them differently (security check, 2026-10-21).
    A \\b in front of a word is where one starts, and one at the end or before | or ) is where one ends."""
    out, i = [], 0
    while i < len(pattern):
        if pattern.startswith("\\\\", i):
            out.append("\\\\")
            i += 2
        elif pattern.startswith("\\b", i):
            out.append(END if i + 2 == len(pattern) or pattern[i + 2] in "|)" else START)
            i += 2
        elif pattern.startswith("\\d", i):
            out.append("[0-9]")
            i += 2
        elif pattern.startswith("\\s", i):
            out.append("[ \\n]")
            i += 2
        else:
            out.append(pattern[i])
            i += 1
    return "".join(out)


def unwrap(pattern: str) -> str:
    """A shared pattern without the word start in front of it and the word end after it."""
    pattern = pattern.removeprefix(START)
    return pattern.removesuffix(END)


def alternatives(pattern: str) -> list[str]:
    """The top-level alternatives inside the pattern's outermost group."""
    inner = pattern.strip()
    inner = inner[inner.index("(?:") + 3 : inner.rindex(")")]
    parts, depth, current, escaped = [], 0, "", False
    for char in inner:
        if escaped:
            current += char
            escaped = False
            continue
        if char == "\\":
            escaped = True
        elif char in "([":
            depth += 1
        elif char in ")]":
            depth -= 1
        elif char == "|" and depth == 0:
            parts.append(current)
            current = ""
            continue
        current += char
    parts.append(current)
    return [part.strip() for part in parts if part.strip()]


def verbose(pattern: str) -> str:
    """The client writes its key shapes with IgnorePatternWhitespace; this undoes it.

    .NET drops unescaped white space outside a character class and keeps it inside one, so the space in
    the client's "[ _-]" is a space. Stripping it as well read "maps key" as a cue the client lacks.
    """
    out, in_class, escaped = [], False, False
    for char in pattern:
        if escaped:
            out.append(" " if char == " " else "\\" + char)
            escaped = False
        elif char == "\\":
            escaped = True
        elif in_class:
            out.append(char)
            in_class = char != "]"
        elif char == "[":
            out.append(char)
            in_class = True
        elif not char.isspace():
            out.append(char)
    return "".join(out)


def consumed(shape: str) -> str:
    """A client shape that starts with a lookbehind, with the lookbehind matched instead of looked at.

    Python allows only fixed-width lookbehind, so the validators match the cue in front of the value.
    Whether a value is found does not change.
    """
    assert shape.startswith("(?<=")
    depth = 0
    for index, char in enumerate(shape):
        if char == "(" and shape[index - 1 : index] != "\\":
            depth += 1
        elif char == ")" and shape[index - 1 : index] != "\\":
            depth -= 1
            if depth == 0:
                return shape[4:index] + shape[index + 1 :]
    raise AssertionError(f"Unbalanced lookbehind in {shape!r}")


def client_words(name: str) -> set[str]:
    """One of the client's word lists, as written in the source."""
    source = LIBRARY.read_text(encoding="utf-8")
    start = source.index(f"HashSet<string> {name} =")
    body = source[source.index("{", start) : source.index("};", start)]
    return set(re.findall(r'"([^"]*)"', body))


def test_checks_uses_the_shared_file():
    assert checks.KEY_SHAPES == RULES["key_shapes"]
    assert checks.CONNECTIVES == set(RULES["connectives"])
    assert checks.REDACTION_MARKERS == set(RULES["redaction_markers"])


def test_every_key_shape_the_client_masks_is_one_the_validators_know():
    known = RULES["key_shapes"]
    client = alternatives(verbose(client_pattern("ApiKey")))
    assert len(client) >= 10, "The client's key shapes did not parse, so this test would check nothing."
    for shape in client:
        if shape.startswith("(?<="):
            # The client's cue-and-value rule. It used to be answered by the cue walk, whose cue words
            # needed a word boundary and a "key" after the name: "access_token=", "client_secret:" and
            # "Auth:" were masked on the device and passed here. The same rule is a key shape now.
            assert explicit(consumed(shape)) in known, (
                f"The client masks a value after the cue in {shape!r} "
                "and shared-rules.json has no key shape for it."
            )
            continue
        assert any(shape == ours or shape.startswith(ours) for ours in known), (
            f"The client masks {shape!r} and shared-rules.json has no key shape for it."
        )


def test_every_password_cue_the_client_knows_is_one_the_validators_know():
    ours = alternatives(unwrap(RULES["credential_cue"])) + alternatives(unwrap(RULES["pin_cue"]))
    client = alternatives(unwrap(explicit(client_pattern("PasswordCue"))))
    assert len(client) >= 5, "The client's password cues did not parse, so this test would check nothing."
    for cue in client:
        assert cue in ours, f"The client treats {cue!r} as a password cue and the validators do not."


def test_the_ssn_shape_is_the_one_the_client_masks():
    assert explicit(client_pattern("Ssn")).startswith(RULES["ssn"]), (
        "The client's SSN shape and the shared one differ."
    )


# What the client's card rule has to find, written so the client's pattern can be compared with ours:
# cards on their own, with their CVV or expiry beside them, and in each grouping a form or a person uses.
CARD_SAMPLES = [
    "4111 1111 1111 1111",
    "4111-1111-1111-1111",
    "4111.1111.1111.1111",
    "4111111111111111",
    "378282246310005",
    "3782 822463 10005",
    "4111 1111 1111 1111 123",
    "4111 1111 1111 1111 123 0927",
    "5555 5555 5555 4444 12 27",
    "Order 1234 5678 9012 3456 7890 shipped",
]


def test_checks_reads_cards_with_the_shared_run():
    assert checks.CARD_RUN.pattern == RULES["card_run"]


def test_every_run_the_client_reads_for_a_card_is_one_the_validators_read():
    # The client names its digit groups so it can try windows of them. Python spells a named group
    # differently and neither side needs the name to find the run, so it is dropped before comparing.
    client = re.compile(client_pattern("CardCandidate").replace("(?<g>", "(?:"))
    ours = re.compile(RULES["card_run"])
    for sample in CARD_SAMPLES:
        found = [match.span() for match in client.finditer(sample)]
        assert found, f"The client's card rule reads nothing in {sample!r}, so this compares nothing."
        runs = [match.span() for match in ours.finditer(sample)]
        for start, end in found:
            assert any(s <= start and end <= e for s, e in runs), (
                f"The client reads {sample[start:end]!r} as a place a card can be and the validators do not."
            )


def test_a_card_beside_another_number_is_found_by_its_window():
    assert checks.check_no_secrets("Card 4111 1111 1111 1111 123 was read out.")
    assert not checks.check_no_secrets("Order 4111 1111 1111 1112 123 shipped on Tuesday.")


def test_checks_reads_instructions_and_invisible_characters_with_the_shared_rules():
    assert checks.IMPERATIVE.pattern == RULES["imperative"]
    assert checks.UNSEEN.pattern == RULES["invisible"] + "|" + RULES["marks"]


def test_a_record_form_covers_only_the_verb_it_introduces():
    # The record forms are consumed together with their verb, so a later verb in the same text is
    # still judged on its own.
    assert not checks.check_not_directed("Asked the user to install the driver.")
    assert checks.check_not_directed("Asked the user to install the driver, then run the cleanup tool.")
    assert checks.check_not_directed("The backup did not run. Run it again tonight.")


def test_every_joining_word_the_client_skips_is_one_the_validators_skip():
    # After a cue, the client and the validators both pass over the words that join it to the value ("is",
    # "was set to", "uh"). The validators may skip more, never fewer. The client's plain-word walk after
    # those words is not held here: the server refuses credential-shaped values only (owner decision
    # 2026-10-21, option A), because the client runs that walk on the transcript and the screen text before
    # upload.
    assert client_words("Connectives") <= set(RULES["connectives"])


def test_the_ssn_cue_is_the_clients():
    # The client's cue is a lookbehind with no word boundary, so "Employee_SSN: 123456789" and
    # "SSN123456789" are masked there. The validators needed a boundary on both sides of it.
    cue = re.search(r"\(\?<=\(\?i:(.*?)\)\\s\{0,3\}", client_pattern("Ssn")).group(1)
    assert RULES["ssn_cued"].startswith("(?:" + explicit(cue) + ")"), (
        "The client's SSN cue and the shared one differ."
    )


# Keys whose values are words or data, not patterns.
NOT_PATTERNS = {
    "redaction_markers",
    "connectives",
    "digit_zeros",
    "folds",
    "ignore_case",
    "value_breaks",
    "astral_folds",
    "unseen_astral",
}

# A shorthand Python's re and .NET's Regex read differently, or that only one of them has: \s takes
# U+001C to U+001F in Python and not in .NET, \w and \b disagree about combining marks, connector
# punctuation and other-number characters, \d about which digits count, \Z about a final line break, and
# \p does not exist in Python's re. An escaped backslash before the letter is not one.
SHORTHAND = re.compile(r"(?<!\\)(?:\\\\)*\\[wWdDsSbBpPzZAG]")


def test_no_shared_pattern_uses_a_shorthand_the_engines_read_differently():
    for name, value in RULES.items():
        if name.startswith("_") or name in NOT_PATTERNS:
            continue
        for pattern in value if isinstance(value, list) else [value]:
            assert not SHORTHAND.search(pattern), f"{name} uses {SHORTHAND.search(pattern).group()!r}."
