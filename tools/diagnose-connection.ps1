# Run on the VSPC server (elevated PowerShell). Read-only: collects why VSPC shows plugins as "Disconnected".
# Starts, stops and changes nothing. The output is also saved to report-builder-connection.txt on the desktop.
param(
    [string]$PluginId = "a1022f7c296c4a2d8a17835022125846",
    [int]$ServicePort = 33261,
    [int]$RegistryPort = 5017,
    [int]$Hours = 24
)

$out = Join-Path ([Environment]::GetFolderPath("Desktop")) "report-builder-connection.txt"
Start-Transcript -Path $out -Force | Out-Null
$since = (Get-Date).AddHours(-$Hours)

Write-Host "=== 1. VSPC version ==="
Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*", "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*" -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -match "Service Provider Console|Availability Console" } |
    Select-Object DisplayName, DisplayVersion | Format-Table -AutoSize | Out-String -Width 200

Write-Host "=== 2. Installed .NET runtimes (plugins built from the template need Microsoft.AspNetCore.App 8.x) ==="
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) { & $dotnet.Source --list-runtimes } else { Write-Host "dotnet is not on PATH" }
foreach ($fx in "Microsoft.AspNetCore.App", "Microsoft.NETCore.App") {
    $key = "HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\$fx"
    $versions = (Get-Item $key -ErrorAction SilentlyContinue).Property
    Write-Host ("{0} (registry): {1}" -f $fx, $(if ($versions) { $versions -join ", " } else { "none" }))
}

Write-Host "`n=== 3. Plugin service executables on disk ==="
$roots = @((Join-Path $env:ProgramData "Veeam"), (Join-Path $env:ProgramFiles "Veeam")) | Where-Object { Test-Path $_ }
$exes = foreach ($root in $roots) { Get-ChildItem $root -Recurse -Filter "*.Service.exe" -ErrorAction SilentlyContinue }
$exes | Where-Object { $_.FullName -match "plugin" -or $_.Name -eq "ReportBuilder.Service.exe" } |
    Select-Object LastWriteTime, Length, FullName | Format-Table -AutoSize | Out-String -Width 300

Write-Host "=== 4. Running plugin service processes ==="
$procs = Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -match "plugin" -or $_.Name -eq "ReportBuilder.Service.exe" }
if ($procs) {
    $procs | Select-Object ProcessId, Name, CreationDate, ExecutablePath, CommandLine | Format-List | Out-String -Width 300
} else {
    Write-Host "No plugin service process is running."
}

Write-Host "=== 5. Listening ports: plugin service ($ServicePort), plugin registry ($RegistryPort), and all Veeam processes ==="
$listen = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue
$names = @{}
Get-Process | ForEach-Object { $names[$_.Id] = $_.ProcessName }
$listen | Where-Object { $_.LocalPort -in $ServicePort, $RegistryPort -or $names[[int]$_.OwningProcess] -match "Veeam|Plugin|ReportBuilder" } |
    Sort-Object LocalPort -Unique |
    Select-Object LocalAddress, LocalPort, OwningProcess, @{ n = "Process"; e = { $names[[int]$_.OwningProcess] } } |
    Format-Table -AutoSize | Out-String -Width 200
Write-Host ("Port {0} (registry) reachable: {1}" -f $RegistryPort, (Test-NetConnection localhost -Port $RegistryPort -WarningAction SilentlyContinue).TcpTestSucceeded)
Write-Host ("Port {0} (Report Builder) reachable: {1}" -f $ServicePort, (Test-NetConnection localhost -Port $ServicePort -WarningAction SilentlyContinue).TcpTestSucceeded)

Write-Host "`n=== 6. Application event log: .NET start-up failures and crashes (last $Hours hours) ==="
Get-WinEvent -FilterHashtable @{ LogName = "Application"; StartTime = $since; ProviderName = ".NET Runtime", "Application Error" } -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match "Service\.exe|ReportBuilder|plugin" } |
    Select-Object -First 8 |
    ForEach-Object { "`n--- {0} {1} (ID {2})" -f $_.TimeCreated, $_.ProviderName, $_.Id; ($_.Message -split "`n" | Select-Object -First 15) -join "`n" }

Write-Host "`n=== 7. Report Builder service log (most recent file, last 80 lines) ==="
$rbLogs = Join-Path $env:ProgramData "VeeamReportBuilder\Logs"
$latest = Get-ChildItem $rbLogs -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($latest) { Write-Host "--- $($latest.FullName) ($($latest.LastWriteTime))"; Get-Content $latest.FullName -Tail 80 } else { Write-Host "No log files in $rbLogs" }

Write-Host "`n=== 8. VSPC server log entries about plugins (last $Hours hours) ==="
$logRoot = Join-Path $env:ProgramData "Veeam\Veeam Availability Console\Log"
Get-ChildItem $logRoot -Recurse -Filter *.log -ErrorAction SilentlyContinue |
    Where-Object { $_.LastWriteTime -gt $since -and $_.FullName -notmatch "\\UI\\|WebUI" } |
    ForEach-Object {
        Select-String -LiteralPath $_.FullName -Pattern "$PluginId|ReportBuilder|PluginRegistry|PluginLibrary|Disconnected|plugin.*(register|connect|health|start|fail)" -Context 2, 8 -ErrorAction SilentlyContinue
    } |
    Select-Object -Last 15 |
    ForEach-Object { "`n--- $($_.Path):$($_.LineNumber)"; $_.Context.PreContext; $_.Line; $_.Context.PostContext }

Stop-Transcript | Out-Null
Write-Host "`nSaved to $out"
