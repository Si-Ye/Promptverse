[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path -LiteralPath $Root).Path
$prefix = [IO.Path]::TrimEndingDirectorySeparator($base) + [IO.Path]::DirectorySeparatorChar
$files = @('README.md','docs/README.md','docs/getting-started.md','docs/privacy.md',
    'docs/troubleshooting.md','docs/isolated-profile.md','docs/build-and-test.md',
    "docs/release-notes-$Version.md","docs/validation-$Version.md")
$images = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($relative in $files) {
    $file = Join-Path $base $relative
    $body = Get-Content -LiteralPath $file -Raw -Encoding utf8
    if ($body -notmatch '[\u4e00-\u9fff]' -or $body -match 'Users[\\/]|Promptverse-QA[\\/]|file:///') {
        throw "Missing Chinese text or a private build path in $relative"
    }
    $pattern = '(?<image>!)?\[[^\]\r\n]*\]\((?<path>[^)\r\n]+)\)|(?:(?<image>src)|href)="(?<path>[^"]+)"'
    foreach ($link in [regex]::Matches($body, $pattern)) {
        $href = $link.Groups['path'].Value.Trim('<','>')
        if ($href -match '^(https://|#)') { continue }
        $path = [Uri]::UnescapeDataString(($href -split '#')[0])
        $item = [IO.Path]::GetFullPath((Join-Path (Split-Path $file -Parent) $path))
        if (!$item.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $item -PathType Leaf)) {
            throw "Missing or out-of-package document link in $relative -> $href"
        }
        if ($link.Groups['image'].Success) {
            if ((Get-Item -LiteralPath $item).Length -lt 100) { throw "Empty image: $href" }
            [void]$images.Add($item)
        }
    }
}
$readme = Get-Content -LiteralPath (Join-Path $base 'README.md') -Raw -Encoding utf8
foreach ($rid in 'win-x64','win-arm64') {
    foreach ($kind in 'setup.exe','portable.zip') {
        $target = "releases/download/v$Version/Promptverse-$Version-$rid-$kind"
        if (!$readme.Contains($target)) { throw "Missing release download in README: $target" }
    }
}
if (!$readme.Contains("releases/download/v$Version/SHA256SUMS.txt")) { throw 'Missing checksum link' }
if ($images.Count -lt 1) { throw 'No embedded documentation images' }
Write-Host "Verified $($files.Count) Chinese guides with $($images.Count) embedded images for $Version."
