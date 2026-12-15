# Read the release version without evaluating any MSBuild targets.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../../src/Cotabby.App/Cotabby.App.csproj'
[xml]$xml = Get-Content -LiteralPath $project -Raw -Encoding utf8
$versions = $xml.SelectNodes('/Project/PropertyGroup/Version')
if ($versions.Count -ne 1 -or $versions[0].InnerText -cnotmatch '^\d+\.\d+\.\d+(?:-[a-z]+\.\d+)?$') {
    throw 'Expected one x.y.z or x.y.z-beta.n project version.'
}
$versions[0].InnerText
