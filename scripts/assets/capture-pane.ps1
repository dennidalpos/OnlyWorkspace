<#
.SYNOPSIS
    Rigenera le catture del riquadro in assets/screenshots da scenari sintetici.
.DESCRIPTION
    Solo il riquadro, non Outlook né una build installata: TaskPane.html riceve i messaggi di
    scripts\assets\capture-pane.scenarios.json da un finto chrome.webview e viene catturato con Edge headless
    a 440×860, scala 1,5, tema scuro. Le pagine inglesi passano prima da PaneLanguage.Localize con
    TaskPane.en.json, come nel componente aggiuntivo. Stessi scenari, stessi pixel a ogni esecuzione.
      pwsh -NoProfile -File scripts\assets\capture-pane.ps1
      pwsh -NoProfile -File scripts\assets\capture-pane.ps1 -Scenario en-summary,it-tabella-dati
    Richiede node, Microsoft Edge e la build net48 di OnlyWorkspace.Outlook (Release, o -Configuration Debug).
    Se cambia it-tabella-dati, rigenerare social e presentazione (scripts\assets\generate-assets.py), che la usano.
.PARAMETER Scenario
    Nomi degli scenari da catturare (default: tutti).
.PARAMETER Configuration
    Configurazione della build da cui caricare PaneLanguage.
.PARAMETER Edge
    Percorso di msedge.exe.
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [string[]]$Scenario = @(),
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$Edge = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $PSScriptRoot '..\build\build-paths.ps1')
$null = Get-Command node -ErrorAction Stop
if (!$Edge) {
    $Edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (!$Edge -or !(Test-Path -LiteralPath $Edge)) { throw 'msedge.exe non trovato: indicarlo con -Edge.' }
$outputDirectory = Get-OnlyWorkspaceOutputDirectory -RepositoryRoot $repoRoot -Configuration $Configuration
$ui = Join-Path $repoRoot 'src\OnlyWorkspace.Outlook\UI'
$work = Join-Path ([IO.Path]::GetTempPath()) ('ow-capture-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $work | Out-Null
try {
    # PaneLanguage è nel componente net48: la localizzazione gira in Windows PowerShell 5.1.
    $english = Join-Path $work 'TaskPane.en.html'
    $localize = Join-Path $work 'localize.ps1'
    @'
param([string]$Assembly, [string]$Html, [string]$Json, [string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -Path $Assembly
$encoding = New-Object System.Text.UTF8Encoding($false)
$map = New-Object 'System.Collections.Generic.Dictionary[string,string]'
foreach ($p in ([IO.File]::ReadAllText($Json, $encoding) | ConvertFrom-Json).PSObject.Properties) { $map[$p.Name] = $p.Value }
[IO.File]::WriteAllText($Out, [OnlyWorkspace.Outlook.UI.PaneLanguage]::Localize([IO.File]::ReadAllText($Html, $encoding), $map), $encoding)
'@ | Set-Content -LiteralPath $localize -Encoding utf8
    $windowsPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    & $windowsPowerShell -NoProfile -ExecutionPolicy Bypass -File $localize -Assembly (Join-Path $outputDirectory 'OnlyWorkspace.Outlook.dll') `
        -Html (Join-Path $ui 'TaskPane.html') -Json (Join-Path $ui 'TaskPane.en.json') -Out $english
    if ($LASTEXITCODE -ne 0) { throw 'Localizzazione inglese del riquadro non riuscita.' }

    & node (Join-Path $PSScriptRoot 'capture-pane.mjs') $Edge (Join-Path $PSScriptRoot 'capture-pane.scenarios.json') $repoRoot $work `
        (Join-Path $ui 'TaskPane.html') $english @Scenario
    if ($LASTEXITCODE -ne 0) { throw 'Cattura non riuscita.' }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
