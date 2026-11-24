<#
.SYNOPSIS
    Fails when a file git tracks, or would add, uses a name this project never publishes.

.DESCRIPTION
    Reads the denylist (one .NET regular expression per line, matched ignoring case; blank lines
    and lines starting with # are skipped), then searches the path and the text of every tracked
    file and of every untracked file that .gitignore does not exclude.

    The denylist is private. It lives in reference\, which is git-ignored, so a fresh clone has
    nothing to check against: the script says so and passes.

    Exit codes: 0 = clean, or no denylist; 1 = a denied name was found; 2 = the check could not run.

    Runs under Windows PowerShell 5.1 and PowerShell 7. Keep this file plain ASCII: 5.1 reads a
    script without a byte-order mark in the ANSI code page.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\Check-Naming.ps1
#>
[CmdletBinding()]
param(
    # The repository root; the folder above tools\ by default.
    [string]$Root,

    # The word list; reference\denylist.txt under the root by default.
    [string]$Denylist
)

$ErrorActionPreference = 'Stop'

# Resolved here, not as a parameter default: 5.1 has no $PSScriptRoot yet while it binds parameters.
if (-not $Root) {
    $Root = Split-Path -Parent $PSScriptRoot
}

if (-not $Denylist) {
    $Denylist = Join-Path $Root 'reference\denylist.txt'
}

if (-not (Test-Path -LiteralPath $Denylist -PathType Leaf)) {
    Write-Output "Check-Naming: no denylist at $Denylist - nothing to check against."
    exit 0
}

$options = [System.Text.RegularExpressions.RegexOptions]'IgnoreCase, CultureInvariant'
$patterns = @()
foreach ($line in [System.IO.File]::ReadAllLines($Denylist)) {
    $entry = $line.Trim()
    if ($entry.Length -eq 0 -or $entry.StartsWith('#')) {
        continue
    }

    try {
        $patterns += New-Object System.Text.RegularExpressions.Regex($entry, $options)
    }
    catch {
        Write-Output "Check-Naming: denylist entry '$entry' is not a valid regular expression."
        exit 2
    }
}

if ($patterns.Count -eq 0) {
    Write-Output 'Check-Naming: the denylist has no entries - nothing to check against.'
    exit 0
}

# One alternation of every entry, to skip clean files quickly; an inline option inside an entry
# stays inside its own group.
$any = New-Object System.Text.RegularExpressions.Regex(('(?:' + (($patterns | ForEach-Object { $_.ToString() }) -join ')|(?:') + ')'), $options)

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Write-Output 'Check-Naming: git is not on PATH, so the tracked files cannot be listed.'
    exit 2
}

try {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
}
catch {
    # No console to configure (output redirected by a caller); file names here are ASCII anyway.
}

$listed = & git -C $Root -c core.quotepath=off ls-files --cached --others --exclude-standard
if ($LASTEXITCODE -ne 0) {
    Write-Output "Check-Naming: 'git ls-files' failed in $Root (is it a git repository?)."
    exit 2
}

# Formats that hold no text worth reading; everything else is searched as text.
$binary = @('.png', '.ico', '.bmp', '.jpg', '.jpeg', '.gif', '.wav', '.flac', '.mp3', '.dll', '.exe', '.pdb',
            '.zip', '.7z', '.pdf', '.snk', '.ttf', '.otf', '.vst3', '.res')

$hits = 0
$searched = 0
$missing = 0
foreach ($relative in @($listed)) {
    if ([string]::IsNullOrWhiteSpace($relative)) {
        continue
    }

    foreach ($pattern in $patterns) {
        if ($pattern.IsMatch($relative)) {
            Write-Output ("{0}: the path matches '{1}'" -f $relative, $pattern)
            $hits++
        }
    }

    $full = Join-Path $Root $relative
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        # Deleted in the working tree but still in the index, or a name the console mangled.
        $missing++
        continue
    }

    if ($binary -contains [System.IO.Path]::GetExtension($full).ToLowerInvariant()) {
        continue
    }

    $searched++
    if (-not $any.IsMatch([System.IO.File]::ReadAllText($full))) {
        continue
    }

    $lines = [System.IO.File]::ReadAllLines($full)
    for ($n = 0; $n -lt $lines.Length; $n++) {
        foreach ($pattern in $patterns) {
            if ($pattern.IsMatch($lines[$n])) {
                Write-Output ("{0}:{1}: matches '{2}'" -f $relative, ($n + 1), $pattern)
                $hits++
            }
        }
    }
}

if ($hits -gt 0) {
    Write-Output "Check-Naming: FAILED - $hits use(s) of a denied name. Describe the thing by what it does instead."
    exit 1
}

$note = ''
if ($missing -gt 0) {
    $note = ", $missing listed path(s) not on disk"
}

Write-Output "Check-Naming: clean - $searched file(s) searched against $($patterns.Count) entries$note."
exit 0
