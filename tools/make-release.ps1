# Builds the distribution ZIP (ARCHITECTURE §1.2):
#   Kuronuri.exe, Kuronuri.exe.config, Kuronuri.Core.dll, pdfium.dll, settings.json,
#   LICENSE.txt, THIRD-PARTY-NOTICES.txt, 利用の手引き.txt
# Usage (repository root):  pwsh tools/make-release.ps1 [-SkipTests]
param([switch]$SkipTests)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$PdfiumSha256 = "ba884cc5c6f2c3cd7c2ecca9dce36c2e341f78eb586abd691a2bbc017aa9871e"
$PdfiumBytes = 7830016

Write-Output "== forbidden-API check"
$psExe = (Get-Process -Id $PID).Path
& $psExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "check-forbidden.ps1")
if ($LASTEXITCODE -ne 0) { throw "check-forbidden failed" }

Write-Output "== build"
dotnet build Kuronuri.sln -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "build failed" }
if (-not $SkipTests) {
    Write-Output "== test"
    dotnet test Kuronuri.sln -c Release --nologo --no-build -v quiet
    if ($LASTEXITCODE -ne 0) { throw "tests failed" }
}

[xml]$props = Get-Content (Join-Path $root "Directory.Build.props") -Raw -Encoding UTF8
$expectedVersion = ($props.SelectSingleNode('//*[local-name()="Version"]').InnerText).Trim()
if ($expectedVersion -notmatch '^\d+\.\d+\.\d+$') { throw "invalid Version in Directory.Build.props: '$expectedVersion'" }

$bin = Join-Path $root "src/Kuronuri.App/bin/Release"
$exePath = Join-Path $bin "Kuronuri.exe"
$version = (Get-Item $exePath).VersionInfo.ProductVersion
if (-not $version) { throw "Kuronuri.exe ProductVersion is empty" }
$version = ($version -split '\+')[0]
if ($version -ne $expectedVersion) { throw "Kuronuri.exe version '$version' does not match Directory.Build.props '$expectedVersion'" }

$pdfium = Get-Item (Join-Path $bin "pdfium.dll")
$sha = (Get-FileHash $pdfium.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if ($pdfium.Length -ne $PdfiumBytes -or $sha -ne $PdfiumSha256) { throw "pdfium.dll does not match the pinned build (size $($pdfium.Length), sha256 $sha)" }

# Default settings must be valid JSON for kuronuri.
$settingsSrc = Join-Path $root "docs/settings.default.json"
$settingsObj = Get-Content $settingsSrc -Raw -Encoding UTF8 | ConvertFrom-Json
if ($settingsObj.app -ne "kuronuri") { throw "docs/settings.default.json has unexpected app field" }

$dist = Join-Path $root "dist"
$stage = Join-Path $dist "kuronuri-$version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null

foreach ($f in "Kuronuri.exe", "Kuronuri.exe.config", "Kuronuri.Core.dll", "pdfium.dll") { Copy-Item (Join-Path $bin $f) $stage }
Copy-Item (Join-Path $root "LICENSE") (Join-Path $stage "LICENSE.txt")
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.txt") $stage
Copy-Item $settingsSrc (Join-Path $stage "settings.json")

# User guide as plain UTF-8 text with BOM (opens correctly in Notepad on every Windows version).
$guide = (Get-Content (Join-Path $root "docs/USER_GUIDE.md") -Raw -Encoding UTF8).Replace("`r`n", "`n")   # LF first; CRLF is added below
$label = "$version" + $(if ($version.StartsWith("0.")) { "（プレビュー）" } else { "" })   # same wording as HelpWindow.WithVersion
$nl = if ($guide.StartsWith("# ")) { $guide.IndexOf("`n") } else { -1 }
$guide = if ($nl -lt 0) { "対象の版: $label`n`n" + $guide } else { $guide.Substring(0, $nl + 1) + "`n対象の版: $label`n" + $guide.Substring($nl + 1) }
[IO.File]::WriteAllText((Join-Path $stage "利用の手引き.txt"), $guide.Replace("`n", "`r`n"), (New-Object Text.UTF8Encoding($true)))

# Verify exact staged file set and staged pdfium.dll integrity before zipping.
$expectedFiles = @("Kuronuri.Core.dll", "Kuronuri.exe", "Kuronuri.exe.config", "LICENSE.txt", "pdfium.dll", "settings.json", "THIRD-PARTY-NOTICES.txt", "利用の手引き.txt") | Sort-Object
$actualFiles = @(Get-ChildItem $stage -File | Select-Object -ExpandProperty Name | Sort-Object)
if (($expectedFiles -join "|") -ne ($actualFiles -join "|")) { throw "unexpected staged file list: $($actualFiles -join ', ')" }
$stagedPdfium = Get-Item (Join-Path $stage "pdfium.dll")
$stagedSha = (Get-FileHash $stagedPdfium.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if ($stagedPdfium.Length -ne $PdfiumBytes -or $stagedSha -ne $PdfiumSha256) { throw "staged pdfium.dll verification failed" }

$zip = Join-Path $dist "kuronuri-$version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip
$zipSha = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output "== done"
Get-ChildItem $stage | Select-Object Name, Length | Format-Table -AutoSize | Out-String | Write-Output
Write-Output "$zip"
Write-Output "sha256 $zipSha"
