<#
.SYNOPSIS
    Records a demo video of ScreenTrail on this laptop: the e2e loop with a real model drafting, paced for
    a viewer, then a tour of the app. The MP4 stays on this machine, in the user's Videos folder.
    Based on scripts/windows/e2e/run-e2e.ps1. Run by .github/workflows/demo-recording.yml.
#>
[CmdletBinding()]
param(
    [int]$Port = 5071,
    [string]$OutDir,
    [int]$DraftTimeout = 240,
    [switch]$InjectClicks,
    [Parameter(Mandatory)][string]$FfmpegDir,
    [string]$VideoPath
)

. (Join-Path $PSScriptRoot '..\demo\common.ps1')
$env:SCREENTRAIL_E2E_DEMO = '1'

$script:Failures = 0
$script:Passes = 0
$script:StepNumber = @{}
$script:Started = @()

if (-not $OutDir) {
    if ($env:RUNNER_TEMP) { $OutDir = Join-Path $env:RUNNER_TEMP 'e2e' } else { $OutDir = $script:DemoE2eDir }
}
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$script:Log = Join-Path $OutDir 'e2e.log'
[IO.File]::WriteAllText($script:Log, '', (New-Object Text.UTF8Encoding $false))

$AppDir = Join-Path $env:LOCALAPPDATA 'ScreenTrail.Dev\demo-recording-app'
$BackendUrl = "https://localhost:$Port"
$OnHostedRunner = ($env:RUNNER_ENVIRONMENT -eq 'github-hosted')
$DataDir = Join-Path $env:LOCALAPPDATA 'ScreenTrail'

# --- Output ------------------------------------------------------------------------------------------

function Write-Line([string]$Text) {
    # The drafting key is in the backend's environment: no line this script writes may carry it, whatever
    # an error message quotes. The job log and the uploaded text are public.
    if ($script:DemoKeyForScrub) { $Text = $Text.Replace($script:DemoKeyForScrub, '[drafting key]') }
    $Text = [regex]::Replace($Text, 'sk-ant-[A-Za-z0-9_\-]+', '[drafting key]')
    $Text = [regex]::Replace($Text, 'AIza[0-9A-Za-z_\-]{20,}', '[drafting key]')
    Write-Host $Text
    [IO.File]::AppendAllText($script:Log, $Text + "`r`n", (New-Object Text.UTF8Encoding $false))
}

function Step {
    param([Parameter(Mandatory)][string]$Phase, [Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$WaitingFor, [Parameter(Mandatory)][scriptblock]$Body)

    $number = 1 + [int]$script:StepNumber[$Phase]
    $script:StepNumber[$Phase] = $number
    $label = '{0}-{1:00} {2}' -f $Phase, $number, $Name
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try {
        $detail = & $Body
        $script:Passes++
        Write-Line ('PASS {0} ({1:0.0} s): waited for {2}. {3}' -f $label, $clock.Elapsed.TotalSeconds, $WaitingFor, (@($detail) -join ' '))
        return $true
    }
    catch {
        $script:Failures++
        Write-Line ('FAIL {0} ({1:0.0} s): waited for {2}. {3}' -f $label, $clock.Elapsed.TotalSeconds, $WaitingFor, (Protect-Text $_.Exception.Message))
        return $false
    }
}

function Finish {
    Write-Line ''
    if ($script:Failures -eq 0) {
        Write-Line "PASS e2e: all $script:Passes steps passed. Logs: $OutDir"
        exit 0
    }
    Write-Line "FAIL e2e: $script:Failures step(s) failed, $script:Passes passed. Logs: $OutDir"
    exit 1
}

# A fake secret for this run only, so a leak cannot be a coincidence and nothing secret-shaped sits in the
# repository. Two words and four digits: the shape a password typed into a support session has.
function New-FakeSecret {
    $bytes = New-Object byte[] 4
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($bytes) } finally { $generator.Dispose() }
    # The words are common.ps1's, so report.ps1 can remove a leaked secret by its shape.
    $first = $script:E2eSecretFirstWords[$bytes[0] % $script:E2eSecretFirstWords.Count]
    $second = $script:E2eSecretSecondWords[$bytes[1] % $script:E2eSecretSecondWords.Count]
    $digits = '{0:0000}' -f ((([int]$bytes[2]) * 256 + [int]$bytes[3]) % 10000)
    return $first + $digits + $second
}

function Start-Logged {
    param([string]$Role, [string]$FilePath, [string[]]$Arguments = @(), [string]$WorkingDirectory, [hashtable]$Environment, [string]$WindowStyle = 'Hidden')

    $out = Join-Path $OutDir "$Role.out.log"
    $err = Join-Path $OutDir "$Role.err.log"
    $process = Invoke-WithEnvironment -Variables $Environment -Body {
        $startArgs = @{
            FilePath = $FilePath
            WorkingDirectory = $WorkingDirectory
            WindowStyle = $WindowStyle
            RedirectStandardOutput = $out
            RedirectStandardError = $err
            PassThru = $true
        }
        if ($Arguments.Count -gt 0) { $startArgs['ArgumentList'] = $Arguments }
        Start-Process @startArgs
    }
    # Windows PowerShell 5.1 forgets a started process's exit code unless its handle was opened while it
    # ran; touching it here is what makes ExitCode readable after the process stops.
    $null = $process.Handle
    $script:Started = @($script:Started) + @([pscustomobject]@{ Role = $Role; Process = $process })
    return $process
}

function Read-Logs([string]$Role) {
    return @(Read-SharedLog (Join-Path $OutDir "$Role.out.log")) + @(Read-SharedLog (Join-Path $OutDir "$Role.err.log"))
}

# The letters of the secret in runs of five or more, so a log that holds it with one digit misread still counts.
function Get-SecretParts([string]$Secret) {
    return @([regex]::Matches($Secret, '[A-Za-z]{5,}') | ForEach-Object { $_.Value }) + @($Secret)
}

Write-Line "ScreenTrail end-to-end run (ST-013), $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') on $env:COMPUTERNAME"
Write-Line "Backend $BackendUrl, logs in $OutDir, clicks: $(if ($InjectClicks) { 'real (SendInput)' } else { 'mark moment over the pipe' })"
Write-Line ''

# Everything from here to the summary runs inside one try, so whatever fails or is interrupted (Ctrl+C
# included), the finally stops every process this script started and puts the technician's capture
# settings file back as it was. A setup step that fails throws this marker to get there.
$script:AbortMarker = 'e2e-abort: a setup step failed'
$captureFile = Join-Path $DataDir 'capture.json'
$captureBefore = $null
if (Test-Path -LiteralPath $captureFile) { $captureBefore = [IO.File]::ReadAllBytes($captureFile) }

try {

# --- Setup -------------------------------------------------------------------------------------------

$secret = New-FakeSecret
$signingKey = New-SigningKey

if (-not (Step 'setup' 'windows' 'Windows PowerShell 5.1 or later inside a ScreenTrail clone' {
    if ($env:OS -ne 'Windows_NT') { throw 'This is not Windows.' }
    if ($PSVersionTable.PSVersion.Major -lt 5) { throw "PowerShell $($PSVersionTable.PSVersion) is too old." }
    if (-not (Test-Path -LiteralPath $script:DemoApiProject)) { throw "No backend project under $script:DemoRepo." }
    "PowerShell $($PSVersionTable.PSVersion), repository $script:DemoRepo."
})) { throw $script:AbortMarker }

if (-not (Step 'setup' 'dotnet' 'a .NET 10 SDK that global.json accepts' {
    $result = Invoke-Native -FilePath 'dotnet' -ArgumentList @('--version') -WorkingDirectory $script:DemoRepo
    $version = ($result.Lines | Select-Object -Last 1)
    if ($result.ExitCode -ne 0 -or -not ($version -match '^10\.')) { throw "dotnet --version said: $version" }
    "SDK $version."
})) { throw $script:AbortMarker }

if (-not (Step 'setup' 'nothing-running' 'no ScreenTrail service or UI already running for this user' {
    $others = @(Get-Process -Name 'ScreenTrail.Service', 'ScreenTrail.UI', 'ScreenTrail.E2E' -ErrorAction SilentlyContinue)
    if ($others.Count -gt 0) {
        throw ('Already running: ' + (@($others | ForEach-Object { "$($_.ProcessName) pid $($_.Id)" }) -join ', ') + '. Stop the demo (scripts\windows\demo\stop.cmd) or quit ScreenTrail first.')
    }
    if (Test-Path -LiteralPath $script:DemoDeviceCredential) {
        throw "This machine has an invite-activated device ($script:DemoDeviceCredential), which the service prefers to a development token, and the e2e database does not know it. See 'Activated device' in docs\dev\demo.md."
    }
    if (Get-PortOwner $Port) { throw "Port $Port is in use by $((Get-PortOwner $Port).Name)." }
    'Nothing in the way.'
})) { throw $script:AbortMarker }

$connection = $null
if (-not (Step 'setup' 'postgres' 'PostgreSQL to answer' {
    if ($OnHostedRunner -and @(Get-PostgresServices).Count -gt 0) {
        # The hosted image ships PostgreSQL as a disabled service, with its credentials in PGUSER and
        # PGPASSWORD (actions/runner-images, Windows databases).
        $service = @(Get-PostgresServices)[0]
        if ($service.Status -ne 'Running') {
            Set-Service -Name $service.Name -StartupType Manual
            Start-Service -Name $service.Name
        }
        $user = if ($env:PGUSER) { $env:PGUSER } else { 'postgres' }
        $password = if ($env:PGPASSWORD) { $env:PGPASSWORD } else { 'root' }
        $script:connection = New-ConnectionString -HostName 'localhost' -Port 5432 -User $user -Password $password
        $where = "the runner's $($service.Name) service"
    }
    else {
        $saved = (Read-UserSecrets)[$script:KeyDatabase]
        if (-not $saved) { throw 'No database connection is saved. Run scripts\windows\demo\setup.cmd once first.' }
        $script:connection = $saved
        $where = 'the server demo setup saved'
    }

    # A database of the test's own, so a run never touches the demo's sessions or tenants.
    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    $builder.set_ConnectionString($script:connection)
    $builder['Database'] = 'screentrail_demo_recording'
    $script:connection = $builder.get_ConnectionString()

    $parts = Get-ConnectionParts $script:connection
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-TcpPort -HostName $parts.Host -Port $parts.Port)) {
        if ((Get-Date) -gt $deadline) { throw "Nothing answers on $($parts.Host):$($parts.Port) after 60 s ($where)." }
        Start-Sleep -Seconds 1
    }
    "$where answers on $($parts.Host):$($parts.Port); database screentrail_e2e."
})) { throw $script:AbortMarker }
$connection = $script:connection

if (-not (Step 'setup' 'certificate' 'the development certificate to be trusted, as the client checks it' {
    if (Test-DevCertificateTrusted) { return 'Already trusted for this user.' }
    if (-not $OnHostedRunner) { throw 'The development certificate is missing or not trusted. Run scripts\windows\demo\setup.cmd (answer Yes to Windows).' }

    # A hosted VM: create the certificate, then trust it for the machine. The per-user trust store asks
    # with a dialog nobody can answer; the machine store, as the runner's administrator, does not.
    $created = Invoke-Native -FilePath 'dotnet' -ArgumentList @('dev-certs', 'https')
    if ($created.ExitCode -ne 0) { throw ('dotnet dev-certs https failed: ' + ((Get-Tail -Lines $created.Lines -Count 4) -join ' ')) }
    $certificate = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Extensions | Where-Object { $_.Oid.Value -eq '1.3.6.1.4.1.311.84.1.1' } } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $certificate) { throw 'dotnet dev-certs made no certificate in CurrentUser\My.' }
    $file = Join-Path $OutDir 'devcert.cer'
    Export-Certificate -Cert $certificate -FilePath $file -Type CERT | Out-Null
    Import-Certificate -FilePath $file -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
    Remove-Item -LiteralPath $file -Force
    'Created and trusted for this machine (a CI runner, thrown away after the job).'
})) { throw $script:AbortMarker }

$apiDll = $null
if (-not (Step 'setup' 'backend-build' 'the backend to build' {
    $build = Invoke-Native -FilePath 'dotnet' -ArgumentList @('build', $script:DemoApiProject, '-c', 'Debug', '--nologo', '-v', 'quiet')
    if ($build.ExitCode -ne 0) { throw ('The backend does not build: ' + ((Get-Tail -Lines $build.Lines -Count 8) -join ' | ')) }
    $target = Invoke-Native -FilePath 'dotnet' -ArgumentList @('msbuild', $script:DemoApiProject, '-getProperty:TargetPath', '-p:Configuration=Debug', '-nologo')
    $dll = (@($target.Lines | Where-Object { $_.Trim() }) | Select-Object -Last 1)
    if (-not $dll -or -not (Test-Path -LiteralPath $dll.Trim())) { throw 'The backend built and its output could not be found.' }
    $script:apiDll = $dll.Trim()
    'Built (Debug).'
})) { throw $script:AbortMarker }
$apiDll = $script:apiDll

if (-not (Step 'setup' 'migrations' 'every migration to apply to screentrail_e2e' {
    Add-DotNetToolsToPath
    if (-not (Get-EfToolInstalledVersion)) {
        $install = Invoke-Native -FilePath 'dotnet' -ArgumentList @('tool', 'install', '--global', 'dotnet-ef', '--version', (Get-EfToolVersion))
        if ($install.ExitCode -ne 0) { throw ('dotnet-ef would not install: ' + ((Get-Tail -Lines $install.Lines -Count 4) -join ' ')) }
    }
    $update = Invoke-DatabaseUpdate -ConnectionString $connection -NoBuild
    if ($update.Outcome -ne 'ok') { throw "Migrations: $($update.Outcome). $(($update.Detail | Select-Object -Last 4) -join ' | ')" }
    "$($update.Applied) applied (zero means it was up to date)."
})) { throw $script:AbortMarker }

# Everything the test backend needs is passed below, so it reads no user-secrets file. In Development the
# API would otherwise load the demo's (the drafting key and the demo's own signing key among them) from
# %APPDATA%, which is where it looks first. An empty folder of this run's own in its place keeps those
# out of a process that has no use for them, on the laptop whose account also runs the demo. Process
# scope only, like every variable here: nothing is written to the user or machine environment.
$noUserSecrets = Join-Path $OutDir 'no-user-secrets'
if (-not (Test-Path -LiteralPath $noUserSecrets)) { New-Item -ItemType Directory -Path $noUserSecrets -Force | Out-Null }

$demoSecrets = Read-UserSecrets
$demoProvider = [string]$demoSecrets[$script:KeyProvider]
$demoKey = [string]$demoSecrets[$script:KeyDrafting]
$script:DemoKeyForScrub = $demoKey
if (-not $demoProvider) { $demoProvider = 'claude' }
if (-not $demoKey) { Write-Line 'FAIL setup: no drafting key in the demo user secrets; run scripts\windows\demo\setup.cmd'; throw $script:AbortMarker }
Write-Line "Drafting with: $demoProvider (key from the demo's user secrets, not shown)"

$backendEnvironment = @{
    'APPDATA' = $noUserSecrets
    'ASPNETCORE_ENVIRONMENT' = 'Development'
    'ASPNETCORE_URLS' = $BackendUrl
    'ConnectionStrings__Postgres' = $connection
    'Jwt__SigningKey' = $signingKey
    'Providers__Demo' = 'true'
    'Summarization__Provider' = $demoProvider
    'Summarization__ApiKey' = $demoKey
    'SCREENTRAIL_DEVICE_TOKEN' = $null
    'SCREENTRAIL_E2E_SECRET' = $null
}

$backend = $null
if (-not (Step 'setup' 'backend' "the backend to answer /health over a trusted certificate on $BackendUrl" {
    $script:backend = Start-Logged -Role 'backend' -FilePath 'dotnet' -Arguments @("`"$apiDll`"") -WorkingDirectory $script:DemoApiDir -Environment $backendEnvironment
    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline) {
        if ($script:backend.HasExited) { throw ('The backend stopped while starting: ' + ((Get-Tail -Lines (Read-Logs 'backend') -Count 6 -Secrets @($signingKey, $demoKey)) -join ' | ')) }
        $probe = Invoke-Probe -Url "$BackendUrl/health" -TimeoutSeconds 3
        if ($probe.Status -eq 200) { return "pid $($script:backend.Id), Development, demo PSA and scripted drafting on." }
        if ($probe.Failure -eq 'TrustFailure') { throw 'The backend answered and Windows does not trust its certificate.' }
        Start-Sleep -Seconds 1
    }
    throw 'No answer from /health in 90 s.'
})) { throw $script:AbortMarker }
$backend = $script:backend

$token = $null
if (-not (Step 'setup' 'enrol' 'a development device token the backend accepts' {
    $enrolEnvironment = $backendEnvironment.Clone()
    $enrolEnvironment['ASPNETCORE_URLS'] = $null
    $enrol = Invoke-WithEnvironment -Variables $enrolEnvironment -Body {
        Invoke-Native -FilePath 'dotnet' -ArgumentList @($apiDll, '--enrol-dev-device') -WorkingDirectory $script:DemoApiDir
    }
    foreach ($line in $enrol.Lines) {
        $match = [regex]::Match($line, '^SCREENTRAIL_DEVICE_TOKEN=(\S+)\s*$')
        if ($match.Success) { $script:token = $match.Groups[1].Value }
    }
    if ($enrol.ExitCode -ne 0 -or -not $script:token) { throw ('Enrolment failed: ' + ((Get-Tail -Lines $enrol.Lines -Count 4 -Secrets @($signingKey, $demoKey)) -join ' | ')) }
    $me = Invoke-Probe -Url "$BackendUrl/v1/me" -Headers @{ 'Authorization' = "Bearer $script:token" }
    if ($me.Status -ne 200) { throw "The backend answered /v1/me with $($me.Status)." }
    'Enrolled; the backend accepts the token (value not shown).'
})) { throw $script:AbortMarker }
$token = $script:token

if (-not (Step 'setup' 'client-publish' 'the capture service, the UI and the driver published into one folder' {
    & $script:DemoRunLocal -Output $AppDir -NoLaunch | Out-Null
    $driverProject = Join-Path $script:DemoRepo 'client\ScreenTrail.E2E\ScreenTrail.E2E.csproj'
    $published = Invoke-Native -FilePath 'dotnet' -ArgumentList @('publish', $driverProject, '-c', 'Debug', '-o', $AppDir, '--nologo', '-v', 'quiet')
    if ($published.ExitCode -ne 0) { throw ('Publishing the driver failed: ' + ((Get-Tail -Lines $published.Lines -Count 6) -join ' | ')) }
    foreach ($exe in @('ScreenTrail.Service.exe', 'ScreenTrail.UI.exe', 'ScreenTrail.E2E.exe')) {
        if (-not (Test-Path -LiteralPath (Join-Path $AppDir $exe))) { throw "$exe is not in $AppDir." }
    }
    "Service, UI and driver in $AppDir."
})) { throw $script:AbortMarker }

$serviceEnvironment = @{
    'SCREENTRAIL_BACKEND' = $BackendUrl
    'SCREENTRAIL_DEVICE_TOKEN' = $token
    'SCREENTRAIL_LOG_LEVEL' = 'Debug'
    'SCREENTRAIL_CRASH_REPORTS' = '1'
    'SCREENTRAIL_E2E_SECRET' = $null
}
$crashDir = Join-Path $DataDir 'crashes'
$crashesBefore = @()
if (Test-Path -LiteralPath $crashDir) { $crashesBefore = @(Get-ChildItem -LiteralPath $crashDir -File | ForEach-Object { $_.Name }) }

$service = $null
if (-not (Step 'setup' 'service' 'the capture service to start and publish its pipe token' {
    $tokenFile = Join-Path $DataDir 'ipc.token'
    $before = if (Test-Path -LiteralPath $tokenFile) { (Get-Item -LiteralPath $tokenFile).LastWriteTimeUtc } else { [DateTime]::MinValue }
    $script:service = Start-Logged -Role 'service' -FilePath (Join-Path $AppDir 'ScreenTrail.Service.exe') -WorkingDirectory $AppDir -Environment $serviceEnvironment
    $deadline = (Get-Date).AddSeconds(45)
    while ((Get-Date) -lt $deadline) {
        if ($script:service.HasExited) { throw ("The service exited with code $($script:service.ExitCode): " + ((Get-Tail -Lines (Read-Logs 'service') -Count 6) -join ' | ')) }
        if ((Test-Path -LiteralPath $tokenFile) -and (Get-Item -LiteralPath $tokenFile).LastWriteTimeUtc -gt $before) {
            $started = @(Read-Logs 'service' | Where-Object { $_ -match 'Capture service started' })
            if ($started.Count -gt 0) { return "pid $($script:service.Id). $(($started[-1] -replace '^.*?(Capture service started)', '$1'))" }
        }
        Start-Sleep -Milliseconds 500
    }
    throw ('The service did not say it started in 45 s: ' + ((Get-Tail -Lines (Read-Logs 'service') -Count 6) -join ' | '))
})) { throw $script:AbortMarker }
$service = $script:service

$ui = $null
if (-not (Step 'setup' 'ui' 'the UI to start and stay up' {
    $uiEnvironment = @{ 'SCREENTRAIL_DEVICE_TOKEN' = $null; 'SCREENTRAIL_BACKEND' = $null; 'SCREENTRAIL_CRASH_REPORTS' = '1'; 'SCREENTRAIL_E2E_SECRET' = $null }
    # Logged like the others, so the secret check reads what the UI wrote too. Shown normally: a hidden
    # start would apply to the first window the UI shows, which can be the pill. --background: started as at
    # sign-in, in the tray, so the shell window takes no focus from the run's remote tool.
    $script:ui = Start-Logged -Role 'ui' -FilePath (Join-Path $AppDir 'ScreenTrail.UI.exe') -Arguments @('--background') -WorkingDirectory $AppDir -Environment $uiEnvironment -WindowStyle 'Normal'
    Start-Sleep -Seconds 5
    if ($script:ui.HasExited) { throw "The UI exited with code $($script:ui.ExitCode)." }
    "pid $($script:ui.Id)."
})) { throw $script:AbortMarker }
$ui = $script:ui

# --- The loop ----------------------------------------------------------------------------------------

$ffmpeg = Join-Path $FfmpegDir 'ffmpeg.exe'
$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = $ffmpeg
$psi.Arguments = "-y -hide_banner -loglevel warning -f gdigrab -framerate 30 -draw_mouse 1 -i desktop -vf `"scale='min(1920,iw)':-2,format=yuv420p`" -c:v libx264 -preset veryfast -crf 23 -movflags +faststart `"$VideoPath`""
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$script:Recorder = [Diagnostics.Process]::Start($psi)
$script:RecorderErr = $script:Recorder.StandardError.ReadToEndAsync()
Start-Sleep -Seconds 2
if ($script:Recorder.HasExited) { Write-Line ("FAIL recorder: ffmpeg exited: " + $script:RecorderErr.Result); throw $script:AbortMarker }
Write-Line "Recording the desktop to $VideoPath"
try { (New-Object -ComObject Shell.Application).MinimizeAll() } catch { }
Start-Sleep -Seconds 3


Write-Line ''
$driverArgs = @('--backend', $BackendUrl, '--draft-timeout', [string]$DraftTimeout)
if ($InjectClicks) { $driverArgs += '--inject-clicks' }
$driverCode = Invoke-WithEnvironment -Variables @{ 'SCREENTRAIL_E2E_SECRET' = $secret; 'SCREENTRAIL_DEVICE_TOKEN' = $null } -Body {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        # The secret is not scrubbed from the driver's lines: the driver never prints it, and the log
        # check below is how a line that did would be caught.
        & (Join-Path $AppDir 'ScreenTrail.E2E.exe') @driverArgs 2>&1 | ForEach-Object { Write-Line (Protect-Text -Text "$_" -Secrets @($token, $signingKey, $demoKey)) }
        $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
}
if ($driverCode -ne 0) { $script:Failures++ } else { $script:Passes++ }
Write-Line ''

# --- The tour: the app's own window, then the note on the demo ticket ------------------------------
try { & (Join-Path $PSScriptRoot 'tour.ps1') -AppDir $AppDir -BackendUrl $BackendUrl -Log $script:Log } catch { Write-Line "tour: $($_.Exception.Message)" }

# --- Teardown ----------------------------------------------------------------------------------------

$driverExe = Join-Path $AppDir 'ScreenTrail.E2E.exe'

function Stop-Console {
    param($Process, [string]$Role, [string]$Said)

    if ($Process.HasExited) { throw "$Role had already exited, with code $($Process.ExitCode), before it was asked to stop." }
    $sent = Invoke-Native -FilePath $driverExe -ArgumentList @('--stop', [string]$Process.Id)
    if ($sent.ExitCode -ne 0) {
        $why = switch ($sent.ExitCode) {
            3 { 'its console could not be attached to' }
            4 { 'its console is shared with other processes, which the event would reach too' }
            5 { 'GenerateConsoleCtrlEvent failed' }
            default { "the helper exited $($sent.ExitCode)" }
        }
        Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue
        throw "Ctrl+Break could not be sent to $Role ($why); it was killed instead."
    }
    if (-not $Process.WaitForExit(30000)) {
        Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue
        throw "$Role did not stop within 30 s of Ctrl+Break, and was killed."
    }
    $Process.WaitForExit()
    $said = @(Read-Logs $Role | Where-Object { $_ -match $Said })
    if ($Process.ExitCode -ne 0) { throw "$Role exited with code $($Process.ExitCode)." }
    if ($said.Count -eq 0) { throw "$Role exited 0 without logging that it was stopping ('$Said')." }
    "Exit code 0, and it said it was stopping."
}

$null = Step 'teardown' 'ui-alive' 'the UI to still be running after the whole session' {
    if ($ui.HasExited) { throw "The UI exited during the run, with code $($ui.ExitCode)." }
    'Still running.'
}

$null = Step 'teardown' 'service-stop' 'the capture service to stop cleanly on Ctrl+Break' {
    Stop-Console -Process $service -Role 'service' -Said 'Capture service stopping'
}

$null = Step 'teardown' 'service-log-level' 'the service to log at the level SCREENTRAIL_LOG_LEVEL asked for (Debug)' {
    $debug = @(Read-Logs 'service' | Where-Object { $_ -match '^\S+ DEBUG ' })
    if ($debug.Count -eq 0) { throw 'SCREENTRAIL_LOG_LEVEL=Debug and the service logged no Debug line.' }
    "$($debug.Count) Debug line(s)."
}

$null = Step 'teardown' 'ui-outlives-service' 'the UI to survive the service going away' {
    Start-Sleep -Seconds 5
    if ($ui.HasExited) { throw "The UI exited with code $($ui.ExitCode) when the service stopped." }
    # The tray's Quit is the UI's only way out, and it is a click; there is nothing to send it. It is
    # closed here, and the check that matters is the one above: it did not fall over.
    Stop-Process -Id $ui.Id -Force -ErrorAction SilentlyContinue
    'Still running five seconds later; closed.'
}

$null = Step 'teardown' 'backend-stop' 'the backend to stop cleanly on Ctrl+Break' {
    Stop-Console -Process $backend -Role 'backend' -Said 'Application is shutting down'
}

$null = Step 'teardown' 'no-crash' 'no crash report from the service or the UI' {
    $now = @()
    if (Test-Path -LiteralPath $crashDir) { $now = @(Get-ChildItem -LiteralPath $crashDir -File | Where-Object { $crashesBefore -notcontains $_.Name }) }
    if ($now.Count -gt 0) {
        foreach ($report in $now) {
            Write-Line "  crash report $($report.Name):"
            foreach ($line in @(Read-SharedLog $report.FullName | Select-Object -First 25)) { Write-Line "    $line" }
        }
        throw "$($now.Count) new crash report(s)."
    }
    'None.'
}

$null = Step 'teardown' 'no-secret-in-logs' "the run's fake secret to appear in no log or crash report" {
    $parts = Get-SecretParts $secret
    $hits = @()
    # Every log this run wrote (the backend's, the service's, the UI's and its own), and any crash report
    # either process left during it.
    $files = @(Get-ChildItem -LiteralPath $OutDir -File -Filter '*.log')
    if (Test-Path -LiteralPath $crashDir) { $files += @(Get-ChildItem -LiteralPath $crashDir -File | Where-Object { $crashesBefore -notcontains $_.Name }) }
    foreach ($file in $files) {
        $text = (@(Read-SharedLog $file.FullName) -join "`n")
        foreach ($part in $parts) {
            if ($text.IndexOf($part, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $hits += $file.Name; break }
        }
    }
    if ($hits.Count -gt 0) { throw "Found in: $(($hits | Sort-Object -Unique) -join ', ')." }
    "Checked $($files.Count) file(s)."
}

}
catch {
    if ("$($_.Exception.Message)" -ne $script:AbortMarker) {
        $script:Failures++
        Write-Line ('FAIL e2e-runner: the runner itself stopped: ' + (Protect-Text "$($_.Exception.Message)"))
    }
}
finally {
    if ($script:Recorder -and -not $script:Recorder.HasExited) {
        try { $script:Recorder.StandardInput.Write('q'); $script:Recorder.StandardInput.Flush() } catch { }
        if (-not $script:Recorder.WaitForExit(60000)) { Stop-Process -Id $script:Recorder.Id -Force -ErrorAction SilentlyContinue }
        Write-Line "Recorder stopped (exit $($script:Recorder.ExitCode)). $($script:RecorderErr.Result)"
    }
    # Anything still running that this script started, whatever happened above.
    foreach ($entry in $script:Started) {
        try {
            if ($entry.Process -and -not $entry.Process.HasExited) {
                Write-Line "  stopping $($entry.Role) (pid $($entry.Process.Id)), still running"
                Stop-Process -Id $entry.Process.Id -Force -ErrorAction SilentlyContinue
                $null = $entry.Process.WaitForExit(10000)
            }
        }
        catch { }
    }

    # The technician's capture settings as they were before the run, byte for byte. The driver puts All
    # windows back over the pipe too; this holds even when it never got the chance (INV-5). Only when this
    # run started the service, which is the only way the file could have been changed by it, and only when
    # the bytes differ: a run that stopped early, or a technician's own change made meanwhile while no
    # service of ours was up, is left alone.
    try {
        $startedService = @($script:Started | Where-Object { $_.Role -eq 'service' }).Count -gt 0
        $captureNow = $null
        if (Test-Path -LiteralPath $captureFile) { $captureNow = [IO.File]::ReadAllBytes($captureFile) }
        $same = ($null -eq $captureBefore -and $null -eq $captureNow) -or
            ($null -ne $captureBefore -and $null -ne $captureNow -and [Convert]::ToBase64String($captureBefore) -eq [Convert]::ToBase64String($captureNow))
        if ($startedService -and -not $same) {
            if ($null -ne $captureBefore) {
                [IO.File]::WriteAllBytes($captureFile, $captureBefore)
            }
            else {
                Remove-Item -LiteralPath $captureFile -Force
            }
            Write-Line '  the capture settings file was put back as it was before the run'
        }
    }
    catch {
        Write-Line "  warning: the capture settings file could not be put back: $($_.Exception.Message)"
    }
}

Finish
