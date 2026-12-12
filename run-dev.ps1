Set-Location "D:\Projects\DeskCast"
$host.UI.RawUI.WindowTitle = "DeskCast Dev"
Write-Host "Сборка и запуск DeskCast..." -ForegroundColor Cyan
dotnet run --project src\DeskCast\DeskCast.csproj
if ($LASTEXITCODE -ne 0) {
    Write-Host "`nавершилось с ошибкой (код $LASTEXITCODE)." -ForegroundColor Red
    $log = "$env:APPDATA\DeskCast\logs\deskcast.log"
    if (Test-Path $log) {
        Write-Host "--- оследние строки deskcast.log ---" -ForegroundColor Yellow
        Get-Content $log -Tail 25
    }
}
