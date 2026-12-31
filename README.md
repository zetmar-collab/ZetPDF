# ZetPDF

Edytor PDF dla Windows 10/11 x64 (C# / .NET 8 / WPF). Wersja **0.7.3-test**.
Interfejs po polsku i angielsku, motyw jasny i ciemny, bez telemetrii. Program sam łączy się z siecią tylko w jednym celu: raz dziennie pyta GitHub o nowszą wersję (można to wyłączyć w Ustawieniach). Pozostałe połączenia działają tylko na wyraźne polecenie użytkownika: pobranie aktualizacji, znacznik czasu, strona WWW do PDF, dane unieważnień certyfikatów, asystent AI (domyślnie tylko program Ollama na tym samym komputerze).

## Pobieranie

Gotowy instalator i wersja przenośna (ZIP z programem i folderem `voices`) są w zakładce [Releases](../../releases).
Pliki nie są jeszcze podpisane cyfrowo, więc Windows SmartScreen może pokazać ostrzeżenie („Więcej informacji” → „Uruchom mimo to”).

## Funkcje

- Podgląd: karty dokumentów, powiększanie i układy stron, wyszukiwanie, miniatury, zakładki, druk, czytanie na głos (7 polskich i 3 angielskie głosy Wilga w zestawie, działają bez internetu), widok równoległy.
- Strony: wstawianie, usuwanie, wyodrębnianie, obracanie, kadrowanie, podział, scalanie, znak wodny, nagłówek i stopka, numeracja Bates.
- Komentarze, stemple, pomiary, kalkulator księgowy, eksport/import XFDF.
- Formularze: wypełnianie i tworzenie pól (także kod QR/PDF417), dane FDF/XFDF/CSV, JavaScript formularzy w piaskownicy, Wypełnij i podpisz.
- Edycja tekstu i obiektów, łącza, konwersje (obrazy, TXT, DOCX), OCR (Tesseract, pol/eng).
- Ochrona: szyfrowanie AES-256, redakcja z trwałym usunięciem treści, oczyszczanie dokumentu, podpisy cyfrowe z weryfikacją, porównanie dokumentów, Kreator działań.
- Ułatwienia dostępu: sprawdzanie reguł i podstawowe automatyczne tagowanie; indeks pełnotekstowy folderu.
- Tworzenie PDF ze skanera, strony WWW (przez zainstalowaną przeglądarkę Edge) i plików Office (przez zainstalowany Microsoft Office); eksport do XLSX i HTML.
- PDF/A-2b: własne sprawdzanie reguł i konwersja (bez certyfikowanej walidacji).
- Rozpoznawanie pól formularza, druk wsadowy i broszury, panel warstw, autozapis z odzyskiwaniem po awarii.
- Podpisy długoterminowe (dane unieważnień w pliku), opcja domyślnie wyłączona.
- Przywracanie ostatniej sesji, tryb nocny i sepia, skróty Alt+litera na wstążce, edycja pola tekstowego w miejscu, kolory zakładek, profile redakcji (także w Kreatorze działań), prostowanie skanów przed OCR, formularz zachowany przy scalaniu i wyodrębnianiu stron.
- Aktualizacje: propozycja instalacji nowej wersji, pobranie dopiero po zgodzie, ze sprawdzeniem sumy kontrolnej.
- Raport po redakcji, propozycja OCR przed redakcją skanów, wzorce REGON i numeru dowodu osobistego.
- Seryjne wypełnianie formularza z pliku XLSX lub CSV; krok „Podpisz cyfrowo” w Kreatorze działań.
- Dopisywanie wypełnionych pól i komentarzy do podpisanego pliku bez unieważniania podpisu; kontrola wyglądu stron po optymalizacji; przeniesienie czytelnych stron uszkodzonego pliku do nowego dokumentu; samoczynne odświeżanie indeksu folderu przy wyszukiwaniu.
- Centrum narzędzi na ekranie startowym, historia wersji dokumentu, zmniejszanie pliku do podanego rozmiaru, wykrywanie pustych i powtórzonych stron, porównanie dwóch wersji obok siebie z raportem PDF.
- Poprawianie skanów, monitorowane foldery, profile eksportu i wydruku, zapis dokumentu jako MP3 lub WAV.
- Asystent AI na lokalnym modelu (Ollama): streszczenie, pytania z odnośnikami do stron, dane z faktury, nazwy plików, tłumaczenie zaznaczenia. Jeśli Ollamy nie ma na komputerze, program proponuje otwarcie strony, z której można ją pobrać.

Ograniczenia opisuje [docs/OGRANICZENIA.md](docs/OGRANICZENIA.md), wyniki kontroli [docs/RAPORT_KONTROLI.md](docs/RAPORT_KONTROLI.md).

### Linia poleceń

Działanie z Kreatora można uruchomić bez okien, np. z Harmonogramu zadań:

```
ZetPDF.exe --run-action "Zoptymalizuj dla Internetu" --out C:\wynik --report C:\raport.txt C:\wejscie
```

## Budowanie

Wymagania: .NET SDK 8.0.4xx (przypięty w `global.json`), Windows x64, opcjonalnie Inno Setup 6 do instalatora.

```powershell
dotnet build ZetPDF.sln -c Release
dotnet test ZetPDF.sln -c Release
pwsh tools\publish\publish.ps1        # dist\: ZetPDF.exe, voices\ (pobiera głosy Wilga, 66 MB), README, licencje
pwsh installer\build-installer.ps1    # installer\Output\ZetPDF-Setup-<wersja>.exe
pwsh installer\build-portable.ps1     # installer\Output\ZetPDF-<wersja>-portable-win-x64.zip
```

Podpis cyfrowy plików programu jest opcjonalny i wymaga własnego certyfikatu do podpisywania kodu oraz Windows SDK. Przed uruchomieniem skryptów ustaw `ZETPDF_SIGN_THUMBPRINT` na odcisk certyfikatu z magazynu Windows. Bez niego skrypty tworzą pliki niepodpisane i wypisują ostrzeżenie.

## Licencje bibliotek

Biblioteki programu mają licencje permisywne (MIT, BSD, Apache 2.0); lista w [docs/LICENCJE.md](docs/LICENCJE.md).

**Wyjątek: głosy [Wilga](https://huggingface.co/lion-ai/wilga) (© lion-ai) są na licencji [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/) i wolno ich używać tylko w celach niekomercyjnych.** Do użytku komercyjnego trzeba usunąć folder `voices` (czytanie działa wtedy na głosach z Windows) albo uzyskać zgodę autorów.

PDFsharp jest celowo przypięty do wersji 6.2.4 (MIT) – nowsze wydania 6.5+ są na licencji AGPL.

Autor ZetPDF: Marek Zettel. Kod: © Marek Zettel, wszelkie prawa zastrzeżone (repozytorium nie udziela licencji na kod programu). Warunki używania programu: [ZetPDF-LICENSE.txt](src/ZetPDF.App/Licenses/ZetPDF-LICENSE.txt).
