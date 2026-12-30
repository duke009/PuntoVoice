# PoC: TinyASR vs Whisper в PuntoVoice

## Что проверялось

- `tinyasr.dll` (API v10) собран из `dkaraush/tinyasr` (`cargo build --release --features c-api`, локально добавлен `cdylib`), Windows x64 MSVC.
- Модели: `en-ru-uk.tzf` (36.49 МБ raw), `silero_vad.onnx` (2.1 МБ), `tinypar.tpar` (0.77 МБ); суммарно ~39 МБ.
- Аудио: 8 TTS-фраз (4 RU, 4 EN), 16 кГц моно, Microsoft Irina/Zira; длительность 3.8–6.8 с.
- Сравнение: TinyASR file mode (beam=4) и streaming (чанки 320 мс) против Whisper small/base через Whisper.net 1.8.1 + Vulkan на RTX 3050 Laptop (i5-1155G7, 8 логических потоков, 4 потока у TinyASR).

## Результаты

| Метрика | TinyASR file | TinyASR streaming | Whisper small (Vulkan) | Whisper base (Vulkan) |
|---|---:|---:|---:|---:|
| Точность на TTS-наборе | 7/8 WER 0%, ru-02 WER 25%/CER 6% | те же 7/8 | 7/8 WER 0%, ru-02 так же | 7/8 WER 0%, ru-01 «Привет!» вместо «Привет,» |
| Задержка на фразу 3.8–6.8 с | **39–79 мс** (67–99x realtime) | 0.65–1.15 с на весь поток; первый preview 1–24 мс, макс. push 95–248 мс | 500–640 мс после прогрева (первый вызов 2824 мс) | 280–340 мс |
| Модель | ~38 МБ (3 языка) | — | 465 МБ | 141 МБ |
| GPU | не нужен (CPU SIMD) | не нужен | Vulkan | Vulkan |
| Streaming / preview | есть (partial/commit/eou) | есть | нет | нет |
| Пунктуация/заглавные | встроены | встроены | частично | частично |

Финальный текст TinyASR file mode совпал с ожидаемым на 7 из 8 фраз; единственное расхождение — ru-02 («Ну э эта как бы…» TTS), где WER 25%/CER 6% одинаков у TinyASR и Whisper small.

В приложении после release потоковая сессия закрывается, а финальный текст считается быстрым file-проходом по всей записи; в интеграционном тесте production-классов: file-проход 76–114 мс, предпросмотр обновлялся 10–13 раз на фразу и содержал корректный промежуточный текст.

## Вывод

TinyASR подходит для PuntoVoice: на русском по бенчмарку примерно вдвое меньше ошибок, чем у Whisper small, при модели в 12 раз меньше и без GPU; на английском — паритет с small. Для PuntoVoice выигрыш ещё и в потоковом предпросмотре и освобождении GPU для LLM-постобработки. Ограничения: вендорский бенчмарк, мало реальных записей в PoC (TTS), CPU-нагрузка при streaming на длинных фразах.

## Файлы

- `tinyasr/` — клон библиотеки (не коммитить; собирается в `tinyasr.dll`).
- `models/` — скачанные и распакованные модели (не коммитить).
- `audio/` — TTS-примеры (не коммитить).
- `PoC/` — C#-харнесс TinyASR (P/Invoke, file + streaming).
- `WhisperCompare/` — C#-харнесс Whisper.net для сравнения.
