# Run on the VSPC server (elevated PowerShell). Read-only: finds out how VSPC 9.4 expects plugins to trust the TLS
# certificate of its plugin registry (gRPC, port 5017). Starts, stops and changes nothing; no secrets are printed.
# The output is also saved to report-builder-registry-tls.txt on the desktop.
param([int]$RegistryPort = 5017)

$out = Join-Path ([Environment]::GetFolderPath("Desktop")) "report-builder-registry-tls.txt"
Start-Transcript -Path $out -Force | Out-Null

Write-Host "=== 1. Certificate served by the plugin registry on 127.0.0.1:$RegistryPort ==="
$script:cert = $null; $script:chainInfo = @()
try {
    $tcp = New-Object System.Net.Sockets.TcpClient("127.0.0.1", $RegistryPort)
    $callback = [System.Net.Security.RemoteCertificateValidationCallback] {
        param($s, $c, $chain, $errors)
        $script:cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($c)
        $script:sslErrors = $errors
        $script:chainInfo = $chain.ChainElements | ForEach-Object { "{0} | thumbprint {1}" -f $_.Certificate.Subject, $_.Certificate.Thumbprint }
        $script:chainStatus = ($chain.ChainStatus | ForEach-Object { $_.Status }) -join ", "
        return $true  # only to read the certificate; nothing is sent
    }
    $ssl = New-Object System.Net.Security.SslStream($tcp.GetStream(), $false, $callback)
    $ssl.AuthenticateAsClient("localhost")
    $ssl.Dispose(); $tcp.Dispose()
} catch { Write-Host "TLS handshake failed: $($_.Exception.Message)" }
if ($script:cert) {
    Write-Host "Subject:    $($script:cert.Subject)"
    Write-Host "Issuer:     $($script:cert.Issuer)"
    Write-Host "Thumbprint: $($script:cert.Thumbprint)  (SHA-1)"
    Write-Host "Valid:      $($script:cert.NotBefore) to $($script:cert.NotAfter)"
    $san = $script:cert.Extensions | Where-Object { $_.Oid.Value -eq "2.5.29.17" }
    if ($san) { Write-Host "SAN:        $($san.Format($false))" }
    Write-Host "SSL errors: $($script:sslErrors)"
    Write-Host "Chain status: $($script:chainStatus)"
    Write-Host "Chain:"; $script:chainInfo | ForEach-Object { Write-Host "  $_" }

    Write-Host "`nLocalMachine stores that hold this certificate or its issuer:"
    $issuerThumbs = @()
    Get-ChildItem Cert:\LocalMachine -ErrorAction SilentlyContinue | ForEach-Object {
        $store = $_.Name
        Get-ChildItem "Cert:\LocalMachine\$store" -ErrorAction SilentlyContinue | Where-Object {
            $_.Thumbprint -eq $script:cert.Thumbprint -or $_.Subject -eq $script:cert.Issuer
        } | ForEach-Object { "  {0}: {1} ({2}){3}" -f $store, $_.Subject, $_.Thumbprint, $(if ($_.HasPrivateKey) { " [has private key]" } else { "" }) }
    }
}

Write-Host "`n=== 2. Environment variable names in VSPC's PluginManager (what VSPC can pass to plugins) ==="
$pmDir = Join-Path $env:ProgramFiles "Veeam\Availability Console\ApplicationServer\Services\PluginLibrary"
$names = New-Object System.Collections.Generic.SortedSet[string]
Get-ChildItem $pmDir -Recurse -Include *.dll, *.exe -ErrorAction SilentlyContinue | Where-Object { $_.Name -match "Veeam" } | ForEach-Object {
    $bytes = [IO.File]::ReadAllBytes($_.FullName)
    foreach ($text in [Text.Encoding]::Unicode.GetString($bytes), [Text.Encoding]::ASCII.GetString($bytes)) {
        foreach ($m in [regex]::Matches($text, "\b(GRPC|PLUGIN|VSPC|VAC)_[A-Z0-9_]{3,}\b")) { [void]$names.Add($m.Value) }
    }
}
$names | ForEach-Object { Write-Host "  $_" }

Write-Host "`n=== 3. PluginManager configuration: TLS, certificate and endpoint settings ==="
Get-ChildItem $pmDir -Recurse -Include *.json, *.config -ErrorAction SilentlyContinue | ForEach-Object {
    Select-String -LiteralPath $_.FullName -Pattern "Certificate|Thumbprint|Https|Kestrel|Endpoint|$RegistryPort|GRPC_|Tls" -ErrorAction SilentlyContinue |
        ForEach-Object { "  {0}:{1}: {2}" -f $_.Filename, $_.LineNumber, ($_.Line.Trim() -replace '("?(Password|Secret|Key)"?\s*[:=]\s*)"[^"]*"', '$1"***"') }
}

Write-Host "`n=== 4. How Veeam Intelligence (a VSPC plugin that still connects) reaches the registry ==="
$vi = Get-ChildItem (Join-Path $env:ProgramData "Veeam\Veeam Availability Console\PluginLibrary\deploy") -Directory -Filter "veeam.intelligence*" -ErrorAction SilentlyContinue |
    Get-ChildItem -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($vi) {
    Write-Host "--- $($vi.FullName)"
    Get-ChildItem $vi.FullName -Recurse -Include *.json, *.config -ErrorAction SilentlyContinue | ForEach-Object {
        Select-String -LiteralPath $_.FullName -Pattern "Certificate|Thumbprint|Tls|Ssl|GRPC_|Registry|5017" -ErrorAction SilentlyContinue |
            ForEach-Object { "  {0}:{1}: {2}" -f $_.Filename, $_.LineNumber, $_.Line.Trim() }
    }
    $viNames = New-Object System.Collections.Generic.SortedSet[string]
    Get-ChildItem $vi.FullName -Recurse -Include *.dll, *.exe -ErrorAction SilentlyContinue | Where-Object { $_.Name -match "Veeam" } | ForEach-Object {
        $text = [Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes($_.FullName))
        foreach ($m in [regex]::Matches($text, "\b(GRPC|PLUGIN|VSPC|VAC)_[A-Z0-9_]{3,}\b")) { [void]$viNames.Add($m.Value) }
    }
    Write-Host "  Environment variable names in its binaries:"; $viNames | ForEach-Object { Write-Host "    $_" }
}
$viLog = Get-ChildItem (Join-Path $env:ProgramData "Veeam\Veeam Availability Console\Log\Veeam Intelligence") -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($viLog) {
    Write-Host "  Log lines about the registry or TLS ($($viLog.Name)):"
    Select-String -LiteralPath $viLog.FullName -Pattern "regist|certificate|tls|ssl|5017|grpc" -ErrorAction SilentlyContinue |
        Select-Object -Last 10 | ForEach-Object { "    $($_.Line.Trim())" }
}

Write-Host "`n=== 5. PluginManager log lines about plugin registration and TLS (last 200 matches) ==="
$logRoot = Join-Path $env:ProgramData "Veeam\Veeam Availability Console\Log"
Get-ChildItem $logRoot -Recurse -Filter *.log -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "PluginLibrary|PluginManager" -and $_.LastWriteTime -gt (Get-Date).AddDays(-1) } |
    ForEach-Object { Select-String -LiteralPath $_.FullName -Pattern "regist|certificate|tls|ssl|handshake|a1022f7c296c4a2d8a17835022125846|reportbuilder" -ErrorAction SilentlyContinue } |
    Select-Object -Last 40 | ForEach-Object { "  $($_.Filename):$($_.LineNumber): $($_.Line.Trim())" }

Stop-Transcript | Out-Null
Write-Host "`nSaved to $out"
