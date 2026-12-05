# Package test of the dev setup (Todo-first desktop spec §11: T01, T03-T07 silent part, T13, T27): installs, updates
# and reinstalls the real HeyGenda-dev-setup.exe silently for the runner's own Windows user, then asks the installed
# app which modules it uses (--report-features). Runs only on a throwaway GitHub-hosted runner: it deletes the
# Hey Genda Dev data folder of the user it runs as.
#   ./installer/test-setup.ps1 [-Setup artifacts/HeyGenda-dev-setup.exe]
param([string]$Setup = "artifacts/HeyGenda-dev-setup.exe")
$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted") { throw "Runs only on a GitHub-hosted runner (it deletes the Hey Genda Dev data folder)." }
$Setup = (Resolve-Path $Setup).Path
$data = Join-Path $env:LOCALAPPDATA "alondra1-dev"   # BuildEnvironment.DataFolder of the dev build
$dir = Join-Path $env:RUNNER_TEMP "heygenda-dev-app"
$handoff = Join-Path $data "installer-features.json"

function Install([string[]]$Options) {
    $arguments = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=`"$dir`"") + $Options
    return (Start-Process $Setup -ArgumentList $arguments -Wait -PassThru).ExitCode
}

function Report {
    $log = Join-Path $data "logs\setup.log"
    Remove-Item $log -ErrorAction SilentlyContinue
    $app = Start-Process (Join-Path $dir "HeyGenda.exe") -ArgumentList "--report-features", "--exit" -Wait -PassThru
    if ($app.ExitCode -ne 0) { throw "the installed app exited with $($app.ExitCode)" }
    return (Select-String -Path $log -Pattern "^features: ").Line
}

function Expect([string]$Case, $Got, $Want) {
    if ($Got -ne $Want) { throw "$Case`: got '$Got', expected '$Want'" }
    Write-Host "ok  $Case  ($Got)"
}

function Reset {
    $uninstaller = Join-Path $dir "unins000.exe"
    if (Test-Path $uninstaller) { Start-Process $uninstaller -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait }
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}

# T01/T06: a new installation without options is To-do only.
Reset
Expect "T06 silent install, exit code" (Install @()) 0
Expect "T06 hand-off file" ((Get-Content $handoff -Raw).Trim()) '{"schemaVersion":1,"modules":{"todo":true,"mail":false,"notes":false},"origin":"installer"}'
Expect "T01 default choice" (Report) "features: todo (origin installer)"
Expect "hand-off file read once" (Test-Path $handoff) $false

# T13: an update over a profile that chose keeps the choice, even with a different option.
Expect "T13 update, exit code" (Install @("/MODULES=mail,notes")) 0
Expect "T13 no new hand-off" (Test-Path $handoff) $false
Expect "T13 choice kept" (Report) "features: todo (origin installer)"

# T03-T05: each choice on a new profile turns on exactly those modules.
foreach ($case in @(@("T03", "mail", "todo,mail"), @("T04", "notes", "todo,notes"), @("T05", "mail,notes", "todo,mail,notes"), @("todo named", "todo", "todo"))) {
    Reset
    Expect "$($case[0]) exit code" (Install @("/MODULES=$($case[1])")) 0
    Expect "$($case[0]) modules" (Report) "features: $($case[2]) (origin installer)"
}

# Uninstalling keeps the data and the choice; a reinstall uses them (and ignores a new option).
Start-Process (Join-Path $dir "unins000.exe") -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait
Expect "uninstall keeps the choice" (Test-Path (Join-Path $data "features.json")) $true
Expect "reinstall, exit code" (Install @("/MODULES=mail")) 0
Expect "reinstall keeps the choice" (Report) "features: todo (origin installer)"

# An unknown module stops setup before anything is installed or written.
Reset
Expect "unknown module refused" ((Install @("/MODULES=mail,chat")) -ne 0) $true
Expect "nothing installed" (Test-Path (Join-Path $dir "HeyGenda.exe")) $false
Expect "nothing handed off" (Test-Path $handoff) $false

Reset
Write-Host "Package test passed."
