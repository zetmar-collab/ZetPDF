ZetPDF 0.8.0-test
=================

[PL]

Co to jest
  ZetPDF to edytor PDF dla Windows (wersja testowa 0.8.0-test). Program ZetPDF.exe i folder voices\ – bez instalacji
  i bez instalowania .NET (środowisko .NET 8, PDFium i Tesseract OCR są w środku).

Wymagania
  - Windows 10 lub 11, 64-bitowy (x64).
  - Ok. 450 MB wolnego miejsca (przy pierwszym uruchomieniu .NET rozpakowuje biblioteki natywne do folderu
    tymczasowego, a przy pierwszym OCR dane Tesseract trafiają do %LOCALAPPDATA%\ZetPDF\ocr\5.2.0\).
  - Ikony: czcionka Segoe Fluent Icons (Windows 11) lub Segoe MDL2 Assets (Windows 10) – są w systemie.

Uruchamianie
  - Dwukrotne kliknięcie ZetPDF.exe, przeciągnięcie pliku PDF na okno albo z wiersza poleceń:
      ZetPDF.exe "C:\Dokumenty\plik.pdf" "drugi plik.pdf"
      ZetPDF.exe "zaszyfrowany.pdf" -pwdHASŁO        (hasło dla wszystkich podanych plików)
  - Język (polski/angielski) i motyw (jasny/ciemny/jak w systemie): Plik > Ustawienia (Ctrl+K), działa od razu.
  - Windows może przy pierwszym uruchomieniu pokazać ostrzeżenie SmartScreen (plik nie jest podpisany cyfrowo).

Nowe w 0.8.0
  - Asystent AI: gdy Ollamy nie ma na komputerze, program proponuje otwarcie strony, z której można ją pobrać.
    Modele chmurowe wymagają zgody na wysłanie tekstu poza komputer. Odpowiedzi są szybsze.
  - Edycja całego akapitu (Shift+kliknięcie), obrót treści o dowolny kąt, okno historii cofania.
  - Odczyt danych z wielu faktur do jednego pliku, pola formularzy z komórkami na znaki, hasła i wielokrotnego wyboru.
  - Dodatkowe języki OCR pobierane na życzenie (Plik > Ustawienia > Dokumenty).
  - Porównanie z ręcznym parowaniem stron, hasła w Kreatorze działań, uruchamianie działań z wiersza poleceń.
  - Eksport do Worda rozpoznaje tabele i kolumny.
  - Poprawki błędów, m.in. obrót, wstawianie, zastępowanie i dzielenie stron z okien dialogowych nie kończą się błędem.

Nowe w 0.7.3
  - Program pyta przed przywróceniem wersji z historii, która mogła pochodzić z chronionego dokumentu.
  - Strona internetowa jako PDF: gotowy dokument nie czeka już na zamknięcie przeglądarki Edge.

Nowe w 0.7.2
  - Historia wersji pamięta uprawnienia dokumentu z chwili zapisania wersji i sprawdza je przy kopiowaniu i przywracaniu.

Nowe w 0.7.1
  - Kopia z historii wersji i eksport z profilem do PDF wymagają prawa do kopiowania treści. Przy dokumencie z hasłem
    program ostrzega, że kopia nie będzie go miała.
  - Dokładniejsze sprawdzanie podpisu aktualizacji.

Nowe w 0.7.0
  - Ekran startowy z narzędziami, historia wersji (Plik), zmniejszanie do podanego rozmiaru, puste i powtórzone strony.
  - Porównanie dokumentów obok siebie z raportem PDF, poprawianie skanów, profile eksportu i wydruku.
  - Monitorowane foldery (działają przy otwartym programie) i zapis dokumentu jako MP3 lub WAV. Nagrania głosami
    Wilga wolno wykorzystywać tylko niekomercyjnie (CC BY-NC 4.0).
  - Asystent AI (Początek > Asystent AI). Wymaga osobno zainstalowanego programu Ollama z modelem.

Nowe w 0.6.0
  - Edytuj obiekt: prawy przycisk myszy > wyśrodkowanie na stronie (w pionie i poziomie albo w jednym kierunku).
  - Pomoc > Instrukcja obsługi.
  - Pomoc > O programie: autor (Marek Zettel) i licencja programu (także LICENSES\ZetPDF-LICENSE.txt).

Nowe w etapie 3 (dodatki)
  - Pomiary: odległość, obwód, pole, skala i kalibracja, eksport CSV (Komentarz > Pomiary).
  - Kalkulator księgowy: suma liczb z zaznaczonego tekstu (format polski), wstawienie wyniku na stronę.
  - Pole kodu kreskowego/QR (QR, PDF417, DataMatrix) kodujące wartości pól formularza.
  - JavaScript w formularzach (obliczenia, formaty, walidacja) w piaskownicy z limitami; domyślnie tylko
    wbudowane funkcje AF*, dowolny skrypt dopiero po zgodzie (Formularz > Skrypty formularza). Skrypty dokumentu
    (przy otwarciu) nigdy nie są wykonywane.
  - Czytanie na głos (Ułatwienia dostępu > Czytanie na głos) – bez sieci. W zestawie 7 polskich i 3 angielskie głosy
    Wilga (folder voices\ obok ZetPDF.exe), do tego głosy SAPI zainstalowane w Windows. Głosów Wilga wolno używać
    tylko niekomercyjnie (CC BY-NC 4.0). Wymagają Microsoft Visual C++ Redistributable x64 14.40 lub nowszego
    (https://aka.ms/vs/17/release/vc_redist.x64.exe). Bez niego lub bez folderu voices\ zostają głosy z Windows.
  - Sprawdzanie ułatwień dostępu (tytuł, język, tagi, tekst alternatywny i inne) z naprawą i raportem HTML/TXT.
  - Widok równoległy dwóch dokumentów w jednej karcie (Widok > Porównanie), z synchronizacją przewijania.
  - Indeks pełnotekstowy folderu i wyszukiwanie zaawansowane (Widok > Wyszukiwanie) z eksportem CSV;
    indeks w %LOCALAPPDATA%\ZetPDF\index\ (pliki zaszyfrowane hasłem są pomijane).

Nowe w partii 2
  - Eksport do Excela (XLSX, tabele wykrywane z układu tekstu) i do HTML.
  - PDF/A-2b: własne sprawdzenie wybranych reguł i konwersja. To nie jest certyfikowana walidacja.
  - Tworzenie PDF ze skanera (WIA), ze strony WWW (zainstalowana Microsoft Edge) i z DOCX, XLSX, PPTX (zainstalowany Microsoft Office).

Gdzie są dane
  - Ustawienia:        %APPDATA%\ZetPDF\settings.json (podpisy, stempele, działania Kreatora – obok)
  - Indeks folderów:  %LOCALAPPDATA%\ZetPDF\index\*.zidx
  - Dziennik (log):    %LOCALAPPDATA%\ZetPDF\logs\zetpdf-RRRRMMDD.log (przechowywany 14 dni)
  - Pliki tymczasowe:  %TEMP%\ZetPDF\<numer procesu>\ (usuwane przy zamknięciu programu)
  - Zmienna środowiskowa ZETPDF_HOME=<folder> przenosi wszystkie te foldery (np. wersja przenośna, testy).

Prywatność
  - Brak telemetrii, brak kont.
  - Raz dziennie po uruchomieniu program pyta GitHub, czy jest nowsza wersja (wyłączysz to w Ustawieniach).
    GitHub zobaczy Twój adres IP. Pobranie i instalacja zaczynają się dopiero po Twojej zgodzie.
  - Pozostałe połączenia, zawsze na Twoje polecenie:
    1) znacznik czasu podpisu cyfrowego (TSA) pod adresem, który sam wpiszesz w Ustawieniach – tylko wtedy,
       gdy zaznaczysz tę opcję przy podpisywaniu (wysyłany jest wyłącznie skrót SHA-256);
    2) polecenie Konwertuj > Ze strony WWW: po wpisaniu adresu i zatwierdzeniu w oknie stronę pobiera
       zainstalowana przeglądarka Microsoft Edge (osobny, tymczasowy profil usuwany po zakończeniu);
    3) podpisy długoterminowe: opcja w oknie podpisu (domyślnie wyłączona) oraz przyciski w panelu Podpisy pobierają dane
       unieważnień (OCSP, CRL) spod adresów zapisanych w certyfikacie podpisu lub wpisanych przez Ciebie. Program przed
       połączeniem pokazuje adresy. Te serwery zobaczą Twój adres IP i to, jaki certyfikat jest sprawdzany.
    4) asystent AI: tekst dokumentu trafia do programu Ollama na tym komputerze, a do innego serwera tylko wtedy,
       gdy sam wpiszesz jego adres i zaznaczysz zgodę.
  - Historia wersji trzyma wcześniejsze stany dokumentów w %LOCALAPPDATA%\ZetPDF\versions\, także sprzed redakcji.
    Odczyta je tylko to konto Windows. Usuniesz je w Plik > Historia wersji.
  - Łącza w dokumentach otwierają się w przeglądarce dopiero po potwierdzeniu.

Znane ograniczenia
  - Opis: docs\OGRANICZENIA.md w repozytorium (m.in. edycja tekstu w niektórych czcionkach tylko przez zakrycie,
    redakcja zamienia stronę na obraz, PDF->DOCX podstawowy, wbudowany w Windows podgląd PDF nie otwiera AES-256).

Licencje
  - Folder LICENSES\ zawiera teksty licencji bibliotek i noty o prawach autorskich (THIRD-PARTY-NOTICES.txt).
  - BRAKUJE w nim pełnych tekstów licencji FreeType (FTL), IJG/libjpeg-turbo, libpng i Unicode/ICU
    (komponenty wkompilowane w PDFium). Przed dystrybucją komercyjną trzeba dołączyć plik LICENSE z projektu
    https://github.com/bblanchon/pdfium-binaries (wersja 157.0.8100). Noty wymagane przez te licencje są
    w LICENSES\PDFium-ThirdParty.txt i w programie: Pomoc > Licencje bibliotek.
  - Głosy Wilga: © lion-ai, CC BY-NC 4.0, tylko użytek niekomercyjny. Treść: voices\wilga\LICENSE.txt i NOTICE.txt.

Wersja: 0.8.0-test (wersja do testów, nie do produkcji).


[EN]

What it is
  ZetPDF is a PDF editor for Windows (test build 0.8.0-test). ZetPDF.exe and the voices\ folder – no installation and no .NET
  installation required (.NET 8 runtime, PDFium and Tesseract OCR are embedded).

Requirements
  - Windows 10 or 11, 64-bit (x64).
  - About 450 MB of free disk space (on first start .NET extracts native libraries to the temp folder; on first
    OCR the Tesseract data goes to %LOCALAPPDATA%\ZetPDF\ocr\5.2.0\).
  - Icons use the Segoe Fluent Icons (Windows 11) or Segoe MDL2 Assets (Windows 10) system font.

How to run
  - Double-click ZetPDF.exe, drop a PDF onto the window, or from the command line:
      ZetPDF.exe "C:\Documents\file.pdf" "second file.pdf"
      ZetPDF.exe "encrypted.pdf" -pwdPASSWORD        (password used for all given files)
  - Language (Polish/English) and theme (light/dark/system): File > Settings (Ctrl+K), applied immediately.
  - Windows SmartScreen may warn on first start (the file is not code-signed).

New in 0.8.0
  - AI assistant: if Ollama is not installed, ZetPDF offers to open its download page. Cloud models need consent to
    send text outside the computer. Answers are faster.
  - Whole-paragraph editing (Shift+click), content rotation by any angle, undo history window.
  - Invoice data from many files into one, comb, password and multi-select form fields.
  - Extra OCR languages downloaded on request (File > Settings > Documents).
  - Comparison with manual page pairing, passwords in the Action Wizard, actions from the command line.
  - Word export recognises tables and columns.
  - Bug fixes, e.g. rotating, inserting, replacing and splitting pages from dialogs no longer fail.

New in 0.7.3
  - The program asks before restoring a version from history that may come from a protected document.
  - Web page to PDF: the finished document no longer waits for Edge to close.

New in 0.7.2
  - Version history remembers the document permissions from when a version was stored and checks them when copying
    and restoring.

New in 0.7.1
  - Copies from version history and profile exports to PDF need the right to copy content. For a password-protected
    document the program warns that the copy will not have the password.
  - Stricter signature checks for updates.

New in 0.7.0
  - Start screen with tools, version history (File), reducing to a target size, blank and duplicate pages.
  - Side-by-side comparison with a PDF report, scan clean-up, export and print profiles.
  - Watched folders (they work while the program is open) and saving a document as MP3 or WAV. Recordings made with
    the Wilga voices are for non-commercial use only (CC BY-NC 4.0).
  - AI Assistant (Home > AI Assistant). Needs the Ollama program with a model, installed separately.

New in 0.6.0
  - Edit Object: right-click > center on page (both directions or one).
  - Help > User Guide.
  - Help > About: author (Marek Zettel) and program license (also LICENSES\ZetPDF-LICENSE.txt).

New in stage 3 (add-ons)
  - Measuring: distance, perimeter, area, scale and calibration, CSV export (Comment > Measure).
  - Accounting calculator: sums numbers from the selected text (Polish format), inserts the result on the page.
  - Barcode/QR field (QR, PDF417, DataMatrix) encoding form field values.
  - JavaScript in forms (calculations, formats, validation) in a sandbox with limits; by default only built-in AF*
    functions, any script only after consent (Form > Form Scripts). Document-level scripts are never run.
  - Read Aloud (Accessibility > Read Aloud) – no network. Includes 7 Polish and 3 English Wilga voices (voices\
    folder next to ZetPDF.exe) and the SAPI voices installed in Windows. The Wilga voices are for non-commercial
    use only (CC BY-NC 4.0). They need Microsoft Visual C++ Redistributable x64 14.40 or newer
    (https://aka.ms/vs/17/release/vc_redist.x64.exe). Without it or without voices\, Windows voices are used.
  - Accessibility check (title, language, tags, alternative text and more) with fixes and an HTML/TXT report.
  - Parallel view of two documents in one tab (View > Compare), with synchronized scrolling.
  - Full-text folder index and advanced search (View > Find) with CSV export; the index is stored in
    %LOCALAPPDATA%\ZetPDF\index\ (password-protected files are skipped).

New in batch 2
  - Export to Excel (XLSX, tables detected from the text layout) and to HTML.
  - PDF/A-2b: ZetPDF's own check of selected rules and conversion. This is not a certified validation.
  - Create PDF from a scanner (WIA), a web page (installed Microsoft Edge) and DOCX, XLSX, PPTX (installed Microsoft Office).

Where data is stored
  - Settings:     %APPDATA%\ZetPDF\settings.json (signatures, stamps, Action Wizard actions next to it)
  - Folder index: %LOCALAPPDATA%\ZetPDF\index\*.zidx
  - Log:          %LOCALAPPDATA%\ZetPDF\logs\zetpdf-YYYYMMDD.log (kept for 14 days)
  - Temp files:   %TEMP%\ZetPDF\<process id>\ (removed on exit)
  - Environment variable ZETPDF_HOME=<folder> relocates all of them (portable use, tests).

Privacy
  - No telemetry, no accounts.
  - Once a day after starting, the program asks GitHub if there is a newer version (you can turn this off in Settings).
    GitHub will see your IP address. Download and installation start only after you agree.
  - Other connections, always on your command: (1) the digital signature timestamp (TSA), see below;
    (2) Convert > From Web Page: after you enter an address and confirm in the window, the installed Microsoft Edge
    downloads the page (separate temporary profile, removed afterwards);
    (3) long-term signatures: an option in the signing window (off by default) and buttons in the Signatures panel download
    revocation data (OCSP, CRL) from the addresses in the signing certificate or typed by you. The program lists the
    addresses before connecting. These servers will see your IP address and which certificate is being checked.
  - The time stamp goes to the address you enter in Settings, only when
    you tick that option while signing (only a SHA-256 hash is sent).
    4) AI Assistant: document text goes to the Ollama program on this computer, and to another server only if you
       enter its address and give consent.
  - Version history keeps earlier document states in %LOCALAPPDATA%\ZetPDF\versions\, also from before redaction.
    Only this Windows account can read them. Remove them in File > Version History.
  - Links in documents open in the browser only after confirmation.

Known limitations
  - See docs\OGRANICZENIA.md in the repository (Polish).

Licenses
  - The LICENSES\ folder contains license texts and copyright notices (THIRD-PARTY-NOTICES.txt).
  - MISSING: full license texts of FreeType (FTL), IJG/libjpeg-turbo, libpng and Unicode/ICU (components compiled
    into PDFium). Before commercial distribution add the LICENSE file from
    https://github.com/bblanchon/pdfium-binaries (version 157.0.8100). The notices required by these licenses are
    in LICENSES\PDFium-ThirdParty.txt and in the program: Help > Third-party licenses.
  - Wilga voices: © lion-ai, CC BY-NC 4.0, non-commercial use only. See voices\wilga\LICENSE.txt and NOTICE.txt.

Version: 0.8.0-test (test build, not for production use).
