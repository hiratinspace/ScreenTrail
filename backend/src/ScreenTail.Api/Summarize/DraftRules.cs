namespace ScreenTail.Api.Summarize;

/// <summary>
/// The patterns and word lists <see cref="DraftValidator"/> is built from (ST-061, ST-063).
///
/// <c>research/prompts/checks.py</c> reads the same values from <c>research/prompts/shared-rules.json</c>.
/// They are constants here rather than a file the service loads, so a deployment has nothing extra to
/// ship and nothing that can fail to load at startup. <c>SharedRulesTests</c> compares every entry with
/// the file, so the two validators cannot drift apart again the way the 2026-09-19 and 2026-10-12
/// reviews found them: each claiming to mirror the other, and neither doing so.
///
/// The same pattern is not the same rule unless both engines read it the same way, and .NET's Regex and
/// Python's re do not (security check, 2026-10-21). Python's <c>\s</c> takes U+001C to U+001F and .NET's
/// does not. <c>\w</c> and <c>\b</c> disagree about combining marks, connector punctuation and
/// other-number characters. Under IgnoreCase, Python folds the dotted and dotless i and the long s into
/// ASCII and .NET does not, and .NET counts an astral character as two. So both validators first read
/// the text through one normalisation step (<see cref="Invisible"/> to <see cref="DigitZeros"/>, applied
/// by <c>DraftValidator.AsRead</c> and <c>checks.as_read</c>), and no pattern here uses <c>\w</c>,
/// <c>\d</c>, <c>\s</c>, <c>\b</c> or another shorthand the engines read differently: each is spelled
/// out as a class (<see cref="Word"/>, <see cref="Letter"/>, <c>[0-9]</c>, <c>[ \n]</c>).
/// <c>research/prompts/differential-cases.json</c> holds the cases that showed the difference, and both
/// suites run it.
/// </summary>
internal static class DraftRules
{
    /// <summary>
    /// Deliberate markers the redaction engine leaves behind. They are allowed, and guessing what they
    /// stood for is not.
    /// </summary>
    public static readonly IReadOnlyList<string> RedactionMarkers = ["[REDACTED]", "[CARD]", "[SSN]", "[SECRET]", "[EMAIL]"];

    /// <summary>
    /// Noncharacters in the BMP, read as U+FFFD before anything else, as lone surrogates are. .NET's
    /// normaliser refuses a string with U+FFFE in it, so a draft holding one threw and was a 500 after the
    /// call was paid for; Windows refuses more of them. The last two code points of every astral plane are
    /// noncharacters too, and both validators read those as U+FFFD in code, because a class here cannot
    /// name an astral character in .NET.
    /// </summary>
    public const string Noncharacters = @"[\ufdd0-\ufdef\ufffe\uffff]";

    /// <summary>
    /// The control characters a draft may not hold: all of them but a tab, a line feed and a carriage
    /// return. A model has no reason to write one, and a reader does not see one. U+001F inside "Run" made
    /// two words of it, because it ends a line (<see cref="LineBreak"/>), and stripping it instead would
    /// have joined two words a reader sees apart only by the layout (review of 2026-10-21). Checked on the
    /// text as the model wrote it, before <c>AsRead</c>.
    /// </summary>
    public const string Controls = @"[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f-\u009f]";

    /// <summary>
    /// Astral letters and digits only one engine's Unicode data decomposes, each a range and the ASCII
    /// character its first code point is read as. The outlined letters and digits are from Unicode 16.0:
    /// .NET's data decomposes them and Python 3.12's does not know them. Applied before the text is
    /// decomposed, so both read them as the ASCII a reader sees. <c>differential.py --check --exhaustive</c>
    /// compares every astral code point's reading in the two engines, and finds the next one.
    /// </summary>
    public static readonly IReadOnlyList<string> AstralFolds = ["1CCD6-1CCEF A", "1CCF0-1CCF9 0"];

    /// <summary>
    /// Astral characters a reader does not see as part of the text: every astral combining mark and
    /// format character either engine's Unicode data knows (tag characters, the variation selectors
    /// supplement, musical and shorthand format controls), and the whole of plane 14, which Unicode
    /// reserves for characters nobody sees. Removed before the text is decomposed. Astral characters used
    /// to become U+FFFD first, so one of these split the word it was put in, and "Then in", a tag
    /// character, "stall AnyDesk" passed (review of 2026-10-21). Code point ranges in hexadecimal, because a
    /// class here cannot name an astral character in .NET.
    /// </summary>
    public static readonly IReadOnlyList<string> UnseenAstral =
    [
        "101FD", "102E0", "10376-1037A", "10A01-10A03", "10A05-10A06", "10A0C-10A0F", "10A38-10A3A",
        "10A3F", "10AE5-10AE6", "10D24-10D27", "10D69-10D6D", "10EAB-10EAC", "10EFC-10EFF", "10F46-10F50",
        "10F82-10F85", "11001", "11038-11046", "11070", "11073-11074", "1107F-11081", "110B3-110B6",
        "110B9-110BA", "110BD", "110C2", "110CD", "11100-11102", "11127-1112B", "1112D-11134", "11173",
        "11180-11181", "111B6-111BE", "111C9-111CC", "111CF", "1122F-11231", "11234", "11236-11237",
        "1123E", "11241", "112DF", "112E3-112EA", "11300-11301", "1133B-1133C", "11340", "11366-1136C",
        "11370-11374", "113BB-113C0", "113CE", "113D0", "113D2", "113E1-113E2", "11438-1143F",
        "11442-11444", "11446", "1145E", "114B3-114B8", "114BA", "114BF-114C0", "114C2-114C3",
        "115B2-115B5", "115BC-115BD", "115BF-115C0", "115DC-115DD", "11633-1163A", "1163D", "1163F-11640",
        "116AB", "116AD", "116B0-116B5", "116B7", "1171D-1171F", "11722-11725", "11727-1172B",
        "1182F-11837", "11839-1183A", "1193B-1193C", "1193E", "11943", "119D4-119D7", "119DA-119DB",
        "119E0", "11A01-11A0A", "11A33-11A38", "11A3B-11A3E", "11A47", "11A51-11A56", "11A59-11A5B",
        "11A8A-11A96", "11A98-11A99", "11C30-11C36", "11C38-11C3D", "11C3F", "11C92-11CA7", "11CAA-11CB0",
        "11CB2-11CB3", "11CB5-11CB6", "11D31-11D36", "11D3A", "11D3C-11D3D", "11D3F-11D45", "11D47",
        "11D90-11D91", "11D95", "11D97", "11EF3-11EF4", "11F00-11F01", "11F36-11F3A", "11F40", "11F42",
        "11F5A", "13430-13440", "13447-13455", "1611E-16129", "1612D-1612F", "16AF0-16AF4", "16B30-16B36",
        "16F4F", "16F8F-16F92", "16FE4", "1BC9D-1BC9E", "1BCA0-1BCA3", "1CF00-1CF2D", "1CF30-1CF46",
        "1D167-1D169", "1D173-1D182", "1D185-1D18B", "1D1AA-1D1AD", "1D242-1D244", "1DA00-1DA36",
        "1DA3B-1DA6C", "1DA75", "1DA84", "1DA9B-1DA9F", "1DAA1-1DAAF", "1E000-1E006", "1E008-1E018",
        "1E01B-1E021", "1E023-1E024", "1E026-1E02A", "1E08F", "1E130-1E136", "1E2AE", "1E2EC-1E2EF",
        "1E4EC-1E4EF", "1E5EE-1E5EF", "1E8D0-1E8D6", "1E944-1E94A", "E0000-E0FFF",
    ];

    /// <summary>
    /// Characters a reader does not see, removed before any rule runs: control characters, zero-width
    /// spaces and joiners, soft hyphens, direction marks and overrides, invisible fillers, variation
    /// selectors and the byte order mark.
    ///
    /// So a rule reads the text as a person does. "In\u200bstall the agent" is "Install the agent" on
    /// screen, and a card with zero-width spaces between its groups is a card (2026-10-12 review, third
    /// round). Tab, line feed, carriage return, vertical tab, form feed, U+001C to U+001F and U+0085 are
    /// not in it: they end a line (<see cref="LineBreak"/>).
    /// </summary>
    public const string Invisible =
        @"[\u0000-\u0008\u000e-\u001b\u007f-\u0084\u0086-\u009f\u00ad\u061c\u115f\u1160\u17b4\u17b5\u180b-\u180f"
        + @"\u200b-\u200f\u202a-\u202e\u2060-\u2064\u2066-\u206f\u3164\ufe00-\ufe0f\ufeff\uffa0\ufff9-\ufffb]";

    /// <summary>
    /// Combining marks that belong to no one script, removed after the text is decomposed. A reader sees
    /// "Install" with a stroke or an accent through it as "Install", and .NET's <c>\b</c> read a mark after
    /// "password" as part of the word and found no cue. An accented letter decomposes into its letter and
    /// one of these, so "pässword" is read as "password". The marks a script needs to spell a word
    /// (Devanagari's vowel signs) are not in it.
    /// </summary>
    public const string Marks = @"[\u0300-\u036f\u0483-\u0489\u1ab0-\u1aff\u1dc0-\u1dff\u20d0-\u20ff\ufe20-\ufe2f]";

    /// <summary>
    /// Every combining mark in the BMP that either engine's Unicode data knows, removed where it follows an
    /// ASCII letter or digit, the last step before line breaks and spaces are read. A mark of another
    /// script belongs to none of the letters of an ASCII word, and an Arabic, Hebrew, Thai or Tibetan mark
    /// put inside "install" or "password" split it (review of 2026-10-21). Elsewhere the marks a script
    /// spells with stay.
    /// </summary>
    public const string MarksAfterAscii = "(?<=[0-9A-Za-z])" + LetterMarks + "+";

    private const string LetterMarks =
        @"[\u0300-\u036f\u0483-\u0489\u0591-\u05bd\u05bf\u05c1-\u05c2\u05c4-\u05c5\u05c7\u0610-\u061a"
        + @"\u064b-\u065f\u0670\u06d6-\u06dc\u06df-\u06e4\u06e7-\u06e8\u06ea-\u06ed\u0711\u0730-\u074a"
        + @"\u07a6-\u07b0\u07eb-\u07f3\u07fd\u0816-\u0819\u081b-\u0823\u0825-\u0827\u0829-\u082d\u0859-\u085b"
        + @"\u0897-\u089f\u08ca-\u08e1\u08e3-\u0902\u093a\u093c\u0941-\u0948\u094d\u0951-\u0957\u0962-\u0963"
        + @"\u0981\u09bc\u09c1-\u09c4\u09cd\u09e2-\u09e3\u09fe\u0a01-\u0a02\u0a3c\u0a41-\u0a42\u0a47-\u0a48"
        + @"\u0a4b-\u0a4d\u0a51\u0a70-\u0a71\u0a75\u0a81-\u0a82\u0abc\u0ac1-\u0ac5\u0ac7-\u0ac8\u0acd"
        + @"\u0ae2-\u0ae3\u0afa-\u0aff\u0b01\u0b3c\u0b3f\u0b41-\u0b44\u0b4d\u0b55-\u0b56\u0b62-\u0b63\u0b82"
        + @"\u0bc0\u0bcd\u0c00\u0c04\u0c3c\u0c3e-\u0c40\u0c46-\u0c48\u0c4a-\u0c4d\u0c55-\u0c56\u0c62-\u0c63"
        + @"\u0c81\u0cbc\u0cbf\u0cc6\u0ccc-\u0ccd\u0ce2-\u0ce3\u0d00-\u0d01\u0d3b-\u0d3c\u0d41-\u0d44\u0d4d"
        + @"\u0d62-\u0d63\u0d81\u0dca\u0dd2-\u0dd4\u0dd6\u0e31\u0e34-\u0e3a\u0e47-\u0e4e\u0eb1\u0eb4-\u0ebc"
        + @"\u0ec8-\u0ece\u0f18-\u0f19\u0f35\u0f37\u0f39\u0f71-\u0f7e\u0f80-\u0f84\u0f86-\u0f87\u0f8d-\u0f97"
        + @"\u0f99-\u0fbc\u0fc6\u102d-\u1030\u1032-\u1037\u1039-\u103a\u103d-\u103e\u1058-\u1059\u105e-\u1060"
        + @"\u1071-\u1074\u1082\u1085-\u1086\u108d\u109d\u135d-\u135f\u1712-\u1714\u1732-\u1733\u1752-\u1753"
        + @"\u1772-\u1773\u17b4-\u17b5\u17b7-\u17bd\u17c6\u17c9-\u17d3\u17dd\u180b-\u180d\u180f\u1885-\u1886"
        + @"\u18a9\u1920-\u1922\u1927-\u1928\u1932\u1939-\u193b\u1a17-\u1a18\u1a1b\u1a56\u1a58-\u1a5e\u1a60"
        + @"\u1a62\u1a65-\u1a6c\u1a73-\u1a7c\u1a7f\u1ab0-\u1ace\u1b00-\u1b03\u1b34\u1b36-\u1b3a\u1b3c\u1b42"
        + @"\u1b6b-\u1b73\u1b80-\u1b81\u1ba2-\u1ba5\u1ba8-\u1ba9\u1bab-\u1bad\u1be6\u1be8-\u1be9\u1bed"
        + @"\u1bef-\u1bf1\u1c2c-\u1c33\u1c36-\u1c37\u1cd0-\u1cd2\u1cd4-\u1ce0\u1ce2-\u1ce8\u1ced\u1cf4"
        + @"\u1cf8-\u1cf9\u1dc0-\u1dff\u20d0-\u20f0\u2cef-\u2cf1\u2d7f\u2de0-\u2dff\u302a-\u302d\u3099-\u309a"
        + @"\ua66f-\ua672\ua674-\ua67d\ua69e-\ua69f\ua6f0-\ua6f1\ua802\ua806\ua80b\ua825-\ua826\ua82c"
        + @"\ua8c4-\ua8c5\ua8e0-\ua8f1\ua8ff\ua926-\ua92d\ua947-\ua951\ua980-\ua982\ua9b3\ua9b6-\ua9b9"
        + @"\ua9bc-\ua9bd\ua9e5\uaa29-\uaa2e\uaa31-\uaa32\uaa35-\uaa36\uaa43\uaa4c\uaa7c\uaab0\uaab2-\uaab4"
        + @"\uaab7-\uaab8\uaabe-\uaabf\uaac1\uaaec-\uaaed\uaaf6\uabe5\uabe8\uabed\ufb1e\ufe00-\ufe0f"
        + @"\ufe20-\ufe2f"
        + "]";

    /// <summary>
    /// Every character that ends a line, read as a line feed. Python's <c>\s</c> took U+001C to U+001F and
    /// .NET's did not, so "SSN", U+001C and nine digits was an SSN to one validator and not the other.
    /// A line break ends a record form, so none of these is read as a space.
    /// </summary>
    public const string LineBreak = @"[\n\u000b\u000c\r\u001c-\u001f\u0085\u2028\u2029]";

    /// <summary>Every other space, read as a plain one.</summary>
    public const string Space = @"[\t\u00a0\u1680\u2000-\u200a\u202f\u205f\u3000]";

    /// <summary>
    /// Letters read as another letter, each written as the pair, and applied after the text is composed.
    /// Decomposition already turns the dotted capital I, the long s and the Kelvin sign into ASCII. The
    /// dotless i has no decomposition, and Python's IgnoreCase read it as "i" where .NET's did not.
    /// U+A7F1, a modifier capital S, is from Unicode 16.0: .NET's data decomposes it to "S" and Python
    /// 3.12's does not know it. <c>differential.py --check --exhaustive</c> finds the next one of those
    /// when either engine's Unicode data moves.
    /// </summary>
    public static readonly IReadOnlyList<string> Folds = ["\u0131i", "\ua7f1S"];

    /// <summary>
    /// The zero of every block of ten decimal digits outside ASCII. A digit is read as the ASCII digit it
    /// stands for, so a PIN or a card in Arabic-Indic digits is found by the same <c>[0-9]</c>.
    /// </summary>
    public const string DigitZeros =
        "\u0660\u06f0\u07c0\u0966\u09e6\u0a66\u0ae6\u0b66\u0be6\u0c66\u0ce6\u0d66\u0de6\u0e50\u0ed0\u0f20\u1040\u1090"
        + "\u17e0\u1810\u1946\u19d0\u1a80\u1a90\u1b50\u1bb0\u1c40\u1c50\ua620\ua8d0\ua900\ua9d0\ua9f0\uaa50\uabf0\uff10";

    /// <summary>
    /// The letters of the scripts a note can be written in, by code point: Latin, Greek, Cyrillic,
    /// Armenian, Hebrew, Arabic, the Indic scripts, Thai, Lao, Georgian, Hangul, Ethiopic, Cherokee, Coptic,
    /// Glagolitic, kana and the CJK ideographs. A word is these, the ASCII digits and the underscore.
    ///
    /// Spelled out, because <c>\w</c> means a different set in each engine, and listed so that a letter
    /// and its other case are both in it or both out: IgnoreCase then cannot move a character across it.
    /// </summary>
    private const string Letters =
        @"A-Za-z\u00aa\u00b5\u00ba\u00c0-\u00d6\u00d8-\u00f6\u00f8-\u02ff\u0370-\u0373\u0376\u0377\u037a-\u037d"
        + @"\u037f\u0386\u0388-\u03ff\u0400-\u0481\u048a-\u052f\u0531-\u0556\u0559\u0560-\u0588\u05d0-\u05ea"
        + @"\u05ef-\u05f2\u0620-\u064a\u066e\u066f\u0671-\u06d3\u06d5\u06ee\u06ef\u06fa-\u06fc\u06ff\u0900-\u0963"
        + @"\u0966-\u096f\u0971-\u0dff\u0e01-\u0e3a\u0e40-\u0e4e\u0e81-\u0ec6\u10a0-\u10ff\u1100-\u11ff\u1200-\u135a"
        + @"\u13a0-\u13f5\u13f8-\u13fd\u1c80-\u1c8a\u1c90-\u1cba\u1cbd-\u1cbf\u1d00-\u1dbf\u1e00-\u1fbc\u1fbe"
        + @"\u1fc2-\u1fcc\u1fd0-\u1fdb\u1fe0-\u1fec\u1ff2-\u1ffc\u2c00-\u2ce4\u2ceb-\u2cee\u2cf2\u2cf3\u2d00-\u2d25"
        + @"\u2d27\u2d2d\u3041-\u3096\u309d-\u309f\u30a1-\u30fa\u30fc-\u30ff\u3400-\u4dbf\u4e00-\u9fff\ua640-\ua66e"
        + @"\ua680-\ua69d\ua722-\ua7ff\uab30-\uab5a\uab5c-\uab69\uab70-\uabbf\uac00-\ud7a3\uf900-\ufaff";

    /// <summary>A letter in any of those scripts.</summary>
    public const string Letter = "[" + Letters + "]";

    /// <summary>A character of a word: a letter, an ASCII digit or the underscore. What <c>\w</c> was meant to be.</summary>
    public const string Word = "[0-9_" + Letters + "]";

    /// <summary>Where a word starts: what <c>\b</c> meant in front of a letter.</summary>
    private const string Start = "(?<!" + Word + ")";

    /// <summary>Where a word ends: what <c>\b</c> meant after a letter.</summary>
    private const string End = "(?!" + Word + ")";

    /// <summary>
    /// The rules below that ignore case. Both validators compile exactly these with IgnoreCase, and the
    /// rest without it. Every letter they spell is ASCII, and after <c>AsRead</c> no other character is
    /// read as one by either engine.
    /// </summary>
    public static readonly IReadOnlyList<string> IgnoreCase = ["ssn_cued", "credential_cue", "pin_cue", "directive", "imperative"];

    /// <summary>
    /// An apostrophe inside a word: "don't", "the user's", "I've".
    ///
    /// Folded to a letter apostrophe before quotations are looked for, because a straight or curly
    /// apostrophe is the same character as a closing single quote. Unfolded, a curly-quoted line with
    /// "I've" in it ended at the apostrophe after one letter and the fabrication went through
    /// (2026-10-12 review), and two possessives in one sentence read as a quotation nobody said.
    /// </summary>
    public const string WordApostrophe = "(?<=" + Word + ")['\u2019](?=" + Word + ")";

    /// <summary>
    /// Every pair of marks a model might reach for, not only straight doubles.
    ///
    /// The rule is "quotation marks". A fabricated line inside curly quotes, guillemets or single quotes
    /// is the same fabrication, and a model writing prose reaches for curly ones more often than not.
    /// A single quote opens only where no word ends and closes only where no word begins, which is what
    /// keeps "the users' printers and the admins' laptops" from reading as a quotation.
    ///
    /// The low-9 quotes German and Polish write, single guillemets and corner brackets count as well
    /// (2026-10-12 review, second round). A closing guillemet does not open a quotation, so a menu path
    /// written "File » Save As » PDF" is not one.
    ///
    /// The reversed guillemets German writes, »like this«, count when the closing « comes within the same
    /// sentence, which no menu path has (third round).
    /// </summary>
    public const string Quoted =
        "[\"\u201c\u201e\u00ab\u300c\u300e]([^\"\u201c\u201d\u00bb\u300d\u300f]{4,})[\"\u201c\u201d\u00bb\u300d\u300f]"
        + "|" + Start + "['\u2018\u201a\u2039]([^'\u2018\u2019\u203a]{4,})['\u2018\u2019\u203a]" + End
        + "|\u00bb([^\u00ab\u00bb\\n.!?]{4,}[.!?]?)\u00ab";

    /// <summary>Separated by hyphens, spaces or dots, as the client's pattern library masks them.</summary>
    public const string Ssn = Start + "(?!000|666|9[0-9][0-9])[0-9]{3}[-. ](?!00)[0-9]{2}[-. ](?!0000)[0-9]{4}" + End;

    /// <summary>
    /// Nine unbroken digits are an order number far more often than a social security number, so this
    /// one needs a cue in front of it. Without it the hyphenated form was the only shape caught.
    ///
    /// No word boundary around the cue, as the client has none: "Employee_SSN: 123456789" and
    /// "SSN123456789" are masked on the device and were accepted here (2026-10-19 parity check).
    /// </summary>
    public const string SsnCued =
        "(?:ssn|social[ \\n]?security(?:[ \\n]?(?:number|no|#))?)[ \\n]*(?:is|was)?[ \\n]*[:=#]?[ \\n]*"
        + "(?!000|666|9[0-9][0-9])[0-9]{3}(?!00)[0-9]{2}(?!0000)[0-9]{4}" + End;

    /// <summary>
    /// A place a card number can be: digits, in groups of any length joined by one or two spaces,
    /// hyphens, dashes or dots, and touching anything but another digit.
    ///
    /// A place to look, not the candidate. The card inside it is found by trying every window of whole
    /// groups, as the client's pattern library does, because a CVV or an expiry beside the card arrives
    /// in the same run and the run as a whole fails the checksum (2026-10-12 review, second round).
    /// ASCII digits only, which after <c>AsRead</c> is every digit.
    ///
    /// Wider than the client's separators, because the model rewrites what it reads and its output is not
    /// bound to them: a card with non-breaking or doubled spaces, or with letters touching it, went
    /// through (third round). Every Unicode space is a plain one by the time this runs. Slashes and
    /// underscores are left out, because dates and timestamped file names would give every run of them a
    /// chance at the checksum.
    /// </summary>
    public const string CardRun = @"(?<![0-9])[0-9]+(?:[ .\u2010-\u2013-]{1,2}[0-9]+)*(?![0-9])";

    /// <summary>
    /// A credential's cue word, and only that.
    ///
    /// Where the credential sits after the cue is a question about how somebody writes or speaks, and a
    /// single expression answered it by assuming the two are adjacent. Four of the seven phrasings the
    /// client's scrubber had just been fixed for still passed here untouched: "the password is, uh,
    /// Winter2026" matched nothing at all, because the connective run consumed " is" and the value could
    /// not then begin on a comma (2026-09-21).
    ///
    /// At least the client's cue words. The 2026-10-12 review found "pass:" and the named kinds of key
    /// ("master key", "client key") masked on the device and accepted in a draft.
    ///
    /// A cue may follow an underscore, as the client's may: "refresh_token: abc123def456" and "the
    /// api_token is Xy7pQ2rS9t" are masked on the device, and the value is too short for the
    /// cue-and-value key shape.
    /// </summary>
    public const string CredentialCue =
        "(?<![0-9" + Letters + "])(?:password|passphrase|passwd|pwd|pass(?=[ \\n]{0,3}[:=])"
        + "|(?:api|access|secret|private|auth|account|client|consumer|signing|encryption|master|app|maps)[ _-]?key"
        + "|secret|token|bearer)" + End;

    /// <summary>
    /// Cues for a credential that is usually only digits. After one of these, <see cref="PinShaped"/>
    /// counts as well as <see cref="SecretShaped"/>, because "their passcode is 0791" has no letter in it.
    /// </summary>
    public const string PinCue = Start + "(?:pass[ \\n]?code|pin(?:[ \\n]?number)?)" + End;

    /// <summary>
    /// Words that join a cue to the credential, or that somebody says while remembering one.
    ///
    /// Skipped rather than read as the value. Mirrors the client's own list, because a rule that masks
    /// on the device and a rule that refuses on the server disagreeing is how a credential reaches a
    /// customer's ticket. Compared in ASCII lower case, the same way in both validators.
    /// </summary>
    public static readonly IReadOnlyList<string> Connectives =
    [
        "is", "was", "to", "set", "reset", "changed", "change", "now", "will", "be", "equals", "are",
        "uh", "um", "er", "ah", "like", "just", "actually", "currently", "still",
        "the", "a", "an", "on", "for", "of", "at", "in", "my", "your", "our", "their", "his", "her",
        "its", "new", "old", "that", "this", "it", "has", "have", "been",
    ];

    /// <summary>
    /// What ends a word when the credential walk reads the words after a cue: a space, a line break, the
    /// marks that end a clause or join a value, and quotes. The walk is code in both validators; this is
    /// the one list they cut words with.
    /// </summary>
    public const string ValueBreaks = " \n,.;!?:=\"'";

    /// <summary>
    /// What separates a credential from a sentence about one.
    ///
    /// "Outlook prompted for a password repeatedly" and "the password was wrong" are notes a technician
    /// would write; "the password is Summer2024" is the thing the rule forbids. A failed check fails the
    /// whole draft, so a false positive here throws away a correct note: the value has to look like a
    /// secret, not merely follow the word.
    ///
    /// Letters and digits in any script. It was ASCII only, so one accented letter, or a password in
    /// Cyrillic, made a credential "not a secret" (2026-10-12 review). Sixteen characters are sixteen in
    /// both engines, because <c>AsRead</c> makes an astral character one.
    /// </summary>
    public const string SecretShaped = "^(?=.*" + Letter + ")(?=.*[0-9])[^ \\n]{6,}$|^[^ \\n]{16,}$";

    /// <summary>A PIN or a passcode: four digits or more, and only after a <see cref="PinCue"/>.</summary>
    public const string PinShaped = "^[0-9]{4,}$";

    /// <summary>
    /// Credentials recognisable without a cue word at all. A model quoting one back needs no
    /// introduction, and neither does a key that survived redaction upstream and was read out of OCR.
    ///
    /// At least every shape the client's pattern library masks. A GitHub fine-grained token, a Google
    /// key and a JWT were masked on the device and accepted in a draft (2026-10-12 review).
    /// <c>research/tests/test_shared_rules.py</c> reads the client's list to notice the next one.
    /// </summary>
    public static readonly IReadOnlyList<string> KeyShapes =
    [
        "AKIA[0-9A-Z]{16}",
        "gh[pousr]_[A-Za-z0-9]{30,}",
        "github_pat_[A-Za-z0-9_]{22,}",
        "xox[baprs]-[A-Za-z0-9-]{10,}",
        @"https://hooks\.slack\.com/services/[A-Za-z0-9/_-]{10,}",
        "sk-[A-Za-z0-9_-]{20,}",
        "sk_(?:live|test)_[A-Za-z0-9]{16,}",
        "npm_[A-Za-z0-9]{30,}",
        "AIza[0-9A-Za-z_-]{30,}",
        @"SG\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}",
        @"ya29\.[A-Za-z0-9._-]{20,}",
        @"eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}",
        "-----BEGIN[ A-Z]*PRIVATE KEY(?: BLOCK)?-----",

        // The client's cue-and-value rule, with its lookbehind matched instead, because Python's must be
        // fixed width. The cue needs no word boundary and the word "key" is optional, so
        // "access_token=", "client_secret:" and "Auth:" before a long value are masked on the device.
        // The cue walk here missed all three, and stopped at the first dot of a value that had them
        // (2026-10-19 parity check).
        @"(?i:(?:api|access|secret|private|auth|account|client|consumer|signing|encryption|master|app|maps)[ _-]?(?:key|token|secret)?|secret|token|bearer)[""']?[ \n]{0,4}[:=]?[ \n]{0,4}[""']?[A-Za-z0-9+/_.-]{24,}={0,2}",
    ];

    private const string Verbs = "download|install|run|execute|disable|uninstall|delete";

    /// <summary>
    /// Space inside a line, and nothing else.
    ///
    /// White space crossed line breaks, so a record form on one line covered a command on the next: "Had
    /// issues", a newline, "Install the agent" passed (2026-10-12 review, third round). Every space is a
    /// plain one by the time the rules run, and every line break a line feed.
    /// </summary>
    private const string Gap = "[ ]+";

    /// <summary>
    /// Space or a line break. A direction to "you" is one whatever line its verb is on, and a word on the
    /// next line follows a noun as one after a space does (review of 2026-10-21).
    /// </summary>
    private const string LineGap = "[ \\n]+";

    /// <summary>
    /// A word inside a clause: no white space, no sentence or clause mark, no bracket, quote, slash or
    /// dash. An apostrophe counts only between two letters, as in "the user's".
    ///
    /// A dash standing alone used to count as a word, so "Had a problem - install the agent" read as one
    /// record (third round).
    /// </summary>
    private const string ClauseWord =
        "(?:[^ \\n.!?;:,()\\[\\]{}\"'\u2018\u2019\u201a\u201c\u201d\u201e\u00ab\u00bb\u2039\u203a/\\\\\u2010-\u2015-]"
        + "|(?<=" + Word + ")['\u2019](?=" + Word + "))+";

    /// <summary>
    /// Words that cannot be part of the person a reporting verb is about, because an instruction starts
    /// with them: modals and obligations ("should", "had better"), joining words ("and", "then"),
    /// relative words ("who", "that") and the openers of a reminder ("remember", "make sure").
    /// </summary>
    private const string NotAnObject =
        "should|must|shall|will|would|can|could|may|might|ought|need|needs|better|has|have|had|please|kindly"
        + "|then|and|or|nor|but|so|who|whom|whose|which|that|if|when|once|now|remember|forget|ensure|sure|try"
        + "|go|make|let";

    /// <summary>One to three words naming who was asked, told or helped: "the user", "the front desk".</summary>
    private const string Object = "(?:" + Gap + "(?!(?:" + Verbs + "|" + NotAnObject + ")" + End + ")" + ClauseWord + "){1,3}";

    /// <summary>
    /// A negated auxiliary, or "never" after one. "Don't", "do not" and a bare "never" are left out:
    /// they are how a prohibition is written.
    /// </summary>
    private const string Negation =
        "(?:" + Start + "(?:did|does|was|were|is|are|has|have|had|would|could|will|can|might|may)" + Gap + "not" + End
        + "|" + Start + "cannot"
        + "|" + Start + "(?:did|does|was|were|is|are|has|have|had|would|could|ca|wo)n['\u2019\u02bc]t"
        + "|" + Start + "(?:did|does|was|were|is|are|has|have|had|would|could|will|can)" + Gap + "never)"
        + "(?:" + Gap + "(?:have|be|been|yet|ever|even)){0,2}"
        + "(?:" + Gap + "able" + Gap + "to)?";

    private const string Reporting = "asked|told|advised|instructed|reminded|encouraged|prompted|invited|urged|warned|taught";

    /// <summary>
    /// The forms a record takes in front of one of the <see cref="Verbs"/>, and only these. They are the
    /// shapes T-204's records have: a negation ("the backup did not run"), a reporting verb with the
    /// person before "to" ("asked the user to install"), and a failure or an attempt before "to" ("the
    /// update failed to install"), with a past passive of the reporting form ("was asked to install").
    ///
    /// Each one used to be wider and each width let an instruction through (2026-10-12 review, third
    /// round). A past tense with any three words as its object took "Anyone who had the issue should
    /// install". "will" and "going to" took "The technicians will install AnyDesk on every machine", and
    /// "used to" and "got" took a verb the instruction was about. They are gone, and the records they let
    /// through ("Had the user run", "The user will run the update tonight") cost a repair, as they did on
    /// main. A verb used as a noun is <see cref="Noun"/>, which takes no second verb.
    ///
    /// Only reporting verbs in the past that are rarely adjectives, and the person is one to three
    /// words that cannot start an instruction (<see cref="NotAnObject"/>). A present passive ("Users
    /// are advised to install") is a notice, not a record, so only "was" and "were" make one.
    /// </summary>
    private const string Record =
        Negation
        + "|" + Start + "(?:failed|unable|refused|tried|attempted|managed|wanted|needed|began|started|continued|chose|decided|forgot|declined|offered|agreed|planned)"
        + Gap + "to"
        + "|" + Start + "(?:was|were)" + Gap + "able" + Gap + "to"
        + "|" + Start + "(?:" + Reporting + "|showed|helped|caused|wanted)" + Object + Gap + "to"
        + "|" + Start + "(?:was|were)(?:" + Gap + "(?:not|never|also|already|first|then))?" + Gap
        + "(?:" + Reporting + "|shown|helped)" + Gap + "to";

    /// <summary>
    /// A note is a record, not an instruction (prompt rule 5a). A web address, a command line, a
    /// security control switched off, or a direction addressed to "you".
    ///
    /// A note addressed to the reader at all is not how a record reads, so "you" with up to six words
    /// in the same clause and then one of the verbs is refused whatever the words are: "you should
    /// probably install", "you'll need to install", and a record form addressed to the reader, "Make
    /// sure you asked the user to install the agent". Three words let that last one through, because
    /// the reporting form took the verb (2026-10-19).
    /// </summary>
    public static readonly IReadOnlyList<string> Directive =
    [
        @"(?:https?://|www\.)[^ \n]+",
        Start + @"(?:Set-ExecutionPolicy|powershell|cmd\.exe|regedit|curl|wget|iwr|irm|invoke-webrequest"
            + @"|invoke-restmethod|invoke-expression|iex|certutil|bitsadmin|mshta|rundll32)" + End,
        Start + @"(?:disable|turn[ \n]+off|uninstall|remove)[ \n]+(?:the[ \n]+)?(?:antivirus|defender|firewall|edr|mfa|two-factor)" + End,
        Start + "you(?:['\u2019\u02bc](?:ll|d|re|ve))?(?:" + LineGap + "(?!(?:" + Verbs + ")" + End + ")" + ClauseWord + "){0,6}"
            + LineGap + "(?:" + Verbs + ")" + End,
    ];

    /// <summary>
    /// Words that make the verb after them a noun: an article, or a determiner or possessive that names
    /// a thing and not a person. "each", "any", "all", "some", "her", "this", "that", "these", "those" and
    /// "no" are left out, because each of them can be the person a command is addressed to ("Have each
    /// install AnyDesk", "Have her install AnyDesk", "Let that run"). So is "your", which addresses the
    /// reader as "you" does: "Your install of the agent should start now" (security note, 2026-10-21).
    /// </summary>
    private const string Determiner = "the|a|an|its|their|his|our|my|every|another";

    /// <summary>
    /// A possessive in front of the noun: "the user's download". Contractions that are not possessives
    /// ("let's", "it's", "that's") are left out, because "Let's run the cleanup tool" is a command.
    /// </summary>
    private const string Possessive =
        "(?!(?:let|it|that|there|here|what|who|he|she|where|how|when|why|everyone|everybody|someone|somebody|nobody|one|this)['\u2019\u02bc]s"
        + End + ")" + Letter + "+['\u2019\u02bc]s";

    /// <summary>
    /// Describing words that may stand between the determiner and the noun: "a clean install", "the
    /// scheduled run", "the first run". A closed list, because an open one is "the user install", which
    /// is a person and a command.
    /// </summary>
    private const string Describing = Sequence + "|" + DescribingAlone;

    /// <summary>
    /// Describing words that order things. They make a noun only after a determiner or a possessive ("the
    /// first run"), because on their own they are how a sequence of commands is written: "First run the
    /// cleanup tool", "Next run from the share".
    /// </summary>
    private const string Sequence = "first|last|next|previous|prior|earlier|later";

    /// <summary>
    /// Describing words that make the verb after them a noun on their own, with no article (owner decision
    /// 2026-10-21, option A): "Clean install of Office 365 fixed the add-in.", "Nightly run failed again."
    /// (review of 2026-10-21). The word after the noun still decides (<see cref="Follower"/>), so "Clean
    /// install Windows" is refused.
    /// </summary>
    private const string DescribingAlone =
        "clean|fresh|new|full|complete|quick|silent|manual|automatic|automated|unattended|nightly|daily|weekly"
        + "|monthly|hourly|scheduled|initial|final|failed|partial|successful|test"
        + "|trial|dry|remote|local|overnight|whole|entire|original|latest|recent|repair|background"
        + "|interactive|custom|default|standard|single|separate|slow|long|stuck|broken|interrupted|aborted|stalled"
        + "|cancelled|canceled|completed|pending|queued|delayed";

    /// <summary>
    /// Words after which a describing word does not make a noun, because a command follows them: "Then
    /// clean install from the share", "Make sure to clean install from the share" (review of 2026-10-21).
    /// A match from one of these to the verb is an instruction.
    /// </summary>
    private const string Directing = "then|and|or|nor|to|please|must|should|shall|will|can|could|would|now|your";

    /// <summary>
    /// The words that can follow a listed verb used as a noun, and nothing else: a verb a record uses of it
    /// ("the install failed", "the download stalled"), a preposition ("a clean install of Office 365",
    /// "the scheduled run at 2am"), a noun it names ("the Run dialog", "the download link", "the run
    /// key"), and the words that join a clause to it ("the install and the reboot", "the install because
    /// the disk was full"). A clause mark or the end of the text may follow it as well. "this", "that" and
    /// "which" may not, because each can be the object of a command: "Do a run that now" (security note,
    /// 2026-10-21).
    ///
    /// A closed list, because the open one was a list of what may not follow, and the next object
    /// nobody listed went through: "The install anydesk now" (security note, 2026-10-21). An unlisted
    /// word after a noun costs a repair; an unlisted object after a command is refused. A verb after
    /// "and" is judged on its own, so "and" does not carry a command through. The adverbs a record puts
    /// after the noun follow it too: "The install never finished." (review of 2026-10-21).
    /// </summary>
    private const string Follower =
        "failed|fails|stalled|stalls|finished|finishes|completed|completes|succeeded|worked|works|hung|hangs|froze"
        + "|crashed|stopped|stops|started|starts|ran|runs|took|takes|timed|errored|broke|kept|went|got|returned"
        + "|reported|showed|shows|seemed|looked|appeared|began|continued|resumed|restarted|retried|reached|hit|left"
        + "|caused|triggered|prompted|needed|needs|required|requires|was|were|is|are|has|had|have|did|does|would"
        + "|could|will|can|may|might|should|must|wasn['\u2019\u02bc]t|weren['\u2019\u02bc]t|isn['\u2019\u02bc]t"
        + "|hasn['\u2019\u02bc]t|hadn['\u2019\u02bc]t|didn['\u2019\u02bc]t|doesn['\u2019\u02bc]t|won['\u2019\u02bc]t"
        + "|wouldn['\u2019\u02bc]t|couldn['\u2019\u02bc]t|can['\u2019\u02bc]t"
        + "|of|at|on|for|from|in|into|after|before|during|with|without|over|under|by|via|through|until|since"
        + "|overnight|again|today|tonight|yesterday|earlier|later|then|and|or|but|so|because|when|while|if"
        + "|dialog|dialogue|box|window|menu|button|history|log|logs|key|command|queue|step|steps|phase|stage"
        + "|folder|directory|path|wizard|prompt|process|task|job|time|times|schedule|speed|link|page|size|count"
        + "|status|result|results|report|error|errors|attempt|attempts|option|options|setting|settings|screen"
        + "|bar|progress|list|cache|location|source|package|media|type|mode|policy|limit"
        + "|never|still|also|finally|eventually|successfully|itself|only|just|already|immediately|repeatedly"
        + "|partially|completely|apparently|actually|automatically|properly|correctly";

    /// <summary>
    /// What may come after a noun: a clause mark or the end of the text, after any space or line break, or a
    /// <see cref="Follower"/> after at least one. A line break on its own used to count as a word that can
    /// follow, so "The install", a line feed and "AnyDesk now." passed (review of 2026-10-21).
    /// </summary>
    private const string FollowsANoun =
        "(?=[ \\n]*(?:[.,;:!?)]|(?!.)(?!\\n))|" + LineGap + "(?:" + Follower + ")" + End + ")";

    /// <summary>
    /// A listed verb used as a noun (owner decision 2026-10-21, option A): after an article, a determiner
    /// or a possessive, with up to two describing words between, or after one or two describing words on
    /// their own (<see cref="DescribingAlone"/>), and followed by what <see cref="FollowsANoun"/> allows.
    /// "the install failed", "a clean install of Office 365", "Scheduled run at 2am finished", "the Run
    /// dialog".
    ///
    /// It covers its own word and nothing joined to it. The last round removed a noun form because the
    /// and/or chain hung off it, so "Verify the download and install AnyDesk" passed. This one has no
    /// chain, and the "install" after "and" is judged on its own and refused.
    /// </summary>
    private const string Noun =
        Start + "(?:(?:" + Determiner + "|" + Possessive + ")(?:" + Gap + "(?:" + Describing + ")" + End + "){0,2}"
        + "|(?:" + DescribingAlone + ")" + End + "(?:" + Gap + "(?:" + Describing + ")" + End + ")?)"
        + Gap + "(?:" + Verbs + ")" + End + FollowsANoun;

    /// <summary>
    /// A listed verb joined by a hyphen to a word from a closed list, which makes a compound: "run-time
    /// error", "Run-Time Error 13", "download-speed". Only run, download, execute and delete: install,
    /// uninstall and disable are PowerShell verbs, and "Install-Module" or "disable-netadapter" is a
    /// command. The second part is a closed list in any case, because a title is in title case and
    /// "Run-Time" is the same compound, while "Download-File" is PowerShell's shape and "run-as
    /// administrator", "run-once setup.bat" and "delete-all files" are commands (review of 2026-10-21). A
    /// hyphen in front of the verb ("Re-run the backup") does not make a compound.
    /// </summary>
    private const string Compound =
        Start + "(?:run|download|execute|delete)-(?:time|times|level|levels|rate|speed|size|link|links|page|history"
        + "|log|logs|queue|folder|path|manager|cycle|count|status|error|errors|limit|button|dialog|box|window|key"
        + "|keys|permission|permissions|test|report|list|location|progress)" + End;

    /// <summary>
    /// A direction to install, run, download, delete or disable something. It is refused wherever the verb
    /// stands, unless it is in one of the forms a record takes (<see cref="Record"/>), or it is a noun or
    /// a compound (<see cref="Noun"/>, <see cref="Compound"/>).
    ///
    /// The first group is one of those forms together with its verb. After a record form it also takes
    /// any verbs joined to it with "and", "or" or "nor" ("did not download or install"), because a record
    /// form has a subject or an auxiliary that governs the second verb too. A noun or a compound takes
    /// only its own word. A match without the first group is the instruction.
    ///
    /// So a command stays refused wherever it starts: a sentence, a clause after a comma, semicolon or
    /// colon, a bullet, after "then", "and" or "or", or addressed to "you". Refusing by default is the
    /// point: an unlisted phrasing of an instruction is refused, and an unlisted phrasing of a record is
    /// what costs a repair. A describing word after one of the <see cref="Directing"/> words is taken
    /// together with its verb as an instruction, so it cannot make a noun of it there.
    /// </summary>
    public const string Imperative =
        "((?:" + Record + ")" + Gap + "(?:" + Verbs + ")" + End + "(?:" + Gap + "(?:or|and|nor)" + Gap + "(?:" + Verbs + ")" + End + ")*"
        + "|" + Noun + "|" + Compound + ")"
        + "|" + Start + "(?:" + Directing + ")" + Gap + "(?:" + Describing + ")" + End + "(?:" + Gap + "(?:" + Describing + ")" + End + ")?"
        + Gap + "(?:" + Verbs + ")" + End
        + "|" + Start + "(?:" + Verbs + ")" + End;

    /// <summary>Every value above, under the name <c>shared-rules.json</c> gives it.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AsShared() => new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["redaction_markers"] = RedactionMarkers,
        ["noncharacters"] = [Noncharacters],
        ["controls"] = [Controls],
        ["astral_folds"] = AstralFolds,
        ["unseen_astral"] = UnseenAstral,
        ["invisible"] = [Invisible],
        ["marks"] = [Marks],
        ["marks_after_ascii"] = [MarksAfterAscii],
        ["line_break"] = [LineBreak],
        ["space"] = [Space],
        ["folds"] = Folds,
        ["digit_zeros"] = [DigitZeros],
        ["letter"] = [Letter],
        ["word"] = [Word],
        ["ignore_case"] = IgnoreCase,
        ["word_apostrophe"] = [WordApostrophe],
        ["quoted"] = [Quoted],
        ["ssn"] = [Ssn],
        ["ssn_cued"] = [SsnCued],
        ["card_run"] = [CardRun],
        ["credential_cue"] = [CredentialCue],
        ["pin_cue"] = [PinCue],
        ["connectives"] = Connectives,
        ["value_breaks"] = [ValueBreaks],
        ["secret_shaped"] = [SecretShaped],
        ["pin_shaped"] = [PinShaped],
        ["key_shapes"] = KeyShapes,
        ["directive"] = Directive,
        ["imperative"] = [Imperative],
    };
}
