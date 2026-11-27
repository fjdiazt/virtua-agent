#Requires -Version 7.4
param(
    [ValidateRange(1, 65535)][int] $Port = 5020,
    [ValidateRange(1, 65535)][int] $CodexPort = 5021
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'This launcher requires Windows. Use Docker Compose on other platforms.' }
if ($Port -eq $CodexPort) { throw 'The API and Codex ports must differ.' }

function Ensure-PrivateDirectory([string] $Path) {
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $directory = [IO.DirectoryInfo]::new($Path)
    if (-not $directory.Exists) {
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetOwner($user)
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $user, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
        [IO.FileSystemAclExtensions]::Create($directory, $acl)
        $directory.Refresh()
    }

    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Expected a private directory, found a reparse point at $Path."
    }
    $existingAcl = [IO.FileSystemAclExtensions]::GetAccessControl($directory)
    $otherAccess = $existingAcl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference -ne $user }
    if ($existingAcl.GetOwner([Security.Principal.SecurityIdentifier]) -ne $user -or $otherAccess) {
        throw "The directory must be private to the current Windows user: $Path"
    }
}

function Start-LocalProcess([string] $File, [string[]] $Arguments, [string] $Directory, [hashtable] $Environment) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $File
    $start.WorkingDirectory = $Directory
    $start.UseShellExecute = $false
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    foreach ($name in $Environment.Keys) { $start.Environment[$name] = $Environment[$name] }
    return [Diagnostics.Process]::Start($start)
}

$project = Join-Path (Split-Path $PSScriptRoot) 'src/virtua-agent-api/VirtuaAgent.Api'
if (-not (Test-Path -LiteralPath (Join-Path $project 'wwwroot/app/index.html'))) {
    throw 'Build the UI from the repo root with npm run build --prefix src/virtua-agent-app.'
}

foreach ($candidate in @($Port, $CodexPort)) {
    $listeners = Get-NetTCPConnection -State Listen -LocalPort $candidate -ErrorAction SilentlyContinue
    if ($listeners) {
        $owners = ($listeners.OwningProcess | Sort-Object -Unique) -join ', '
        throw "Port $candidate is already listening (PID $owners). Choose a free port."
    }
}

$dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
$cliPrefix = @()
$nativeCodex = Get-Command codex.exe -ErrorAction SilentlyContinue
if ($nativeCodex) {
    $codex = $nativeCodex.Source
} else {
    $npm = Get-Command npm.cmd -ErrorAction SilentlyContinue
    if (-not $npm) { throw 'Install a Codex CLI with Windows WebSocket capability-token support.' }
    $globalModules = & $npm.Source root -g
    if ($LASTEXITCODE -ne 0) { throw 'Could not locate the globally installed npm Codex CLI.' }
    $cliEntry = Join-Path $globalModules '@openai/codex/bin/codex.js'
    if (-not (Test-Path -LiteralPath $cliEntry -PathType Leaf)) {
        throw 'Install a Codex CLI with Windows WebSocket capability-token support.'
    }
    $codex = (Get-Command node.exe -ErrorAction Stop).Source
    $cliPrefix = @($cliEntry)
}
$helpText = & $codex @cliPrefix app-server --help | Out-String
if ($LASTEXITCODE -ne 0 -or $helpText -notmatch '--ws-token-file' -or $helpText -notmatch 'capability-token') {
    throw 'This Codex CLI lacks WebSocket capability-token support. Update the Windows CLI.'
}

$localDirectory = Join-Path $env:LOCALAPPDATA 'VirtuaAgent'
Ensure-PrivateDirectory $localDirectory
$codexHome = Join-Path $localDirectory 'codex-home'
Ensure-PrivateDirectory $codexHome
$tokenFile = Join-Path $localDirectory ("sidecar-{0:N}.token" -f [Guid]::NewGuid())
$listenUrl = "ws://127.0.0.1:$CodexPort"
$appUrl = "http://localhost:$Port"
$sidecar = $null
$api = $null
try {
    $token = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    [IO.File]::WriteAllText($tokenFile, $token)
    $token = $null
    $sidecar = Start-LocalProcess $codex ($cliPrefix + @(
        'app-server', '--listen', $listenUrl, '--ws-auth', 'capability-token', '--ws-token-file', $tokenFile
    )) $project @{ CODEX_HOME = $codexHome }
    $api = Start-LocalProcess $dotnet @('run', '--no-launch-profile', '--', '--urls', $appUrl) $project @{
        ASPNETCORE_ENVIRONMENT = 'Development'
        Codex__WebSocketUrl = $listenUrl
        Codex__WebSocketTokenFile = $tokenFile
        Codex__WorkingDirectory = $project
    }

    $ready = $false
    $diagnostic = 'The API did not answer.'
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($deadline.Elapsed.TotalSeconds -lt 60) {
        if ($sidecar.HasExited) { throw "Codex sidecar exited with code $($sidecar.ExitCode). Check its output above." }
        if ($api.HasExited) { throw "Virtua Agent API exited with code $($api.ExitCode). Check its output above." }
        try {
            $state = Invoke-RestMethod "$appUrl/v1/codex/account" -NoProxy -ConnectionTimeoutSeconds 1 -OperationTimeoutSeconds 6
            $ready = $state.status -in @('disconnected', 'connected')
            if ($ready) { break }
            if ($state.error) { $diagnostic = $state.error }
        } catch {
            # The API may still be building and starting.
        }
        Start-Sleep -Milliseconds 250
    }
    if (-not $ready) { throw "Virtua Agent did not become ready. $diagnostic" }

    Write-Host "Virtua Agent ready at $appUrl/app/settings (Codex account: $($state.status)). Press Ctrl+C to stop."
    $warned = $false
    while (-not $api.WaitForExit(250)) {
        if (-not $warned -and $sidecar.HasExited) {
            Write-Warning 'Codex sidecar stopped. Restart the launcher to restore Codex.'
            $warned = $true
        }
    }
    if ($api.ExitCode -ne 0) { throw "Virtua Agent API exited with code $($api.ExitCode)." }
} finally {
    foreach ($process in @($api, $sidecar)) {
        if (-not $process) { continue }
        try {
            if (-not $process.HasExited) { $process.Kill($true) }
        } catch [InvalidOperationException] {
            if (-not $process.HasExited) { Write-Warning 'Could not stop a Virtua Agent child process.' }
        } catch {
            Write-Warning 'Could not stop a Virtua Agent child process.'
        } finally {
            $process.Dispose()
        }
    }
    if (Test-Path -LiteralPath $tokenFile) { Remove-Item -LiteralPath $tokenFile }
}
