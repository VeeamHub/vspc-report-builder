# Creates a self-signed code-signing certificate and exports it to .\sign.p12 for build.bat.
# Run it once and sign every release with the same certificate: the catalog lists the certificate's
# fingerprint, so a new certificate needs a catalog change.
# For testing only; sign production plugins with a certificate from a trusted CA.
#
# Usage: .\create_sign_certificate.ps1 [-Password <SecureString>] [-Path <file>]
#   The password can also come from the CERT_PASSWORD environment variable; without either, the script
#   asks for it. It is never stored in this script.
param(
    [SecureString]$Password,
    [string]$Path = ".\sign.p12"
)

$ErrorActionPreference = "Stop"

if (Test-Path -LiteralPath $Path) {
    Write-Error (("'{0}' already exists; the signing certificate is created only once. Keep using it. " +
                  "To replace it on purpose, move it away first and list the new fingerprint in the catalog.") -f $Path)
    exit 1
}

function ConvertTo-PlainText([SecureString]$Value) {
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

if (-not $Password) {
    if ($env:CERT_PASSWORD) {
        $Password = ConvertTo-SecureString -String $env:CERT_PASSWORD -AsPlainText -Force
    }
    else {
        $Password = Read-Host "Password for the new certificate" -AsSecureString
        $confirm = Read-Host "Repeat the password" -AsSecureString
        if ((ConvertTo-PlainText $Password) -cne (ConvertTo-PlainText $confirm)) {
            Write-Error "The passwords don't match."
            exit 1
        }
    }
}
$plain = ConvertTo-PlainText $Password
if ($plain.Length -lt 12 -or $plain -ceq "CertificatePassword123") {
    Write-Error "Choose a password of at least 12 characters (and not the old default)."
    exit 1
}
$plain = $null

# Create a self-signed certificate
$cert = New-SelfSignedCertificate -Subject "CN=Chris Arceneaux, OU=Veeam Community Plugins" `
                                  -FriendlyName "Veeam Community Plugins" `
                                  -Type CodeSigning `
                                  -KeyUsage DigitalSignature `
                                  -KeyLength 2048 `
                                  -KeyAlgorithm RSA `
                                  -HashAlgorithm SHA256 `
                                  -Provider "Microsoft Enhanced RSA and AES Cryptographic Provider" `
                                  -CertStoreLocation "Cert:\CurrentUser\My"

try {
    Export-PfxCertificate -Cert $cert -FilePath $Path -Password $Password | Out-Null
}
finally {
    # Remove the certificate from the store after export: the .p12 file is the only copy.
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store("My", "CurrentUser")
    $store.Open("ReadWrite")
    $store.Remove($cert)
    $store.Close()
}

$sha256 = [System.Security.Cryptography.SHA256]::Create()
$fingerprint = -join ($sha256.ComputeHash($cert.RawData) | ForEach-Object { $_.ToString("X2") })
Write-Host "Certificate has been created: $Path"
Write-Host "SHA-256 fingerprint (for the catalog's signingCertificates): $fingerprint"
