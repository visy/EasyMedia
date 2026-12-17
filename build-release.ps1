# Builds the release zips into release\: tests, publishes both variants, adds musqld and the licences.
#   easymedia-<version>-win-x64.zip             needs the .NET 8 Desktop Runtime
#   easymedia-<version>-win-x64-standalone.zip  needs nothing installed
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$musqlUrl = 'https://github.com/samyfodil/musql/releases/download/v0.9.0/musql-windows-amd64.zip'
$musqlSha = '0da74299646687e4336e75dd87556024a61689900e2adea91ba33ba9393deb44'

[xml]$proj = Get-Content "$root\src\EasyMedia\EasyMedia.csproj"
$version = "$($proj.Project.PropertyGroup.Version)".Trim()

# musqld is not kept in this repository: fetch the pinned release once and check it.
$musql = "$root\tools\musql"
if (-not (Test-Path "$musql\musqld.exe") -or -not (Test-Path "$musql\LICENSE")) {
    New-Item -ItemType Directory -Force $musql | Out-Null
    $zip = Join-Path ([IO.Path]::GetTempPath()) "musql-$musqlSha.zip"
    Invoke-WebRequest $musqlUrl -OutFile $zip
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $musqlSha) { throw "musql download does not match the pinned hash" }
    $unpacked = Join-Path ([IO.Path]::GetTempPath()) "musql-$musqlSha"
    Expand-Archive $zip $unpacked -Force
    Get-ChildItem $unpacked -Recurse -Include musqld.exe, LICENSE | Copy-Item -Destination $musql -Force
}

dotnet test "$root\tests\EasyMedia.Tests" --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "tests failed" }

$out = "$root\release"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
foreach ($variant in @(@{ Name = ''; SelfContained = 'false' }, @{ Name = '-standalone'; SelfContained = 'true' })) {
    $dir = "$out\easymedia-$version-win-x64$($variant.Name)"
    dotnet publish "$root\src\EasyMedia\EasyMedia.csproj" -c Release -r win-x64 --self-contained $variant.SelfContained `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $dir --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "publish failed" }
    Copy-Item "$musql\musqld.exe" $dir
    Copy-Item "$musql\LICENSE" "$dir\musqld-LICENSE.txt"
    Copy-Item "$root\LICENSE" "$dir\LICENSE.txt"
    Copy-Item "$root\README.md" $dir
    Compress-Archive "$dir\*" "$dir.zip"
    Remove-Item $dir -Recurse -Force
}
Get-ChildItem $out | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
