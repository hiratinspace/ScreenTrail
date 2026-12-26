using System.Text.RegularExpressions;
using ScreenTrail.Shared.Schema;

namespace ScreenTrail.Core.Privacy;

/// <summary>
/// The kinds of secret an MSP's sessions show that have a shape of their own (K2, DEC-08): credentials on
/// a command line and in a web address, a Wi-Fi key as Windows lists it, recovery and MFA setup keys, the
/// ITIN, and the password word in every language the sign-in heuristic knows. Each takes only the value,
/// never the command or the label, so the line still says what was done. Every pattern here is bounded and
/// runs under the same match budget as the rest of the library: input built to make one backtrack costs
/// time, never the scan (a timeout is reported incomplete and the frame is discarded, as for any rule).
/// </summary>
internal static partial class PatternLibrary
{
    /// <summary>
    /// The sign-in heuristic's password words that <see cref="PasswordCue"/> does not already match, as one
    /// cue: "Kennwort:", "Mot de passe :", "contraseña", "passwort ist ..." (K2: one cue list for both). Built
    /// from <see cref="LoginScreenHeuristic.PasswordWords"/>, so a word added there is masked here too.
    /// </summary>
    private static readonly Regex SharedPasswordCue = new(
        @"(?<![\p{L}\p{N}])(?:"
        + string.Join('|', LoginScreenHeuristic.PasswordWords
            .Where(word => !PasswordCue().IsMatch(word))
            .Select(word => Regex.Escape(word).Replace(@"\ ", @"\s+", StringComparison.Ordinal)))
        + @")(?![\p{L}\p{N}])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(BuiltInTimeoutMs));

    /// <summary>The credentials that follow a cue of their own and a value the cue rule's walk reads.</summary>
    private static IEnumerable<PatternMatch> SharedCuePasswords(string text, Action onIncomplete)
    {
        foreach (Match m in Safely(SharedPasswordCue.Matches(text), onIncomplete))
        {
            if (SecretAfter(text, m.Index + m.Length) is { Length: > 0 } secret)
            {
                yield return new PatternMatch(MaskKind.Password, secret.Start, secret.Length, "[REDACTED]") { CueStarts = [m.Index] };
            }
        }
    }

    /// <summary>
    /// A password on a command line or in a web address: the value only, which is one token. Command-line
    /// values must look like a secret (<see cref="LooksLikeSecret"/>), because the page's next line is
    /// joined onto a command that ends where its value would be ("net user jdoe" over "User name jdoe").
    /// </summary>
    private static IEnumerable<PatternMatch> CommandLinePasswords(string text, Action onIncomplete)
    {
        foreach (var (index, length) in Values(UrlUserInfo().Matches(text), onIncomplete))
        {
            yield return new PatternMatch(MaskKind.Password, index, length, "[REDACTED]");
        }

        foreach (var regex in new[] { NetUseAfterPath(), NetUseAfterUser(), NetUser(), PsExecPassword() })
        {
            foreach (var (index, length) in Values(regex.Matches(text), onIncomplete))
            {
                if (LooksLikeSecret(text.Substring(index, length)))
                {
                    yield return new PatternMatch(MaskKind.Password, index, length, "[REDACTED]");
                }
            }
        }

        // Quoted, so the quotes say where the value is, whatever it looks like.
        foreach (var (index, length) in Values(SecureStringValue().Matches(text), onIncomplete).Concat(Values(QuotedPasswordOption().Matches(text), onIncomplete)))
        {
            yield return new PatternMatch(MaskKind.Password, index, length, "[REDACTED]");
        }

        // curl, sqlcmd and schtasks (ST-185).
        foreach (var (name, command, option) in new[] { ("cur", CurlCommand(), CurlUser()), ("sqlcmd", SqlcmdCommand(), SqlcmdPassword()), ("schtasks", SchtasksCommand(), SchtasksPassword()) })
        {
            // Most pages name none of them, and this costs those a fraction of what the pattern does.
            if (!text.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var (index, length) in OptionValues(text, command, option, onIncomplete))
            {
                yield return new PatternMatch(MaskKind.Password, index, length, "[REDACTED]");
            }
        }
    }

    /// <summary>
    /// How many characters after a command's name its option is looked for. A curl call with its headers
    /// and its data, or a scheduled task with the program it runs, is a few lines long.
    /// </summary>
    internal const int CommandReach = 600;

    /// <summary>
    /// The values of an option that means a password after one command and something else after another:
    /// -P is a port to scp. Each option goes with the last command named before it, within
    /// <see cref="CommandReach"/>; a command pattern's <c>other</c> group names the commands that have the
    /// same option for something else. The names are found first, then the options in one walk beside them,
    /// so the time is linear in the text.
    /// </summary>
    private static IEnumerable<(int Index, int Length)> OptionValues(string text, Regex command, Regex option, Action onIncomplete)
    {
        var commands = CommandsIn(text, command, onIncomplete);
        if (commands.Count == 0)
        {
            yield break;
        }

        var nearest = 0;
        foreach (Match m in Safely(option.Matches(text, commands[0].End), onIncomplete))
        {
            while (nearest + 1 < commands.Count && commands[nearest + 1].End <= m.Index)
            {
                nearest++;
            }

            var (end, other) = commands[nearest];
            if (!other && m.Index - end <= CommandReach && IsOptionValue(m, text, end))
            {
                yield return (m.Groups["v"].Index, m.Groups["v"].Length);
            }
        }
    }

    /// <summary>
    /// Where each command's name ends, in order, from the first that is the command itself. Another
    /// command's name takes the options after it over only where it is surely outside quotes: inside them
    /// it is part of an argument (-Q 'select 1; grep x'). Where a quote was not read, or the command's own
    /// name stands inside one, both readings are kept and the name is left out while either has a quote
    /// open: in doubt the option is this command's, and its value is masked.
    /// </summary>
    private static List<(int End, bool Other)> CommandsIn(string text, Regex command, Action onIncomplete)
    {
        var commands = new List<(int End, bool Other)>();
        var (at, quotes) = (0, OpenQuotes.None);
        foreach (Match m in Safely(command.Matches(text), onIncomplete))
        {
            var other = m.Groups["other"].Success;
            if (commands.Count == 0)
            {
                if (!other)
                {
                    at = m.Index + m.Length;
                    quotes = OpenQuotes.Outside;
                    commands.Add((at, false));
                }

                continue;
            }

            for (; at < m.Index; at++)
            {
                quotes = After(quotes, text, at);
            }

            if (!other)
            {
                quotes |= OpenQuotes.Outside;
                commands.Add((m.Index + m.Length, false));
            }
            else if (quotes == OpenQuotes.Outside)
            {
                commands.Add((m.Index + m.Length, true));
            }
        }

        return commands;
    }

    /// <summary>What may be open at a place in the text; more than one where it cannot be told.</summary>
    [Flags]
    private enum OpenQuotes
    {
        None = 0,
        Outside = 1,
        Double = 2,
        Single = 4,
    }

    /// <summary>
    /// What may be open after the character at <paramref name="at"/>. A quote after a backslash or a
    /// backtick is a character of the argument, and so is an apostrophe inside a word.
    /// </summary>
    private static OpenQuotes After(OpenQuotes open, string text, int at)
    {
        var mark = text[at] switch
        {
            '"' or '“' or '”' => OpenQuotes.Double,
            '\'' or '‘' or '’' => OpenQuotes.Single,
            _ => OpenQuotes.None,
        };
        var before = at > 0 ? text[at - 1] : ' ';
        if (mark == OpenQuotes.None || before is '\\' or '`'
            || (mark == OpenQuotes.Single && char.IsLetterOrDigit(before) && at + 1 < text.Length && char.IsLetterOrDigit(text[at + 1])))
        {
            return open;
        }

        // Outside, the mark opens; inside its own kind it closes; inside the other kind it is a character.
        return (open & ~(OpenQuotes.Outside | mark))
            | (open.HasFlag(OpenQuotes.Outside) ? mark : OpenQuotes.None)
            | (open.HasFlag(mark) ? OpenQuotes.Outside : OpenQuotes.None);
    }

    /// <summary>
    /// Whether what stands after a password option is a password. In quotes, or run together with the
    /// option, it is whatever it looks like (group <c>loose</c> marks the other form), and so it is after a
    /// space where the command names the account the password is for. Where it names none it must look like
    /// a secret, as for the commands above: the next word may be a sentence's about the option. A mark alone is not one ("/rp *" asks for it), nor is a documentation
    /// page's placeholder in angle brackets.
    /// </summary>
    /// <param name="command">Where the name of the command the option goes with ends in the text.</param>
    private static bool IsOptionValue(Match option, string text, int command)
    {
        var value = option.Groups["v"].ValueSpan;
        if (value.Length < 4 && IsPunctuation(value.ToString()))
        {
            return false;
        }

        if (value[^1] == '>' && (value[0] == '<' || option.Groups["user"].ValueSpan.StartsWith('<')))
        {
            return false;
        }

        // sqlcmd's own -p prints statistics and takes at most a 1. It is read as -P only on a command that
        // names a login, which is what a password goes with.
        var small = option.Groups["small"].Success;
        var before = text.AsSpan(command, option.Index - command);
        var after = text.AsSpan(option.Index + option.Length, Math.Min(AccountReach, text.Length - option.Index - option.Length));
        if (small && (value is "1" || !NamesALogin(before)))
        {
            return false;
        }

        // schtasks takes /p only with /u, either side of it; without one it is another tool's ("dir /p").
        if (option.Groups["remote"].Success)
        {
            if (!NamesAnAccount(before, "/u") && !NamesAnAccount(after, "/u"))
            {
                return false;
            }
        }

        if (!option.Groups["loose"].Success || LooksLikeSecret(value.Trim(",.;:()").ToString()))
        {
            return true;
        }

        if (ASentenceGoesOn(after))
        {
            return false;
        }

        // For these two the account was looked for above.
        if (small || option.Groups["remote"].Success)
        {
            return true;
        }

        return text[option.Index] == '/'
            ? NamesAnAccount(before, "/ru") || NamesAnAccount(after, "/ru")
            : NamesALogin(before) || NamesALogin(after);
    }

    /// <summary>Whether a sqlcmd command's options so far have -U among them, its hyphen read as any dash.</summary>
    private static bool NamesALogin(ReadOnlySpan<char> options)
    {
        for (var i = 2; i < options.Length; i++)
        {
            if (options[i] is 'U' or 'u' && options[i - 1] is '-' or (>= '‐' and <= '―') or '−' && char.IsWhiteSpace(options[i - 2]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a word in small letters follows on the same line, as in "/p for the remote computer". After a
    /// command's password stands another option, a prompt, a separator or nothing.
    /// </summary>
    private static bool ASentenceGoesOn(ReadOnlySpan<char> after)
    {
        var start = 0;
        while (start < after.Length && after[start] is (' ' or '\t'))
        {
            start++;
        }

        var end = start;
        while (end < after.Length && char.IsLower(after[end]))
        {
            end++;
        }

        return start > 0 && end > start && (end == after.Length || char.IsWhiteSpace(after[end]) || after[end] is (',' or '.' or ';'));
    }

    /// <summary>How many characters after a password option the account's option is looked for.</summary>
    private const int AccountReach = 100;

    /// <summary>Whether /u or /ru, in either case, stands among a schtasks command's options.</summary>
    private static bool NamesAnAccount(ReadOnlySpan<char> options, string account)
    {
        for (var i = options.IndexOf(account, StringComparison.OrdinalIgnoreCase); i >= 0;)
        {
            var end = i + account.Length;
            if ((i == 0 || char.IsWhiteSpace(options[i - 1])) && end < options.Length && char.IsWhiteSpace(options[end]))
            {
                return true;
            }

            var next = options[end..].IndexOf(account, StringComparison.OrdinalIgnoreCase);
            i = next < 0 ? -1 : end + next;
        }

        return false;
    }

    /// <summary>BitLocker recovery keys, MFA setup keys and the secret of an otpauth address.</summary>
    private static IEnumerable<PatternMatch> RecoveryAndSetupKeys(string text, Action onIncomplete)
    {
        foreach (var (index, length) in Values(RecoveryKey().Matches(text), onIncomplete))
        {
            yield return new PatternMatch(MaskKind.ApiKey, index, length, "[SECRET]");
        }

        foreach (Match m in Safely(SixCharacterGroups().Matches(text), onIncomplete))
        {
            foreach (var (index, length) in RecoveryKeysIn(m))
            {
                yield return new PatternMatch(MaskKind.ApiKey, index, length, "[SECRET]");
            }
        }

        foreach (var (index, length) in Values(MfaSetupKey().Matches(text), onIncomplete))
        {
            if (LooksLikeSetupKey(text.AsSpan(index, length)))
            {
                yield return new PatternMatch(MaskKind.ApiKey, index, length, "[SECRET]");
            }
        }

        foreach (var (index, length) in Values(OtpAuthSecret().Matches(text), onIncomplete))
        {
            yield return new PatternMatch(MaskKind.ApiKey, index, length, "[SECRET]");
        }
    }

    /// <summary>The groups in a BitLocker recovery key.</summary>
    private const int RecoveryKeyGroups = 8;

    /// <summary>
    /// How many different groups of eight must be ones BitLocker writes (<see cref="IsRecoveryGroup"/>)
    /// for the eight to be a key where no dash or label says so (ST-185). Not all eight, because the OCR
    /// engine misreads digits, and one misread digit always fails its group. Simulated: with one digit in
    /// fifty misread, five keeps 99.2% of keys, six 94.7% and all eight 38.1%. A run of consecutive
    /// numbers never has five, and of tables of 100 six-digit numbers rising by random steps, 0.9% have eight
    /// in a row that do; those eight are masked and the rest of the table stays. Different ones, so a number
    /// repeated down a column does not count eight times.
    /// </summary>
    internal const int RecoveryKeyGroupsNeeded = 5;

    /// <summary>
    /// Every eight neighbouring groups of a run that are a recovery key. All of them, merged where they
    /// overlap, as for cards (<see cref="CardsIn"/>): a six-digit number beside the key may be taken with it,
    /// and no part of the key is left.
    /// </summary>
    private static IEnumerable<(int Index, int Length)> RecoveryKeysIn(Match run)
    {
        var groups = run.Groups["g"].Captures;
        var genuine = new int[groups.Count];
        for (var i = 0; i < genuine.Length; i++)
        {
            genuine[i] = IsRecoveryGroup(groups[i].ValueSpan, out var value) ? value : -1;
        }

        for (var first = 0; first + RecoveryKeyGroups <= genuine.Length; first++)
        {
            var different = 0;
            for (var i = first; i < first + RecoveryKeyGroups; i++)
            {
                different += genuine[i] >= 0 && !genuine.AsSpan(first, i - first).Contains(genuine[i]) ? 1 : 0;
            }

            if (different >= RecoveryKeyGroupsNeeded)
            {
                var last = groups[first + RecoveryKeyGroups - 1];
                yield return (groups[first].Index, last.Index + last.Length - groups[first].Index);
            }
        }
    }

    /// <summary>Whether a group is one BitLocker writes: 16 bits of the key times 11, so a multiple of 11 below 720,896.</summary>
    internal static bool IsRecoveryGroup(ReadOnlySpan<char> group, out int value) =>
        int.TryParse(group, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) && value % 11 == 0 && value < 65_536 * 11;

    /// <summary>The ITIN: a social security number's shape in the range that rule leaves out on purpose.</summary>
    private static IEnumerable<PatternMatch> Itins(string text, Action onIncomplete)
    {
        foreach (Match m in Safely(Itin().Matches(text), onIncomplete))
        {
            yield return new PatternMatch(MaskKind.Ssn, m.Index, m.Length, "[SSN]");
        }
    }

    /// <summary>
    /// The United States ids masked only beside their label (<see cref="RedactionPolicy.LabelledIds"/>). A
    /// routing number is masked only when its checksum holds. Counted with the social security numbers:
    /// the counts' kinds are the session schema's, and these are personal ids too.
    /// </summary>
    private static IEnumerable<PatternMatch> LabelledIds(string text, Action onIncomplete)
    {
        foreach (var regex in new[] { MedicareNumber(), PassportNumber(), DriversLicence(), BankAccount() })
        {
            foreach (var (index, length) in Values(regex.Matches(text), onIncomplete))
            {
                yield return new PatternMatch(MaskKind.Ssn, index, length, "[REDACTED]");
            }
        }

        foreach (var (index, length) in Values(RoutingNumber().Matches(text), onIncomplete))
        {
            if (PassesAbaChecksum(text.AsSpan(index, length)))
            {
                yield return new PatternMatch(MaskKind.Ssn, index, length, "[REDACTED]");
            }
        }
    }

    /// <summary>Each match's <c>v</c> group: the value, without the command or the label around it.</summary>
    private static IEnumerable<(int Index, int Length)> Values(MatchCollection matches, Action onIncomplete)
    {
        foreach (Match m in Safely(matches, onIncomplete))
        {
            var value = m.Groups["v"];
            if (value.Success && value.Length > 0)
            {
                yield return (value.Index, value.Length);
            }
        }
    }

    /// <summary>
    /// Whether a run of base32 groups after an MFA cue is a key rather than words: one case throughout, and
    /// a digit of base32 (2 to 7) in it or all capitals. "type that into your" is four groups of four
    /// letters too. A random key of 16 characters has a digit in all but about 4 in 100.
    /// </summary>
    internal static bool LooksLikeSetupKey(ReadOnlySpan<char> run)
    {
        var (upper, lower, digit) = (false, false, false);
        foreach (var c in run)
        {
            upper |= char.IsAsciiLetterUpper(c);
            lower |= char.IsAsciiLetterLower(c);
            digit |= char.IsAsciiDigit(c);
        }

        return !(upper && lower) && (digit || upper);
    }

    /// <summary>The ABA routing number checksum: 3, 7 and 1 times the digits in turn, a multiple of ten.</summary>
    internal static bool PassesAbaChecksum(ReadOnlySpan<char> number)
    {
        if (number.Length != 9)
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            if (!char.IsAsciiDigit(number[i]))
            {
                return false;
            }

            sum += (number[i] - '0') * (i % 3) switch { 0 => 3, 1 => 7, _ => 1 };
        }

        return sum % 10 == 0;
    }

    // A password in a web address's user information: "https://admin:value@host", "postgres://svc:value@10.0.0.5",
    // "redis://:value@host" (no user name), "ftp://jane@contoso.example:value@host" (an email address as the user).
    // The password runs to the last @ before the host, so one typed with an @, # or ? in it is masked whole;
    // a / ends it, since past one the address is a path.
    [GeneratedRegex(@"\b[A-Za-z][A-Za-z0-9+.-]{1,30}://[^\s:/?#]{0,256}:(?<v>[^\s/]{1,256})@", RegexOptions.CultureInvariant, BuiltInTimeoutMs)]
    private static partial Regex UrlUserInfo();

    // "net use [Z:] \\server\share value": the password is the argument after the share.
    [GeneratedRegex(@"\bnet\s+use(?:\s+(?:[A-Za-z]:|\*))?\s+\\\\\S{1,260}\s+(?<v>(?![/*])\S{1,128})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, BuiltInTimeoutMs)]
    private static partial Regex NetUseAfterPath();

    // "net use \\server\share /user:name value": the password is the argument after the user.
    [GeneratedRegex(@"\bnet\s+use\s[^\r\n]{0,300}?\s/u(?:ser)?:\S{1,128}\s+(?<v>(?![/*])\S{1,128})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, BuiltInTimeoutMs)]
    private static partial Regex NetUseAfterUser();

    // "net user name value [/add]".
    [GeneratedRegex(@"\bnet\s+user\s+(?![/*])\S{1,128}\s+(?<v>(?![/*])\S{1,128})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, BuiltInTimeoutMs)]
    private static partial Regex NetUser();

    // "psexec \\host -u name -p value": -p only on a psexec line, since elsewhere it is a port or a path.
    [GeneratedRegex(@"\bpsexec(?:64)?(?:\.exe)?\b[^\r\n]{0,300}?\s-p\s+(?<v>(?!-)\S{1,128})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, BuiltInTimeoutMs)]
    private static partial Regex PsExecPassword();

    // "ConvertTo-SecureString [-String] 'value' -AsPlainText": the quoted value, straight or curly quotes.
    [GeneratedRegex(
        """\bConvertTo-SecureString\b(?:[^\r\n|;]{0,200}?-String)?\s+(?:["“”](?<v>[^"“”\r\n]{1,256}(?:["“”](?:(?=["“”\\\p{L}\p{N}])|(?<=[\\`].))[^"“”\r\n]{0,128}){0,8})(?:["“”]|(?=\s|$))|['‘’](?<v>[^'‘’\r\n]{1,256}(?:['‘’](?:(?=['‘’\\\p{L}\p{N}])|(?<=[\\`].))[^'‘’\r\n]{0,128}){0,8})(?:['‘’]|(?=\s|$)))""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        BuiltInTimeoutMs)]
    private static partial Regex SecureStringValue();

    // "-Password 'value'" and "--password=value" in quotes: all of it, past a quote that is part of it (ST-185).
    // The labelled rule reads the same words, and takes one of them.
    [GeneratedRegex(
        """(?<!\S)[-‐-―−]{1,2}password(?:\s{1,4}|[=:])(?:["“”](?<v>[^"“”\r\n]{1,256}(?:["“”](?:(?=["“”\\\p{L}\p{N}])|(?<=[\\`].))[^"“”\r\n]{0,128}){0,8})(?:["“”]|(?=\s|$))|['‘’](?<v>[^'‘’\r\n]{1,256}(?:['‘’](?:(?=['‘’\\\p{L}\p{N}])|(?<=[\\`].))[^'‘’\r\n]{0,128}){0,8})(?:['‘’]|(?=\s|$)))""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        BuiltInTimeoutMs)]
    private static partial Regex QuotedPasswordOption();

    // The three commands of ST-185, and group "other": the commands that have the same option for something
    // else. Such a name counts only where a command can stand: at the start of the text or a line, after a
    // prompt, or after | ; or & with a space beside it. Anywhere else the option stays this command's and
    // its value is masked, a port or an image's name on an unclear line with it. The l of curl is read as
    // 1, I or |.
    [GeneratedRegex(
        """
        (?<![\w-])(?i:cur[l1|i](?:\.exe)?)(?!\w)
        | (?<![\w-])(?<other>(?:docker|podman|rsync)
          (?<=(?:(?:^|[\r\n])\s{0,4}|[|;&]\s{1,4}|[\s|&][|;&]|[\p{L}\\:)\]]>\s{0,4}|[$\#%]\s{1,4})(?:sudo\s{1,4})?[A-Za-z-]{2,60})(?<!-\w\s{1,4}[A-Za-z-]{2,60})(?:\.exe)?(?=\s))
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace,
        BuiltInTimeoutMs)]
    private static partial Regex CurlCommand();

    [GeneratedRegex(
        """
        (?<![\w-])(?i:sqlcmd(?:\.exe)?)(?!\w)
        | (?<![\w-])(?<other>(?:ssh|scp|sftp|pscp|psftp|plink|docker|podman|rsync|grep|nmap|mkdir|tar|curl
            |(?:Get|Set|New|Remove|Import|Export|Copy|Move|Test|Start|Stop|Invoke|Select|Where|Out|Write|Install|ConvertTo|ConvertFrom)-[A-Z][A-Za-z]{1,40})
          (?<=(?:(?:^|[\r\n])\s{0,4}|[|;&]\s{1,4}|[\s|&][|;&]|[\p{L}\\:)\]]>\s{0,4}|[$\#%]\s{1,4})(?:sudo\s{1,4})?[A-Za-z-]{2,60})(?<!-\w\s{1,4}[A-Za-z-]{2,60})(?:\.exe)?(?=\s))
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace,
        BuiltInTimeoutMs)]
    private static partial Regex SqlcmdCommand();

    [GeneratedRegex(@"(?<![\w-])schtasks(?:\.exe)?(?!\w)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, BuiltInTimeoutMs)]
    private static partial Regex SchtasksCommand();

    // In the three patterns below a quoted value goes on past a quote that is part of it: one after a backslash
    // or a backtick, a doubled one, and one with more of the value straight after it ('it'\''s', "ab"cd). With
    // no quote after that to end it, the rest of the row is taken.
    // "-u name:value", "-uname:value", "-sku name:value", "--user name:value", and the same for a proxy
    // ("--proxy-user", "-U"), with quotes round both or
    // round the value: the part after the first colon. A hyphen may be read as any dash and the u as a
    // capital. After a space at the colon ("admin: value") the value must look like a secret and be no
    // address, since "-u admin:" is written for an empty password. "+%H:%M" is what date takes after -u.
    [GeneratedRegex(
        """
        (?<!\S)(?:[-‐-―−][aBfgGiIjkLlnNOpqRsSvZ\#0-6]{0,8}[uU]\s{0,4}|[-‐-―−]{1,2}(?i:(?:proxy[-‐-―−])?user)(?:\s{1,4}|=))(?!\+%|https?://)
        (?:
            ["“”](?<user>[^"“”:\r\n]{0,128}):(?<v>[^"“”\r\n]{1,256}(?:["“”](?:(?=["“”\\\p{L}\p{N}])|(?<=[\\`].))[^"“”\r\n]{0,128}){0,8})(?:["“”]|(?=\s|$))
          | ['‘’](?<user>[^'‘’:\r\n]{0,128}):(?<v>[^'‘’\r\n]{1,256}(?:['‘’](?:(?=['‘’\\\p{L}\p{N}])|(?<=[\\`].))[^'‘’\r\n]{0,128}){0,8})(?:['‘’]|(?=\s|$))
          | (?<user>[^\s:]{0,128}):(?:["“”](?<v>[^"“”\r\n]{1,256}(?:["“”](?:(?=["“”\\\p{L}\p{N}])|(?<=[\\`].))[^"“”\r\n]{0,128}){0,8})(?:["“”]|(?=\s|$))|['‘’](?<v>[^'‘’\r\n]{1,256}(?:['‘’](?:(?=['‘’\\\p{L}\p{N}])|(?<=[\\`].))[^'‘’\r\n]{0,128}){0,8})(?:['‘’]|(?=\s|$)))
          | (?<user>[^\s:]{0,128})\s?:(?!https?://)(?<v>(?:\\[ ]|\S){1,256})
          | (?<user>[^\s:]{1,128})(?<loose>:\s{1,2})(?!\S{0,16}://)(?<v>[\p{L}\p{N}]\S{5,127})
        )
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace,
        BuiltInTimeoutMs)]
    private static partial Regex CurlUser();

    // "-P value", "-Pvalue", and -z and -Z, which set a new password, with or without quotes. A P read as a small one is group "small".
    [GeneratedRegex(
        """
        (?<!\S)[-‐-―−](?:[PzZ]|(?<small>p))
        (?:
            \s{0,4}(?:["“”](?<v>[^"“”\r\n]{1,128}(?:["“”](?:(?=["“”\\\p{L}\p{N}])|(?<=[\\`].))[^"“”\r\n]{0,128}){0,8})(?:["“”]|(?=\s|$))|['‘’](?<v>[^'‘’\r\n]{1,128}(?:['‘’](?:(?=['‘’\\\p{L}\p{N}])|(?<=[\\`].))[^'‘’\r\n]{0,128}){0,8})(?:['‘’]|(?=\s|$)))
          | (?<v>(?:\\[ ]|\S){1,128})
          | (?<loose>\s{1,4})(?![-‐-―−])(?<v>(?:\\[ ]|\S){1,128})
        )
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace,
        BuiltInTimeoutMs)]
    private static partial Regex SqlcmdPassword();

    // "/rp value", and "/p value" for the remote computer, with or without quotes; "/rp *" asks for it.
    [GeneratedRegex(
        """
        (?<!\S)/\s?(?:rp|(?<remote>p))
        (?:
            \s{1,4}(?:["“”](?<v>[^"“”\r\n]{1,128}(?:["“”](?:(?=["“”\\\p{L}\p{N}])|(?<=[\\`].))[^"“”\r\n]{0,128}){0,8})(?:["“”]|(?=\s|$))|['‘’](?<v>[^'‘’\r\n]{1,128}(?:['‘’](?:(?=['‘’\\\p{L}\p{N}])|(?<=[\\`].))[^'‘’\r\n]{0,128}){0,8})(?:['‘’]|(?=\s|$)))
          | (?<loose>\s{1,4})(?!/)(?<v>\S{1,128})
        )
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace,
        BuiltInTimeoutMs)]
    private static partial Regex SchtasksPassword();

    // Eight or more groups of six digits with spaces, dashes or both between them (ST-185), which
    // RecoveryKeysIn looks for a recovery key in. A few letters are taken for the digits the engine reads
    // them for; such a group counts as misread.
    [GeneratedRegex(
        @"(?<!\w)(?<g>[0-9OIlSB]{6})(?:(?:\s{0,2}[-‐-―−]\s{0,2}|\s{1,3})(?<g>[0-9OIlSB]{6})){7,}(?!\w)",
        RegexOptions.CultureInvariant,
        BuiltInTimeoutMs)]
    private static partial Regex SixCharacterGroups();

    // A BitLocker recovery key: eight groups of six digits, or after "recovery key" two or more of them
    // however they are separated, as one is read out.
    [GeneratedRegex(
        @"\b(?<v>\d{6}(?:[-‐–—]\d{6}){7})\b|(?i:\brecovery\s+(?:key|password)\b)[^\d\r\n]{0,40}(?<v>\d{6}(?:[-‐–—\s]{1,3}\d{6}){1,7})\b",
        RegexOptions.CultureInvariant,
        BuiltInTimeoutMs)]
    private static partial Regex RecoveryKey();

    // An MFA setup key: base32 in four or more groups of four, or one run, after the words an
    // authenticator's "can't scan" page puts before it.
    [GeneratedRegex(
        @"(?i:\b(?:secret\s+key|setup\s+key|can['’]?t\s+scan|cannot\s+scan|enter\s+(?:this|the)\s+(?:code|key)|manual(?:ly)?\s+entry(?:\s+key)?|key\s+for\s+manual\s+entry|totp\s+(?:key|secret)))[^\r\n]{0,60}?(?<![A-Za-z0-9])(?<v>[A-Za-z2-7]{4}(?:[ -]?[A-Za-z2-7]{4}){3,15})(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant,
        BuiltInTimeoutMs)]
    private static partial Regex MfaSetupKey();

    // The secret of an otpauth address, which an authenticator's QR code holds as text.
    [GeneratedRegex(@"otpauth://\S{0,300}?[?&]secret=(?<v>[A-Z2-7]{16,128}=*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, BuiltInTimeoutMs)]
    private static partial Regex OtpAuthSecret();

    // An ITIN, 9XX-XX-XXXX with the middle groups the IRS issues, on sight with a dash, or after its label
    // with any separator or none.
    [GeneratedRegex(
        @"\b9\d{2}[-‐–](?:5\d|6[0-5]|7\d|8[0-8]|9[0-2]|9[4-9])[-‐–]\d{4}\b"
        + @"|(?<=(?i:\bitin|individual\s{1,3}taxpayer\s{1,3}identification\s{1,3}number)(?i:\s{0,3}(?:number|no\.?|#))?\s{0,3}[:=#]?\s{0,3})9\d{2}[-‐–. ]?(?:5\d|6[0-5]|7\d|8[0-8]|9[0-2]|9[4-9])[-‐–. ]?\d{4}\b",
        RegexOptions.CultureInvariant,
        BuiltInTimeoutMs)]
    private static partial Regex Itin();

    // Beside its label only (RedactionPolicy.LabelledIds). Medicare's beneficiary identifier has a fixed
    // shape of digits and the letters it allows.
    [GeneratedRegex(
        @"(?i:\bmedicare(?:\s+(?:beneficiary\s+identifier|number|no\.?|#|id|card(?:\s+number)?))?)\s{0,3}[:#=]?\s{0,3}(?<v>[1-9][AC-HJKMNP-RT-Y][AC-HJKMNP-RT-Y0-9]\d-?[AC-HJKMNP-RT-Y][AC-HJKMNP-RT-Y0-9]\d-?[AC-HJKMNP-RT-Y]{2}\d{2})\b"
        + @"|\bMBI\s{0,3}[:#=]?\s{0,3}(?<v>[1-9][AC-HJKMNP-RT-Y][AC-HJKMNP-RT-Y0-9]\d-?[AC-HJKMNP-RT-Y][AC-HJKMNP-RT-Y0-9]\d-?[AC-HJKMNP-RT-Y]{2}\d{2})\b",
        RegexOptions.CultureInvariant,
        BuiltInTimeoutMs)]
    private static partial Regex MedicareNumber();

    [GeneratedRegex(@"(?i:\bpassport(?:\s*(?:number|no\.?|num|#|id))?)\s{0,3}[:#=]?\s{0,3}(?<v>[A-Z]{0,2}\d{6,9})\b", RegexOptions.CultureInvariant, BuiltInTimeoutMs)]
    private static partial Regex PassportNumber();

    // "Driver's License", "DL #", "DL No.", "DLN"; not "DL" alone, which is a server's model ("DL380").
    [GeneratedRegex(
        @"(?i:\bdriver['’]?s?\s+licen[cs]e(?:\s*(?:number|no\.?|num|#|id))?|\bDL\s*(?:#|no\.?|number|num)|\bDLN)\s{0,3}[:#=]?\s{0,3}(?<v>(?=[A-Za-z0-9-]{0,20}\d)[A-Za-z0-9][A-Za-z0-9-]{3,20}[A-Za-z0-9])\b",
        RegexOptions.CultureInvariant,
        BuiltInTimeoutMs)]
    private static partial Regex DriversLicence();

    [GeneratedRegex(@"(?i:\b(?:routing|ABA|RTN)(?:\s*(?:transit\s+)?(?:number|no\.?|num|#))?)\s{0,3}[:#=]?\s{0,3}(?<v>\d{9})\b", RegexOptions.CultureInvariant, BuiltInTimeoutMs)]
    private static partial Regex RoutingNumber();

    // A bank account number after a bank's word for it; "account number" alone is a PSA's own customer number.
    [GeneratedRegex(
        @"(?i:\b(?:bank|checking|chequing|savings|deposit)\s+(?:account|acct)\.?(?:\s*(?:number|no\.?|num|#))?)\s{0,3}[:#=]?\s{0,3}(?<v>\d(?:[ -]?\d){3,16})\b",
        RegexOptions.CultureInvariant,
        BuiltInTimeoutMs)]
    private static partial Regex BankAccount();
}
