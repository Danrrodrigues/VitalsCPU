#!/usr/bin/env pwsh
# Builds VitalsCPU and runs its assertion harness.
#
# This script exists because `VitalsCPU.exe --selfcheck` cannot be run usefully straight
# from a shell: the app is a WinExe (GUI subsystem), so a shell neither waits for it nor
# receives its stdout, and the exit code comes back empty. Start-Process with -Wait and a
# redirected stdout is what actually works, locally and in CI alike.
#
# Usage: ./scripts/selfcheck.ps1 [-Release]
# Exit code: 0 all checks passed, non-zero otherwise.

param([switch]$Release)

$ErrorActionPreference = 'Stop'

$configuration = if ($Release) { 'Release' } else { 'Debug' }
$project = Join-Path (Split-Path -Parent $PSScriptRoot) 'src/VitalsCPU'

dotnet build $project -c $configuration --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Join-Path $project "bin/$configuration/net10.0-windows/win-x64/VitalsCPU.exe"
$log = Join-Path ([System.IO.Path]::GetTempPath()) 'vitalscpu-selfcheck.out'

$run = Start-Process -FilePath $exe -ArgumentList '--selfcheck' `
    -Wait -PassThru -NoNewWindow -RedirectStandardOutput $log

if (Test-Path $log) { Get-Content $log }
exit $run.ExitCode
