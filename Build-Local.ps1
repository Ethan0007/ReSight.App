$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$project = Join-Path $repo 'src/ReSight.AspNetCore/ReSight.AspNetCore.csproj'
$solution = Join-Path $repo 'samples/OrdersApi/OrdersApi.sln'
$feed = Join-Path $repo 'artifacts/feed'
$config = Join-Path $repo 'NuGet.Config'

function Invoke-DotNet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed." }
}
Invoke-DotNet @('restore', $project, '--configfile', $config)
Invoke-DotNet @('pack', $project, '--no-restore', '-c', 'Release', '-o', $feed)
$reporter = Join-Path $repo 'src/ReSight.TestReporter/ReSight.TestReporter.csproj'
Invoke-DotNet @('restore', $reporter, '--configfile', $config)
Invoke-DotNet @('pack', $reporter, '--no-restore', '-c', 'Release', '-o', $feed)
Invoke-DotNet @('restore', $solution, '--configfile', $config, '-m:1')
Invoke-DotNet @('build', $solution, '--no-restore', '-m:1')
