[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$RuntimeIdentifier = "win-x64",
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"
$solution = Join-Path $PSScriptRoot "..\MovieManager.sln"
$project = Join-Path $PSScriptRoot "..\src\MovieManager.Desktop\MovieManager.Desktop.csproj"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET SDK is not installed. Install the .NET 11 SDK and Windows Desktop targeting pack."
}

$version = (& dotnet --version).Trim()
Write-Host "Using .NET SDK $version"
if ([version]($version.Split('-')[0]) -lt [version]"11.0.100") {
    throw "MovieManager targets .NET 11. Install .NET SDK 11.0.100 or newer."
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $PSScriptRoot "..\artifacts\publish\$RuntimeIdentifier"
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path $OutputDirectory) {
    Remove-Item $OutputDirectory -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

Write-Host "Restoring solution for $RuntimeIdentifier..."
dotnet restore $solution --runtime $RuntimeIdentifier
if ($LASTEXITCODE -ne 0) { throw "Solution restore failed." }

Write-Host "Building solution ($Configuration, $RuntimeIdentifier)..."
dotnet build $solution --configuration $Configuration --runtime $RuntimeIdentifier --no-restore
if ($LASTEXITCODE -ne 0) { throw "Solution build failed." }

Write-Host "Publishing self-contained Windows application..."
dotnet publish $project --configuration $Configuration --runtime $RuntimeIdentifier `
    --self-contained true --no-restore `
    -p:PublishSingleFile=false -p:PublishTrimmed=false `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:DebugSymbols=false `
    --output $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed." }

$exe = Join-Path $OutputDirectory "MovieManager.Desktop.exe"
if (-not (Test-Path $exe)) { throw "Publish completed but MovieManager.Desktop.exe was not found." }

$files = Get-ChildItem $OutputDirectory -File -Recurse
if ($files.Count -lt 2) { throw "Publish output looks incomplete (only $($files.Count) file(s))." }
$manifest = foreach ($file in $files | Sort-Object FullName) {
    $relative = $file.FullName.Substring($OutputDirectory.Length).TrimStart('\','/')
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    [PSCustomObject]@{ Path = $relative; SizeBytes = $file.Length; SHA256 = $hash }
}
$manifest | Export-Csv -LiteralPath (Join-Path $OutputDirectory 'SHA256-MANIFEST.csv') -NoTypeInformation -Encoding UTF8

$releaseInfo = @"
MovieManager release package
Version: 0.2.0
Runtime: $RuntimeIdentifier
Configuration: $Configuration
BuiltUtc: $([DateTime]::UtcNow.ToString('O'))
Executable: MovieManager.Desktop.exe
Data directory: %LOCALAPPDATA%\MovieManager (not included in installer)
"@
Set-Content -LiteralPath (Join-Path $OutputDirectory 'RELEASE-INFO.txt') -Value $releaseInfo -Encoding UTF8

Write-Host "Release output verified: $exe"
Write-Host "Files: $($files.Count); total bytes: $(($files | Measure-Object Length -Sum).Sum)"
Write-Host "Next: compile installer/MovieManager.iss with Inno Setup, then test fresh install and upgrade on Windows."
