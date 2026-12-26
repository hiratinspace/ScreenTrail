using ScreenTrail.Core.Privacy;

namespace ScreenTrail.Tests.Privacy;

/// <summary>
/// ST-185: the password of a curl, sqlcmd or schtasks command line and a BitLocker recovery key written
/// with spaces, in the forms a screen shows and the OCR engine reads. Each is held to being masked in the
/// stored text and painted over in the picture, and the text round about these commands to staying as it
/// is. The plain form of each kind is a row of <see cref="SecretKinds"/>.
/// </summary>
public sealed class CommandLineSecretTests
{
    private const string Key = "110803 271612 564531 026840 442739 380710 647834 501930";

    private static readonly RedactionEngine Engine = new();

    [Theory]

    // curl: the option anywhere on the line, quoted either way, after a prompt, beside other short options.
    [InlineData("curl https://nas01.example/api -u admin:Harbour7Lamp", "Harbour7Lamp")]
    [InlineData(@"C:\Users\jo> curl.exe -sk -u CORP\admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("jo@web01:~$ curl -sku admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u 'admin:Harbour 7 Lamp' https://nas01.example", "Harbour 7 Lamp")]
    [InlineData("curl -u admin:'Harbour 7 Lamp' https://nas01.example", "Harbour 7 Lamp")]
    [InlineData("curl --user=\"admin:Harbour7Lamp\" https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u jane@contoso.example:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u :Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u admin:sunshine https://nas01.example", "sunshine")]
    [InlineData("curl -u admin:pa:ss@w0rd https://nas01.example", "pa:ss@w0rd")]
    [InlineData("curl -H \"Content-Type: application/json; charset=utf-8\" -d \"{ a: 1 }\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -d \"restart the docker host\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("docker run --rm curlimages/curl -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u jo https://a.example; curl -u admin:Harbour7Lamp https://b.example", "Harbour7Lamp")]

    // As the engine reads it: smart quotes, a long dash, a capital, wide spaces, a space at the colon.
    [InlineData("curl -u “admin:Harbour 7 Lamp” https://nas01.example", "Harbour 7 Lamp")]
    [InlineData("curl —user admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl –u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("cur1 -U admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl   -u   admin:Harbour7Lamp   https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u admin: Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u admin :Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -u \"admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]

    // sqlcmd.
    [InlineData("1> exit C:\\> sqlcmd.exe -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -U sa -P\"correct horse\" -S sql01", "correct horse")]
    [InlineData("sqlcmd -U sa -P 'correct horse' -S sql01", "correct horse")]
    [InlineData("sqlcmd -P Harbour7Lamp -U sa", "Harbour7Lamp")]
    [InlineData("docker exec -it sql sqlcmd -S localhost -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S docker -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("SQLCMD –U sa –P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -U sa -P “correct horse” -S sql01", "correct horse")]
    [InlineData("sqlcmd  -U  sa  -P   Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -U sa -Psunshine", "sunshine")]
    [InlineData("sqlcmd -S srv01 -U sa -P letmein", "letmein")]
    [InlineData("sqlcmd -S srv01 -U sa -P Welcome -d master", "Welcome")]
    [InlineData("sqlcmd -S srv01 -P sunshine -U sa", "sunshine")]
    [InlineData("sqlcmd -S srv01 -U sa -p sunshine", "sunshine")]
    [InlineData("sqlcmd -S srv01 -U jo -z sunshine", "sunshine")]
    [InlineData("sqlcmd -S srv01 -U sa -P letmein C:\\> dir", "letmein")]
    [InlineData("sqlcmd -S srv01 -U sa -P letmein\nselect the rows", "letmein")]

    // The option's capital read as a small letter: masked where the command names a login.
    [InlineData("sqlcmd -S sql01 -U sa -p Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -u sa -pHarbour7Lamp", "Harbour7Lamp")]

    // The other password options of the same three commands.
    [InlineData("curl --proxy-user=jo:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl –proxy-user \"jo:Harbour 7 Lamp\" https://nas01.example", "Harbour 7 Lamp")]
    [InlineData("curl -x proxy.example:3128 -U jo:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("sqlcmd -U jo -zHarbour7Lamp -S sql01", "Harbour7Lamp")]
    [InlineData("sqlcmd -U jo -ZHarbour7Lamp -S sql01", "Harbour7Lamp")]
    [InlineData("sqlcmd -U jo -z \"correct horse\" -S sql01", "correct horse")]
    [InlineData("sqlcmd -U jo -P Tulip4471x –Z Harbour7Lamp", "Tulip4471x Harbour7Lamp")]
    [InlineData("schtasks /run /s srv01 /u admin /p \"correct horse\" /tn Nightly", "correct horse")]
    [InlineData("SCHTASKS /Run /S srv01 /U admin /P Harbour7Lamp /TN Nightly", "Harbour7Lamp")]
    [InlineData("schtasks /run /s srv01 /p Harbour7Lamp /u admin /tn Nightly", "Harbour7Lamp")]
    [InlineData("schtasks /create /s srv01 /u admin /p Harbour7Lamp /ru svc /rp Tulip4471x", "Harbour7Lamp Tulip4471x")]

    // A quote or a space that is part of the password.
    [InlineData("curl -u \"admin:pa\\\"ss1Word\" https://nas01.example", "ss1Word")]
    [InlineData("curl -u \"admin:pa\\\" ss1Word\" https://nas01.example", "ss1Word")]
    [InlineData("curl -u 'admin:don'\\''t7Xray' https://nas01.example", "t7Xray")]
    [InlineData("curl -u admin:\"Harbour\"7Lamp https://nas01.example", "Harbour 7Lamp")]
    [InlineData("curl -u admin:Harbour\\ 7Lamp https://nas01.example", "Harbour 7Lamp")]
    [InlineData("sqlcmd -U sa -P \"Harbour\"\"7Lamp\" -S sql01", "Harbour 7Lamp")]
    [InlineData("sqlcmd -U sa -P 'Harbour''7Lamp' -S sql01", "Harbour 7Lamp")]
    [InlineData("sqlcmd -U sa -P \"Harbour`\"7Lamp\" -S sql01", "Harbour 7Lamp")]
    [InlineData("schtasks /create /ru svc /rp \"Harbour\"\"7Lamp\" /tn Nightly", "Harbour 7Lamp")]

    [InlineData("New-Thing -Password 'Harbour''7Lamp' -Name nas01", "Harbour 7Lamp")]
    [InlineData("New-Thing -Password \"Harbour`\"7Lamp\" -Name nas01", "Harbour 7Lamp")]
    [InlineData("New-Thing -Password “Harbour””7Lamp” -Name nas01", "Harbour 7Lamp")]
    [InlineData("mysql --password=\"Harbour\\\"7Lamp\" -u jo", "Harbour 7Lamp")]
    [InlineData("mysql --password='Harbour'\\''7Lamp' -u jo", "Harbour 7Lamp")]
    [InlineData("ConvertTo-SecureString 'Harbour''7Lamp' -AsPlainText -Force", "Harbour 7Lamp")]
    [InlineData("ConvertTo-SecureString \"Harbour`\"7Lamp\" -AsPlainText -Force", "Harbour 7Lamp")]
    [InlineData("ConvertTo-SecureString \"Harbour'7Lamp\" -AsPlainText -Force", "Harbour 7Lamp")]

    // Another command's name inside an argument, or as one, is not another command.
    [InlineData("sqlcmd -S sql01 -Q \"select grep from tools\" -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -Q \"select 1; docker run it\" -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -Q \"print ssh -P\" -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -Q 'select 1 | grep x' -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -Q “exec docker run now” -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -d docker -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S ssh -P Harbour7Lamp -U sa", "Harbour7Lamp")]
    [InlineData("sqlcmd -S  ssh  -P Harbour7Lamp -U sa", "Harbour7Lamp")]
    [InlineData("sqlcmd -S \"docker\" -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01\\ docker -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -i C:\\Jobs\\nightly backup\\ grep -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("1> sqlcmd -S sql01 > my-docker -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S $ssh -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("curl -d \"docker run 7\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -d \"rsync -a files:/srv\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -d \"done; rsync -a files:/srv\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -H \"X-Job: docker run web2\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -H \"X-Job: a && docker run web2\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -H “X-Job: a; docker run web2” -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -Q \"print 1; rsync -a files\" -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -Q \"print 1 & docker run web2\" -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("curl -d \"print \\\"; docker run web2\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -Q ‘print don’t; docker run web2’ -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("curl -d \"curl test; docker run web2\" -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("sqlcmd -Q \"print 1 sqlcmd -S sql01 -Q \"print 2; docker run web2\" -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("curl -d \"print 1; docker run web2 -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl -d docker run -u admin:Harbour7Lamp https://nas01.example", "Harbour7Lamp")]
    [InlineData("curl https://nas01.example rsync -a -u admin:Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("curl https://nas01.example/?a=1&docker -u admin:Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("curl -s https://nas01.example > docker -u admin:Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 ssh -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 docker run -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01 -E && docker exec -it sql sqlcmd -U sa -P Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("ssh jo@web01; sqlcmd -S sql01 -U sa -P Harbour7Lamp", "Harbour7Lamp")]

    // schtasks.
    [InlineData("schtasks /create /tn j /ru svc /rp letmein", "letmein")]
    [InlineData("schtasks /create /tn j /rp letmein /ru svc", "letmein")]
    [InlineData(@"schtasks /create /s pc /u corp\bob /p Summer /tn j", "Summer")]
    [InlineData(@"schtasks /create /ru CORP\svc /rp Harbour7Lamp /tn Nightly /sc daily", "Harbour7Lamp")]
    [InlineData(@"C:\> schtasks.exe /Change /TN Nightly /RU svc /Rp Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("schtasks /create /ru svc /rp “correct horse” /tn Nightly", "correct horse")]
    [InlineData("schtasks /create /ru svc /rp 'correct horse' /tn Nightly", "correct horse")]
    [InlineData("schtasks /create /ru svc  /rp   Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("schtasks /create /ru svc / rp Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("schtasks /create /ru svc /rp *Harbour7", "Harbour7")]

    // The recovery key: wide spaces, long dashes, words round it, a number beside it.
    [InlineData("110803  271612  564531  026840  442739  380710  647834  501930", "026840 442739")]
    [InlineData("110803 – 271612 – 564531 – 026840 – 442739 – 380710 – 647834 – 501930", "026840 442739")]
    [InlineData("Write down " + Key + " and keep it safe", "026840 442739")]
    [InlineData("555123 " + Key + " 555124", "110803 501930")]
    public void ThePasswordIsMaskedInTheTextAndInThePicture(string text, string secret) => AssertMasked(text, secret, SecretKindTests.Lay(text));

    /// <summary>A command the window's edge cut: before the value, inside it, and before the option.</summary>
    [Theory]
    [InlineData("curl -s https://nas01.example/api -u\nadmin:Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("curl -s https://nas01.example/api/v2/volumes \\\n-u admin:Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01.corp.example -U sa -P\nHarbour7Lamp -d crm", "Harbour7Lamp")]
    [InlineData("sqlcmd -S sql01.corp.example -U sa\n-P Harbour7Lamp -d crm", "Harbour7Lamp")]
    [InlineData("schtasks /create /tn Nightly /ru svc /rp\nHarbour7Lamp /sc daily", "Harbour7Lamp")]
    [InlineData("schtasks /create /tn Nightly /sc daily\n/ru svc /rp Harbour7Lamp", "Harbour7Lamp")]
    [InlineData("110803 271612 564531 026840\n442739 380710 647834 501930", "026840 442739")]
    public void AWrappedCommandIsMaskedInTheTextAndInThePicture(string text, string secret) => AssertMasked(text, secret, SecretKindTests.Lay(text));

    /// <summary>A value cut in two by its row's end loses both pieces in the picture.</summary>
    [Theory]
    [InlineData("curl -s https://nas01.example/api -u admin:Harbour\n7Lamp", "admin:Harbour 7Lamp")]
    [InlineData("sqlcmd -S sql01.corp.example -U sa -P Harbour\n7Lamp", "Harbour 7Lamp")]
    [InlineData("schtasks /create /tn Nightly /ru svc /rp Harbour\n7Lamp", "Harbour 7Lamp")]
    public void AValueCutByItsRowsEndIsMaskedInBothPieces(string text, string pieces)
    {
        var words = SecretKindTests.Lay(text);
        var redaction = Engine.RedactFrame(words);

        Assert.True(redaction.Complete);
        foreach (var piece in pieces.Split(' '))
        {
            Assert.True(Covered(redaction, words.Single(w => w.Text == piece)), $"\"{piece}\" is not painted over: \"{redaction.Text}\"");
        }
    }

    /// <summary>
    /// The engine reads a digit of a recovery key wrong now and then, and the key is masked still: with up
    /// to three of its eight groups misread, whether as another digit or as a letter that looks like one.
    /// </summary>
    [Theory]
    [InlineData("110808 271612 564531 026840 442739 380710 647834 501930")]
    [InlineData("110808 271612 564581 026840 442789 380710 647834 501930")]
    [InlineData("110803 271612 564531 O26840 442739 3807l0 647834 S01930")]
    public void ARecoveryKeyWithMisreadGroupsIsMaskedWhole(string text) => AssertMasked(text, text, SecretKindTests.Lay(text));

    /// <summary>Text about these commands, other tools' options of the same letters, and commands with no password.</summary>
    [Theory]

    // curl.
    [InlineData("curl https://nas01.example:8443/status")]
    [InlineData("curl -O https://downloads.example/agent-7.2.1.msi")]
    [InlineData("curl -u admin https://nas01.example")]
    [InlineData("curl -u admin https://nas01.example:8443/api")]
    [InlineData("curl --negotiate -u : https://intranet.example/api")]
    [InlineData("curl -u admin: https://nas01.example")]
    [InlineData("curl: option -u: requires parameter")]
    [InlineData("curl --help: -u, --user <user:value> Server user and its value")]
    [InlineData("curl -u <user>:<your-value-1> https://nas01.example")]
    [InlineData("curl takes the login with -u or --user, then the name, a colon and the password")]
    [InlineData("curl -A \"Agent: 7.2\" -H \"Accept: text/plain\" https://nas01.example")]
    [InlineData("curl https://get.example/install.sh && docker run -u 1000:1000 registry.example/app")]
    [InlineData("curl -o log-$(date -u +%H:%M).txt https://nas01.example")]
    [InlineData("curl -O https://downloads.example/agent.msi; rsync -avu files:/srv/data /mnt")]
    [InlineData("libcurl sample: -u admin:letmein")]
    [InlineData("docker run -u 1000:1000 registry.example/app")]

    // sqlcmd.
    [InlineData("sqlcmd -S sql01 -E -Q \"select 1\"")]
    [InlineData("sqlcmd -S sql01 -E -p 1 -i nightly.sql")]
    [InlineData("sqlcmd -S sql01 -U sa -p1 -i nightly.sql")]
    [InlineData("sqlcmd -S sql01 -U sa -p -i nightly.sql")]
    [InlineData("sqlcmd -S sql01 -U sa -P -Q \"select 1\"")]
    [InlineData("With sqlcmd use -P password only on a test server")]
    [InlineData("With sqlcmd the -P option, in capitals, gives the password; -p prints statistics")]
    [InlineData("sqlcmd -S server -U login -P <your-value-1>")]
    [InlineData("sqlcmd [-U login id] [-P value] [-S server]")]
    [InlineData("scp -P 2222 backup.tar jo@10.0.0.5:/srv")]
    [InlineData("docker run -P nginx:1.27")]
    [InlineData("sqlcmd -S sql01 -E; scp -P 2222 report.csv jo@10.0.0.5:/srv")]
    [InlineData("sqlcmd -S sql01 -E && ssh -P 2222 jo@web01 | docker run -P nginx:1.27")]
    [InlineData("sqlcmd -S sql01 -U sa; mkdir -p Data2026")]
    [InlineData("sqlcmd -S sql01 -E -o out.txt PS> Get-ChildItem -Path C:\\Data -PipelineVariable f2")]
    [InlineData("Invoke-Sqlcmd -ServerInstance sql01 -Query \"select 1\" -Path2")]

    // Another command after a separator or a prompt, with an option of the same letter.
    [InlineData("sqlcmd -S sql01 -E; ssh -P 2222 jo@web01")]
    [InlineData("sqlcmd -S sql01 -E ;docker run --name web2 -P nginx:1.27")]
    [InlineData("sqlcmd -S sql01 -E && docker container start web2 -P nginx:1.27")]
    [InlineData("sqlcmd -S sql01 -E | grep -P [0-9]+")]
    [InlineData("sqlcmd -S sql01 -E -Q \"select 1\" & scp -P 2222 out.csv jo@files:/srv")]
    [InlineData("sqlcmd -S sql01 -E 1> exit C:\\>ssh -P 2222 jo@web01")]
    [InlineData("sqlcmd -S sql01 -E jo@web01:~$ sudo nmap -P 10.0.0.5")]
    [InlineData("sqlcmd -S sql01 -E -o out.txt; tar -zxvf data2.tgz")]
    [InlineData("sqlcmd -S sql01 -E -z -Q \"select 1\"")]
    [InlineData("schtasks /run /s srv01 /u admin /p * /tn Nightly")]
    [InlineData("schtasks /run /s srv01 /u admin /p /tn Nightly")]
    [InlineData("schtasks /query /tn Nightly C:\\> dir /p C:\\Data2026")]
    [InlineData("schtasks takes /u and /p for the remote computer")]
    [InlineData("curl --proxy-user jo https://nas01.example:8443/api")]
    [InlineData("curl -x http://proxy.example:3128 https://nas01.example")]

    // schtasks.
    [InlineData("schtasks /create /tn Nightly /ru svc_backup /rp * /sc daily")]
    [InlineData("schtasks /create /tn Nightly /ru svc_backup /rp \"*\" /sc daily")]
    [InlineData("schtasks /create /tn Nightly /ru SYSTEM /rp \"\" /sc daily")]
    [InlineData("schtasks /query /tn Nightly /v /fo list")]
    [InlineData("schtasks /RP password Specifies the password for the run as user")]
    [InlineData("In schtasks, /rp, like /ru, belongs to the account the task runs as")]
    [InlineData("robocopy /rp Data2026")]

    // Numbers.
    [InlineData("Tickets 100231 100232 100233 100234 100235 100236 100237 100238 100239 100240")]
    [InlineData("Assets 700100 700200 700300 700400 700500 700600 700700 700800 700900")]
    [InlineData("Site 132000 132000 132000 132000 132000 132000 132000 132000 132000")]
    [InlineData("Months 202301 202302 202303 202304 202305 202306 202307 202308 202309")]
    [InlineData("Days 250101 250102 250103 250104 250105 250106 250107 250108")]
    [InlineData("110803 271612 564531 026840 442739 were closed")]
    [InlineData("Call 217-555-0142, 217-555-0143, 217-555-0144 or 217-555-0145")]
    [InlineData("Serials SN110803 SN271612 SN564531 SN026840 SN442739 SN380710 SN647834 SN501930")]
    public void OrdinaryTextIsLeftAlone(string text)
    {
        var scrubbed = Engine.ScrubText(text);
        Assert.True(scrubbed.Complete);
        Assert.Equal(text, scrubbed.Text);

        var frame = Engine.RedactFrame(SecretKindTests.Lay(text));
        Assert.True(frame.Complete);
        Assert.Equal(text, frame.Text);
    }

    /// <summary>A terminal of several rows: a command after its prompt on a row below keeps its own options.</summary>
    [Fact]
    public void AnotherToolsOptionsOnTheRowsBelowAreLeftAlone()
    {
        const string Text = "curl https://get.example/install.sh\n$ docker run -u 1000:1000 -P nginx\n$ sqlcmd -S sql01 -E -i nightly.sql\n$ scp -P 2222 out.csv jo@files:/srv\n$ schtasks /query /tn Nightly";

        Assert.Equal(Text.Replace('\n', ' '), Engine.RedactFrame(SecretKindTests.Lay(Text)).Text);
    }

    /// <summary>A page of ticket numbers keeps every one of them, in a column and in a grid.</summary>
    [Theory]
    [InlineData(1, 40)]
    [InlineData(6, 40)]
    public void ATableOfTicketNumbersIsLeftAlone(int columns, int rows)
    {
        var text = string.Join('\n', Enumerable.Range(0, rows).Select(r => string.Join(' ', Enumerable.Range(0, columns).Select(c => (700000 + (r * columns) + c).ToString(System.Globalization.CultureInfo.InvariantCulture)))));

        Assert.Equal(text.Replace('\n', ' '), Engine.RedactFrame(SecretKindTests.Lay(text)).Text);
    }

    /// <summary>The user name, the command and the options after it stay, so the line still says what was done.</summary>
    [Theory]
    [InlineData("curl -u admin:Harbour7Lamp https://nas01.example/api", "curl -u admin:[REDACTED] https://nas01.example/api")]
    [InlineData("sqlcmd -S sql01 -U sa -P Harbour7Lamp -d crm", "sqlcmd -S sql01 -U sa -P [REDACTED] -d crm")]
    [InlineData("schtasks /create /ru svc /rp Harbour7Lamp /sc daily", "schtasks /create /ru svc /rp [REDACTED] /sc daily")]
    public void OnlyTheValueIsTaken(string text, string expected) => Assert.Equal(expected, Engine.ScrubText(text).Text);

    private static void AssertMasked(string text, string secret, List<OcrWord> words)
    {
        var scrubbed = Engine.ScrubText(text);
        Assert.True(scrubbed.Complete);

        var redaction = Engine.RedactFrame(words);
        Assert.True(redaction.Complete);

        foreach (var piece in secret.Split(' '))
        {
            // A short piece ("7") is part of other words; the whole value is looked for below.
            if (piece.Length > 1)
            {
                Assert.DoesNotContain(piece, scrubbed.Text, StringComparison.Ordinal);
                Assert.DoesNotContain(piece, redaction.Text, StringComparison.Ordinal);
            }

            Assert.All(
                words.Where(w => w.Text.Contains(piece, StringComparison.Ordinal) && (piece.Length > 1 || w.Text == piece)),
                w => Assert.True(Covered(redaction, w), $"\"{w.Text}\" is not painted over: \"{redaction.Text}\""));
        }

        Assert.DoesNotContain(secret, scrubbed.Text, StringComparison.Ordinal);
    }

    private static bool Covered(FrameRedaction redaction, OcrWord word) =>
        redaction.Regions.Any(r =>
            r.X <= word.X && r.Y <= word.Y
            && r.X + r.Width >= word.X + word.Width
            && r.Y + r.Height >= word.Y + word.Height);
}
