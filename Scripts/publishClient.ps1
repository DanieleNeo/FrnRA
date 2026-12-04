param(
  [string]$ConfigPath = (Join-Path $PSScriptRoot 'deploy.client.local.json')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Resolve-PathSafe([string]$p) {
  if ([string]::IsNullOrWhiteSpace($p)) { return $null }
  if ([System.IO.Path]::IsPathRooted($p)) { return $p }
  return (Join-Path -Path (Get-Location) -ChildPath $p)
}

function Resolve-PathFromBase([string]$baseDir, [string]$p) {
  if ([string]::IsNullOrWhiteSpace($p)) { return $null }
  if ([System.IO.Path]::IsPathRooted($p)) { return $p }
  return (Join-Path -Path $baseDir -ChildPath $p)
}

function Ensure-Dir([string]$path) {
  if (-not (Test-Path -LiteralPath $path)) {
    New-Item -ItemType Directory -Path $path -Force | Out-Null
  }
}

function Quote-Arg([string]$a) {
  if ($null -eq $a) { return "" }
  # Se contiene spazi o virgolette, quotiamo e escape delle quote interne
  if ($a -match '[\s"]') {
    $escaped = $a -replace '"','\"'
    return '"' + $escaped + '"'
  }
  return $a
}

function Run([string]$file, [string[]]$argList, [string]$workingDir = $null) {
  $printArgs = ($argList | ForEach-Object { Quote-Arg $_ }) -join ' '
  Write-Host ">> $file $printArgs" -ForegroundColor Cyan

  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = $file
  $psi.Arguments = $printArgs
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError  = $true
  $psi.UseShellExecute = $false
  if ($workingDir) { $psi.WorkingDirectory = $workingDir }

  $p = New-Object System.Diagnostics.Process
  $p.StartInfo = $psi
  [void]$p.Start()
  $out = $p.StandardOutput.ReadToEnd()
  $err = $p.StandardError.ReadToEnd()
  $p.WaitForExit()

  if ($out) { Write-Host $out }
  if ($p.ExitCode -ne 0) {
    if ($err) { Write-Host $err -ForegroundColor Red }
    throw "Comando fallito ($file), ExitCode=$($p.ExitCode)"
  }
}

function Write-Sha1Line([string]$filePath, [string]$fileNameOverride = $null) {
  $hash = (Get-FileHash -Algorithm SHA1 -LiteralPath $filePath).Hash.ToLowerInvariant()
  $name = if ($fileNameOverride) { $fileNameOverride } else { Split-Path -Leaf $filePath }
  return "$hash  $name"
}

function Find-7Zip([string]$overridePath) {
  if ($overridePath) {
    $p = Resolve-PathSafe $overridePath
    if (Test-Path -LiteralPath $p) { return $p }
    throw "7z.exe non trovato in $p"
  }

  $cmd = Get-Command 7z.exe -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }

  $candidates = @(@(
    "$env:ProgramFiles\7-Zip\7z.exe",
    "${env:ProgramFiles(x86)}\7-Zip\7z.exe"
  ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) })

  if ($candidates.Count -gt 0) { return $candidates[0] }

  throw "7-Zip non trovato (installa 7-Zip o imposta SevenZipPath nel config)"
}

# ----------------------------
# Load config
# ----------------------------
if (-not (Test-Path -LiteralPath $ConfigPath)) {
  throw "Config non trovata: $ConfigPath"
}

$ConfigPath = (Resolve-Path -LiteralPath $ConfigPath).Path
$config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json

$repoRoot = Resolve-PathFromBase (Split-Path -Parent $ConfigPath) $config.RepoRoot
if (-not $repoRoot) { throw "RepoRoot mancante" }
$repoRoot = (Resolve-Path -LiteralPath $repoRoot).Path

$clientProject = Resolve-PathFromBase $repoRoot $config.ClientProject
$artifactDir   = Resolve-PathFromBase $repoRoot $config.ArtifactDir
$publishOutDir = Resolve-PathFromBase $repoRoot $config.PublishOutput

if (-not $artifactDir)   { $artifactDir   = Join-Path $repoRoot ".artifacts\client" }
if (-not $publishOutDir) { $publishOutDir = Join-Path $artifactDir "publish" }

$destShare     = Resolve-PathFromBase $repoRoot $config.Destination
$updaterPath   = Join-Path $PSScriptRoot 'frnraclientupdater.sh'
if (-not (Test-Path -LiteralPath $updaterPath -PathType Leaf)) {
  throw "Updater non trovato: $updaterPath"
}
$configuration = if ($config.Configuration) { $config.Configuration } else { "Release" }
$runtime       = $config.Runtime
if ($runtime -notin @('linux-arm', 'linux-arm64', 'linux-x64')) {
  throw 'Runtime deve essere linux-arm, linux-arm64 o linux-x64.'
}
$selfContained = [bool]$config.SelfContained
$packageName   = if ($config.PackageName) { $config.PackageName } else { "FrnRA.Client" }
$publishLatest = if ($null -eq $config.PublishLatest) { $true } else { [bool]$config.PublishLatest }
$whatIf        = [bool]$config.WhatIf

$versionTag = $config.VersionTag
if (-not $versionTag -or $versionTag -eq "auto") {
  $versionTag = Get-Date -Format "yyyyMMdd_HHmmss"
}

$sevenZip = Find-7Zip $config.SevenZipPath
$gzipLevel = 9

Ensure-Dir $artifactDir
Ensure-Dir $publishOutDir

Write-Host "RepoRoot:      $repoRoot"
Write-Host "ClientProject: $clientProject"
Write-Host "ArtifactDir:   $artifactDir"
Write-Host "PublishOutput: $publishOutDir"
Write-Host "Destination:   $destShare"
Write-Host "Runtime:       $runtime"
Write-Host "7z:            $sevenZip"
Write-Host ""

# ----------------------------
# 1) dotnet publish
# ----------------------------
if (Test-Path -LiteralPath $publishOutDir) {
  Remove-Item -LiteralPath $publishOutDir -Recurse -Force
}
Ensure-Dir $publishOutDir

$dotnetArgs = @("publish", $clientProject, "-c", $configuration, "-o", $publishOutDir, "-r", $runtime, "-p:UseAppHost=true")

if ($selfContained) {
  $dotnetArgs += @("--self-contained", "true")
} else {
  $dotnetArgs += @("--self-contained", "false")
}

Run "dotnet" $dotnetArgs $repoRoot

# ----------------------------
# 2) Packaging tar.gz (7-Zip, gzip level 9)
# ----------------------------
$baseName = "$packageName-$versionTag"
$tarPath  = Join-Path $artifactDir "$baseName.tar"
$tgzPath  = Join-Path $artifactDir "$baseName.tar.gz"
$shaPath  = "$tgzPath.sha1"

$latestName = "$packageName-latest.tar.gz"
$latestTgz  = Join-Path $destShare $latestName
$latestSha  = Join-Path $destShare "$latestName.sha1"

Remove-Item -LiteralPath $tarPath, $tgzPath, $shaPath -Force -ErrorAction SilentlyContinue

$sevenZipTarArgs = @("a", "-ttar", $tarPath, ".")
Run $sevenZip $sevenZipTarArgs $publishOutDir

$sevenZipGzArgs = @("a", "-tgzip", "-mx=$gzipLevel", $tgzPath, $tarPath)
Run $sevenZip $sevenZipGzArgs $repoRoot

Remove-Item -LiteralPath $tarPath -Force

# ----------------------------
# 3) SHA1
# ----------------------------
(Write-Sha1Line $tgzPath) | Set-Content -LiteralPath $shaPath -Encoding ASCII

# ----------------------------
# 4) Publish
# ----------------------------
$destTgz = Join-Path $destShare (Split-Path -Leaf $tgzPath)
$destSha = Join-Path $destShare (Split-Path -Leaf $shaPath)
$destUpdater = Join-Path $destShare (Split-Path -Leaf $updaterPath)

if ($whatIf) {
  Write-Host "[WHATIF] $tgzPath -> $destTgz"
  Write-Host "[WHATIF] $shaPath -> $destSha"
  if ($publishLatest) {
    Write-Host "[WHATIF] $tgzPath -> $latestTgz"
    Write-Host "[WHATIF] sha1 -> $latestSha"
  }
  Write-Host "[WHATIF] $updaterPath -> $destUpdater"
}
else {
  Ensure-Dir $destShare
  Copy-Item -LiteralPath $tgzPath -Destination $destTgz -Force
  Copy-Item -LiteralPath $shaPath -Destination $destSha -Force

  if ($publishLatest) {
    Copy-Item -LiteralPath $tgzPath -Destination $latestTgz -Force
    (Write-Sha1Line $tgzPath $latestName) | Set-Content -LiteralPath $latestSha -Encoding ASCII
  }

  Copy-Item -LiteralPath $updaterPath -Destination $destUpdater -Force
  Write-Host "Updater pubblicato: $destUpdater"
}

Write-Host "OK - Pubblicato $baseName" -ForegroundColor Green
