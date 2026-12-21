@rem Builds the UI and Service, then packs and signs the plugin .nupkg.
@rem
@rem Usage: build.bat [--password <password>]
@rem   Signs with CERT_PATH (default: sign.p12). The certificate's password comes from --password or the
@rem   CERT_PASSWORD environment variable; without either, the script asks for it. If the default sign.p12
@rem   doesn't exist yet, it is created once with create_sign_certificate.ps1 and reused by every later build.

@rem Keep the password and other variables out of the calling console.
setlocal

if /i "%~1"=="-p" set "CERT_PASSWORD=%~2"
if /i "%~1"=="--password" set "CERT_PASSWORD=%~2"

@rem Settle the certificate before the long build, so a missing file or wrong password fails at once.
if not "%CERT_PATH%"=="" if not exist "%CERT_PATH%" (
    echo Certificate file "%CERT_PATH%" ^(from CERT_PATH^) not found.
    exit /b 1
)
if "%CERT_PATH%"=="" set "CERT_PATH=sign.p12"

if exist "%CERT_PATH%" goto have_certificate
echo No signing certificate yet: creating %CERT_PATH% once. Every later build reuses it.
if "%CERT_PASSWORD%"=="" call :read_password "Password for the new certificate" CERT_PASSWORD
if "%CERT_PASSWORD%"=="" exit /b 1
call :read_password "Repeat the password" CERT_CONFIRM
if not "%CERT_PASSWORD%"=="%CERT_CONFIRM%" (
    echo The passwords don't match.
    exit /b 1
)
set "CERT_CONFIRM="
@rem create_sign_certificate.ps1 reads the password from CERT_PASSWORD.
powershell -NoProfile -ExecutionPolicy Bypass -File .\create_sign_certificate.ps1 -Path "%CERT_PATH%" || exit /b 1
goto check_password

:have_certificate
if "%CERT_PASSWORD%"=="" call :read_password "Password for %CERT_PATH%" CERT_PASSWORD

:check_password
powershell -NoProfile -Command "try { [void][Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path $env:CERT_PATH).Path, $env:CERT_PASSWORD) } catch { exit 1 }"
if errorlevel 1 (
    echo The password doesn't open "%CERT_PATH%".
    exit /b 1
)

if exist .\src\Service\bin\ rmdir /s /q .\src\Service\bin\
for %%D in (ui-layout-config ui-content ui-script service agent) do if exist .\content\any\any\%%D\ rmdir /s /q .\content\any\any\%%D\

cd .\src\UI\
call npm install || exit /b 1
call npm run build:production || exit /b 1
cd ..\..

xcopy .\src\UI\build\ .\content\any\any\ /S /E /Y /I

SET CONFIGURATION=Release
dotnet publish .\src\Service\ReportBuilder.Service.csproj -c:%CONFIGURATION% -p:PublishProfile=FolderProfile || exit /b 1

xcopy .\src\Service\bin\publish\ .\content\any\any\service\ /S /E /Y /I

if not exist ".\build" mkdir .\build
dotnet pack .\src\Service\ReportBuilder.Service.csproj --output ".\build" --no-build --no-dependencies --no-restore || exit /b 1

@rem dotnet nuget sign only takes the password as an argument.
dotnet nuget sign .\build\*.nupkg --certificate-path "%CERT_PATH%" --certificate-password "%CERT_PASSWORD%" --timestamper http://timestamp.digicert.com --verbosity detailed
exit /b %errorlevel%

@rem Asks for a password without showing it (the prompt goes to stderr, so only the password is captured),
@rem and stores it in the variable named by %2.
:read_password
for /f "usebackq delims=" %%P in (`powershell -NoProfile -Command "[Console]::Error.Write('%~1: '); $p = ''; while (($k = [Console]::ReadKey($true)).Key -ne 'Enter') { if ($k.Key -eq 'Backspace') { if ($p.Length) { $p = $p.Substring(0, $p.Length - 1) } } else { $p += $k.KeyChar } }; [Console]::Error.WriteLine(); $p"`) do set "%~2=%%P"
exit /b 0
