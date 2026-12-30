# Contributing

Спасибо, что хочешь помочь PuntoVoice. Проект небольшой, поэтому правила простые.

## Требования

- Windows 10 (1809+) или Windows 11, x64.
- .NET 8 SDK.
- Microsoft Visual C++ Redistributable 2015–2022 x64 (нужен для нативных библиотек TinyASR/LLamaSharp; для сборки и юнит-тестов обычно не обязателен).

## Сборка и тесты

```powershell
dotnet restore PuntoVoice.sln
dotnet build PuntoVoice.sln -c Release
dotnet test PuntoVoice.sln -c Release
```

Публикация:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1
```

## Архитектурные правила

- Зависимости направлены только внутрь: `App → Infrastructure → Application → Core`.
- `PuntoVoice.Core` не знает о Win32, WinForms, NAudio, TinyASR и LLamaSharp.
- `PuntoVoice.Application` не ссылается на инфраструктуру и UI; всё общение с внешним миром — через порты из `Application/Abstractions`.
- `PuntoVoice.Infrastructure` содержит адаптеры Windows/NAudio/TinyASR (P/Invoke к `tinyasr.dll`)/LLamaSharp.
- `PuntoVoice.App` — единственное место, где собирается граф объектов (`AppComposition`) и происходит маршалинг в UI-поток.
- Новую функциональность оформляй через существующие порты или добавляй новый порт, а не тащи Win32/UI в Application.
- Подробности — в [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).

## Что проверять перед PR

- [ ] `dotnet build PuntoVoice.sln -c Release` проходит без предупреждений.
- [ ] `dotnet test PuntoVoice.sln -c Release` — все тесты зелёные.
- [ ] Добавлены/обновлены тесты для новой логики.
- [ ] Обновлены `README.md` / `docs/ARCHITECTURE.md` / `CHANGELOG.md`, если изменилось поведение.
- [ ] Ручной smoke-тест: приложение стартует, хоткей `Shift+Space` работает, короткий тап вставляет пробел, удержание запускает запись и живой предпросмотр (окно растёт по высоте на длинном тексте), `Ctrl` во время записи показывает перечёркнутый значок `AI` и пропускает ИИ-улучшение, `Shift+V` печатает `V`, сообщение «Речь не распознана» показывается только в попапе.

## Стиль кода

- C# 12, nullable reference types включены, неявные `using` включены.
- Комментарии — только там, где объясняют причину решения, а не «что делает код».
- Без сторонних библиотек без необходимости; новые NuGet-пакеты обсуждай в issue.
- Не коммить `bin/`, `obj/`, `publish/`, файлы моделей (`*.bin`, `*.tzf`, `*.onnx`, `*.tpar`, `*.gguf`), логи и локальные настройки — они в `.gitignore`. Исключение — `native/tinyasr/win-x64/tinyasr.dll`, который лежит в репозитории осознанно для сборки без Rust-тулчейна.

## Сообщения об ошибках

Прикладывай:

- версию Windows и сборки PuntoVoice;
- шаги воспроизведения;
- фрагмент `%LOCALAPPDATA%\PuntoVoice\logs\puntovoice.log`;
- какое приложение было целевым и какая раскладка активна.
