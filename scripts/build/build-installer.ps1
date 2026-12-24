<#
.SYNOPSIS
    Compila la soluzione (senza eseguire i test: vedi tests\scripts\Run-Tests.ps1), prepara il pacchetto di distribuzione, firma i binari e genera l'installer NSIS.
.DESCRIPTION
    Conforme alle specifiche di distribuzione OnlyWorkspace (docs/admin/installazione.md).
#>

[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDirectory = '',
    # Community builds: skip every signing step and the certificate checks. The setup is then NOT signed and Windows shows an unknown publisher.
    [switch]$Unsigned
)

$ErrorActionPreference = "Stop"

function Assert-SignedFile([string]$Path, [string]$Thumbprint) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint) {
        throw "Firma non valida o certificato inatteso: $Path (stato: $($signature.Status))."
    }
}

$repoRoot = (Resolve-Path "$PSScriptRoot\..\..").Path
$sourceRevision = $null
$sourceDirty = $null
if ((Test-Path -LiteralPath (Join-Path $repoRoot '.git')) -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $sourceRevision = & git -C $repoRoot rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Impossibile identificare il commit del pacchetto.' }
    $sourceChanges = & git -C $repoRoot status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0) { throw 'Impossibile verificare lo stato del checkout.' }
    $sourceDirty = [bool]$sourceChanges
}
. (Join-Path $PSScriptRoot 'build-paths.ps1')
$outlookPaths = Get-OnlyWorkspaceBuildPaths -RepositoryRoot $repoRoot -Configuration $Configuration
# One fixed package folder, always the same: the build stages in a sibling folder and replaces it only after the installer is built and signed.
$customOutput = [bool]$OutputDirectory
if (!$customOutput) {
    $packageParent = if ($outlookPaths.ArtifactsPath) { Join-Path $outlookPaths.ArtifactsPath 'package' } else { Join-Path $repoRoot 'dist' }
    $finalDirectory = [IO.Path]::GetFullPath((Join-Path $packageParent 'package'))
    $OutputDirectory = $finalDirectory + '.staging'
    if (Test-Path -LiteralPath $OutputDirectory) { Remove-Item -LiteralPath $OutputDirectory -Recurse -Force }
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($customOutput -and (Test-Path -LiteralPath $OutputDirectory)) { throw "La cartella del pacchetto esiste già: $OutputDirectory. Usare una destinazione nuova o omettere -OutputDirectory." }
$publishDir = Join-Path $OutputDirectory 'publish'
$distDir = Join-Path $OutputDirectory 'dist'
$certsDir = Join-Path $repoRoot "certs"
$nsisExe = "C:\Program Files (x86)\NSIS\makensis.exe"

# Gli script di firma leggono la password del PFX da questa variabile: meglio fermarsi prima di compilare.
if (!$Unsigned -and [string]::IsNullOrWhiteSpace($env:ONLYAPPS_PFX_PASSWORD)) {
    throw "Variabile d'ambiente ONLYAPPS_PFX_PASSWORD non impostata (password di certs\OnlyApps.pfx)."
}

if (!(Test-Path $nsisExe)) {
    throw "NSIS non trovato in $nsisExe. Verificare l'installazione di NSIS 3.13."
}

Write-Host "==> 1. Compilazione soluzione ($Configuration)..." -ForegroundColor Cyan
& dotnet build "$repoRoot\OnlyWorkspace.sln" -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Compilazione fallita con codice $LASTEXITCODE" }

Write-Host "==> 2. Preparazione cartella publish..." -ForegroundColor Cyan
# Staging is rebuilt from scratch on every run; a failed run leaves the previous package untouched.
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
if (!(Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir -Force | Out-Null
}

# Copia file Outlook Add-in
$outlookBin = Get-OnlyWorkspaceOutputDirectory -RepositoryRoot $repoRoot -Configuration $Configuration
Copy-Item -Path "$outlookBin\*" -Destination $publishDir -Recurse -Force
# Fuori dal pacchetto: simboli di debug e loader WebView2 ARM64 (TaskPaneControl usa solo win-x64/win-x86)
Remove-Item -Path "$publishDir\*.pdb" -Force
Remove-Item -Path "$publishDir\runtimes\win-arm64" -Recurse -Force -ErrorAction SilentlyContinue

# Copia ConfigTool (versione net48 per ambiente Windows client)
$configToolBin = Get-OnlyWorkspaceOutputDirectory -RepositoryRoot $repoRoot -Configuration $Configuration -Project OnlyWorkspace.ConfigTool
Copy-Item -Path "$configToolBin\OnlyWorkspace.ConfigTool.exe*" -Destination $publishDir -Force

# Copia estrattore allegati in sottocartella (dipendenze isolate da quelle dell'add-in)
$extractorBin = Get-OnlyWorkspaceOutputDirectory -RepositoryRoot $repoRoot -Configuration $Configuration -Project OnlyWorkspace.AttachmentExtractor
$extractorDest = Join-Path $publishDir "extractor"
New-Item -ItemType Directory -Path $extractorDest -Force | Out-Null
Copy-Item -Path "$extractorBin\*" -Destination $extractorDest -Exclude "*.pdb" -Force

# Copia il riconoscitore locale (secondo strato NER, #247) in sottocartella; il modello non è nel pacchetto finché la licenza dei dati non è decisa (#245, #246)
$recognizerBin = Get-OnlyWorkspaceOutputDirectory -RepositoryRoot $repoRoot -Configuration $Configuration -Project OnlyWorkspace.PiiRecognizer
$recognizerDest = Join-Path $publishDir "recognizer"
New-Item -ItemType Directory -Path $recognizerDest -Force | Out-Null
# Import libraries (*.lib, about 22 MB of onnxruntime) are build-time only: the setup carries the DLLs.
Copy-Item -Path "$recognizerBin\*" -Destination $recognizerDest -Exclude "*.pdb", "*.lib" -Force

# Copia avvisi licenze di terze parti
# No-PIA is verified on every distributed managed assembly before removing stale interop DLLs.
# Read PE metadata without loading .NET Framework assemblies into the packaging process.
foreach ($managedBinary in Get-ChildItem -LiteralPath $publishDir -Recurse -File | Where-Object { $_.Extension -in '.dll','.exe' -and $_.Name -notin 'Microsoft.Office.Interop.Outlook.dll','Microsoft.Office.Interop.Word.dll' }) {
    $peStream = [IO.File]::OpenRead($managedBinary.FullName)
    $peReader = $null
    try {
        $peReader = [Reflection.PortableExecutable.PEReader]::new($peStream)
        if (!$peReader.HasMetadata) { continue }
        $metadataReader = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($peReader)
        foreach ($assemblyHandle in $metadataReader.AssemblyReferences) {
            $assemblyReference = $metadataReader.GetString($metadataReader.GetAssemblyReference($assemblyHandle).Name)
            if ($assemblyReference -like 'Microsoft.Office.Interop.*') { throw "PIA runtime ancora richiesta da $($managedBinary.Name): $assemblyReference" }
        }
    }
    finally { if ($peReader) { $peReader.Dispose() }; $peStream.Dispose() }
}
foreach ($piaName in @('Microsoft.Office.Interop.Outlook.dll','Microsoft.Office.Interop.Word.dll')) {
    $stagedPia = Join-Path $publishDir $piaName
    if (Test-Path -LiteralPath $stagedPia) { Remove-Item -LiteralPath $stagedPia -Force }
}

$noticesSrc = Join-Path $repoRoot "THIRD-PARTY-NOTICES.txt"
if (Test-Path $noticesSrc) {
    Copy-Item -Path $noticesSrc -Destination $publishDir -Force
}

# Apache-2.0 section 4: redistributions carry the license and the NOTICE file.
foreach ($licenseName in @('LICENSE','NOTICE')) {
    $licenseSrc = Join-Path $repoRoot $licenseName
    if (Test-Path $licenseSrc) { Copy-Item -Path $licenseSrc -Destination $publishDir -Force }
}

# Copia configurazione template di base
$templateSrc = Join-Path $repoRoot "deployment\config.template.json"
if (Test-Path $templateSrc) {
    Copy-Item -Path $templateSrc -Destination $publishDir -Force
}

# La coppia del certificato distribuito: uno nuovo, generato qui, non sarebbe attendibile (signtool verify /pa)
# e firmerebbe con un'identità diversa da quella installata sui PC.
$cerPath = Join-Path $certsDir "OnlyApps.cer"
$pfxPath = Join-Path $certsDir "OnlyApps.pfx"
if (!$Unsigned -and (!(Test-Path $cerPath) -or !(Test-Path $pfxPath))) {
    throw "Certificato assente o incompleto: servono certs\OnlyApps.cer e certs\OnlyApps.pfx del certificato distribuito. Ripristinarli dal backup; scripts\build\create-code-signing-cert.ps1 crea un'identità nuova solo per un primo rilascio, da rendere attendibile prima della build."
}
if (!$Unsigned) {
    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($cerPath)
    try { $signerThumbprint = $certificate.Thumbprint }
    finally { $certificate.Dispose() }
}

if ($Unsigned) {
    Write-Host "==> 3. Firma digitale saltata (-Unsigned)." -ForegroundColor Yellow
}
else {
    Write-Host "==> 3. Firma digitale binari in publish..." -ForegroundColor Cyan
    $binariesToSign = @(Get-ChildItem -Path $publishDir -Include "OnlyWorkspace.*.dll", "OnlyWorkspace.ConfigTool.exe", "OnlyWorkspace.AttachmentExtractor.exe", "OnlyWorkspace.PiiRecognizer.exe" -Recurse -File | Select-Object -ExpandProperty FullName)
    if ($binariesToSign.Count -eq 0) { throw "Nessun binario OnlyWorkspace da firmare in $publishDir." }
    foreach ($bin in $binariesToSign) {
        & pwsh -ExecutionPolicy Bypass -File "$PSScriptRoot\sign-binaries.ps1" -Files @($bin)
        if ($LASTEXITCODE -ne 0) { throw "Firma binario fallita con codice ${LASTEXITCODE}: $bin" }
        Assert-SignedFile $bin $signerThumbprint
    }
}

Write-Host "==> 4. Compilazione Installer NSIS..." -ForegroundColor Cyan
$nsiScript = Join-Path $repoRoot "installer\OnlyWorkspaceSetup.nsi"
# Versione del prodotto: unica fonte Directory.Build.props
$version = ([xml](Get-Content (Join-Path $repoRoot "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Versione non valida in Directory.Build.props: '$version' (atteso x.y.z)." }
$installerPath = Join-Path $distDir "OnlyWorkspaceSetup.exe"
$nsisArguments = @("/DPRODUCT_VERSION=$version", "/DPUBLISH_DIR=$publishDir", "/DINSTALLER_PATH=$installerPath")
if ($Unsigned) { $nsisArguments += '/DUNSIGNED' }
& $nsisExe @nsisArguments $nsiScript
if ($LASTEXITCODE -ne 0) { throw "Compilazione NSIS fallita con codice $LASTEXITCODE" }

if (!(Test-Path $installerPath)) {
    throw "Installer generato non trovato in $installerPath"
}

if (!$Unsigned) {
    Write-Host "==> 5. Firma digitale dell'installer NSIS..." -ForegroundColor Cyan
    & pwsh -ExecutionPolicy Bypass -File "$PSScriptRoot\sign-binaries.ps1" -Files $installerPath
    if ($LASTEXITCODE -ne 0) { throw "Firma installer fallita con codice $LASTEXITCODE" }
    Assert-SignedFile $installerPath $signerThumbprint
}

$receipt = [ordered]@{
    Version = $version
    Configuration = $Configuration
    SourceRevision = $sourceRevision
    SourceDirty = $sourceDirty
    Installer = [IO.Path]::GetFileName($installerPath)
    Sha256 = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
    Signed = !$Unsigned
    SignerThumbprint = if (!$Unsigned) { $signerThumbprint } else { $null }
}
$receipt | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $distDir 'build-receipt.json') -Encoding utf8

if (!$customOutput) {
    if (Test-Path -LiteralPath $finalDirectory) { Remove-Item -LiteralPath $finalDirectory -Recurse -Force }
    Move-Item -LiteralPath $OutputDirectory -Destination $finalDirectory
    $installerPath = Join-Path (Join-Path $finalDirectory 'dist') 'OnlyWorkspaceSetup.exe'
    if (!$Unsigned) { Assert-SignedFile $installerPath $signerThumbprint }
}

Write-Host "==> Pacchetto di installazione completato con successo:" -ForegroundColor Green
Write-Host "    $installerPath ($( [math]::Round((Get-Item $installerPath).Length / 1MB, 2) ) MB)" -ForegroundColor Green
