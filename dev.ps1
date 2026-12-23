#Requires -Version 7.0
param([string] $Command = 'help')

$ErrorActionPreference = 'Stop'
$project = 'src/SampleLib'
$spacing = 'tooling/src/Ascom.Spacing'
$executable = if ($IsWindows) { 'samplib.exe' } else { 'samplib' }

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

function Publish-SampleLib {
    Invoke-Dotnet publish $project -c Release --use-current-runtime --self-contained `
        '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' `
        '-p:DebugType=embedded' -o ./publish
}

function Get-DeploymentDirectory {
    $directory = $env:SAMPLELIB_DEPLOY_DIR
    if (-not $directory -and (Test-Path -LiteralPath '.env' -PathType Leaf)) {
        foreach ($line in Get-Content -LiteralPath '.env') {
            if ($line -match '^\s*SAMPLELIB_DEPLOY_DIR\s*=\s*(.*)$') {
                $directory = $Matches[1].TrimEnd()
                if ($directory -cmatch '^("([^"]*)"|''([^'']*)'')$') {
                    $directory = $directory.Substring(1, $directory.Length - 2)
                }
            }
        }
    }
    if (-not $directory) {
        throw 'Set SAMPLELIB_DEPLOY_DIR in your environment or .env.'
    }
    if ($directory.StartsWith('~/')) {
        $directory = Join-Path $HOME $directory.Substring(2)
    }
    return $directory
}

$commands = [ordered]@{
    'setup' = 'Restore NuGet dependencies and CSharpier. Requires the .NET 11 SDK.'
    'build' = 'Build SampleLib in Release mode.'
    'test' = 'Build SampleLib in Release mode and run tests/smoke.py with Python 3.'
    'format' = 'Format SampleLib source with Ascom Spacing, then CSharpier.'
    'spacing' = 'Alias for format.'
    'run' = 'Run SampleLib with the supplied arguments.'
    'publish' = 'Publish a self-contained executable for this OS and architecture to ./publish.'
    'deploy' = 'Publish and copy the executable to SAMPLELIB_DEPLOY_DIR, from the environment or .env.'
    'help' = 'Show the command list or help for COMMAND.'
}

function Show-Help([string] $Topic) {
    if (-not $Topic) {
        Write-Output 'Usage: ./dev.ps1 COMMAND [ARGUMENTS]', ''
        foreach ($entry in $commands.GetEnumerator()) {
            Write-Output ('  {0,-10} {1}' -f $entry.Key, $entry.Value)
        }
        Write-Output '', 'Run ./dev.ps1 COMMAND --help for details.'
        return
    }
    if (-not $commands.Contains($Topic)) {
        throw "Unknown command: $Topic"
    }
    $usage = switch ($Topic) {
        'run' { 'run [SAMPLELIB_ARGUMENTS]' }
        'help' { 'help [COMMAND]' }
        default { $Topic }
    }
    Write-Output "Usage: ./dev.ps1 $usage", $commands[$Topic]
    if ($Topic -eq 'run') {
        Write-Output 'Run ./dev.ps1 run help or ./dev.ps1 run COMMAND [VERB] --help for SampleLib help.'
    }
}

if ($Command -in '-h', '--help' -or
    (-not $PSBoundParameters.ContainsKey('Command') -and $args.Count -eq 1 -and $args[0] -in '-h', '--help')) {
    Show-Help
    exit 0
}
if ($Command -eq 'help') {
    if ($args.Count -gt 1) {
        throw 'Usage: ./dev.ps1 help [COMMAND]'
    }
    if ($args[0] -in '-h', '--help') {
        Show-Help help
    } else {
        Show-Help $args[0]
    }
    exit 0
}
if (-not $commands.Contains($Command)) {
    throw "Unknown command: $Command"
}
if ($args.Count -eq 1 -and $args[0] -in '-h', '--help') {
    Show-Help $Command
    exit 0
}
if ($Command -ne 'run' -and $args.Count) {
    throw "$Command takes no arguments."
}

Push-Location -LiteralPath $PSScriptRoot
try {
    if (-not (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue) -or
        (& dotnet --version) -notmatch '^11\.') {
        throw 'Install the .NET 11 SDK specified in global.json and ensure dotnet is on PATH.'
    }

    switch ($Command) {
        'setup' {
            if (-not (Get-Command python3, python -CommandType Application -ErrorAction SilentlyContinue)) {
                Write-Warning 'Install Python 3 to run the smoke tests.'
            }
            Invoke-Dotnet tool restore
            Invoke-Dotnet restore $project
            Invoke-Dotnet restore $spacing
            Invoke-Dotnet tool run csharpier '--' --version
        }
        'build' { Invoke-Dotnet build $project -c Release }
        'test' {
            $python = Get-Command python3, python -CommandType Application -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if (-not $python) {
                throw 'Install Python 3 to run the smoke tests.'
            }
            Invoke-Dotnet build $project -c Release
            & $python.Source tests/smoke.py dotnet "$project/bin/Release/net11.0/samplib.dll"
            if ($LASTEXITCODE -ne 0) {
                exit $LASTEXITCODE
            }
        }
        { $_ -in 'format', 'spacing' } {
            Invoke-Dotnet tool restore
            Invoke-Dotnet run --project $spacing '--' $project
            Invoke-Dotnet tool run csharpier '--' format $project
        }
        'run' { Invoke-Dotnet run --project $project -c Release '--' @args }
        'publish' { Publish-SampleLib }
        'deploy' {
            $destination = Get-DeploymentDirectory
            Publish-SampleLib
            $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($destination)
            [void][IO.Directory]::CreateDirectory($destination)
            $target = Join-Path $destination $executable
            $staged = Join-Path $destination ('.samplib-deploy-' + [guid]::NewGuid())
            try {
                Copy-Item -LiteralPath "publish/$executable" -Destination $staged
                [IO.File]::Move($staged, $target, $true)
            }
            finally {
                [IO.File]::Delete($staged)
            }
            Write-Output "Deployed $target"
        }
    }
}
finally {
    Pop-Location
}
