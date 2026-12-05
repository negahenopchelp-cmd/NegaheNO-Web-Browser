param(
    [switch]$RequireSigning
)

$ErrorActionPreference = "Stop"

$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$projectFile = Join-Path $projectRoot "NegaheNO.WebBrowser.csproj"
$projectXml = [xml](Get-Content -LiteralPath $projectFile -Raw)
$appVersion = [string]$projectXml.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($appVersion)) {
    throw "The application version is missing from the project file."
}

$distFolder = Join-Path $projectRoot "dist"
$publishFolder = Join-Path $distFolder "publish"
$runtimeInstaller = Join-Path $distFolder "MicrosoftEdgeWebView2Setup.exe"
$signingPfx = $env:WINDOWS_SIGNING_PFX
$signingPassword = $env:WINDOWS_SIGNING_PASSWORD
$signingEnabled = -not [string]::IsNullOrWhiteSpace($signingPfx) `
    -or -not [string]::IsNullOrWhiteSpace($signingPassword)
$innoCompiler = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue

if ($RequireSigning -and (-not $signingPfx -or -not $signingPassword)) {
    throw "Release builds require WINDOWS_SIGNING_PFX and WINDOWS_SIGNING_PASSWORD."
}
if ($signingEnabled -and (-not $signingPfx -or -not $signingPassword)) {
    throw "Set both WINDOWS_SIGNING_PFX and WINDOWS_SIGNING_PASSWORD, or neither."
}
if ($signingEnabled -and -not (Test-Path -LiteralPath $signingPfx -PathType Leaf)) {
    throw "The signing certificate file was not found."
}

function Sign-Artifact([string]$filePath) {
    $signtool = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($signtool) {
        $signtoolPath = $signtool.Source
    } else {
        $windowsKitsBin = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
        $signtoolPath = Get-ChildItem -Path $windowsKitsBin -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "\\x64\\signtool\.exe$" } |
            Sort-Object -Property FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $signtoolPath) {
        throw "SignTool was not found. Install the Windows SDK on the build machine."
    }

    & $signtoolPath sign /f $signingPfx /p $signingPassword /fd SHA256 `
        /tr "http://timestamp.digicert.com" /td SHA256 $filePath
    if ($LASTEXITCODE -ne 0) {
        throw "SignTool failed to sign $([IO.Path]::GetFileName($filePath))."
    }

    & $signtoolPath verify /pa $filePath | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "The signature could not be verified for $([IO.Path]::GetFileName($filePath))."
    }
}

if (-not $innoCompiler) {
    $knownCompiler = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
    if (Test-Path $knownCompiler) {
        $innoCompiler = [pscustomobject]@{ Source = $knownCompiler }
    } else {
        throw "Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php, then run this script again."
    }
}

New-Item -ItemType Directory -Force -Path $distFolder | Out-Null
dotnet publish (Join-Path $projectRoot "NegaheNO.WebBrowser.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    --output $publishFolder
if ($LASTEXITCODE -ne 0) {
    throw "The self-contained Windows publish failed."
}

$publishedApp = Join-Path $publishFolder "NegaheNO.WebBrowser.exe"
if ($signingEnabled) {
    Sign-Artifact $publishedApp
}

if (-not (Test-Path $runtimeInstaller)) {
    $uri = "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
    Invoke-WebRequest -Uri $uri -OutFile $runtimeInstaller
}

$signature = Get-AuthenticodeSignature -FilePath $runtimeInstaller
if ($signature.Status -ne "Valid" -or $signature.SignerCertificate.Subject -notmatch "Microsoft Corporation") {
    throw "The WebView2 Runtime bootstrapper does not have a valid Microsoft signature."
}

$scriptFile = Join-Path $PSScriptRoot "NegaheNO.WebBrowser.iss"
& $innoCompiler.Source "/DAppVersion=$appVersion" $scriptFile
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup failed to build the installer."
}

$installer = Join-Path $distFolder "NegaheNO-WebBrowser-Setup-$appVersion.exe"
if (-not (Test-Path $installer)) {
    throw "Installer output was not created: $installer"
}

if ($signingEnabled) {
    Sign-Artifact $installer
    $signature = Get-AuthenticodeSignature -FilePath $installer
    if ($signature.Status -ne "Valid") {
        throw "The generated installer signature is not valid."
    }
} elseif ($RequireSigning) {
    throw "The release installer was not signed."
} else {
    Write-Warning "No code-signing certificate was configured; the installer is unsigned."
}

Write-Output "Windows installer created: $installer"
