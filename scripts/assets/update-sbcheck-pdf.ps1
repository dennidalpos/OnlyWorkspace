<#
.SYNOPSIS
    Segna come rivisto il rumore dei PDF rigenerati che `sb check` scambia per indirizzi email.
.DESCRIPTION
    I flussi compressi di assets/deck/*.pdf e assets/print/*.pdf contengono sequenze di byte
    con la forma di un indirizzo; ogni rigenerazione ne produce di nuove e il pre-push le blocca.
    Da lanciare dopo il commit dei PDF rigenerati (sb check legge i commit non pushati):
      pwsh -NoProfile -File scripts\assets\update-sbcheck-pdf.ps1
    Aggiunge a .sbcheck-ignore solo i rilevamenti con regola email, percorso *.pdf ed estratto
    che non sembra un indirizzo vero, con la motivazione già usata nel file; poi si committa
    .sbcheck-ignore. Tutto il resto viene elencato e non ignorato: lo script esce con 1.
    Le impronte dei PDF precedenti restano, perché `sb check --history` rilegge la storia.
.PARAMETER Repo
    Radice del repository (default: la cartella sopra scripts).
.PARAMETER FindingsJson
    File con l'output di `sb check --json` da usare al posto di eseguire sb (per i test).
#>
[CmdletBinding()]
param(
    [string]$Repo = '',
    [string]$FindingsJson = ''
)

$ErrorActionPreference = 'Stop'
$reason = 'Binary PDF stream noise, no real address'
if (!$Repo) { $Repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path }
$ignoreFile = Join-Path $Repo '.sbcheck-ignore'

function Test-PlausibleAddress([string]$Excerpt) {
    # Rumore binario: maiuscole sparse, simboli, domini di una lettera. Un indirizzo vero
    # (anche fittizio, come team@studio.example) va rivisto da una persona.
    $Excerpt -cmatch '^[a-z0-9._%+-]{2,}@([a-z0-9-]{2,}\.)+[a-z]{2,}$'
}

if ($FindingsJson) {
    $raw = [IO.File]::ReadAllText($FindingsJson)
} else {
    $null = Get-Command sb -ErrorAction Stop
    $raw = (& sb check --json $Repo 2>$null | Out-String)
    if ($LASTEXITCODE -notin 0, 2) { throw "sb check è terminato con $LASTEXITCODE." }
}
$findings = @(if ($raw.Trim()) { $raw | ConvertFrom-Json })

$noise = @()
$others = @()
foreach ($f in $findings) {
    if ($f.rule -eq 'email' -and $f.path -like '*.pdf' -and !(Test-PlausibleAddress $f.excerpt)) { $noise += $f } else { $others += $f }
}

$known = @{}
if (Test-Path -LiteralPath $ignoreFile) {
    foreach ($line in [IO.File]::ReadAllLines($ignoreFile)) {
        $fingerprint = ($line -split '\s+', 2)[0]
        if ($fingerprint -and !$fingerprint.StartsWith('#')) { $known[$fingerprint] = $true }
    }
}
$new = @($noise | ForEach-Object { $_.fingerprint } | Sort-Object -Unique | Where-Object { !$known.ContainsKey($_) })
if ($new.Count -gt 0) {
    $text = if (Test-Path -LiteralPath $ignoreFile) { [IO.File]::ReadAllText($ignoreFile) } else { '' }
    if ($text -and !$text.EndsWith("`n")) { $text += "`n" }
    $text += (($new | ForEach-Object { "$_ $reason" }) -join "`n") + "`n"
    [IO.File]::WriteAllText($ignoreFile, $text, [Text.UTF8Encoding]::new($false))
}
Write-Output "Rumore PDF: $($noise.Count) rilevamenti, $($new.Count) impronte nuove in .sbcheck-ignore."

if ($others.Count -gt 0) {
    Write-Output "Da rivedere a mano ($($others.Count)), non ignorati:"
    foreach ($f in $others) { Write-Output "  $($f.path):$($f.line)  $($f.rule)  $($f.excerpt)  [$($f.fingerprint)]" }
    exit 1
}
exit 0
