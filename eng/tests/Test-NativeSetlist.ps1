# Runs the native fixture or packages the browsing benchmark for another Windows PC.
param(
    [switch]$DisplaySettings,
    [switch]$SyncReport,
    [switch]$SongBrowser,
    [switch]$CaptureScreenshots,
    [switch]$BrowseBenchmark,
    [switch]$PackageBrowseBenchmark,
    [switch]$ProfileBrowseBenchmark,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier = 'win-x64'
)

$ErrorActionPreference = 'Stop'
if ($BrowseBenchmark -and $PackageBrowseBenchmark) { throw 'Choose whether to run or package the benchmark.' }
if ($ProfileBrowseBenchmark -and !$BrowseBenchmark -and !$PackageBrowseBenchmark) { throw 'Choose whether to run or package the phase profile.' }
if ($DisplaySettings -and ($BrowseBenchmark -or $PackageBrowseBenchmark)) { throw 'Choose display settings or the browsing benchmark.' }
if ($SyncReport -and ($DisplaySettings -or $BrowseBenchmark -or $PackageBrowseBenchmark)) { throw 'Run the sync report check on its own.' }
if ($SongBrowser -and ($DisplaySettings -or $SyncReport -or $BrowseBenchmark -or $PackageBrowseBenchmark)) { throw 'Run the song browser check on its own.' }
$profileBuild = @()
$benchmarkArgs = @('--browse-benchmark')
if ($ProfileBrowseBenchmark)
{
    $profileBuild += '-p:ChordBookBrowseProfile=true'
    $benchmarkArgs += '--profile-browse-benchmark'
}
$repoDirectory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$fixtureDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ChordBookSetlistSmoke-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureDirectory | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeSetlistSmoke.cs') -Destination (Join-Path $fixtureDirectory 'Program.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeImportReviewSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeImportReviewSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeSongBrowserSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeSongBrowserSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeSongBrowserBenchmark.cs') -Destination (Join-Path $fixtureDirectory 'NativeSongBrowserBenchmark.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeKeyboardSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeKeyboardSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SyntheticPdf.cs') -Destination (Join-Path $fixtureDirectory 'SyntheticPdf.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeSongMetadataSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeSongMetadataSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeBookStartupSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeBookStartupSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeFileOpeningSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeFileOpeningSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeMetadataImportSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeMetadataImportSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeViewSortSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeViewSortSmoke.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeOutputEditorSmoke.cs') -Destination (Join-Path $fixtureDirectory 'NativeOutputEditorSmoke.cs')
Copy-Item -LiteralPath (Join-Path $repoDirectory 'global.json') -Destination (Join-Path $fixtureDirectory 'global.json')
$resources = [IO.File]::ReadAllText((Join-Path $repoDirectory 'src/Menees.Chords.Book.Maui/App.xaml')).Replace('Menees.Chords.Book.Maui.App', 'SetlistSmoke.SmokeMauiApp')
[IO.File]::WriteAllText((Join-Path $fixtureDirectory 'SmokeMauiApp.xaml'), $resources, [Text.UTF8Encoding]::new($false))
$applicationXaml = '<maui:MauiWinUIApplication x:Class="SetlistSmoke.SmokeWindowsApp" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:maui="using:Microsoft.Maui" />'
[IO.File]::WriteAllText((Join-Path $fixtureDirectory 'SmokeApp.xaml'), $applicationXaml, [Text.UTF8Encoding]::new($false))
[xml]$packages = Get-Content -LiteralPath (Join-Path $repoDirectory 'Directory.Packages.props')
$mauiVersion = ($packages.Project.ItemGroup.PackageVersion | Where-Object Include -eq 'Microsoft.Maui.Controls').Version
$project = [Security.SecurityElement]::Escape((Join-Path $repoDirectory 'src/Menees.Chords.Book.Maui/Menees.Chords.Book.Maui.csproj'))
[xml]$appProject = Get-Content -LiteralPath (Join-Path $repoDirectory 'src/Menees.Chords.Book.Maui/Menees.Chords.Book.Maui.csproj')
$collectionHandler = $appProject.Project.PropertyGroup.UseWindowsCollectionView2Handler
$selfContainedWindows = if ($PackageBrowseBenchmark) { '<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>' } else { '' }
# The fixture owns Windows App SDK deployment. The app project is loaded as a library.
$referenceOptions = if ($PackageBrowseBenchmark) {
    ' AdditionalProperties="WindowsAppSDKSelfContained=false;WindowsAppSdkBootstrapInitialize=false"'
} else { '' }
$projectText = @"
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net11.0-windows10.0.19041.0</TargetFramework><UseWinUI>true</UseWinUI><UseMaui>true</UseMaui><UseWindowsCollectionView2Handler>$collectionHandler</UseWindowsCollectionView2Handler><WindowsPackageType>None</WindowsPackageType><RuntimeIdentifier>$RuntimeIdentifier</RuntimeIdentifier><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><DefineConstants>DISABLE_XAML_GENERATED_MAIN</DefineConstants><DefaultLanguage>en-US</DefaultLanguage><SatelliteResourceLanguages>en-US</SatelliteResourceLanguages>$selfContainedWindows</PropertyGroup>
<ItemGroup><Page Remove="SmokeApp.xaml;SmokeMauiApp.xaml" /><MauiXaml Remove="SmokeApp.xaml" /><ApplicationDefinition Include="SmokeApp.xaml" /><PackageReference Include="Microsoft.Maui.Controls" Version="$mauiVersion" /><ProjectReference Include="$project"$referenceOptions /></ItemGroup>
</Project>
"@
[IO.File]::WriteAllText((Join-Path $fixtureDirectory 'Smoke.csproj'), ($projectText -replace '\r?\n', "`r`n"), [Text.UTF8Encoding]::new($false))
if ($PackageBrowseBenchmark)
{
    $outputDirectory = Join-Path $fixtureDirectory 'Portable'
    dotnet publish (Join-Path $fixtureDirectory 'Smoke.csproj') --configuration Release --self-contained true -m:1 -nr:false `
        -p:PublishSingleFile=false -p:PublishTrimmed=false --output $outputDirectory @profileBuild
    if ($LASTEXITCODE -ne 0) { throw "Benchmark publish failed. Fixture: $fixtureDirectory" }
    foreach ($required in @('Smoke.exe', 'coreclr.dll', 'Microsoft.ui.xaml.dll', 'Viewer\viewer.html'))
    {
        if (!(Test-Path -LiteralPath (Join-Path $outputDirectory $required) -PathType Leaf))
        {
            throw "Benchmark publish is missing $required. Fixture: $fixtureDirectory"
        }
    }

    $launcher = @'
@echo off
setlocal
pushd "%~dp0" || exit /b 1
if exist result.txt del result.txt
if exist trace.txt del trace.txt
echo Running the ChordBook 10,000-song benchmark. Keep its window visible.
start "" /wait "Smoke.exe" __BENCHMARK_ARGS__
if exist result.txt (
    start "" notepad.exe "%CD%\result.txt"
) else if exist trace.txt (
    start "" notepad.exe "%CD%\trace.txt"
) else (
    echo The benchmark exited before it could write a report. Run it from a writable local folder with WebView2 installed.
    pause
)
popd
'@
    $launcher = $launcher.Replace('__BENCHMARK_ARGS__', ($benchmarkArgs -join ' '))
    [IO.File]::WriteAllText((Join-Path $outputDirectory 'Run Benchmark.cmd'), ($launcher -replace '\r?\n', "`r`n"), [Text.Encoding]::ASCII)
    $artifacts = Join-Path $repoDirectory 'artifacts'
    New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
    $packageName = if ($ProfileBrowseBenchmark) { 'ChordBook-BrowseProfile' } else { 'ChordBook-BrowseBenchmark' }
    $archive = Join-Path $artifacts "$packageName-$RuntimeIdentifier-$(Get-Date -Format 'yyyyMMdd-HHmmss').zip"
    Compress-Archive -Path (Join-Path $outputDirectory '*') -DestinationPath $archive
    "Portable benchmark: $archive"
    "Unpacked benchmark: $outputDirectory"
    return
}

$startupFile = Join-Path $fixtureDirectory 'Startup Ω sheet.cho'
[IO.File]::WriteAllText($startupFile, "{title: Startup activation}`r`n[C]Synthetic startup source", [Text.UTF8Encoding]::new($false))
if ($BrowseBenchmark)
{
    dotnet run --configuration Release --project (Join-Path $fixtureDirectory 'Smoke.csproj') @profileBuild -- @benchmarkArgs
}
elseif ($DisplaySettings)
{
    dotnet run --project (Join-Path $fixtureDirectory 'Smoke.csproj') -- --display-settings
}
elseif ($SyncReport)
{
    dotnet run --project (Join-Path $fixtureDirectory 'Smoke.csproj') -- --sync-report
}
elseif ($SongBrowser)
{
    dotnet run --project (Join-Path $fixtureDirectory 'Smoke.csproj') -- --song-browser
}
else
{
    $previousCapture = $env:CHORDBOOK_SMOKE_CAPTURE_SCREENSHOTS
    $previousPhase = $env:CHORDBOOK_SMOKE_PHASE
    try
    {
        if ($CaptureScreenshots) { $env:CHORDBOOK_SMOKE_CAPTURE_SCREENSHOTS = '1' }
        $fixtureProject = Join-Path $fixtureDirectory 'Smoke.csproj'
        dotnet build $fixtureProject
        if ($LASTEXITCODE -ne 0) { throw "Native acceptance build failed. Fixture: $fixtureDirectory" }
        foreach ($phase in @('Browser', 'Setlists', 'Editor', 'Sync'))
        {
            $env:CHORDBOOK_SMOKE_PHASE = $phase
            dotnet run --no-build --project $fixtureProject -- --open $startupFile
            $runExitCode = $LASTEXITCODE
            $result = Get-ChildItem -LiteralPath (Join-Path $fixtureDirectory 'bin') -Filter result.txt -Recurse |
                Where-Object { $_.Directory.Name -eq $phase } | Select-Object -First 1
            if (!$result) { throw "The $phase phase produced no result (exit $runExitCode). Fixture: $fixtureDirectory" }
            $message = [IO.File]::ReadAllText($result.FullName)
            $message
            if ($runExitCode -ne 0 -or !$message.StartsWith('PASS:'))
            {
                throw "The $phase phase failed (exit $runExitCode). Fixture: $fixtureDirectory"
            }
        }
        "PASS: Full Windows acceptance completed all four phases. Fixture: $fixtureDirectory"
        return
    }
    finally
    {
        $env:CHORDBOOK_SMOKE_CAPTURE_SCREENSHOTS = $previousCapture
        $env:CHORDBOOK_SMOKE_PHASE = $previousPhase
    }
}
$runExitCode = $LASTEXITCODE
$resultFile = Get-ChildItem -LiteralPath (Join-Path $fixtureDirectory 'bin') -Filter result.txt -Recurse | Select-Object -First 1
if ($null -eq $resultFile) { throw "Native setlist check produced no result (exit $runExitCode). Fixture: $fixtureDirectory" }
$message = [IO.File]::ReadAllText($resultFile.FullName)
$message
"Capture and disposable fixture: $fixtureDirectory"
if ($runExitCode -ne 0 -or !$message.StartsWith('PASS:')) { throw 'Native setlist check failed.' }
