# PuntoVoice

[![CI](https://github.com/duke009/PuntoVoice/actions/workflows/ci.yml/badge.svg)](https://github.com/duke009/PuntoVoice/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/duke009/PuntoVoice?include_prereleases&sort=semver)](https://github.com/duke009/PuntoVoice/releases/latest)

![PuntoVoice](docs/images/punto-voice-hero.png)

Резидентное приложение для Windows: **офлайн голосовой ввод по удержанию `Shift+Space`** в любое активное поле ввода.

Зажимаете `Shift` и `Space`, говорите — прямо во время речи внизу экрана появляется **живой предпросмотр текста**. Отпускаете клавиши — приложение делает финальный проход распознавания, при необходимости улучшает текст локальной языковой моделью и вставляет его в позицию курсора. Язык определяется по **раскладке клавиатуры активного окна**: русская → `ru`, английская → `en`.

Распознавание работает **локально на CPU** на движке [TinyASR](https://github.com/dkaraush/tinyasr) (модель Telegram, Apache-2.0): пак `en-ru-uk` занимает ≈38 МБ, поддерживает пунктуацию, заглавные, VAD, таймкоды, streaming и full-context second pass. Интернет нужен только для скачивания моделей. Дальше приложение полностью офлайн.

---

## Скачать

Готовые сборки публикуются в [GitHub Releases](https://github.com/duke009/PuntoVoice/releases/latest):

| Файл | Что это |
|---|---|
| `PuntoVoice-<версия>-win-x64-selfcontained.zip` | **Рекомендуется.** Самодостаточная сборка: .NET Runtime уже внутри. Распакуйте архив и запустите `PuntoVoice.exe`. |
| `PuntoVoice-<версия>-win-x64-framework-dependent.zip` | Компактный вариант. Требует установленный [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). |
| `SHA256SUMS.txt` | Контрольные суммы SHA-256 для архивов. |

Модель распознавания TinyASR (≈38 МБ) в архив не входит: она скачается автоматически при первом запуске в `%LOCALAPPDATA%\PuntoVoice\models\tinyasr`. Для полностью офлайн-старта положите туда файлы `en-ru-uk.tzf`, `silero_vad.onnx` и `tinypar.tpar` заранее.

ИИ-модели для улучшения текста (≈940 МБ для RU и ≈1,07 ГБ для EN) тоже не входят в архив: они скачиваются при первом использовании языка, если включено ИИ-улучшение и доступен GPU.

---

## Возможности

- **Живой предпросмотр текста.** Пока вы говорите, TinyASR в потоковом режиме обновляет текст в оверлее. Текст переносится на несколько строк, а окно растёт по высоте (до 62% экрана) — начало длинной диктовки всегда видно. После отпускания клавиш выполняется быстрый full-context second pass по всей записи — итоговый текст точнее предпросмотра.
- **TinyASR вместо Whisper.** Локальное распознавание на CPU (Rust/SIMD), модель ≈38 МБ на три языка (RU/EN/UK; в приложении используются RU и EN). Не требует GPU и не занимает видеопамять.
- **ИИ-улучшение текста (выключено по умолчанию).** Включается галочкой в настройках. Локальная LLM 1.5B (LLamaSharp + Vulkan) убирает слова-паразиты, повторы, поправляет пунктуацию и окончания. RU — `Vikhr-Qwen-2.5-1.5B` (≈940 МБ), EN — `Qwen2.5-1.5B` (≈1,07 ГБ). Работает только при включённом GPU/Vulkan; на CPU шаг пропускается.
- **Вставка без ИИ по `Ctrl`.** Если при отпускании `Shift+Space` удерживать `Ctrl` (нажать его можно в любой момент во время записи), вторая модель не вызывается — вставляется чистый текст TinyASR. В оверлее появляется перечёркнутый красный значок `AI` и подпись «Ctrl — без ИИ-улучшения».
- **Enter после вставки (опционально).** Включите «Нажимать Enter после вставки» в настройках или в контекстном меню иконки в трее — после каждого текста будет нажиматься Enter (удобно для отправки сообщений в Telegram и других мессенджерах).
- **Надёжный fallback.** Если LLM не загрузилась, ответ не прошёл guardrails или превышен таймаут (8 с), вставляется исходный текст TinyASR. Если не удалась потоковая сессия, финальный текст всё равно распознаётся по записанному аудио.
- **Сообщения без лишних всплывашек.** Предупреждения вроде «Речь не распознана» показываются только в экранном попапе, без Windows-уведомлений.
- **Автовыбор языка** по раскладке активного окна.
- **`Shift+Space` без конфликтов.** Удержание — запись, короткое нажатие (<250 мс) — обычный пробел. `Caps Lock` и `Shift+V` свободны.
- **Два способа вставки:** Unicode-ввод по умолчанию (не трогает буфер обмена) или через буфер обмена (`Ctrl+V`).
- **Офлайн и приватность.** Нет облака, аккаунтов, рекламы и телеметрии. Исходный код открыт под MIT; TinyASR распространяется под Apache-2.0.
- **Аккуратный оверлей:** уровень микрофона, язык с флагом, статус этапа, живой предпросмотр и значок отключённого ИИ при `Ctrl`; не забирает фокус.
- **Трей:** настройки, перезагрузка модели распознавания, чекбокс «Нажимать Enter после вставки», автозапуск.
- **Лёгкая поставка:** один exe + `tinyasr.dll` + нативный Vulkan-рантайм LLM; без Python, установщика и админских прав.
- **104 модульных теста** на state machine, guardrails, настройки, потоковый предпросмотр, автонажатие Enter, менеджер моделей и жест.

---

## Требования

- Windows 10 (1809+) или Windows 11, **x64**.
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) — для сборки из исходников (или .NET 8 Desktop Runtime для компактной сборки).
- Microsoft Visual C++ Redistributable 2015–2022 **x64** — может понадобиться для нативных библиотек.
- Для распознавания GPU не нужен: TinyASR работает на CPU.
- Для ИИ-улучшения текста — GPU с Vulkan (NVIDIA/AMD/Intel) и ≈1 ГБ свободного места на язык. Без GPU шаг улучшения пропускается.

---

## Сборка и запуск

```powershell
dotnet restore PuntoVoice.sln
dotnet build PuntoVoice.sln -c Release
dotnet run --project src\PuntoVoice.App\PuntoVoice.App.csproj -c Release
```

После запуска приложение появится в системном трее. При первом запуске оно скачает модель TinyASR (≈38 МБ) в `%LOCALAPPDATA%\PuntoVoice\models\tinyasr` и покажет прогресс.

### Публикация

```powershell
# Требуется установленный .NET 8 Desktop Runtime на целевой машине
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1

# Самодостаточная сборка (включает .NET Runtime)
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -SelfContained -Zip
```

Нативный `tinyasr.dll` лежит в `native\tinyasr\win-x64` и копируется в сборку автоматически. Перед сборкой DLL из исходников TinyASR (Rust) её нужно обновить вручную; исходники библиотеки и лицензия Apache-2.0 — в `native\tinyasr`.

### Релизы на GitHub

Релиз собирается workflow [`.github/workflows/release.yml`](.github/workflows/release.yml) по тегу `v*` или вручную через **Actions → Release → Run workflow**: два zip-архива win-x64 и `SHA256SUMS.txt`.

---

## Как пользоваться

1. Запустите `PuntoVoice.exe` и дождитесь уведомления «Модель распознавания готова (TinyASR (CPU))».
2. Поставьте курсор в любое поле ввода: браузер, Telegram, Word, блокнот, IDE, терминал.
3. **Зажмите `Shift` и `Space`** — появится индикатор «Слушаю…» с меткой языка. Говорите: через ~0,3 с после начала речи в оверлее начнёт появляться живой предпросмотр.
4. Отпустите `Space` или `Shift` — индикатор сменится на «Распознаю…», затем (если включено ИИ-улучшение) на «Улучшаю текст…», затем «Вставляю текст…».
5. Текст появится в поле. При первом использовании ИИ-улучшения для языка скачается текстовая LLM (прогресс виден в оверлее и трее).
6. **Нужно вставить без ИИ-улучшения?** Нажмите и удерживайте `Ctrl` перед тем, как отпустить `Shift+Space`. В оверлее появится перечёркнутый красный значок `AI` и подпись «Ctrl — без ИИ-улучшения»: текст TinyASR будет вставлен сразу, без вызова второй модели.
7. **Нужно сразу отправить сообщение?** Включите «Нажимать Enter после вставки» в настройках или в контекстном меню иконки в трее — после вставки текста PuntoVoice нажмёт `Enter`. Сам текст диктовки всегда вставляется одной строкой: абзацные переносы TinyASR превращаются в пробелы и не отправляют сообщение раньше времени.

Во время записи `Space` **не печатается**. Короткое нажатие `Shift+Space` (<250 мс) вставляет обычный пробел.

### Живой предпросмотр

- Аудио с микрофона идёт в потоковую сессию TinyASR чанками по 50 мс; сессия обрабатывает их блоками по 320 мс и отдаёт `partial`/`commit` события.
- В оверлее показывается весь текущий текст с переносом на несколько строк; окно растёт по высоте по мере диктовки (до 62% высоты экрана), поэтому начало текста всегда видно. Если текст не помещается, показывается начало с многоточием в конце.
- Предпросмотр может отличаться от финального текста: при отпускании клавиш потоковая сессия останавливается и запускается **full-context second pass** по всей записи (beam=4, с абзацами). Он занимает ~0,08–0,12 с на фразе 4–7 с и даёт более точный результат.
- Предпросмотр работает всегда, когда модель загружена; отключать его отдельно не нужно.

---

## Распознавание: TinyASR

Модель: `en-ru-uk.tzf` (Zapformer INT4, ~60M параметров), `silero_vad.onnx` (VAD), `tinypar.tpar` (абзацы). Общий размер после распаковки ≈38 МБ; скачиваются сжатыми `.gz` с Hugging Face (`TelegramMessenger/TinyASR`).

- Язык выбирается по раскладке (`ru`/`en`) и передаётся в TinyASR явно.
- Потоковый режим: `tinyasr_session_*` (greedy partial-текст, обновления ~3 раза в секунду).
- Финальный режим: `tinyasr_file_*` (full-context, beam=4, sliding window).
- Встроенные VAD, пунктуация, заглавные буквы, таймкоды и разбиение на абзацы; приложение дополнительно очищает текст `TranscriptFormatter`.
- Замеры на i5-1155G7 (4 потока): финальный проход по фразе 3,8–6,8 с — **≈76–115 мс**, потоковая обработка успевает в реальном времени; загрузка модели — ~0,25 с.
- Модель хранится в `%LOCALAPPDATA%\PuntoVoice\models\tinyasr`; при повреждении файла удалите папку `tinyasr` и перезапустите приложение.

### Сравнение с Whisper (по бенчмарку TinyASR, WER)

| Язык / датасет | TinyASR | Whisper small | Whisper base | Whisper large-v3 |
|---|---:|---:|---:|---:|
| RU FLEURS | **5,11%** | 10,01% | 20,18% | 3,37% |
| RU Common Voice 17 | **7,58%** | 17,14% | 35,59% | 5,17% |
| RU GOLOS | **16,69%** | 29,65% | 50,48% | 14,32% |
| EN FLEURS | 7,77% | **6,69%** | 11,67% | 4,09% |
| EN Common Voice 17 | **13,48%** | 14,89% | 21,66% | 8,50% |

На русском TinyASR заметно точнее Whisper `small`/`base` при меньшем размере и без GPU; на английском — примерно на уровне `small`. Бенчмарк вендорский, поэтому итог проверялся и на реальных TTS-примерах в PoC.

---

## ИИ-улучшение текста

Опциональный шаг после распознавания: локальная LLM приводит в порядок пунктуацию, окончания, согласование, повторы и слова-паразиты. Ничего не отправляется в облако.

| Язык | Модель | Размер | Файл |
|---|---|---:|---|
| RU | `Vikhr-Qwen-2.5-1.5B-Instruct` (Q4_K_M) | ≈940 МБ | `Vikhr-Qwen-2.5-1.5b-Instruct-Q4_K_M.gguf` |
| EN | `Qwen2.5-1.5B-Instruct` (Q4_K_M) | ≈1,07 ГБ | `qwen2.5-1.5b-instruct-q4_k_m.gguf` |

- Модели скачиваются с ModelScope параллельными HTTP-чанками в `%LOCALAPPDATA%\PuntoVoice\text-models`.
- ИИ-улучшение выключено по умолчанию; включается галочкой «Улучшать текст с помощью ИИ». Выполняется только если включена настройка GPU и доступен Vulkan: на CPU шаг пропускается, чтобы не добавлять секунды к вводу.
- Короткие фразы (<4 слов) в LLM не отправляются.
- Текст передаётся в теге `<transcript>` как данные; guardrails отклоняют ответы-пояснения, стихи, переводы, ответы на вопросы, изменение чисел/ссылок, разметку и слишком далёкие от исходника варианты.
- При отказе guardrails, ошибке загрузки/инференса или таймауте (8 с) вставляется исходный текст TinyASR. После первой ошибки загрузки Vulkan-модели ИИ-улучшение отключается до перезапуска.
- В памяти держится только модель текущего языка; при смене языка предыдущая выгружается.

---

## Настройки

Правый клик по иконке в трее → **Настройки…** (или двойной клик).

- **Способ вставки** — Unicode-ввод (рекомендуется) или через буфер обмена (`Ctrl+V`).
- **Микрофон** — системный по умолчанию или конкретное устройство.
- **Добавлять пробел в конце текста** — включено по умолчанию.
- **Показывать индикатор** — оверлей с уровнем микрофона, языком и живым предпросмотром.
- **Запускать при входе в Windows** — автозапуск через `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
- **Использовать GPU (Vulkan) для ИИ-улучшения текста** — включено по умолчанию; влияет только на LLM, распознавание всегда идёт на CPU.
- **Улучшать текст с помощью ИИ** — **выключено по умолчанию**; при включении модель ~1 ГБ на язык скачается при первом использовании.
- **Нажимать Enter после вставки текста** — выключено по умолчанию; дублируется чекбоксом в контекстном меню иконки в трее (можно переключать без открытия настроек).

Выбор модели распознавания больше не нужен: используется единый пак TinyASR `en-ru-uk`. Потоки CPU можно задать в `settings.json` (`ThreadCount: 0` — авто).

```json
{
  "Version": 1,
  "InjectionMode": "UnicodeTyping",
  "AppendTrailingSpace": true,
  "ShowOverlay": true,
  "LaunchAtStartup": false,
  "UseGpu": true,
  "UseTextPostProcessing": false,
  "PressEnterAfterInsert": false,
  "TextPostProcessingTimeoutMs": 8000,
  "InputDeviceNumber": -1,
  "MinRecordingDurationMs": 350,
  "ThreadCount": 0,
  "SilenceRmsThreshold": 0.0008
}
```

- `UseGpu` — использовать GPU/Vulkan для ИИ-улучшения; `true` по умолчанию. На распознавание TinyASR не влияет.
- `UseTextPostProcessing` — включает локальную LLM; `false` по умолчанию, применяется со следующей диктовки.
- `PressEnterAfterInsert` — нажимать `Enter` после вставки текста; `false` по умолчанию. Переключается также чекбоксом в контекстном меню трея.
- `TextPostProcessingTimeoutMs` — таймаут инференса LLM (1000–30000, по умолчанию 8000).
- `ThreadCount` — число потоков TinyASR; `0` — авто (`ProcessorCount / 2`, 2–8). При изменении модель перезагружается.
- `SilenceRmsThreshold` — порог RMS для отсечения тишины перед распознаванием.
- `MinRecordingDurationMs` — минимальная длительность записи.

---

## Где лежат данные

| Что | Путь |
|---|---|
| Настройки | `%LOCALAPPDATA%\PuntoVoice\settings.json` |
| Модель распознавания | `%LOCALAPPDATA%\PuntoVoice\models\tinyasr\` (`en-ru-uk.tzf`, `silero_vad.onnx`, `tinypar.tpar`) |
| Модели улучшения текста | `%LOCALAPPDATA%\PuntoVoice\text-models\*.gguf` |
| Журналы | `%LOCALAPPDATA%\PuntoVoice\logs\puntovoice.log` (ротация по 2 МБ, до 4 архивов) |

---

## Архитектура

Clean Architecture: Core / Application / Infrastructure / App; ручной composition root в `AppComposition`.

```text
PuntoVoice.App (WinForms, net8.0-windows)
  Program / TrayApplicationContext / StatusOverlayForm (preview) / SettingsForm / AppComposition
        │
        ├── PuntoVoice.Application (net8.0)
        │     VoiceInputController — очередь команд, state machine, сессии, preview-события
        │     TextCorrectionGuard / TranscriptFormatter / PushToTalkGesture
        │     Абстракции: IAudioRecorder, ISpeechRecognizer, IStreamingSpeechSession, ...
        │
        ├── PuntoVoice.Infrastructure (net8.0-windows)
        │     TinyAsrSpeechRecognizer + TinyAsrStreamingSession + TinyAsrNative (P/Invoke)
        │     TinyAsrModelCatalog / TinyAsrModelManager (загрузка .gz + распаковка)
        │     LlamaTextPostProcessor + TextModelManager/Catalog (LLM/Vulkan)
        │     WaveInAudioRecorder (NAudio, аудио-чанки), WindowsTextInjector, хуки, настройки
        │
        └── PuntoVoice.Core (net8.0)
              AppSettings, InputLanguage, AudioClip, Transcript, VoiceInputState, ModelProgress
```

### Поток данных

1. Хоткей `PushToTalkHotkeySource` (`WH_KEYBOARD_LL`) определяет язык по раскладке активного окна.
2. `VoiceInputController` начинает запись и создаёт потоковую сессию TinyASR (`StartStreamingAsync`).
3. `WaveInAudioRecorder` отдаёт чанки PCM 16 кГц моно (50 мс) через `AudioDataAvailable`; контроллер передаёт их в сессию. Сессия обрабатывает блоки по 320 мс и поднимает `PreviewChanged`; `TrayApplicationContext` обновляет оверлей.
4. На release контроллер останавливает запись, закрывает потоковую сессию и запускает быстрый финальный проход `RecognizeAsync` (tinyasr file API, full-context, beam=4).
5. `TranscriptFormatter` нормализует текст; при включённом ИИ-улучшении контроллер запускает LLM, проверяет ответ `TextCorrectionGuard` и при необходимости откатывается к исходному тексту.
6. `WindowsTextInjector` вставляет результат в активное окно (Unicode `SendInput` или Clipboard + `Ctrl+V`).

### Принятые решения

- **Почему TinyASR, а не Whisper.** Меньше модель (≈38 МБ против 465 МБ у `small`), выше точность на русском по бенчмарку, не нужен GPU для распознавания, есть встроенный streaming для живого предпросмотра и быстрый full-context second pass. GPU освобождается для LLM.
- **Почему отдельный second pass.** Потоковый режим оптимизирован под задержку и может ошибаться в окончаниях; финальный проход по всей записи занимает ~0,1 с и даёт более точный текст.
- **Почему CPU-потоки TinyASR.** `tinyasr_set_threads(m, threads)` использует SIMD-ядра и не конфликтует с Vulkan-инференсом LLM; приложение остаётся работоспособным на машинах без GPU.
- **Почему LLM только на GPU.** На CPU инференс 1.5B добавляет секунды; приложение пропускает шаг и вставляет аккуратный текст TinyASR.
- **Почему guardrails.** Локальная LLM всё ещё может перефразировать или поддаться инструкции из текста; guardrails и fallback защищают вставку.

---

## Тесты

```powershell
dotnet test PuntoVoice.sln -c Release
```

Покрыто 104 тестами:

- `VoiceInputController` — happy path RU/EN, короткая запись, тишина, ошибки, отмена, смена настроек, потоковый предпросмотр (Push + PreviewChanged + финальный текст), fallback без/при сбое потока, ИИ-улучшение (применение, отклонение, таймаут, ошибка, отмена, пропуск для коротких фраз, без GPU и при `Ctrl`), автонажатие Enter (вкл/выкл/ошибка);
- `TextCorrectionGuard` — guardrails для RU/EN, бренды, числа, ссылки, разметка, переводы, пояснения, стихи;
- `TinyAsrModelCatalog` / `TinyAsrModelManager` — каталог, скачивание и gzip-распаковка трёх файлов, кэш, ошибки HTTP, повреждённый gzip;
- `PushToTalkGesture`, `TranscriptFormatter`, `AppSettings`, `JsonSettingsStore`, `AudioClip`, `InputLanguage`.

PoC TinyASR и сравнение с Whisper: `poc/TinyAsr` (C#-P/Invoke, file/streaming замеры, TTS-примеры). PoC LLM-постобработки: `poc/TextPolishing`.

---

## Диагностика

- **Не загружается модель распознавания** — проверьте интернет и лог `%LOCALAPPDATA%\PuntoVoice\logs\puntovoice.log`. Удалите папку `%LOCALAPPDATA%\PuntoVoice\models\tinyasr` и перезапустите приложение или положите туда `en-ru-uk.tzf`, `silero_vad.onnx`, `tinypar.tpar` вручную.
- **Нет живого предпросмотра** — проверьте, что в логе есть строка «Потоковое распознавание TinyASR запущено…» и что оверлей включён в настройках; предпросмотр появляется после ~0,3 с речи.
- **ИИ-улучшение не применяется** — по умолчанию оно выключено: включите «Улучшать текст с помощью ИИ», а также «Использовать GPU (Vulkan)…»; проверьте, что в логе нет ошибки загрузки Vulkan-модели. Причина отказа пишется в лог.
- **Сообщение не отправляется в Telegram** — включите «Нажимать Enter после вставки» в настройках или в контекстном меню трея.
- **Вставка не работает в конкретной программе** — попробуйте режим «Через буфер обмена (Ctrl+V)»; для приложений от администратора запустите PuntoVoice от администратора.
- **Хоткей не срабатывает** — проверьте статус в трее и перезапустите приложение.

---

## Структура репозитория

```text
PuntoVoice/
├─ .github/workflows/              # CI и Release (zip + SHA256SUMS)
├─ docs/ARCHITECTURE.md
├─ native/tinyasr/                 # tinyasr.dll (win-x64) + LICENSE Apache-2.0
├─ scripts/publish.ps1
├─ src/
│  ├─ PuntoVoice.Core/
│  ├─ PuntoVoice.Application/
│  ├─ PuntoVoice.Infrastructure/   # TinyASR, LLM, аудио, вставка, настройки
│  └─ PuntoVoice.App/              # WinForms tray, оверлей с предпросмотром
├─ tests/PuntoVoice.Tests/         # 104 теста xUnit
├─ poc/TinyAsr/                    # PoC и сравнение TinyASR vs Whisper
├─ poc/TextPolishing/              # PoC локальной LLM
├─ CHANGELOG.md
├─ CONTRIBUTING.md
├─ LICENSE                         # MIT
└─ PuntoVoice.sln
```

---

## Лицензия и сторонние компоненты

Код PuntoVoice распространяется под лицензией **MIT** — см. [`LICENSE`](LICENSE).

- **TinyASR** (библиотека и модели) — Apache-2.0, © Telegram / dkaraush; текст лицензии: `native/tinyasr/LICENSE`.
- **Silero VAD** — MIT (входит в пак TinyASR).
- **LLamaSharp / llama.cpp** — MIT; модели Qwen2.5 и Vikhr-Qwen распространяются под своими лицензиями (см. карточки моделей).
