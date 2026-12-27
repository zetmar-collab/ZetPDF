# Głosy Wilga w czytaniu na głos – projekt (zatwierdzony 27.12.2026)

**Cel:** naturalne, działające bez internetu głosy polskie i angielskie w czytaniu na głos, dostarczane w instalatorze ZetPDF.

**Decyzja właściciela:** ZetPDF jest niekomercyjny, więc można dołączyć Wilgę (CC BY-NC 4.0) z notą o licencji.

## Zakres
- 10 głosów: Dorota (domyślna pl), Marta, Zosia, Nela, Tomasz, Kuba, Jerzy; Emma (domyślna en), James, Henry. Wybór w obecnym panelu.
- Głosy systemowe (SAPI) zostają na liście: inne języki oraz brak lub uszkodzenie plików Wilgi.
- Synteza zdanie po zdaniu w tle; pauza, stop, szybkość, głośność jak dotąd.
- Podświetlanie: zdanie dokładnie, słowo w przybliżeniu (model nie zwraca pozycji słów).
- Pliki w `voices\wilga` obok programu: w instalatorze i w przenośnym ZIP.
- Noty licencyjne: okno licencji, instalator, README, `docs/LICENCJE.md`.

## Poza zakresem
Pobieranie głosów z sieci przez program, zapis mowy do pliku, inne języki.

## Rozważone podejścia
1. **ONNX Runtime + oryginalny moduł wymowy (WASM) w Wasmtime – wybrane.** Ta sama wymowa co u autorów, jeden proces, bez Pythona.
2. Reguły wymowy przepisane na C#: mniej bibliotek, ale dużo pracy i ryzyko rozjazdu z oryginałem.
3. Osobny program w Pythonie: znacznie większy instalator, drugi proces.

## Decyzje wykonawcze
- Modele nie trafiają do repozytorium: `tools/publish/get-wilga.ps1` pobiera przypiętą rewizję i sprawdza SHA-256.
- Dźwięk przez `waveOut` (winmm), bez dodatkowej biblioteki.
