# PuntoVoice — архитектура

## 1. Обзор

PuntoVoice — резидентное WinForms-приложение для Windows 10/11 x64. Оно слушает глобальный хоткей `Shift+Space`, записывает микрофон, распознаёт речь офлайн через TinyASR, при необходимости улучшает текст локальной LLM (LLamaSharp + Vulkan) и вставляет результат в активное окно.

```text
PuntoVoice.Core            (net8.0, без внешних зависимостей)
      ▲
PuntoVoice.Application     (net8.0 → Core)
      ▲
PuntoVoice.Infrastructure  (net8.0-windows → Core, Application; NAudio, LLamaSharp, tinyasr.dll)
      ▲
PuntoVoice.App             (net8.0-windows, WinForms → Core, Application, Infrastructure)
```

- **Core** — доменные модели и инварианты, без Win32/WinForms/нативных библиотек.
- **Application** — сценарий использования, state machine, guardrails, порты.
- **Infrastructure** — адаптеры: TinyASR (P/Invoke), LLM (LLamaSharp), аудио (NAudio), вставка текста, настройки, логи, хук.
- **App** — composition root, трей, оверлей, настройки.

## 2. Компоненты

### Core

| Тип | Назначение |
|---|---|
| `InputLanguage`, `InputLanguageExtensions` | `Russian`/`English`, код распознавания (`ru`/`en`), определение по `LANGID`. |
| `VoiceInputState` | `Idle`, `Recording`, `Recognizing`, `Polishing`, `Injecting`. |
| `AudioClip`, `AudioMath` | PCM 16 кГц моно, RMS/peak. |
| `AppSettings` | Настройки и `Normalize()`; `UseGpu` — только для LLM, `UseTextPostProcessing` — включение LLM (по умолчанию `false`), `PressEnterAfterInsert` — нажатие Enter после вставки (по умолчанию `false`). |
| `Transcript`, `ModelProgress`, `UserNotification` | Результат распознавания, прогресс модели, уведомления. |

### Application

| Тип | Назначение |
|---|---|
| `VoiceInputController` | Очередь команд, state machine, сессии, запуск потокового распознавания и preview-событий, LLM-постобработка, fallback. |
| `IStreamingSpeechSession` | Потоковая сессия: `Push(float[])`, `PreviewChanged`, `FinishAsync`, `DisposeAsync`. |
| `ISpeechRecognizer` | `InitializeAsync(threads, progress)`, `StartStreamingAsync(language)`, `RecognizeAsync(clip, language)`. |
| `ITextPostProcessor` | `IsAvailable`, `EnsureReadyAsync`, `CorrectAsync`. |
| `TextCorrectionGuard` | Guardrails ответа LLM (язык, длина, числа, ссылки, разметка, переводы, пояснения, сходство). |
| `TranscriptFormatter` | Очистка пробелов, неречевых маркеров, хвостовой пробел. |
| `IAudioRecorder` | `LevelChanged`, `AudioDataAvailable` (чанки PCM), `StartAsync`/`StopAsync`. |
| `PushToTalkGesture` | Чистая логика `Shift+Space`: удержание/короткий тап/авто-повтор. |

### Infrastructure

| Адаптер | Детали |
|---|---|
| `TinyAsrNative` | P/Invoke к `tinyasr.dll` (API v10): загрузка модели, потоки, streaming-сессия, file-сессия, paragraph-модель. |
| `TinyAsrSpeechRecognizer` | Загружает `en-ru-uk.tzf` + `silero_vad.onnx` + `tinypar.tpar`, выставляет потоки, создаёт streaming-сессии и выполняет финальный file-проход (beam=4). |
| `TinyAsrStreamingSession` | Каналом принимает аудиочанки, копит блоки по `tinyasr_chunk_ms` (320 мс), вызывает `tinyasr_session_push`, парсит JSON-события (`partial`, `commit`, `replace`, `eou`), поднимает `PreviewChanged`. Все вызовы нативного объекта — в одном worker-потоке. |
| `TinyAsrModelCatalog` / `TinyAsrModelManager` | Один набор `tinyasr` из трёх `.gz`-файлов; параллельное скачивание (HTTP Range, 8 потоков, повторы) для больших файлов, gzip-распаковка, проверка размеров, кэш. |
| `LlamaTextPostProcessor` | LLamaSharp 0.25 + Vulkan, модели Vikhr-Qwen-2.5-1.5B (RU) / Qwen2.5-1.5B (EN), ChatML-промпт, greedy, одна модель в памяти. `IsAvailable=false` после ошибки загрузки Vulkan. |
| `TextModelManager` / `TextModelCatalog` | Параллельное скачивание GGUF из ModelScope. |
| `WaveInAudioRecorder` | NAudio `WaveInEvent`, 16 кГц/моно/16 бит; на каждый буфер 50 мс отдаёт `LevelChanged` и `AudioDataAvailable`. |
| `WindowsTextInjector` | Unicode `SendInput` или Clipboard + `Ctrl+V` с восстановлением буфера; `PressEnterAsync` нажимает `Enter` через `SendInput` (используется при `PressEnterAfterInsert`). |
| `PushToTalkHotkeySource` | Отдельный поток + `WH_KEYBOARD_LL`, дублирует короткий тап как пробел. |
| `JsonSettingsStore`, `RollingFileLogger`, `RegistryStartupManager`, `AppPaths` | Настройки, логи, автозапуск, пути. |

## 3. State machine

```text
Idle ──Press(lang)──► Recording ──Release──► Recognizing ──► [Polishing] ──► Injecting ──► Idle
                           │                      │                │
                           │                      │                └─ отказ guardrails/ошибка/таймаут → Injecting
                           └─ Cancel / короткий тап / ошибка → Idle
```

- `Recording`: `StartStreamingAsync` создаёт сессию TinyASR (если удалось), `WaveInAudioRecorder` шлёт `AudioDataAvailable`; контроллер делает `session.Push(samples)`. Сессия обрабатывает чанки и поднимает `PreviewChanged` → `TrayApplicationContext` обновляет `StatusOverlayForm.UpdatePreview`.
- `Release`: запись останавливается; потоковая сессия закрывается (`DisposeAsync`), чтобы не тратить CPU; состояние меняется на `Recognizing`; вызывается `RecognizeAsync(clip)` — быстрый full-context проход через `tinyasr_file_*`.
- `Polishing`: если `UseTextPostProcessing && UseGpu && session.IsAvailable` и слов ≥ 4, вызывается LLM; ответ проверяется guardrails; при отказе/ошибке/таймауте (8 с) остаётся текст TinyASR. `PushToTalkHotkeySource` отслеживает нажатие `Ctrl` во время записи: сразу поднимает `SkipAiChanged(true)` (Tray показывает в оверлее перечёркнутый значок `AI` и подпись «Ctrl — без ИИ-улучшения»), а при отпускании передаёт `SkipTextPostProcessing=true`; в этом случае LLM не вызывается и вставляется текст TinyASR.
- Уведомление «Речь не распознана» отправляется с `ShowBalloon: false` — показывается только экранный попап, без Windows balloon.
- `Injecting`: после успешной вставки, если `PressEnterAfterInsert` включён (чекбокс в настройках или контекстном меню трея), вызывается `ITextInjector.PressEnterAsync`. Ошибка Enter логируется и показывается предупреждением, но не отменяет уже вставленный текст.
- `CancelAsync`: отменяет токен сессии (аудио/распознавание/LLM), закрывает потоковую сессию, сбрасывает состояние.

## 4. Потоковый предпросмотр

1. `WaveInAudioRecorder.OnDataAvailable` преобразует 16-битный PCM в `float[]` (50 мс = 1600 сэмплов) и вызывает `AudioDataAvailable`.
2. `VoiceInputController.OnAudioDataAvailable` (поток WaveIn) вызывает `streaming.Push(samples)` — только неблокирующая запись в `Channel<float[]>`.
3. Worker `TinyAsrStreamingSession` накапливает 5120 сэмплов (320 мс) и вызывает `tinyasr_session_push`; разбирает JSON:
   - `partial`: `open` + `tail` — заменяют текущий незафиксированный хвост;
   - `commit`: слова добавляются в зафиксированный список;
   - `replace`: финальная замена (например, абзацы) — применяется при `finish`;
   - `eou`: игнорируется (используется VAD/end-of-turn внутри TinyASR).
4. При изменении текста worker поднимает `PreviewChanged`; контроллер пересылает событие в UI-поток; оверлей показывает весь текст с переносом на несколько строк, увеличивая высоту окна по мере роста текста (до 62% рабочей области экрана; если не помещается — начало с многоточием в конце).
5. На release сессия отменяется; финальный текст берётся из `tinyasr_file_push/finish/next` по всему `AudioClip` (sliding window, beam=4). Это даёт точный результат и задержку ~0,1 с.

## 5. TinyASR: интеграция

- Модель: `en-ru-uk.tzf` (≈36,5 МБ raw, 31,9 МБ gzip), `silero_vad.onnx` (2,1 МБ), `tinypar.tpar` (0,77 МБ). Скачиваются с Hugging Face (`TelegramMessenger/TinyASR`), сохраняются в `%LOCALAPPDATA%\PuntoVoice\models\tinyasr`.
- Каталог содержит точные сжатые и распакованные размеры; менеджер проверяет ≥98% размера, качает `.gz` во временный файл, распаковывает в `.part` и переименовывает атомарно.
- Для файлов ≥4 МБ используется параллельная загрузка Range-чанками по 2 МБ (8 потоков, до 4 попыток на чанк); если сервер не поддерживает Range, происходит откат на обычный поток.
- Нативная DLL: `native/tinyasr/win-x64/tinyasr.dll` (Rust, C API, Apache-2.0), копируется в вывод и publish. Сборка DLL: исходники `dkaraush/tinyasr`, `crate-type` с `cdylib`, `cargo build --release --features c-api`.
- Потоки: `tinyasr_set_threads(models, threads)`; по умолчанию `ProcessorCount / 2`, 2–8. Потоковый и файловый проходы используют CPU SIMD; GPU не требуется.
- Ошибки: `tinyasr_load_file`/`session_new`/`file_new` возвращают NULL и текст ошибки в буфер; `ModelProvisioningException`/`InvalidOperationException` всплывают в контроллер, который показывает уведомление и остаётся в `Idle`.

## 6. LLM-постобработка

- `LlamaTextPostProcessor` инициализирует нативный Vulkan-рантайм LLamaSharp, лениво скачивает GGUF для языка и грузит одну модель в память; при смене языка выгружает предыдущую.
- После загрузки модели выполняется короткий прогрев. `CorrectAsync` собирает ChatML-промпт с `<transcript>…</transcript>` и few-shot примерами, использует greedy-декодирование и возвращает сырой ответ.
- `TextCorrectionGuard` проверяет ответ; при отклонении/ошибке/таймауте контроллер вставляет исходный текст TinyASR.
- `IsAvailable` становится `false` после ошибки загрузки Vulkan-модели — дальнейшие диктовки не пытаются снова грузить LLM до перезапуска.
- Нативные файлы LLamaSharp раскладываются в `runtimes\win-x64\native\vulkan` вручную (Vulkan-пакет + `ggml-cpu.dll` как зависимость `llama.dll`), чтобы публикация с RID не сплющивала их в корень.

## 7. Принятые решения

- **TinyASR вместо Whisper.** Меньше модель, выше точность на русском, не нужен GPU для распознавания, есть streaming для предпросмотра и быстрый full-context second pass. Whisper.net полностью удалён.
- **Два прохода.** Streaming — для мгновенного предпросмотра (greedy, обновления каждые 320 мс); file-режим — для финального точного текста (beam=4, скользящее окно).
- **Распознавание на CPU, LLM на GPU.** TinyASR быстро работает на CPU SIMD и не занимает VRAM; Vulkan-видеокарта остаётся для LLM. На машинах без GPU LLM-шаг пропускается.
- **Потоковая сессия в одном worker-потоке.** Нативные объекты TinyASR не потокобезопасны; канал отделяет аудиопоток от вызовов `tinyasr_session_push`.
- **Финализация по записанному аудио.** Потоковая сессия отменяется на release, чтобы не ждать её `finish`; полный клип отправляется в быстрый file-проход.
- **Fallback на всех этапах.** Сбой потоковой сессии не мешает финальному распознаванию; отказ LLM/guardrails/таймаут оставляет текст TinyASR.

## 8. Тестирование

- 103 юнит-теста xUnit: state machine, streaming preview (Push → PreviewChanged → fallback/финальный текст), guardrails, настройки, автонажатие Enter (вкл/выкл/ошибка), пропуск ИИ по Ctrl, каталог/менеджер TinyASR (скачивание, gzip, ошибки, кэш), жест, форматтер, аудио.
- PoC (`poc/TinyAsr`): P/Invoke к `tinyasr.dll`, file/streaming замеры на TTS-примерах RU/EN, сравнение с Whisper small/base (Vulkan). PoC LLM — `poc/TextPolishing`.
- Нативные библиотеки и реальный микрофон в CI не тестируются; проверка выполняется вручную на Windows с реальным аудио.
