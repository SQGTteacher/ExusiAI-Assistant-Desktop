[CmdletBinding(DefaultParameterSetName = 'Standard')]
param(
    [Parameter(Mandatory)][string] $App,
    [Parameter(Mandatory)][string] $Output,
    [Parameter(ParameterSetName = 'Stress')][switch] $Stress,
    [Parameter(ParameterSetName = 'Soak')][switch] $Soak
)

$ErrorActionPreference = 'Stop'
$appPath = (Resolve-Path -LiteralPath $App).Path
$outputPath = [IO.Path]::GetFullPath($Output)
$null = New-Item -ItemType Directory -Path $outputPath -Force
if (Get-ChildItem -LiteralPath $outputPath -Force | Select-Object -First 1) {
    throw 'Choose a new or empty output directory for ClassIsland verification.'
}
$name = Split-Path -Leaf $appPath
$dumpKey = "HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\$name"
$createdDumpKey = $false
$startedAt = Get-Date
$process = $null

try {
    if ($env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and !(Test-Path -LiteralPath $dumpKey)) {
        try {
            $null = New-Item -Path $dumpKey -Force
            $createdDumpKey = $true
            $null = New-ItemProperty -LiteralPath $dumpKey -Name DumpFolder -PropertyType ExpandString -Value $outputPath
            $null = New-ItemProperty -LiteralPath $dumpKey -Name DumpType -PropertyType DWord -Value 1
            $null = New-ItemProperty -LiteralPath $dumpKey -Name DumpCount -PropertyType DWord -Value 2
        } catch {
            Write-Warning "Could not enable ClassIsland crash dumps. $_"
        }
    }
    $mode = '--verify-classisland'
    $timeout = 180000
    if ($Soak) {
        $mode = '--verify-classisland-soak'
        $timeout = 600000
    } elseif ($Stress) {
        $mode = '--verify-classisland-stress'
        $timeout = 300000
    }
    $process = Start-Process -FilePath $appPath -ArgumentList @($mode, "`"$outputPath`"") -PassThru
    if (!$process.WaitForExit($timeout)) {
        if (!$process.HasExited) {
            $process.Kill($true)
            [void]$process.WaitForExit(10000)
        }
        throw "ClassIsland verification timed out (PID $($process.Id))."
    }
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath (Join-Path $outputPath 'result.txt'))) {
        throw ('ClassIsland verification failed (PID {0}, exit code 0x{1:X8}).' -f $process.Id, $process.ExitCode)
    }
    # The process may return success even if an async weather callback ran after host disposal.
    foreach ($log in Get-ChildItem -LiteralPath $outputPath -Recurse -File -Filter '*.log') {
        $content = Get-Content -LiteralPath $log.FullName -Raw
        if ($content -match 'System\.ObjectDisposedException:[^\r\n]*(?:\r?\n[^\r\n]*){0,10}ClassIsland\.Services\.WeatherService\.') {
            throw "Weather service accessed a disposed dependency. See $($log.Name)."
        }
    }
    Get-Content -LiteralPath (Join-Path $outputPath 'result.txt')
} catch {
    $events = Get-WinEvent -FilterHashtable @{
        LogName = 'Application'
        Id = 1000, 1001
        StartTime = $startedAt
    } -ErrorAction SilentlyContinue | Where-Object { $_.Message -like "*$name*" }
    if ($events) {
        $events | Format-List TimeCreated, Id, ProviderName, Message |
            Out-File -LiteralPath (Join-Path $outputPath 'windows-crash.log')
    }
    throw
} finally {
    if ($null -ne $process) { $process.Dispose() }
    if ($createdDumpKey) { Remove-Item -LiteralPath $dumpKey -Force }
    Get-ChildItem -LiteralPath $outputPath -Recurse -File -Filter '*.log' |
        ForEach-Object { Get-Content -LiteralPath $_.FullName -Tail 100 }
    foreach ($file in 'failure.txt', 'lifecycle-resources.csv') {
        $path = Join-Path $outputPath $file
        if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path }
    }
}
