param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$Dotnet = 'dotnet',
    [switch]$SkipTests,
    [switch]$SkipPublish,
    [switch]$PublishOnly,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot 'ForumReviewMonitor.sln'
$appProject = Join-Path $repoRoot 'src/ForumReviewMonitor.App/ForumReviewMonitor.App.csproj'
$coreTests = Join-Path $repoRoot 'tests/ForumReviewMonitor.Core.Tests/ForumReviewMonitor.Core.Tests.csproj'
$appTests = Join-Path $repoRoot 'tests/ForumReviewMonitor.App.Tests/ForumReviewMonitor.App.Tests.csproj'
$propsPath = Join-Path $repoRoot 'Directory.Build.props'
$rid = 'win-x64'
$outputDir = Join-Path $repoRoot "dist/$rid"

function Get-MsBuildProperty {
    param(
        [string]$XmlPath,
        [string]$Name
    )
    $doc = [xml](Get-Content -Raw $XmlPath)
    $node = $doc.SelectSingleNode("/Project/PropertyGroup/$Name")
    if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
        return $node.InnerText.Trim()
    }
    return $null
}

function Invoke-Step {
    param(
        [string]$Title,
        [scriptblock]$Action
    )
    Write-Host "`n==> $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Step failed: $Title (exit code $LASTEXITCODE)"
    }
}

if (-not $PublishOnly) {
    Invoke-Step "Build solution ($Configuration)" {
        $buildArgs = @('build', $solution, '-c', $Configuration, '-nr:false', '-m:1', '-p:UseSharedCompilation=false')
        if ($NoRestore) { $buildArgs += '--no-restore' }
        & $Dotnet @buildArgs
    }

    if (-not $SkipTests) {
        Invoke-Step "Run Core tests ($Configuration)" {
            & $Dotnet run --project $coreTests -c $Configuration --no-build
        }

        Invoke-Step "Run App desktop tests ($Configuration)" {
            & $Dotnet run --project $appTests -c $Configuration --no-build
        }
    }
}

if (-not $SkipPublish -or $PublishOnly) {
    $version = Get-MsBuildProperty -XmlPath $propsPath -Name 'Version'
    if (-not $version) { throw "Version property not found in $propsPath" }
    $assemblyName = Get-MsBuildProperty -XmlPath $appProject -Name 'AssemblyName'
    if (-not $assemblyName) { $assemblyName = [System.IO.Path]::GetFileNameWithoutExtension($appProject) }

    Invoke-Step "Publish $rid single-file executable ($Configuration)" {
        $publishArgs = @(
            'publish', $appProject,
            '-c', $Configuration,
            '-r', $rid,
            '--self-contained', 'true',
            '-p:PublishSingleFile=true',
            '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-nr:false',
            '-m:1',
            '-p:UseSharedCompilation=false',
            '-o', $outputDir
        )
        if ($NoRestore) { $publishArgs += '--no-restore' }
        & $Dotnet @publishArgs
    }

    $releaseName = "$assemblyName-v$version-$rid.exe"
    $releasePath = Join-Path $outputDir $releaseName
    Move-Item -LiteralPath (Join-Path $outputDir "$assemblyName.exe") -Destination $releasePath -Force
    Get-ChildItem -LiteralPath $outputDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
    Copy-Item (Join-Path $repoRoot 'README.md') (Join-Path $outputDir '使用说明.md') -Force
    Write-Host "Published: $releasePath" -ForegroundColor Green
}

Write-Host "`nAll steps completed successfully." -ForegroundColor Green
