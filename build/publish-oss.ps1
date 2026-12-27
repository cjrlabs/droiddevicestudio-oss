<#
.SYNOPSIS
  Copies the source of a release tag into the local clone of the public repo (DroidDeviceStudio-OSS) as one commit.

.DESCRIPTION
  This repo stays private; its history must never become public (it holds device data from before the fixtures were
  anonymized). The public repo gets one commit per release instead: the files of the tag, limited to the paths in
  $Include, plus README and screenshot from oss/.

  Before committing, every file is scanned for private data: IMEI-like numbers (15 digits with a valid Luhn check
  digit), e-mail addresses, private keys and key stores, and the entries of a local blocklist that is never committed
  (%APPDATA%\DroidDeviceStudio-release\oss-blocklist.txt: one string per line, e.g. the serials, IMEIs and account
  e-mails of the test devices). Any hit stops the script. Intended exceptions go into build/oss-allowlist.txt.

  The script commits and tags in the public clone, it does not push. See docs/open-source.md.

.EXAMPLE
  pwsh build/publish-oss.ps1 -Version 1.1.0
  pwsh build/publish-oss.ps1 -Version 1.1.0 -Target D:\src\DroidDeviceStudio-OSS
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$')]
    [string]$Version,

    # Local clone of https://github.com/cjrlabs/DroidDeviceStudio-OSS.
    [string]$Target = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'DroidDeviceStudio-OSS'),

    # Only scan, build and list what would be published; touches nothing in the public clone.
    [switch]$DryRun,

    # For a version that is already public: one more commit on top (no new tag), e.g. to fix the build.
    # The text goes into the commit message: "DroidDevice Studio 1.0.1: <text>".
    [string]$Fixup,

    # Skip the check build (dotnet build + test of the exported tree, like CI).
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# What becomes public. Everything else (CLAUDE.md, docs/, spikes/, oss/) stays private.
$Include = @(
    'src', 'tests', 'companion', 'build', 'licenses', 'branding', '.github',
    'LICENSE', '.editorconfig', '.gitattributes', '.gitignore', 'Directory.Build.props', 'Directory.Packages.props',
    'DroidDeviceStudio.slnx', 'dotnet-tools.json', 'global.json', 'THIRD-PARTY-NOTICES.md'
)
# Public files that live only in oss/, copied to the same relative path in the public repo.
$Extra = @('README.md', 'docs/screenshot.webp')
# Never public, whatever $Include says.
$ForbiddenExtensions = @('.jks', '.keystore', '.key', '.pfx', '.p12', '.pem', '.snk')

function Invoke-Git([string]$repo, [string[]]$arguments, [string]$what) {
    $output = & git -C $repo @arguments
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
    $output
}

# --- Preconditions -----------------------------------------------------------------------------
$commit = & git -C $root rev-parse --verify --quiet "refs/tags/$Version^{commit}"
if (-not $commit) { throw "Tag $Version does not exist in this repo. Tag the release first." }

if (-not $DryRun) {
    if (-not (Test-Path (Join-Path $Target '.git'))) {
        throw "No git clone at $Target. Clone it first: git clone https://github.com/cjrlabs/DroidDeviceStudio-OSS.git `"$Target`""
    }
    if (Invoke-Git $Target @('status', '--porcelain') 'git status') { throw "The public clone at $Target has uncommitted changes." }
    $tagged = & git -C $Target rev-parse --verify --quiet "refs/tags/$Version"
    if ($Fixup -and -not $tagged) { throw "-Fixup needs tag $Version in the public clone; without it, publish normally." }
    if (-not $Fixup -and $tagged) { throw "The public clone already has tag $Version. For a correction use -Fixup '<what>'." }
}

# --- Export ------------------------------------------------------------------------------------
$staging = Join-Path ([System.IO.Path]::GetTempPath()) "dds-oss-$Version-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory $staging | Out-Null
try {
    $tar = Join-Path $staging '.export.tar'
    $present = @(Invoke-Git $root @('ls-tree', '--name-only', $Version) 'git ls-tree')
    $paths = @($Include | Where-Object { $_ -in $present })
    $absent = @($Include | Where-Object { $_ -notin $present })
    if ('LICENSE' -in $absent) {
        if (-not $DryRun) { throw "Tag $Version has no LICENSE; the public repo needs the GPL-3.0 text." }
        Write-Warning "Tag $Version has no LICENSE (older than the open-source switch)."
    }
    if ($absent) { Write-Warning "Not in tag $Version`: $($absent -join ', ')" }
    Invoke-Git $root (@('archive', '--format=tar', '-o', $tar, $Version, '--') + $paths) 'git archive' | Out-Null
    # Windows' own bsdtar: a GNU tar from Git Bash earlier in PATH reads "C:" as a remote host.
    & (Join-Path $env:SystemRoot 'System32/tar.exe') -xf $tar -C $staging
    if ($LASTEXITCODE -ne 0) { throw "tar failed (exit code $LASTEXITCODE)." }
    Remove-Item $tar

    foreach ($name in $Extra) {
        $source = Join-Path $root "oss/$name"
        if (-not (Test-Path $source)) { throw "oss/$name is missing." }
        $destination = Join-Path $staging $name
        New-Item -ItemType Directory -Force (Split-Path $destination -Parent) | Out-Null
        Copy-Item $source $destination
    }

    # The solution lists private projects too (spikes/); keep only entries whose files are exported.
    $slnx = Join-Path $staging 'DroidDeviceStudio.slnx'
    if (Test-Path $slnx) {
        [xml]$solution = Get-Content $slnx -Raw
        foreach ($node in @($solution.SelectNodes('//Project | //File'))) {
            if (-not (Test-Path (Join-Path $staging $node.GetAttribute('Path')))) {
                Write-Host "Solution: dropping $($node.GetAttribute('Path')) (not public)"
                [void]$node.ParentNode.RemoveChild($node)
            }
        }
        foreach ($folder in @($solution.SelectNodes('//Folder'))) {
            if (-not $folder.HasChildNodes) { [void]$folder.ParentNode.RemoveChild($folder) }
        }
        $settings = [System.Xml.XmlWriterSettings]@{ Indent = $true; OmitXmlDeclaration = $true; Encoding = [System.Text.UTF8Encoding]::new($false) }
        $writer = [System.Xml.XmlWriter]::Create($slnx, $settings)
        try { $solution.Save($writer) } finally { $writer.Dispose() }
        [System.IO.File]::AppendAllText($slnx, "`n")
    }

    # --- Scan ----------------------------------------------------------------------------------
    $allowFile = Join-Path $PSScriptRoot 'oss-allowlist.txt'
    $allowed = if (Test-Path $allowFile) { @(Get-Content $allowFile | Where-Object { $_ -and -not $_.StartsWith('#') } | ForEach-Object Trim) } else { @() }
    $blockFile = Join-Path $env:APPDATA 'DroidDeviceStudio-release/oss-blocklist.txt'
    $blocked = if (Test-Path $blockFile) { @(Get-Content $blockFile | Where-Object { $_ -and -not $_.StartsWith('#') } | ForEach-Object Trim) } else { @() }
    if (-not $blocked) { Write-Warning "No blocklist at $blockFile; only the generic checks run." }

    function Test-Luhn([string]$digits) {
        $sum = 0
        for ($i = 0; $i -lt $digits.Length; $i++) {
            $d = [int][string]$digits[$digits.Length - 1 - $i]
            if ($i % 2 -eq 1) { $d *= 2; if ($d -gt 9) { $d -= 9 } }
            $sum += $d
        }
        $sum % 10 -eq 0
    }

    $hits = [System.Collections.Generic.List[string]]::new()
    $files = Get-ChildItem $staging -Recurse -File
    foreach ($file in $files) {
        $relative = [System.IO.Path]::GetRelativePath($staging, $file.FullName).Replace('\', '/')
        if ($file.Extension.ToLowerInvariant() -in $ForbiddenExtensions) {
            $hits.Add("$relative`: key or key store file"); continue
        }
        if ($file.Length -gt 5MB) { continue }
        $text = [System.IO.File]::ReadAllText($file.FullName)
        if ($text.Contains([char]0)) { continue }   # binary (icons, images)

        if ($text -match '-----BEGIN (?:[A-Z]+ )?PRIVATE KEY-----') { $hits.Add("$relative`: private key") }
        foreach ($m in [regex]::Matches($text, '(?<![0-9])[0-9]{15}(?![0-9])')) {
            if ((Test-Luhn $m.Value) -and $m.Value -notin $allowed -and @($m.Value.ToCharArray() | Select-Object -Unique).Count -gt 2) {
                $hits.Add("$relative`: IMEI-like number $($m.Value)")
            }
        }
        # Third-party license texts are full of author addresses; example.* is reserved for examples.
        $emails = if ($relative.StartsWith('licenses/')) { @() } else { [regex]::Matches($text, '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}') }
        foreach ($m in $emails) {
            if ($m.Value -notin $allowed -and $m.Value -notmatch '@example\.(com|org|net)$') { $hits.Add("$relative`: e-mail address $($m.Value)") }
        }
        foreach ($entry in $blocked) {
            if ($text.Contains($entry, [StringComparison]::OrdinalIgnoreCase)) { $hits.Add("$relative`: blocklist entry '$entry'") }
        }
    }

    if ($hits.Count -gt 0) {
        $hits | Sort-Object -Unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
        throw "$($hits.Count) possible private data hit(s). Fix them in the private repo (new tag), or add intended values to build/oss-allowlist.txt."
    }
    Write-Host "Scan clean: $($files.Count) files." -ForegroundColor Green

    # --- Check build ---------------------------------------------------------------------------
    # Like CI (.github/workflows/ci.yml), in a copy, so no bin/obj end up in the public repo.
    if (-not $SkipBuild) {
        $buildDir = "$staging-build"
        Copy-Item $staging $buildDir -Recurse
        try {
            $solutionFile = Join-Path $buildDir 'DroidDeviceStudio.slnx'
            & dotnet build $solutionFile -c Release -nologo -v q
            if ($LASTEXITCODE -ne 0) { throw "The exported tree does not build (exit code $LASTEXITCODE). CI would fail too." }
            & dotnet test --solution $solutionFile -c Release --no-build
            if ($LASTEXITCODE -ne 0) { throw "Tests of the exported tree failed (exit code $LASTEXITCODE)." }
            Write-Host 'Check build and tests passed.' -ForegroundColor Green
        }
        finally {
            Remove-Item $buildDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    if ($DryRun) {
        $files | Group-Object { [System.IO.Path]::GetRelativePath($staging, $_.FullName).Split([System.IO.Path]::DirectorySeparatorChar)[0] } |
            Sort-Object Name | ForEach-Object { Write-Host ("  {0,-28} {1,5} files" -f $_.Name, $_.Count) }
        return
    }

    # --- Mirror into the public clone ----------------------------------------------------------
    # Replace everything but .git, so files deleted in the private repo disappear here too.
    Get-ChildItem $Target -Force | Where-Object Name -ne '.git' | Remove-Item -Recurse -Force
    Get-ChildItem $staging -Force | Copy-Item -Destination $Target -Recurse -Force

    Invoke-Git $Target @('add', '--all') 'git add' | Out-Null
    $changes = Invoke-Git $Target @('status', '--porcelain') 'git status'
    if (-not $changes) { throw "Nothing changed compared to the last snapshot." }
    if ($Fixup) {
        Invoke-Git $Target @('commit', '--quiet', '-m', "DroidDevice Studio $Version`: $Fixup") 'git commit' | Out-Null
        Write-Host ''
        Write-Host "Fix-up for $Version committed in $Target ($(@($changes).Count) changed files; tag unchanged)." -ForegroundColor Green
        Write-Host 'Check it (git -C <clone> show --stat), then push:'
        Write-Host "  git -C `"$Target`" push origin HEAD"
        return
    }
    Invoke-Git $Target @('commit', '--quiet', '-m', "DroidDevice Studio $Version") 'git commit' | Out-Null
    Invoke-Git $Target @('tag', $Version) 'git tag' | Out-Null

    Write-Host ''
    Write-Host "Snapshot $Version committed and tagged in $Target ($(@($changes).Count) changed files)." -ForegroundColor Green
    Write-Host 'Check it (git -C <clone> show --stat), then push:'
    Write-Host "  git -C `"$Target`" push origin HEAD $Version"
    Write-Host 'Then create the GitHub release on that tag (docs/releasing.md).'
}
finally {
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
}
