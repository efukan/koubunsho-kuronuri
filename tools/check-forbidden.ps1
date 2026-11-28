# Checks the product sources for things the app must never do (AGENTS.md "絶対に破ってはいけない制約").
#   pwsh tools/check-forbidden.ps1      -> exit code 0 when clean, 1 when something was found
# Scope: src/ only (tests may use temp folders, consoles etc.), plus root MSBuild props/targets for dependency checks.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root "src"

$rules = @(
    @{ Name = "temp files";             Pattern = 'GetTempPath|GetTempFileName|(?i:%temp%|%tmp%)|\bTEMP\b|\bTMP\b|new\s+(?:System\.Windows\.Input\.)?Cursor\s*\(' },
    @{ Name = "AppData / user folders"; Pattern = 'SpecialFolder|ApplicationData|LocalApplicationData|AppData|IsolatedStorage|GetEnvironmentVariable|ExpandEnvironmentVariables' },
    @{ Name = "registry";               Pattern = 'Microsoft\.Win32\.Registry|RegistryKey|RegistryView|RegistryHive|Registry\.(CurrentUser|LocalMachine|ClassesRoot|Users|CurrentConfig|GetValue|SetValue)|RegOpenKey|RegCreateKey|RegSetValue|RegQueryValue' },
    @{ Name = "network";                Pattern = 'System\.Net\b|HttpClient|WebClient|WebRequest|HttpWebRequest|FtpWebRequest|HttpListener|TcpClient|UdpClient|NetworkStream|SocketAsyncEventArgs|\bSocket\b|Dns\.|SmtpClient|\bPing\b|WebBrowser|WebView|WinHttp|InternetOpen|URLDownloadToFile|(?i:(?:https?|ftp|wss?)://(?!schemas\.(?:microsoft|openxmlformats)\.com))' },
    @{ Name = "logging / console";      Pattern = 'Debug\.Write|Debug\.Print|Trace\.Write|Trace\.Trace|TraceSource|TraceListener|EventSource|DiagnosticSource|Console\.Write|Console\.Out|Console\.Error|EventLog|File\.AppendAll|ILogger|\bNLog\b|\bSerilog\b|\blog4net\b' },
    @{ Name = "clipboard";              Pattern = '\bClipboard\.|OpenClipboard|SetClipboardData' },
    @{ Name = "external processes";     Pattern = 'Process\.Start|ProcessStartInfo|ShellExecute|CreateProcess|WinExec' },
    @{ Name = "path in exception text"; Pattern = 'throw new [\w.]+\([^;]*\b(path|fileName|FullName|DllPath|dest|filePath|originalPath|reviewPath)\b' }
)

$found = 0
$files = Get-ChildItem $src -Recurse -Include *.cs, *.xaml, *.config, *.manifest | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
foreach ($rule in $rules) {
    $hits = $files | Select-String -Pattern $rule.Pattern -CaseSensitive
    foreach ($h in $hits) {
        $rel = $h.Path.Substring($root.Length + 1)
        Write-Output ("[{0}] {1}:{2}: {3}" -f $rule.Name, $rel, $h.LineNumber, $h.Line.Trim())
        $found++
    }
}

# App.config / *.config must not enable network or trace listeners.
$cfgFiles = $files | Where-Object { $_.Extension -ieq ".config" }
foreach ($cf in $cfgFiles) {
    $hits = $cf | Select-String -Pattern '<system\.net|<system\.diagnostics|<listeners\b'
    foreach ($h in $hits) {
        $rel = $h.Path.Substring($root.Length + 1)
        Write-Output ("[config] {0}:{1}: {2}" -f $rel, $h.LineNumber, $h.Line.Trim())
        $found++
    }
}

# System DLL P/Invokes must restrict search paths to System32 to prevent DLL hijacking.
$sysDllPattern = '\[DllImport\(\s*"(?i:kernel32|user32|gdi32|shell32|dwmapi|advapi32|ole32|comdlg32|shlwapi)(?:\.dll)?"'
$csFiles = $files | Where-Object { $_.Extension -ieq ".cs" }
foreach ($cs in $csFiles) {
    $lines = Get-Content -LiteralPath $cs.FullName -Encoding UTF8
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $sysDllPattern) {
            $lo = [Math]::Max(0, $i - 2)
            $hi = [Math]::Min($lines.Count - 1, $i + 2)
            $ctx = ($lines[$lo..$hi] -join " ")
            if ($ctx -notmatch 'DefaultDllImportSearchPaths\s*\(\s*DllImportSearchPath\.System32\s*\)') {
                $rel = $cs.FullName.Substring($root.Length + 1)
                Write-Output ("[dll-search-path] {0}:{1}: missing [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]" -f $rel, ($i + 1))
                $found++
            }
        }
    }
}

# Third-party dependencies & packaging settings across product *.csproj/*.props/*.targets and root MSBuild files.
$buildFiles = @(Get-ChildItem $src -Recurse -Include *.csproj, *.props, *.targets | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
foreach ($extra in "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props") {
    $p = Join-Path $root $extra
    if (Test-Path $p) { $buildFiles += Get-Item $p }
}

$sawPinnedPdfium = $false
foreach ($bf in $buildFiles) {
    $rel = $bf.FullName.Substring($root.Length + 1)
    [xml]$xml = Get-Content -LiteralPath $bf.FullName -Raw -Encoding UTF8

    foreach ($pr in $xml.SelectNodes('//*[local-name()="PackageReference"]')) {
        $name = $pr.GetAttribute("Include")
        if (-not $name) { $name = $pr.GetAttribute("Update") }
        $version = $pr.GetAttribute("Version")
        if (-not $version) {
            $vNode = $pr.SelectSingleNode('*[local-name()="Version"]')
            if ($vNode) { $version = $vNode.InnerText.Trim() }
        }
        if ($name -ne "bblanchon.PDFium.Win32") {
            Write-Output ("[dependency] {0}: forbidden PackageReference '{1}'" -f $rel, $name)
            $found++
        } elseif ($version -ne "159.0.8152") {
            Write-Output ("[dependency] {0}: PDFium version must be 159.0.8152 (found '{1}')" -f $rel, $version)
            $found++
        } else {
            $sawPinnedPdfium = $true
        }
    }

    foreach ($ref in $xml.SelectNodes('//*[local-name()="Reference"]')) {
        $hint = $ref.SelectSingleNode('*[local-name()="HintPath"]')
        if ($hint) {
            Write-Output ("[dependency] {0}: sideloaded Reference HintPath '{1}'" -f $rel, $hint.InnerText.Trim())
            $found++
        }
    }

    foreach ($sf in $xml.SelectNodes('//*[local-name()="PublishSingleFile"]')) {
        if ($sf.InnerText.Trim() -ieq "true") {
            Write-Output ("[packaging] {0}: PublishSingleFile is forbidden (self-extracts to TEMP)" -f $rel)
            $found++
        }
    }
}

if (-not $sawPinnedPdfium) {
    Write-Output "[dependency] pinned bblanchon.PDFium.Win32 159.0.8152 PackageReference not found in src/"
    $found++
}

if ($found -eq 0) { Write-Output "check-forbidden: OK (no findings)"; exit 0 }
Write-Output "check-forbidden: $found finding(s)"
exit 1
