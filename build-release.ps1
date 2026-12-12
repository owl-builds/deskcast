$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $RootDir

try {
    Write-Host "=== DeskCast Release Build ===" -ForegroundColor Cyan
    Write-Host "[1/2] Running unit tests (Release)..." -ForegroundColor Yellow
    dotnet test DeskCast.sln -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE."
    }

    $PublishDir = Join-Path $RootDir "publish"
    if (Test-Path $PublishDir) {
        Remove-Item -Path $PublishDir -Recurse -Force
    }

    Write-Host "[2/2] Publishing single-file win-x64 release..." -ForegroundColor Yellow
    dotnet publish "src\DeskCast\DeskCast.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o $PublishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    $ExePath = Join-Path $PublishDir "DeskCast.exe"
    if (-not (Test-Path $ExePath)) {
        throw "Expected output executable not found: $ExePath"
    }

    $FileInfo = Get-Item $ExePath
    $SizeMb = [math]::Round($FileInfo.Length / 1MB, 2)
    Write-Host "Success: $($FileInfo.FullName) ($SizeMb MB)" -ForegroundColor Green
}
finally {
    Pop-Location
}
