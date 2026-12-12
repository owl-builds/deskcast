# Регламент выпуска релизов DeskCast

Все релизы DeskCast выпускаются в едином формате: две однофайловые сборки для Windows 10/11 (`win-x64`) с обязательным прогоном Release-тестов и контрольными суммами SHA-256.

---

## 1. Подготовка версии

1. Убедиться, что все изменения в `main` закоммичены и рабочий каталог чист.
2. Обновить `<Version>X.Y.Z</Version>` в `src\DeskCast\DeskCast.csproj`.
3. Обновить `STATE.md` с актуальным статусом и результатами проверок.

---

## 2. Сборка артефактов (`build-release.ps1`)

Запустить из корня репозитория:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-release.ps1 -Version "X.Y.Z"
```

Если `-Version` не указан, скрипт автоматически считывает `<Version>` из `src\DeskCast\DeskCast.csproj`.

### Что выполняет скрипт

1. **Прогон всех тестов в Release:**
   ```powershell
   dotnet test DeskCast.sln -c Release
   ```
   При падении хотя бы одного теста сборка немедленно прерывается.

2. **Сборка №1 — Standalone (основная, не требует установки .NET):**
   ```powershell
   dotnet publish "src\DeskCast\DeskCast.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
   ```
   - Итоговые файлы в `publish\v<Version>\`:
     - `DeskCast-v<Version>-win-x64-standalone.exe` (~65–75 МБ)
     - `DeskCast-v<Version>-win-x64-standalone.exe.sha256`

3. **Сборка №2 — Lite (компактная, для ПК с уже установленным .NET 8 Desktop Runtime x64):**
   ```powershell
   dotnet publish "src\DeskCast\DeskCast.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none
   ```
   - Итоговые файлы в `publish\v<Version>\`:
     - `DeskCast-v<Version>-win-x64-lite.exe` (~6 МБ)
     - `DeskCast-v<Version>-win-x64-lite.exe.sha256`

> **Важно:** категорически запрещено включать `-p:PublishTrimmed=true` для WPF-проекта — тримминг ломает XAML, рефлексию и привязки данных (bindings) в рантайме.

---

## 3. Публикация на GitHub Releases

Создать тег и релиз через `gh` (при необходимости указать полный путь к `gh.exe`) с загрузкой всех 4 файлов из `publish\v<Version>\`:

```powershell
gh release create vX.Y.Z `
  "publish\vX.Y.Z\DeskCast-vX.Y.Z-win-x64-standalone.exe" `
  "publish\vX.Y.Z\DeskCast-vX.Y.Z-win-x64-standalone.exe.sha256" `
  "publish\vX.Y.Z\DeskCast-vX.Y.Z-win-x64-lite.exe" `
  "publish\vX.Y.Z\DeskCast-vX.Y.Z-win-x64-lite.exe.sha256" `
  --title "DeskCast vX.Y.Z" `
  --notes-file ".temp\release-notes-vX.Y.Z.md"
```

Для обновления существующего релиза используются `gh release upload vX.Y.Z ... --clobber` и `gh release edit vX.Y.Z --notes-file ...`.

---

## 4. Обязательный шаблон описания релиза

Описание должно быть понятным обычному пользователю Windows (без перегруза техническим жаргоном в основном списке возможностей) и обязательно содержать все 4 блока:

```markdown
## DeskCast vX.Y.Z

Краткое описание релиза (1–2 предложения).

### Какой файл скачать
- **`DeskCast-vX.Y.Z-win-x64-standalone.exe` (рекомендуется)** — всё внутри (~XX.XX МБ), запускается сразу на Windows 10/11 (x64) без установки `.NET`.
- **`DeskCast-vX.Y.Z-win-x64-lite.exe`** — компактная версия (~X.XX МБ), если у вас уже установлен `.NET 8 Desktop Runtime (x64)`.

### Основные возможности / Что нового
- Список изменений и ключевых функций простым языком.
- **Под капотом:** одна короткая строка о стеке и архитектуре (без жаргона в основных пунктах).

### Важно перед первым запуском
- **Предупреждение Windows SmartScreen:** `.exe` пока не имеет платной цифровой подписи, поэтому Windows может показать экран «Система Windows защитила ваш компьютер» — нажмите **«Подробнее» → «Выполнить в любом случае»**. Весь исходный код открыт в этом репозитории, а целостность файлов можно проверить по SHA-256 ниже.
- **Окна от имени администратора:** если часть программ (например, Диспетчер задач или некоторые игры/лаунчеры) запущены с правами администратора, Windows не позволяет обычной программе их перемещать — DeskCast безопасно их пропустит. Чтобы управлять и ими, запустите DeskCast от имени администратора.
- **Совместимость:** Windows 10 / 11 (64-bit). Работает полностью офлайн, настройки и пресеты хранятся локально в `%AppData%\DeskCast\`.

### Проверка и контрольные суммы
- **Тесты:** N/N xUnit-тестов пройдено (Release)

| Файл | Назначение | Размер | SHA-256 |
|---|---|---:|---|
| `DeskCast-vX.Y.Z-win-x64-standalone.exe` | Автономный (без установки .NET) | XX.XX MB | `<SHA256_STANDALONE>` |
| `DeskCast-vX.Y.Z-win-x64-lite.exe` | Компактный (нужен .NET 8 Desktop Runtime x64) | X.XX MB | `<SHA256_LITE>` |
```
