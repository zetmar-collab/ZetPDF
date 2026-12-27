# Głosy Wilga – plan wdrożenia

**Projekt:** `docs/superpowers/specs/2026-12-27-glosy-wilga-design.md`. Kod w `src/ZetPDF.Viewer/ReadAloud/Wilga/`.

1. [x] `WilgaText.Split(text, language)` – odcinki z pozycjami w tekście; test: skróty, daty, długie wiersze bez kropek.
2. [x] `WilgaFrontend` (Wasmtime) i `WilgaModel` (ONNX) – tekst → próbki 24 kHz i czasy słów; test na prawdziwym modelu.
3. [x] `WaveOutSink` / `SilentSink` i `WilgaSpeechEngine : ISpeechEngine`; test: kolejność słów, pauza, anulowanie, zwolnienie.
4. [x] `CompositeSpeechEngine` (Wilga + SAPI), `SpeechVoice.Bundled`, wybór głosu; test: pl → Dorota, en-GB → Emma, de → systemowy, brak plików → SAPI.
5. [x] Błąd mowy kończy czytanie komunikatem, nie przechodzi po cichu przez kolejne strony.
6. [x] `get-wilga.ps1`, `publish.ps1`, instalator, ZIP, noty licencyjne, README, OGRANICZENIA, DECYZJE.
7. [x] Pełne testy, test dymny exe, instalacja próbna.

**Na co uważać:** strona bez interpunkcji, bardzo długi ciąg znaków, zepsute znaki z PDF, brak urządzenia audio, uszkodzony plik modelu.
