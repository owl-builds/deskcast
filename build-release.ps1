param(
    [string]$Version = "",
    [switch]$IncludeLite
)

$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$CsprojPath = Join-Path $RootDir "src\DeskCast\DeskCast.csproj"
$PublishRoot = Join-Path $RootDir "publish"
$StagingRoot = Join-Path $PublishRoot "_staging"

Push-Location $RootDir

try {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        if (-not (Test-Path $CsprojPath)) {
            throw "Project file not found: $CsprojPath"
        }
        [xml]$ProjectXml = Get-Content -Path $CsprojPath -Raw -Encoding UTF8
        $Version = [string]($ProjectXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    }

    $Version = $Version.Trim().TrimStart('v', 'V')
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Release version could not be resolved. Pass -Version or set <Version> in DeskCast.csproj."
    }

    $OutputDir = Join-Path $PublishRoot "v$Version"
    $StandaloneStaging = Join-Path $StagingRoot "standalone"
    $LiteStaging = Join-Path $StagingRoot "lite"

    Write-Host "=== DeskCast Release Build (v$Version) ===" -ForegroundColor Cyan

    Write-Host "[1/2] Running unit tests (Release)..." -ForegroundColor Yellow
    dotnet test DeskCast.sln -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE."
    }

    if (Test-Path $OutputDir) {
        Remove-Item -Path $OutputDir -Recurse -Force
    }
    New-Item -Path $OutputDir -ItemType Directory -Force | Out-Null

    if (Test-Path $StagingRoot) {
        Remove-Item -Path $StagingRoot -Recurse -Force
    }
    New-Item -Path $StandaloneStaging -ItemType Directory -Force | Out-Null

    # ВАЖНО: PublishTrimmed для WPF не использовать (ломает XAML и привязки).
    Write-Host "[2/2] Publishing Standalone single-file win-x64..." -ForegroundColor Yellow
    dotnet publish "src\DeskCast\DeskCast.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $StandaloneStaging
    if ($LASTEXITCODE -ne 0) {
        throw "Standalone dotnet publish failed with exit code $LASTEXITCODE."
    }

    $StandaloneSrc = Join-Path $StandaloneStaging "DeskCast.exe"
    if (-not (Test-Path $StandaloneSrc)) {
        throw "Expected standalone executable not found: $StandaloneSrc"
    }

    $StandaloneTarget = Join-Path $OutputDir "DeskCast-v$Version-win-x64.exe"
    Move-Item -Path $StandaloneSrc -Destination $StandaloneTarget -Force
    $StandaloneHash = (Get-FileHash -Path $StandaloneTarget -Algorithm SHA256).Hash.ToUpperInvariant()
    $StandaloneInfo = Get-Item $StandaloneTarget
    $StandaloneMb = [math]::Round($StandaloneInfo.Length / 1MB, 2)

    if ($IncludeLite) {
        New-Item -Path $LiteStaging -ItemType Directory -Force | Out-Null
        Write-Host "[+] Publishing optional Lite single-file win-x64..." -ForegroundColor Yellow
        dotnet publish "src\DeskCast\DeskCast.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o $LiteStaging
        if ($LASTEXITCODE -ne 0) {
            throw "Lite dotnet publish failed with exit code $LASTEXITCODE."
        }

        $LiteSrc = Join-Path $LiteStaging "DeskCast.exe"
        if (-not (Test-Path $LiteSrc)) {
            throw "Expected lite executable not found: $LiteSrc"
        }

        $LiteTarget = Join-Path $OutputDir "DeskCast-v$Version-win-x64-lite.exe"
        Move-Item -Path $LiteSrc -Destination $LiteTarget -Force
        $LiteHash = (Get-FileHash -Path $LiteTarget -Algorithm SHA256).Hash.ToUpperInvariant()
        $LiteInfo = Get-Item $LiteTarget
        $LiteMb = [math]::Round($LiteInfo.Length / 1MB, 2)
    }

    Write-Host ""
    Write-Host "=== Release Artifacts Ready: $OutputDir ===" -ForegroundColor Green
    Write-Host "Main:    $($StandaloneInfo.Name) | $StandaloneMb MB ($($StandaloneInfo.Length) bytes)" -ForegroundColor Green
    Write-Host "SHA-256: $StandaloneHash"
    if ($IncludeLite) {
        Write-Host "Lite:    $($LiteInfo.Name) | $LiteMb MB ($($LiteInfo.Length) bytes)" -ForegroundColor Green
        Write-Host "SHA-256: $LiteHash"
    }
}
finally {
    if (Test-Path $StagingRoot) {
        Remove-Item -Path $StagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Pop-Location
}
