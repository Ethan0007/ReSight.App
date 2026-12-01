$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$project = Join-Path $repo 'src/ReSight.AspNetCore/ReSight.AspNetCore.csproj'
$solution = Join-Path $repo 'samples/OrdersApi/OrdersApi.sln'
$feed = Join-Path $repo 'artifacts/feed'
$release = Join-Path $repo 'artifacts/release'
$config = Join-Path $repo 'NuGet.Config'

function Invoke-DotNet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed." }
}
Invoke-DotNet @('restore', $project, '--configfile', $config)
$version = Invoke-DotNet @('msbuild', $project, '-getProperty:PackageVersion', '-p:Configuration=Release')
$releaseDir = Join-Path $release $version
Invoke-DotNet @('pack', $project, '--no-restore', '-c', 'Release', '-o', $releaseDir)
$package = Join-Path $releaseDir "ReSight.$version.nupkg"
New-Item -ItemType Directory -Path $feed -Force | Out-Null
Copy-Item -LiteralPath $package -Destination $feed
Invoke-DotNet @('restore', $solution, '--configfile', $config, '-m:1')
Invoke-DotNet @('build', $solution, '--no-restore', '-m:1', '-c', 'Release')
Write-Host "Release package: $package"
