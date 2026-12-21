# Run on the VSPC server (elevated PowerShell). Read-only: finds the certificate VSPC 9.4 issues to a plugin package,
# which the plugin must present to the plugin registry. Starts, stops and changes nothing; no key material is printed.
# The output is also saved to report-builder-plugin-certificate.txt on the desktop.
param(
    [string]$PluginId = "a1022f7c296c4a2d8a17835022125846",
    [string]$PackageName = "reportbuilder",
    [string]$PluginName = "Report Builder",
    [int]$Hours = 6
)

$out = Join-Path ([Environment]::GetFolderPath("Desktop")) "report-builder-plugin-certificate.txt"
Start-Transcript -Path $out -Force | Out-Null
$since = (Get-Date).AddHours(-$Hours)
$vac = Join-Path $env:ProgramData "Veeam\Veeam Availability Console"

function Describe($c) {
    "{0} | issuer {1} | thumbprint {2} | private key: {3} | {4:yyyy-MM-dd} to {5:yyyy-MM-dd}{6}" -f $c.Subject, $c.Issuer, $c.Thumbprint,
        $(if ($c.HasPrivateKey) { "yes" } else { "no" }), $c.NotBefore, $c.NotAfter, $(if ($c.FriendlyName) { " | friendly name '$($c.FriendlyName)'" } else { "" })
}

Write-Host "=== 1. Report Builder's last start: data root and the certificate it presented ==="
$log = Get-ChildItem (Join-Path $env:ProgramData "VeeamReportBuilder\Logs") -Filter *.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if ($log) {
    $lines = Get-Content $log.FullName
    $start = ($lines | Select-String "Plugin registry address" | Select-Object -Last 1).LineNumber
    if ($start) {
        $lines[($start - 1)..([Math]::Min($lines.Count - 1, $start + 60))] |
            Select-String "VSPC certificates|VSPC TLS|Successfully registered|StatusCode=|Detail=" | Select-Object -First 40 | ForEach-Object { $_.Line }
    }
}

Write-Host "`n=== 2. Certificates in LocalMachine stores that look issued to plugins ==="
Get-ChildItem Cert:\LocalMachine -ErrorAction SilentlyContinue | ForEach-Object {
    $store = $_.Name
    Get-ChildItem "Cert:\LocalMachine\$store" -ErrorAction SilentlyContinue | Where-Object {
        "$($_.Subject) $($_.Issuer) $($_.FriendlyName)" -match "VSPC Plugin|$PluginId|$PackageName|$([regex]::Escape($PluginName))|plugin"
    } | ForEach-Object { "  LocalMachine\{0}: {1}" -f $store, (Describe $_) }
}

Write-Host "`n=== 3. Certificate-like files for this plugin (deploy folder, data root, PluginLibrary) ==="
$roots = @(
    (Join-Path $vac "PluginLibrary\deploy\$PackageName"),
    (Join-Path $vac "Plugins\$PluginName"),
    (Join-Path $vac "PluginLibrary"),
    (Join-Path $env:ProgramFiles "Veeam\Availability Console\ApplicationServer\Services\PluginLibrary")
) | Where-Object { Test-Path $_ }
$certFiles = foreach ($root in $roots) {
    Get-ChildItem $root -Recurse -File -Include *.pfx, *.p12, *.pem, *.crt, *.cer, *.der, *.key -ErrorAction SilentlyContinue
}
$certFiles | Sort-Object FullName -Unique | ForEach-Object {
    "  {0:yyyy-MM-dd HH:mm} {1,8} {2}" -f $_.LastWriteTime, $_.Length, $_.FullName
    if ($_.Extension -in ".crt", ".cer", ".der", ".pem") {
        try { "      " + (Describe (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($_.FullName))) } catch { "      (not a readable public certificate)" }
    }
}
Write-Host "`nAll files in the data root (outside logs):"
$dataRoot = Join-Path $vac "Plugins\$PluginName"
Get-ChildItem $dataRoot -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch "\\logs\\" } |
    ForEach-Object { "  {0:yyyy-MM-dd HH:mm} {1,8} {2}" -f $_.LastWriteTime, $_.Length, $_.FullName.Substring($dataRoot.Length) }
Write-Host "`nOther plugins' data roots (for comparison):"
Get-ChildItem (Join-Path $vac "Plugins") -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $files = Get-ChildItem $_.FullName -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch "\\logs\\" }
    "  {0}: {1}" -f $_.Name, (($files | ForEach-Object { "$($_.Name) ($($_.Length))" }) -join ", ")
}

Write-Host "`n=== 4. VSPC log lines about issuing or checking plugin certificates (last $Hours hours) ==="
Get-ChildItem (Join-Path $vac "Log") -Recurse -Filter *.log -ErrorAction SilentlyContinue |
    Where-Object { $_.LastWriteTime -gt $since -and $_.FullName -notmatch "\\UI\\|WebUI" } |
    ForEach-Object {
        Select-String -LiteralPath $_.FullName -Pattern "issue|certificate|authenticatePlugin|refused|not the one|thumbprint" -ErrorAction SilentlyContinue |
            Where-Object { $_.Line -match "$PluginId|$PackageName|$([regex]::Escape($PluginName))|PluginControl|PluginCertificate|plugin certificate|issued" }
    } |
    Where-Object { $_.Line -notmatch "ConnectHelper|SslStream|HttpConnectionPool|\s+at System\." } |
    Select-Object -Last 30 | ForEach-Object { "  $($_.Filename):$($_.LineNumber): $($_.Line.Trim())" }

Stop-Transcript | Out-Null
Write-Host "`nSaved to $out"
