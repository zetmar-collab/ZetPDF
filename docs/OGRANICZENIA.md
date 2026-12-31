# ZetPDF – znane ograniczenia

Dokument zbiorczy dla użytkownika i testera. Opisuje, czego program nie robi albo robi inaczej, niż można by się spodziewać, pogrupowane według funkcji z etapów 1 i 2; dodatki etapu 3 – rozdział 26. Szczegóły techniczne dla programistów są w plikach modułów `docs\ograniczenia\*.md`, uzasadnienia decyzji – w `docs\DECYZJE.md`.

## 0. Ogólne

- **Model pracy na dokumencie.** Cały plik jest trzymany w pamięci, a każda zmiana zapisuje go od nowa (tak działa Cofnij/Ponów). Przy bardzo dużych plikach (setki MB) każda edycja trwa dłużej; plik większy niż 1 GB jest odrzucany przy otwieraniu z komunikatem (bez wczytywania). Historia Cofnij ma budżet 256 MB na dokument – starsze kroki trafiają do folderu tymczasowego (dla plików zaszyfrowanych chronione DPAPI).
- **PDFsharp zostaje na wersji 6.2.4** (nowsze mają licencję AGPL), więc poprawki tej biblioteki z nowszych wersji nie trafią do programu.
- **Sieć.** Sam z siebie program łączy się tylko z GitHub, raz dziennie, żeby sprawdzić, czy jest nowsza wersja (wyłącznik w Ustawieniach, D-47). Pozostałe połączenia są na polecenie użytkownika: pobranie aktualizacji, asystent AI (rozdz. 32.8), znacznik czasu podpisu (wysyłany jest tylko skrót SHA-256), strona WWW do PDF i dane unieważnień certyfikatów (także certyfikatu podpisanego instalatora aktualizacji). Łącza w dokumentach otwierają się w przeglądarce systemowej dopiero po potwierdzeniu (tylko http, https, mailto).
- **Okna wyboru plików i folderów** są systemowe – ich język i motyw zależą od Windows, nie od ustawień ZetPDF.
- **Interfejs nie był przeklikany ręcznie na pulpicie** (sesja Windows była zablokowana w czasie budowy i kontroli). Sprawdzono go testami automatycznymi, renderem okien do PNG (`ZetPDF.exe --diag-screenshots`) i uruchomieniem exe z plikami (szczegóły w `docs\RAPORT_KONTROLI.md`).

## 1. Otwieranie, zapis, karty (etap 1.1)

- PDFium rozróżnia „brak hasła” i „złe hasło” tylko po tym, czy hasło podano – w obu przypadkach pojawia się okno hasła.
- Uszkodzony plik: PDFium próbuje naprawy, więc obcięty plik może się otworzyć z częścią stron zamiast komunikatu o błędzie; dalsze zmiany takiego pliku mogą się nie udać (pojawi się komunikat).
- Przy zapisie powstaje plik tymczasowy w tym samym folderze, który potem zastępuje oryginał (kopia `.bak` jest usuwana po sukcesie). W folderze tylko do odczytu albo przy pliku zablokowanym przez inny program zapis kończy się komunikatem, oryginał zostaje nietknięty.
- Folder tymczasowy zmieniony w Ustawieniach działa po ponownym uruchomieniu programu.

## 2. Podgląd (etap 1.2)

- „Dopasuj widoczne” (Ctrl+3) jest przybliżone – dopasowuje szerokość strony bez analizy obszaru treści.
- Przy dużym powiększeniu renderowany jest tylko widoczny fragment strony; przy szybkim przewijaniu przez chwilę widać rozmyty podgląd.
- Miniatury pokazują stronę z obrotem zapisanym w pliku, bez obrotu widoku. Pamiętanych jest ok. 160 obrazów miniatur.
- Tryb odczytu i pełny ekran ukrywają wstążkę i panele; wyjście klawiszem Esc.
- Pasek tytułu okien dialogowych przełącza się na ciemny/jasny dopiero po zmianie aktywnego okna, jeśli motyw zmieniono przy otwartym oknie.
- Skróty Alt+litera (KeyTips) obejmują kartę Plik, karty wstążki i przyciski kart; litery są przydzielane automatycznie z etykiet w bieżącym języku, więc po zmianie języka mogą być inne. Zwinięte grupy nie mają własnych liter.
- Nie przeniesiono skrótów z raportu Foxita dla funkcji spoza etapów 1–2 (np. Ctrl+4/5/6, Ctrl+Shift+F, czytanie na głos, e-mail) ani `Alt+3/6/7` (kolidują z wstążką). Skróty jednoliterowe (H, V, T, …) działają dopiero po włączeniu w Ustawieniach i nigdy w polu tekstowym.

## 3. Wyszukiwanie, zaznaczanie, migawka (etap 1.3)

- Wyrazy przeniesione z dywizem do następnego wiersza są łączone przy wyszukiwaniu w widoku i w indeksie folderu („przenoszone” znajduje „przeno-/szone”). Dywiz w środku wiersza („biało-czerwony”) zostaje, więc wyraz złożony przeniesiony akurat na dywizie znajduje się tylko bez dywizu.
- Zaznaczenie tekstu obróconego o kąt inny niż 0/90/180/270° ma prostokąt otaczający; brak zaznaczania kolumnowego.
- Jeśli schowek Windows jest zajęty przez inny program (lub sesja jest zablokowana), kopiowanie kończy się komunikatem „Schowek jest teraz niedostępny”.

## 4. Miniatury i zakładki (etap 1.4)

- PDFsharp 6.2.4 nie zapisuje licznika `/Count` zakładek – ZetPDF ustawia go sam. Kolor (/C), pogrubienie i kursywa zakładek są odczytywane, zapisywane i przenoszone przy scalaniu i dzieleniu; w panelu do wyboru jest 7 kolorów (w ciemnym motywie ciemny kolor zakładki może być słabo czytelny – to kolor z pliku); zakładki z celem nazwanym, którego nie da się rozwiązać, nie mają strony; zakładki z akcją inną niż „przejdź do strony” (np. adres URL) tracą akcję po edycji drzewa.

## 5. Organizacja stron (etap 1.5)

- Strony wyodrębnione, scalone, wstawione, zastąpione, przeplecione lub zduplikowane zachowują pola formularza: powstaje `/AcroForm` z polami, których widżety leżą na skopiowanych stronach (z `/DA`, `/DR`, `/Q`, `/NeedAppearances`, `/SigFlags`). Pola o nazwie zajętej w dokumencie docelowym dostają przyrostek `_2`, `_3`… (inaczej dzieliłyby wartość). Kolejność obliczeń (`/CO`) i skrypty dokumentu nie są przenoszone.
- Kadrowanie z opcją „usuń białe marginesy” pomija strony puste.
- Zmiana rozmiaru stron przelicza położenie komentarzy (prostokąty, linie, rysunki); ramki Trim/Bleed/Art są usuwane.
- Dzielenie według zakładek: strony przed pierwszą zakładką tworzą osobną część. Dzielenie według rozmiaru mierzy faktyczny zapis; strona większa od limitu tworzy osobny plik.
- Scalanie i łączenie plików nie przyjmuje plików zaszyfrowanych hasłem otwarcia (komunikat).

## 6. Znak wodny, tło, nagłówek i stopka, numeracja, Bates (etap 1.6)

- Oznaczenia są rozpoznawalne tylko wtedy, gdy dodał je ZetPDF (własne znaczniki w pliku) – znaków wodnych dodanych w innych programach „Aktualizuj/Usuń” nie zobaczy.
- Numeracja stron jest osobnym oznaczeniem – usuwa się ją w oknie Numeracja stron, nie poleceniem „Usuń nagłówki i stopki”.
- Osadzany jest tylko podzbiór znaków czcionki użytych w oznaczeniu. Obrazy: JPEG, PNG (z przezroczystością), BMP.
- Polecenia Aktualizuj/Usuń są zawsze aktywne; gdy w dokumencie nie ma oznaczeń danego rodzaju, pojawia się komunikat.

## 7. Komentarze (etap 1.7)

- Pokaż/Ukryj komentarze działa tylko w bieżącym widoku (plik się nie zmienia, stan nie jest pamiętany). Miniatury i druk pokazują komentarze niezależnie od przełącznika. W plikach bez formularza AcroForm widżety pól znikają razem z komentarzami.
- Jedna ikona notatki niezależnie od jej typu w pliku; okienka notatek tworzone zamknięte.
- Pole tekstowe: pogrubienie i kursywa nieobsługiwane. Dwuklik narzędziem Wybierz adnotację otwiera edycję tekstu w miejscu (pole tekstowe i maszyna do pisania; objaśnienie – okno Właściwości, Enter – zawsze okno Właściwości). Gdy po zmianie tekstu lub czcionki tekst się nie mieści, ramka rośnie w dół; większa ramka nie jest zmniejszana.
- Zmiana rozmiaru stempla z obrazu skaluje istniejący wygląd bez ponownego próbkowania obrazu.
- Stan recenzji: jedna pozycja stanu na autora, bez pełnej historii; model „Marked” nieobsługiwany.
- XFDF: stemple z obrazu i podpisy odręczne eksportowane bez obrazu (po imporcie stempel tekstowy); załączniki pomijane (są w FDF); tekst sformatowany czytany jako zwykły. FDF: własny parser, bez strumieni obiektów i szyfrowanych FDF.

## 8. Formularze i Wypełnij i podpisz (etap 1.8)

- Wypełnianie działa narzędziem Ręka (i Zaznacz tekst); brak formatowania i obliczeń JavaScript. Hasło wpisane w polu hasła nie jest zapisywane w pliku (tak wymaga standard PDF), więc po wypełnieniu pole zostaje puste.
- Wygląd pól zawiera osadzony Arial; inny czytnik, który sam odtwarza wygląd pola przy edycji, może nie mieć polskich znaków spoza WinAnsi.
- „Spłaszcz przy zapisie” spłaszcza tylko zapisywany plik; otwarty dokument zostaje edytowalny, a opcja nie jest pamiętana po zamknięciu.
- Podpis odręczny zapisywany jako PNG z przezroczystością; przy obrazie białe tło zamieniane na przezroczyste.

## 9. Ochrona hasłem (etap 1.9)

- **AES-256 w czytnikach.** Pliki zaszyfrowane przez ZetPDF (AES-256, V5/R6) otwierają się w PDFium, PdfPig, MuPDF i pypdf (sprawdzone). **Wbudowany w Windows silnik `Windows.Data.Pdf` w ogóle nie otwiera AES-256** (także plików z innych programów) – to ograniczenie Windows, nie ZetPDF.
- **Ponowne szyfrowanie RC4 i AES-128 (DECYZJE D-22).** Plik zaszyfrowany RC4 (przestarzałe, niebezpieczne) otwarty hasłem i zapisany jest szyfrowany ponownie **AES-256** z tymi samymi hasłami i uprawnieniami; AES-128 i AES-256 zostają bez zmian. Po zapisie pasek stanu podaje: „Szyfrowanie RC4 … zastąpiono AES-256”. Bardzo stare czytniki (sprzed PDF 1.7 ExtensionLevel 3) mogą nie otworzyć takiego pliku.
- **Plik otwarty samym hasłem otwarcia (DECYZJE D-08).** Hasło uprawnień jest nieznane, więc przy zapisie ZetPDF nadaje nowe losowe hasło uprawnień (te same ograniczenia; odbiorca i tak potrzebuje hasła otwarcia). Pierwotnego hasła uprawnień nie da się zachować bez jego znajomości.
- **Plik z samym hasłem uprawnień, otwarty bez niego (DECYZJE D-23).** Przed pierwszym zapisem program pyta: podaj hasło uprawnień (ochrona zostaje taka jak w pliku), ustaw nowe hasło uprawnień (AES-256) albo zapisz bez ochrony. Wybór obowiązuje do zamknięcia dokumentu lub polecenia Przywróć. Uwaga: plik z pustym hasłem otwarcia może odszyfrować każdy program – ograniczenia działają tylko w czytnikach, które je respektują (ZetPDF je respektuje).
- **Plik otwarty hasłem uprawnień, gdy nieznane jest niepuste hasło otwarcia (AES-256)** – hasła otwarcia nie da się odtworzyć; przy zapisie hasłem otwarcia staje się hasło uprawnień (komunikat na pasku stanu i we Właściwościach zabezpieczeń). Dla RC4/AES-128 hasło otwarcia jest odzyskiwane.
- AES-128: hasła tylko ze znaków Latin-1 (okno blokuje polskie litery); AES-256 obsługuje polskie znaki.
- Zmiana zabezpieczeń dokumentu otwartego hasłem otwarcia wymaga podania hasła uprawnień (dokument otwiera się ponownie; niezapisane zmiany przepadają po potwierdzeniu).
- Bit uprawnień „ułatwienia dostępu” nie jest osobno ustawiany (PDFsharp 6.2.4).

## 10. Drukowanie (etap 1.10)

- Rozdzielczość druku maks. 300 DPI. Orientacja papieru nie jest przełączana w sterowniku – „orientacja auto” obraca treść strony. Podgląd zakłada A4. Druk kilku stron na arkuszu zawsze dopasowuje strony do komórek. Kopie i sortowanie zależą od sterownika drukarki. Druku na fizycznej drukarce nie testowano (sprawdzono tę samą ścieżkę do pliku XPS).

## 11. Ustawienia (etap 1.11)

- Szerokość panelu bocznego zapisywana w osobnej sekcji `Shell` pliku ustawień.
- Brak stylu motywu dla kalendarza (DatePicker/Calendar).

## 12. Cofnij/Ponów (etap 1.12)

- Podpis cyfrowy jest zapisem do pliku i nie podlega Cofnij. Redakcja da się cofnąć tylko do zamknięcia dokumentu (po zapisie treść jest usunięta na stałe).

## 13. Edycja tekstu (etap 2.1)

- Domyślnie blok tekstu to jedna linia. Cały akapit (przycisk „Cały akapit” albo Shift+klik) jest łamany od nowa w swojej szerokości, ale treść pod nim się nie przesuwa, więc dłuższy akapit może na nią nachodzić. Akapity rozpoznawane są z układu linii (poziomy tekst, jeden rozmiar i krój).
- Stary tekst jest usuwany ze strumienia dla czcionek z tabelą szerokości i czcionek CID `Identity-H/V`. **Dla czcionek Type3, innych CID, 14 standardowych bez szerokości, tekstu w formularzach XObject – stary tekst jest tylko zakrywany białym prostokątem i pozostaje w pliku** (da się go wyodrębnić).
- Nowy tekst pisany jest czcionką systemową (nazwa oryginalnej czcionki mapowana na Arial/Times New Roman/Courier New/Calibri…), nie oryginalnym podzbiorem.
- Wyszukaj i zamień przepisuje całe linie; trafienia rozdzielone między linie są liczone jako niezamienione; tekst obrócony nie jest obsługiwany.

## 14. Edycja obiektów (etap 2.2)

- Wykrywane są obrazy i formularze na najwyższym poziomie treści strony, kształty i bloki tekstu; obrazy w linii (BI/ID/EI) nie są wykrywane.
- Obrót o 90° (klawisze [ ] lub menu), bez swobodnego obrotu myszą. Brak okna wyboru koloru kształtu (kolor z ustawień modułu).

## 15. Łącza i zakładki z nagłówków (etap 2.3)

- Łącza z celami nazwanymi są odczytywane jako „inne”. Adres przełamany między linie nie jest rozpoznawany jako URL.
- Zakładki z nagłówków to heurystyka (rozmiar/pogrubienie); skany po OCR nie dają nagłówków. Zapis zastępuje całe drzewo zakładek (Cofnij przywraca).

## 16. Konwersje (etap 2.4)

- **PDF → DOCX:** akapity, rozmiar, pogrubienie, kursywa, kolor, rodzina czcionki, obrazy PNG/JPEG, strony bez tekstu jako obraz 150 DPI, tabele i kolumny rozpoznane z położenia tekstu (bez linii siatki, więc nietypowy układ może wyjść inaczej; kolumna musi mieć co najmniej 3 linie prozy). Komórki tabeli nie zachowują pogrubienia ani kolorów. **Brak:** pozycjonowania, nagłówków/stopek, stylów, list, przypisów, hiperłączy, pól, komentarzy.
- PDF → TXT: kolejność od góry do dołu; tryb „z układem” to przybliżona siatka znaków.
- PDF → obrazy: istniejące pliki o tej samej nazwie są zastępowane.
- Obrazy → PDF: brak DPI w pliku = 96 DPI. Pliki tekstowe: UTF-8, w razie błędów Windows-1250.

## 17. OCR (etap 2.5)

- Tesseract 5.2.0, dane `tessdata_fast` (pol + eng). Przed OCR strona jest domyślnie prostowana (do ±5°, patrz niżej). Orientacja nie jest przy zwykłym OCR wykrywana – tekst obrócony na obrazie o 90° lub 180° nie zostanie rozpoznany (robi to „Oczyść skan”; strony z obrotem w pliku są obsługiwane).
- Warstwa tekstu: zaznaczenie może nieznacznie odbiegać od obrazu w pionie.
- Ponowne OCR zastępuje poprzednią warstwę ZetPDF tylko, jeśli strona nie była w międzyczasie edytowana.
- Anulowanie działa między stronami. Przegląd podejrzanych słów: do 500 naraz, tylko dla ostatniego OCR, jeśli dokument się nie zmienił.
- Przy pierwszym OCR dane Tesseract są rozpakowywane z exe do `%LOCALAPPDATA%\ZetPDF\ocr\5.2.0\` (ok. 19 MB, bez sieci).

## 18. Redakcja (etap 2.6)

- **Metoda: strona z oznaczeniami jest zamieniana na obraz 300 DPI** z zamalowanymi obszarami i odtworzoną ukrytą warstwą tekstu (bez słów z obszarów). Treść jest trwale usunięta (sprawdzone w PdfPig, PDFium, MuPDF, pypdf i zdekodowanych strumieniach), ale strona traci wektory i czcionki, rośnie rozmiar pliku, a pozycje tekstu wyszukiwalnego są przybliżone.
- Usuwane są tylko oznaczone miejsca (plus wpisy metadanych i tytuły zakładek z tymi słowami). Fraza poza oznaczeniami (inne strony, załączniki, JavaScript, pola formularza poza obszarem) zostaje – do tego służy Oczyszczanie.
- Wzorzec telefonu nie ma sumy kontrolnej i może dawać fałszywe trafienia – lista trafień jest do zatwierdzenia.

## 19. Oczyszczanie dokumentu (etap 2.7)

- PDFsharp przy każdym zapisie dopisuje informację o programie (`Producer`/`Creator` = PDFsharp), daty i minimalny pakiet XMP. Po oczyszczeniu w pliku nie ma tytułu, autora, tematu, słów kluczowych ani starego XMP, ale jest informacja o programie.
- „Łącza do plików zewnętrznych” = akcje Launch, GoToR, GoToE, ImportData, SubmitForm i adresy `file:`; łącza http(s) zostają.

## 20. Optymalizator i skala szarości (etap 2.8)

- Kompresowane są obrazy 8-bitowe szare/RGB; maski, CMYK, JPX, CCITT i obrazy w wyglądach komentarzy zostają bez zmian. Gdy zapis nie zmniejszyłby pliku, zwracany jest oryginał.
- Skala szarości bez rasteryzacji nie zmienia kolorów dodatkowych (Separation/DeviceN), części cieniowań, obrazów w linii, JPEG CMYK, JPX i obrazów 16-bitowych – dla takich plików jest opcja rasteryzacji (150 DPI, tekst przestaje być tekstem).

## 21. Podpisy cyfrowe i znacznik czasu (etap 2.9)

- Format `adbe.pkcs7.detached`, SHA-256; brak profilu PAdES-B-B i danych długoterminowej weryfikacji (LTV).
- Wcześniejsze podpisy zostają ważne, gdy dokument nie był zmieniany od otwarcia albo zmieniono tylko pola formularza i komentarze (patrz 31.5). Każda inna edycja to pełny zapis, który – zgodnie z prawdą – unieważnia podpisy.
- Tekst widocznego podpisu jest rysowany konturami (nie da się go zaznaczyć).
- Weryfikacja: łańcuch certyfikatów tylko z magazynów Windows, **bez sprawdzania unieważnień** (CRL/OCSP wymagałyby sieci); „zmieniono po podpisaniu” nie rozróżnia zmian dozwolonych (DocMDP/FieldMDP). Format `adbe.x509.rsa_sha1` nieobsługiwany.
- **Znacznika czasu z prawdziwym serwerem TSA nie testowano** (brak sieci) – tylko lokalna atrapa i nieosiągalny adres.
- Certyfikaty z magazynu: tylko CurrentUser\My z kluczem prywatnym; karty kryptograficzne mogą pokazać własne okno PIN.

## 22. Tworzenie pól formularza (etap 2.10)

- Pole daty to pole tekstowe z prywatnym znacznikiem – inne czytniki nie walidują daty ani nie pokazują kalendarza.
- Kolejność tabulacji zapisywana jako kolejność widżetów + `/Tabs /W` (PDF 2.0); starsze czytniki mogą stosować własną.
- Zmiana wartości eksportu istniejącego pola wyboru/opcji nie jest przenoszona; zmiana nazwy dotyczy tylko końcowej części nazwy.

## 23. Porównanie dokumentów (etap 2.11)

- Tekst porównywany słowo po słowie; skany bez warstwy tekstu – tylko porównanie graficzne (36 DPI, tylko strony tego samego rozmiaru bez obrotu). Dopasowanie stron heurystyczne. Wyniki w osobnym oknie.

## 24. Kreator działań (etap 2.12)

- „Archiwizuj” tworzy PDF/A-2b tam, gdzie da się to zrobić bez strat (rozdz. 28.3); w pozostałych plikach uzupełnia metadane i usuwa skrypty, a raport podaje powód.
- Pliki zaszyfrowane: okno Kreatora pyta o hasła przed startem (nie są zapisywane), a wynik jest ponownie chroniony; monitorowane foldery i linia poleceń takich plików nie przetwarzają. Krok OCR zawsze na wszystkich stronach. Znak wodny z obrazu nie jest edytowalny w edytorze kroków. Hasła kroku „Chroń hasłem” nie są zapisywane – okno pyta o nie przed uruchomieniem.

## 25. Publikacja i licencje

- `ZetPDF.exe` jest jednym plikiem (PDFium i Tesseract w środku). Natywne biblioteki są przy starcie rozpakowywane przez .NET do folderu tymczasowego użytkownika, dane OCR – do `%LOCALAPPDATA%\ZetPDF\ocr\`.
- W `dist\LICENSES\` brakuje pełnych tekstów licencji FreeType, IJG, libpng i Unicode/ICU (komponenty PDFium) – trzeba je dołączyć z repozytorium pdfium-binaries przed dystrybucją komercyjną (`docs\LICENCJE.md`, sekcja 4).

## 26. Etap 3 (dodatki)

Zbiorczo z `docs\ograniczenia\annotations-forms.md` (pkt 17–25), `renderer-viewer.md` (pkt 15–23) i `edit-convert-ocr.md` (sekcje „Etap 3”), z wynikami kontroli recenzenta (`docs\RAPORT_KONTROLI.md`, rozdz. 9).

### 26.1 Pomiary i skala
- Pomiary (odległość, obwód, pole) zapisywane są jako adnotacje wymiarowe ze słownikiem `/Measure` i własnym wyglądem. Tylko skala prostoliniowa (ta sama w osi X i Y), bez kąta, promienia, pola koła, objętości i współrzędnych geograficznych. Skala strony – jeden obszar na całą stronę (obszary z innych programów są odczytywane, nie edytowane).
- Etykieta jest pozioma (nie obraca się z linią); obrót strony nie jest uwzględniany przy jej rozmieszczeniu. Inny czytnik, który sam odtwarza wygląd, może pokazać pomiar inaczej. Eksport XFDF nie przenosi skali (pomiar wraca jako zwykła linia/wielokąt).
- Kalibracja z jednego odcinka; jednostki: mm, cm, m, km, in, ft, yd, pt.

### 26.2 Kalkulator księgowy
- Okno modalne; liczby z zaznaczenia dodawane przy otwarciu (taśma zachowana do zamknięcia programu). Sumowane są wszystkie liczby z zaznaczenia (także np. numery pozycji). Przy niejednoznacznym „1,234”/„1.234” decyduje język interfejsu. Wynik wstawiany jako pole tekstowe (maszyna do pisania).

### 26.3 Pole kodu kreskowego/QR
- QR, PDF417, DataMatrix (ZXing.Net); dane z wybranych pól (tabulatory albo JSON), rysunek wektorowy w wyglądzie pola. Kod odświeża się tylko przy zmianach pól w ZetPDF – inny program go nie zaktualizuje (brak skryptu Acrobata). Zbyt dużo danych – przekreślona ramka.

### 26.4 JavaScript w formularzach
- Silnik Jint działa **w procesie programu** w piaskownicy (bez dostępu do CLR, plików, sieci, `eval`, `new Function`). Limity na skrypt: 750 ms, 250 000 instrukcji, 16 MB, rekursja 64, tablice 100 000, wyrażenia regularne 200 ms, łańcuchy z funkcji wbudowanych do 1 MB, kod do 256 KB; łącznie na zmianę 2 s i 1000 zdarzeń. Po powtarzanych przekroczeniach lub braku pamięci skrypty dokumentu wyłączają się.
- **Domyślnie** wykonywane są tylko wywołania wbudowanych funkcji AF* z literałami; dowolny JavaScript pól – po zgodzie użytkownika (ustawienie dokumentu, niezapisywane). JavaScript dokumentu (przy otwarciu, akcje dokumentu) i skrypty przycisków **nigdy** nie są wykonywane – tylko podgląd.
- Obsługiwane zdarzenia pól: naciśnięcie klawisza (tylko przy zatwierdzeniu wartości), walidacja, obliczenie (kolejność `/CO`), format (tylko tekst wyświetlany). Minimalne API Acrobata (`event`, `getField`, `app.alert` → pasek stanu, wybrane funkcje AF*); brak m.in. `util.printf`, `AFTime_*`, `resetForm/submitForm/print`, akcji myszy.
- Kontrola recenzenta znalazła i naprawiła obejścia limitów pamięci (do kilku GB w jednej instrukcji); ryzyko szczątkowe – nieprzewidziana funkcja wbudowana Jint – dotyczy tylko trybu „dowolny JavaScript”. Pełna izolacja wymagałaby osobnego procesu.
- Komunikaty błędów skryptów (w raporcie skryptów) zawierają techniczny tekst silnika po angielsku (np. „ZetPDF limit: string too long”, komunikaty Jint) – są przeznaczone dla autora formularza.

### 26.5 Czytanie na głos
- Głosy Wilga (10, w folderze `voices\wilga`): **tylko użytek niekomercyjny** (CC BY-NC 4.0). Wymagają Visual C++ Redistributable x64 14.40+; bez niego, bez plików albo dla innych języków niż polski i angielski czyta głos systemowy.
- Głosy Wilga: pierwsze czytanie w danym języku zaczyna się po ok. 2–3 s (ładowanie modelu). Zmiana szybkości działa od dalszych zdań (do dwóch jest już przygotowanych), głośności po ok. 0,4 s. Czytane słowo jest wskazywane w przybliżeniu, gdy liczba lub skrót rozwija się inaczej niż w tekście.
- System.Speech (SAPI 5): tylko głosy SAPI zainstalowane lokalnie (głosy „OneCore” widoczne tylko w Ustawieniach Windows mogą być niedostępne). Tekst z PDFium w kolejności strumienia treści – dokumenty wielokolumnowe czytane w tej kolejności, tagi nie są używane; skany pomijane.
- Głosy SAPI: zmiana głosu/szybkości/głośności działa od następnej wypowiedzi. Podświetlane jest słowo zgłoszone przez syntezator (liczby/skróty mogą być dzielone).
- Czytanie zatrzymuje się przy zamknięciu dokumentu, przy każdej zmianie dokumentu i przy zamknięciu programu (sprawdzone w exe na pliku 500 stron: czytanie do końca pozostawione włączone → zatrzymane po zamknięciu dokumentów, proces zakończył się sam).
- Panel ustawień czytania to małe niemodalne okno; jego zamknięcie wyłącza tryb czytania.

### 26.6 Widok równoległy
- Realizowany wewnątrz widoku aktywnej karty; tylko **dwa** dokumenty; drugi – tylko podgląd (narzędzie Ręka, bez edycji). Zamknięcie którejkolwiek karty zamyka widok równoległy. Synchronizacja przewija o tę samą odległość (bez dopasowania numerów stron przy różnych rozmiarach).

### 26.7 Sprawdzanie ułatwień dostępu
- Podzbiór PDF/UA: tytuł, wyświetlanie tytułu, język, tagi, drzewo struktury, tekst alternatywny figur, kolejność tabulacji, opisy pól, obecność tekstu, zakładki; kolejność odczytu zawsze „sprawdź ręcznie”. Brak m.in. tabel, list, nagłówków, kontrastu, czcionek, artefaktów, zgodności drzewa struktury z treścią.
- Automatyczna naprawa tylko: tytuł i język (wartości potwierdzane w oknie), wyświetlanie tytułu, kolejność tabulacji, opisy pól. Tagowanie, kolejność odczytu, skany – nie. Tekst alternatywny – ręcznie, tylko w dokumentach otagowanych.
- Raport HTML/TXT w języku interfejsu; tekst z dokumentu (tytuł, nazwa pliku) jest escapowany w HTML (test z `<script>` w tytule).

### 26.8 Indeks pełnotekstowy i wyszukiwanie zaawansowane
- Własny magazyn tekstu (GZip) zamiast SQLite FTS5 (brak natywnych bibliotek w jednym pliku exe). Wyszukiwanie liniowe – przy dziesiątkach tysięcy stron wolniejsze, cały tekst indeksu w pamięci na czas wyszukiwania. Limit 2000 wyników.
- Tekst z PdfPig bez OCR (skany niewyszukiwalne); frazy przeniesione z dywizem nie są odnajdywane. Indeks aktualizowany ręcznie (brak aktualizacji w tle) i bez usuwania z UI. Pliki zaszyfrowane hasłem otwarcia i nieczytelne są pomijane (lista w komunikacie). Uszkodzony plik indeksu jest ignorowany i budowany od nowa.
- Eksport CSV wyników: separator listy kultury, pola w cudzysłowie, neutralizacja formuł (apostrof przed `=`, `+`, `-`, `@`, tabulatorem, CR). Ta sama ochrona dotyczy eksportu pomiarów i danych formularza do CSV.

### 26.9 Wspólne
- Okna i panele etapu 3 nie były klikane myszą na pulpicie; sprawdzono je testami (budowa okien, polecenia), testem dymnym exe (`--diag-smoke`: Access.FullCheck, Index.Search, Measure.Calculator, Form.JavaScript, View.ParallelView z drugim dokumentem, Read.Activate/CurrentPage/Stop/FromPage bez dźwięku) i zrzutami (`--diag-screenshots`). Nie sprawdzono w exe: rysowania pomiarów myszą, okna skali/kalibracji, tworzenia pola kodu kreskowego, budowania indeksu z okna wyboru folderu, czytania z dźwiękiem na głośnikach.

## 27. Partia 1 nowych funkcji (2026-11-04)

### 27.1 Autozapis i odzyskiwanie
- Kopia może być starsza od stanu w chwili awarii o najwyżej jeden interwał (domyślnie 5 min, zakres 1–120). Nieudany autozapis (np. brak miejsca) trafia tylko do dziennika, bez okna; następny przebieg próbuje ponownie.
- Historia Cofnij/Ponów nie jest odzyskiwana (start od kopii). Nie jest też odzyskiwany przełącznik „Spłaszcz przy zapisie” ani wybór z okna D-23 (okno pojawi się ponownie).
- Dokument chroniony: hasła nie są zapisywane, więc odzyskana kopia dostaje ochronę pliku oryginalnego (po podaniu jego hasła). Jeśli w sesji przed awarią zmieniono hasło lub uprawnienia na innym zaszyfrowanym oryginale, po odzyskaniu obowiązują te z pliku na dysku – trzeba ustawić je ponownie. Gdy oryginał jest niedostępny lub bez szyfrowania, program prosi o nowe hasło otwarcia (AES-256, losowe hasło właściciela, uprawnienia z kopii).
- Kopie są związane z kontem Windows (DPAPI): po resecie hasła konta przez administratora lub na innym komputerze są nieczytelne (komunikat przy odzyskiwaniu; wiersz można odrzucić). Opisy nieczytelne po martwych procesach są usuwane przy starcie bez pytania, bo nie da się ich pokazać.
- Na czas zapisu kopii w pamięci jest druga kopia dokumentu (zaszyfrowany blob). DPAPI działa na całej tablicy, bez strumieniowania.

### 27.2 Jedna instancja
- Plik podany w drugim uruchomieniu, który nie istnieje, jest pomijany bez komunikatu (dane z potoku są niezaufane), a okno tylko wychodzi na wierzch. Bezpośrednie pierwsze uruchomienie nadal pokazuje „nie znaleziono”.
- Kopia uruchomiona jako administrator i kopia zwykła nie łączą się (`CurrentUserOnly` sprawdza właściciela potoku) – działają osobno.
- Wiadomość wysłana w chwili zamykania okna głównego, przed końcem procesu, może przepaść.
- Hasło z `-pwd` jest widoczne na liście procesów jak dotąd; potok tego nie zmienia.

### 27.3 Indeksy pełnotekstowe
- DPAPI wiąże indeks z kontem Windows: na innym koncie lub po resecie hasła konta przez administratora indeks jest nieczytelny i trzeba go zbudować od nowa.
- Przepisanie starego indeksu usuwa plik przez podmianę; jawne dane mogą fizycznie zostać na dysku (SSD, kopie w tle systemu), dopóki system ich nie nadpisze.
- Dopóki program nie zostanie uruchomiony po aktualizacji, stare pliki indeksu pozostają jawne. Punkt 26.8 („bez usuwania z UI”) jest nieaktualny: usuwanie jest w oknie Zarządzaj indeksami.
- Cały tekst indeksu jest w pamięci podczas zapisu i odczytu (DPAPI bez strumieniowania); limit jednego pliku indeksu to około 2 GB po kompresji.

### 27.4 Zapis załączników
- Ostrzeżenie opiera się na rozszerzeniu, nie na zawartości: plik wykonywalny z rozszerzeniem `.txt` nie wywoła ostrzeżenia. Nie obejmuje archiwów (`.zip`, `.iso`) z programami w środku ani dokumentów z makrami.

### 27.5 Okna niemodalne
- Dwa starsze okna niemodalne nadal woła się bezpośrednio przez `Window.Show`, nie przez `IDialogService.ShowModeless`: wyniki porównania (`SecurityCommands`) i panel czytania na głos (`ViewerModule`). Działają, ale nie dostają `WindowThemer.Prepare` z usługi; zapisane jako wyjątki w teście i do przeniesienia osobno.
- Kalkulator: kliknięcie „Dodaj zaznaczenie” dwa razy doda te same liczby dwukrotnie (cofnięcie: „Usuń ostatni”). Okno jest podrzędne wobec głównego, więc może zasłaniać fragment dokumentu i minimalizuje się razem z nim.

## 28. Rozbudowa – partia 2 (2026-11-04)

### 28.1 PDF do XLSX
- Jakość zależy od układu: tabele są wykrywane z położenia słów, bez struktury pliku i bez linii siatki. Kolumny bliżej siebie niż około 0,85 rozmiaru czcionki sklejają się w jedną komórkę. Scalone komórki nie są odtwarzane, a komórka wielowierszowa daje osobne wiersze arkusza. Tabela z jednym wierszem danych i bez nagłówka to dla programu dwa zwykłe wiersze tekstu albo tabela dwuwierszowa, zależnie od odstępów.
- Tekst w dwóch szpaltach jest odrzucany progiem średnio 5 słów w komórce; tabela o dwóch kolumnach z długimi opisami trafi do wierszy tekstu, a krótka szpalta może zostać uznana za tabelę.
- Tylko tekst poziomy. Strony obrócone (`/Rotate`) i tekst pionowy nie są obsługiwane poprawnie. Skany bez OCR dają w arkuszu jedynie informację o braku tekstu.
- Liczby: procenty i wartości z jednostką (`12%`, `12,50 zł`) zostają tekstem, podobnie nawiasowy zapis ujemny `(123)`. Liczba bez wskazówki w dokumencie, np. `1,234`, zostaje tekstem. Zapis `601 234 567` zostanie odczytany jako liczba, bo nie różni się od kwoty; telefon z plusem zostaje tekstem. Formatowanie (kolory, czcionki, obramowania) nie jest przenoszone, a obrazy są pomijane.
- Sprawdzono: testy na plikach z PDFsharp oraz otwarcie wyniku w Excelu 2024 przez automatyzację (bez naprawy pliku, `HasFormula=False` dla tekstu z `=HYPERLINK(...)`) i w openpyxl.

### 28.2 PDF do HTML
- Układ strony nie jest odtwarzany: akapity jeden pod drugim, sortowane pionowo (tekst w szpaltach może się przeplatać). Tabele nie są rozpoznawane, a łącza i rysunki wektorowe nie są eksportowane.
- Obrazy tylko te, które zwraca PdfPig z zasobów strony i które da się zapisać jako PNG lub JPEG. JPEG w CMYK trafia do pliku bez konwersji i przeglądarka może pokazać go w złych kolorach. Obrazy wewnątrz formularzy XObject mogą zostać pominięte. Plik może być duży, bo obrazy są w nim zapisane w base64.
- Wyjście sprawdzone testami (`<script>`, `<img onerror>` w treści, `</title>` w metadanych), nie oglądano go w przeglądarce.

### 28.3 PDF/A-2b
- **Nie jest to certyfikowana walidacja ani konwersja certyfikowana.** Pliki wynikowe nie przeszły przez veraPDF ani inny walidator PDF/A, bo w systemie takiego nie ma. Sprawdzone: własne reguły, pypdf i PyMuPDF (struktura, render, osadzenie czcionek).
- Nie sprawdzane (status „nie sprawdzono” w raporcie): zgodność `/Widths` z programami czcionek, które już były osadzone, glify `.notdef`, CMap, CIDSet, CharSet, limity implementacji, operatory niezdefiniowane, obrazy wstawione w treści (w tym ich kolory i filtr LZW), funkcje PostScript, własne schematy XMP, szczegóły tablicy odsyłaczy, budowa JPEG 2000 i profili ICC poza nagłówkiem. Plik „bez błędów” może więc nie przejść walidatora.
- Strona z cyklem formularzy lub zagnieżdżeniem głębszym niż 32 poziomy jest zgłaszana jako nieczytelna i idzie do rasteryzacji. Treść glifów czcionek Type3 (ich zasoby i kolory) nie jest przeglądana. Ochrona przed spreparowanym plikiem dotyczy kodu PDF/A; odczyt i zapis w PDFsharp mają własne zachowanie przy bardzo głębokich strukturach (nie badano).
- Czcionki w treści wykrywane są po operatorach `Tf` i tekstu; zasoby nieużyte nie są błędem. XObject są sprawdzane wszystkie, także te nieużyte. `/DefaultCMYK` nie jest uwzględniany, więc taki plik zostanie uznany za CMYK.
- Czcionka zastępcza nie jest tą samą czcionką: Helvetica staje się Arialem, Times – Times New Roman, Courier – Courier New. Metryki się zgadzają, kształty znaków mogą się nieco różnić; okno zgody to wymienia. Osadzany jest cały plik czcionki, stąd wzrost rozmiaru. Czcionki z `/Differences` lub bez `/WinAnsiEncoding` oraz czcionki CID bez pliku są tylko rasteryzowane.
- Rasteryzacja (200 DPI, PNG bez strat): strona traci tekst wektorowy, łącza, pola formularza i komentarze; zostaje obraz i ukryta warstwa tekstu w poziomie (tekst obrócony trafia do warstwy jako poziomy). Rozmiar pliku rośnie.
- Konwersja usuwa wszystkie załączniki, skrypty, multimedia, XFA, adnotacje ukryte i bez wyglądu, własne metadane XMP i metadane stron; podpisy przestają być ważne, choć ich wygląd zostaje. Wszystko oprócz metadanych jest wymienione w oknie zgody z liczbą.
- Transparencja jest tylko sygnalizowana. Grupa `/CS /DeviceCMYK` daje rasteryzację strony.
- Dokument z oznaczeniem PDF/A po edycji w ZetPDF traci je przy zapisie, bo PDFsharp odtwarza XMP; trzeba przekonwertować ponownie. Krok PDF/A w Kreatorze musi być ostatni, a po nim nie ma sensu krok „Chroń hasłem”. Kreator nie może prosić o zgodę, dlatego pliki z załącznikami, adnotacjami do usunięcia, XFA, podpisami i stronami do rasteryzacji zostają zwykłym PDF z ostrzeżeniem w raporcie. Stare, zapisane działania użytkownika nie dostają kroku same.
- Plik wyniku ma aktualizację przyrostową (stary pakiet XMP, bez `pdfaid`, zostaje w pliku jako nieużywany obiekt). Bez profilu sRGB w Windows konwersja kończy się komunikatem. Okna nie były klikane na pulpicie; działają testy poleceń z anulowanymi oknami, a logika ma testy na usłudze.

### 28.4 Skanowanie (WIA)
- **Prawdziwego skanera nie sprawdzono, bo w systemie żadnego nie ma.** Na tym komputerze przetestowano tylko przepływ na atrapie i listę urządzeń przez prawdziwe COM WIA (pusta lista). Przypisywanie właściwości, `Transfer`, podajnik, kody błędów urządzenia i odczyt danych obrazu nie zostały nigdy uruchomione na urządzeniu; mogą wymagać poprawek.
- Anulowanie w trakcie transferu porzuca wątek, ale skaner dokończy stronę. Strony zeskanowane przed anulowaniem trafiają do dokumentu. Brak obszaru skanowania, jasności, kontrastu, dupleksu (zależy od urządzenia), profili ustawień oraz okna podglądu. Nieobsługiwana rozdzielczość lub tryb nie są zgłaszane; wynik dostanie ustawienia domyślne urządzenia. Limit 1000 stron w jednym przebiegu podajnika.
- Czarno-biały: intencja „tekst”; sterownik decyduje o progu.
- Okno nie było oglądane na pulpicie.

### 28.5 PDF ze strony WWW
- **Połączenie powstaje tylko na to polecenie.** Serwer strony zobaczy adres IP użytkownika, a Edge mimo wyłączonych usług w tle może wykonać własne połączenia, nad którymi ZetPDF nie ma kontroli. Lokalny plik HTML też może pobierać zasoby z internetu, jeśli się do nich odwołuje, i uruchamia swoje skrypty w przeglądarce.
- Wymaga Microsoft Edge (bez niej komunikat). Limit 2 minuty. Strony logowania, wyskakujące zgody na ciasteczka i treść ładowana dopiero po przewinięciu nie są obsługiwane; PDF pokazuje to, co widać po załadowaniu w świeżym profilu. Układ jak na wydruku, bez wyboru rozmiaru papieru. Pełne witryny (poziomy łączy z raportu Foxita) nie są obsługiwane.
- Sprawdzono prawdziwą Edge tylko dla lokalnego pliku HTML z polskimi znakami i polską ścieżką (test). **Pobierania z internetu nie uruchamiano** w testach. Kończenie procesów przy limicie sprawdzono na procesach zastępczych (cmd, ping), a nie na prawdziwej Edge. Okno nie było oglądane na pulpicie.

### 28.6 Office (DOCX, XLSX, PPTX)
- Wymaga zainstalowanej aplikacji: każda sprawdzana osobno. **Na tym komputerze jest tylko Excel.** Sprawdzono prawdziwym Excelem (test integracyjny: polska ścieżka, polskie znaki w PDF, plik uszkodzony, zamknięcie procesu). **Word i PowerPoint nie zostały uruchomione**: test Worda jest pomijany z podaniem przyczyny, a test PowerPointa nie istnieje, więc ich kod nigdy nie działał; nazwane parametry wywołań pochodzą z dokumentacji. Kończenia procesu po limicie czasu nie sprawdzono, bo nie było jak wywołać zawieszenia.
- Office sam może łączyć się z siecią przy otwieraniu (obrazy połączone, zdalne szablony w Word); program nad tym nie panuje. Automatyzacja nie stosuje Widoku chronionego; makra są wyłączone, ale inne treści aktywne w pliku podlegają ustawieniom Office.
- Rozpoznanie „naszego” procesu opiera się na różnicy list przed i po uruchomieniu: program Office uruchomiony przez użytkownika dokładnie w tej chwili mógłby zostać uznany za nasz. PowerPoint: plik chroniony hasłem może czekać na niewidoczne okno aż do limitu 3 minut. Jeśli wtedy PowerPoint działał już wcześniej, nie zostanie zamknięty, a zawieszone okno trzeba zamknąć ręcznie.
- Tylko DOCX, XLSX, PPTX. Stare DOC, XLS, PPT i pliki z makrami (DOCM i inne) nie są obsługiwane. Wynik zależy od ustawień wydruku Office. Arkusz bez zawartości daje błąd konwersji. Pliki łączone mają swój układ bez zakładek i spisu treści.

## 29. Rozbudowa – partia 3 (2026-11-04)

### 29.0 Piaskownica JavaScript: limit wyrażeń regularnych
- Limit 200 ms to czas zegarowy. Na mocno obciążonym komputerze poprawny skrypt z wyrażeniem regularnym może go przekroczyć: pole nie dostanie wtedy wyniku, a w raporcie skryptów pojawi się błąd. Trzy takie przebiegi w jednym dokumencie wyłączają jego skrypty (jak inne limity). Nie ma to wpływu na stabilność programu.

### 29.1 Rozpoznawanie pól formularza
- **To heurystyka na obrazie strony.** Okno pokazuje propozycje do sprawdzenia, nic nie powstaje bez zatwierdzenia.
- **Zmierzona dokładność** na 6 dokumentach wygenerowanych w teście (formularz, ten sam formularz jako skan 200 DPI bez tekstu, tabela z siatką, tabela z liniami, tekst z ozdobnikami, zwykły tekst): 23 poprawne, 0 fałszywych, 0 pominiętych, czyli precyzja i czułość 1,000. **To nie jest wynik na prawdziwych formularzach:** heurystykę strojono na tych samych dokumentach, a prawdziwych skanów nie sprawdzano.
- **Znane słabości, zmierzone bez progu w teście:** skan przekrzywiony o 0,5° – 11 z 11 pól, o 1,5° – 10 z 11 (przed prostowaniem: 9 i 5). Przed analizą strona jest prostowana (kąt do ±5°, z profilu rzutu ciemnych pikseli), a prostokąty pól wracają do układu strony jako prostokąty otaczające, więc przy większym kącie są nieco większe od linii. Formularz w układzie tabeli (etykieta w komórce obok pustej komórki): 0 z 4 pól, bo siatka jest uznawana za tabelę, co jest świadomą ceną braku fałszywych trafień na tabelach.
- Pusty kwadracik jako punktor wyliczenia zostanie uznany za pole wyboru. Kilka kolejnych linii do pisania pod jedną etykietą daje jedno pole (tylko linia z etykietą). Linia bez etykiety na stronie z tekstem jest pomijana. Pola wielowierszowe tylko z prostokątów wyższych niż 30 pt. Wielokropek z odstępami (`. . . .`) nie jest rozpoznawany, a na skanie bez OCR nie ma wielokropków w ogóle. Bez pól opcji, list i przycisków. Linie jaśniejsze niż próg luminancji 170 nie istnieją dla analizy.
- Okno nie było oglądane na pulpicie; działają testy budowy okna, wyniku `SelectedSpecs` i Cofnij/Ponów na sesji.
- Strona przekraczająca limity analizy (20 tys. słów, 3000 linii, 5000 obszarów, 2000 surowych propozycji i inne, D-39) jest pomijana i wymieniana w oknie. Zapytanie o etykietę przegląda najwyżej 1024 słowa, więc na stronie ze spreparowanym nakładaniem słów etykieta może nie być znaleziona.

### 29.2 Automatyczne oznaczanie
- **To wersja podstawowa, a nie zgodność z PDF/UA.** Nie ma tabel (tabela staje się akapitami, jej linie artefaktami), Lbl w listach, spisu treści, przypisów, pól formularzy i łączy w drzewie (bez OBJR), tekstu alternatywnego figur. Rysunki wektorowe są artefaktami, więc wykres wektorowy zniknie dla czytnika ekranu. Zgodności z PDF/UA nie sprawdzono zewnętrznym walidatorem, a drzewo czytano tylko własnym testem przez PDFsharp.
- **Kolejność odczytu to kolejność w strumieniu treści.** W dokumentach wielokolumnowych lub składanych niechronologicznie będzie błędna i trzeba ją sprawdzić ręcznie. Sprawdzanie zgłasza to jako „sprawdź ręcznie”.
- Nagłówki rozpoznawane po rozmiarze i pogrubieniu: duży tekst dekoracyjny będzie nagłówkiem, a nagłówek tej samej wielkości i bez pogrubienia zostanie akapitem. Kilka pogrubionych wierszy pod rząd nie jest nagłówkiem. Nagłówki i stopki wykrywane w górnym i dolnym marginesie MediaBox, bez uwzględnienia `/Rotate`. Tekst w formularzach XObject należy do znacznika `Do` (Figure), nie jest rozbierany na akapity. Tekst obrócony tworzy osobne akapity.
- Strony pomijane (wymieniane w raporcie): obrazy w treści (BI…EI, ograniczenie parsera PDFsharp), niezrównoważone znaczniki, urwane napisy, zagnieżdżenie ponad 64 poziomy, przekroczone limity. Taka strona zostaje bez tagów, a dokument i tak dostaje `/MarkInfo /Marked true`, co raport mówi wprost. Przy dokumencie już oznaczonym stare MCID na stronie pominiętej zostają bez odniesień.
- Zapis idzie przez PDFsharp jak inne edycje, więc podpisy przestają obowiązywać (ostrzeżenie D-23 przy zapisie). Porównanie renderu w programie działa do 1 piksela na punkt, test: 110 DPI. Okno pytania i raport nie były oglądane na pulpicie.

### 29.3 Druk wsadowy i broszura
- **Fizycznej drukarki nie sprawdzono, bo w testach jej nie ma.** Sprawdzono: druk do pliku XPS tą samą ścieżką (`WriteSheets`), liczba i rozmiar arkuszy, kolejność składki. Nie uruchomiono: `PrintToQueue` z biletem broszury, ustawienia dupleksu w sterowniku, faktycznego złożenia wydruku.
- Bez dupleksu w sterowniku użytkownik ustawia druk dwustronny sam; ręcznego dzielenia na strony nieparzyste i parzyste nie ma. Marginesu na grzbiet i kompensacji przesunięcia składki nie ma. Broszura zawsze w jednej składce, bez dzielenia grubych dokumentów na zeszyty. Rozmiar strony jest skalowany do połowy arkusza.
- Druk wsadowy drukuje wszystkie strony każdego pliku, bez zakresów per plik; każdy plik to osobne zadanie, więc kopie nie są sortowane między plikami. Dodanie folderu bez podfolderów, najwyżej 10 tys. plików. Sprawdzenie plików wczytuje każdy z nich do pamięci (po jednym). Okna nie były oglądane na pulpicie; działają testy budowy okien. Podgląd nie obejmuje druku wsadowego.
- Wybór „Rzeczywisty rozmiar” i „własny %” są w broszurze ignorowane na rzecz dopasowania do połowy arkusza.

### 29.3a Pliki spreparowane
- Plik, który wywraca sondę (D-44) albo ma zagnieżdżenie widoczne ponad 256 poziomów, nie otwiera się, choć PDFium umiałby go pokazać. Otwarcie pliku z dysku trwa o około 0,4 s dłużej, a indeks pełnotekstowy tyle samo na każdy plik. Sonda wczytuje dokument dwa razy przez PDFsharp, więc przy bardzo dużych plikach narzut rośnie; ponad limit czasu plik jest odrzucany.
- Sonda sprawdza zachowanie przy otwarciu, zapisie i odczycie stron w PdfPig (20 s na strony). Inny kod rekurencyjny na innych danych (np. nietypowe operacje na drzewach) działa na większym stosie niż sonda, ale nie jest przez nią wykonywany. PDFium działa w procesie programu także przed sondą: awaria natywna PDFium nie jest tym objęta.
- Treść z filtrem nieobsługiwanym lub dłuższym łańcuchem niż 4 filtry to strumień nieczytelny: operacje na treści kończą się komunikatem, a AutoTag wymienia stronę w raporcie. Strumienie urwane po części danych zwracają tę część. Załączniki i dane obrazów w Optymalizatorze nie mają tego limitu (rozpakowanie tylko po wybraniu załącznika lub obrazu); załącznik może być legalnie bardzo duży.
- Plik, którego sonda nie sprawdzi do końca w budżecie (około 240 s przy bardzo dużych dokumentach), wywołuje pytanie z domyślnym Nie, a w operacjach wsadowych zostaje pominięty. Połącz pliki przerywa wtedy całą operację z komunikatem, zamiast pominąć jeden plik. Program i tak może paść na takim pliku, jeśli użytkownik zgodzi się go otworzyć.
- Sprawdzono też sondę na exe single-file. Nie zbadano zachowania Job Object, gdy program działa już w obcym obiekcie zadania z zakazem zagnieżdżeń (przypisanie się nie uda i wtedy każdy plik zostanie odrzucony). Nie oglądano, czy system pokaże raport awarii na innych konfiguracjach WER; ustawiono tryb bez okien i `DIE_ON_UNHANDLED_EXCEPTION`.

### 29.4 Warstwy
- Każda zmiana widoczności to pełny zapis kopii przez PDFsharp i ponowne otwarcie w PDFium, więc przy dużym pliku trwa zauważalnie, a plik, którego PDFsharp nie potrafi otworzyć, nie przełączy warstw (widok pokaże stan z pliku). Pamięć podręczna renderu jest czyszczona, a zaznaczenie tekstu znika.
- Wyszukiwanie i zaznaczanie tekstu mogą nadal obejmować tekst warstwy ukrytej. Druk używa stanu z dokumentu. Warstwy poza `/Order` nie są pokazywane, jeśli `/Order` istnieje. Przy wyodrębnianiu i scalaniu stron warstwy i ich widoczność są zachowywane; bez importu warstw z menu, spłaszczania i edycji właściwości. `/Usage` dla Print i Export oraz warstwy zależne (`/OCMD`) nie są pokazywane osobno. Warstwa z `/Locked` ma wyłączony przełącznik.
- Panel nie był klikany na pulpicie; test buduje panel, a logika ma testy na widoku.

### 29.5 Podpisy długoterminowe
- **To połączenie sieciowe, domyślnie wyłączone.** Serwery OCSP, CRL i TSA zobaczą adres IP użytkownika i to, jaki certyfikat jest sprawdzany. Połączenia przez HTTP nie są szyfrowane. Serwery unieważnień w sieci lokalnej działają tylko po zaznaczeniu opcji w oknie, przy każdym połączeniu od nowa. Jej działania na prawdziwym serwerze w LAN nie sprawdzono; test obejmuje tabelę adresów, przekazanie opcji i odmowę dla pętli zwrotnej. Kontrola adresu działa po DNS, ale jednorazowo przed połączeniem. **Pobieranie OCSP i CRL nie obsługuje proxy:** w sieci, która wymaga proxy, te połączenia się nie udadzą i podpis zostanie bez danych długoterminowych, z informacją w oknie. Klient TSA używa proxy systemu i nie podąża za przekierowaniami, więc serwer TSA przekierowujący z http na https trzeba wpisać adresem docelowym. Adres spoza pokazanej listy wymaga osobnej zgody, a po 3 rundach reszta adresów zostaje niewywołana i wymieniona w wyniku.
- **Prawdziwej sieci i prawdziwego CA nie sprawdzono.** Testy działają na atrapie transportu z mini-CA w pamięci (odpowiedzi OCSP z BouncyCastle, CRL z .NET), a `HttpRevocationTransport` tylko z podstawionym handlerem. **Zgodności z PAdES nie potwierdził zewnętrzny walidator; żadnego nie ma w systemie.**
- Bez TSA nie ma B-LT, więc opcja wymaga adresu w Ustawieniach. Dane dotyczą łańcucha certyfikatu podpisującego; certyfikat TSA trafia do `/Certs` bez danych unieważnień, a do `/VRI` znacznika czasu dokumentu nic nie jest dopisywane. Po B-LTA nie ma mechanizmu kolejnych znaczników czasu ani przypominania o nich. Zmiany po podpisie są porównywane strukturalnie: tylko dla pierwszych 200 tys. obiektów, a podpis zatwierdzający z ograniczeniem `/DocMDP` nie jest osobno sprawdzany.
- Bez OCSP nonce (część responderów go nie obsługuje), więc świeżość oceniana jest po czasie odpowiedzi. CRL: bez delt, list częściowych i pośrednich wystawców. Certyfikat z rozszerzeniem `id-pkix-ocsp-nocheck` nie jest obsługiwany. Skróty SHA-1 w odpowiedziach są akceptowane, bo starsze CA ich używają. Algorytmy spoza RSA i ECDSA nie przejdą weryfikacji.
- Wynik sprawdzania online pokazuje okno i nie zmienia listy w panelu. Okna i przyciski panelu nie były klikane na pulpicie: działają testy budowy okna (opcja domyślnie wyłączona) i usług.

## 30. Poprawki i funkcje z audytu (2026-11-27)

- **Zamknięcie karty w trakcie operacji** nie kończy się już błędem: wynik trwającego polecenia jest odrzucany, a pliki historii Cofnij usuwane po jego zakończeniu.
- **„Zapisz jako” na ten sam plik** pyta tak samo jak Zapisz (plik zmieniony na dysku, podpisy cyfrowe).
- **Ten sam plik otwierany dwa razy naraz** (dwuklik dwa razy, przeciągnięcie) daje jedną kartę.
- **Ustawienia spoza zakresu** w ręcznie zmienionym `settings.json` są sprowadzane do dozwolonych przy wczytaniu.
- **Łącza z domeną spoza ASCII** pokazują w oknie potwierdzenia także postać punycode (`xn--…`), żeby podróbka znanej domeny była widoczna.
- **Przywracanie sesji** (Ustawienia, domyślnie wyłączone): pliki, strony i aktywna karta z chwili zamknięcia programu. Hasła nie są zapamiętywane; dokumenty bez pliku i niezapisane zmiany nie są przywracane (od tego jest autozapis). Lista plików leży w `settings.json`.
- **Tryb nocny i sepia** (karta Widok): tylko podgląd na ekranie – miniatury, druk, migawka, eksport i plik mają oryginalne kolory. Tryb nocny odwraca jasność z zachowaniem odcienia, więc zdjęcia wyglądają nienaturalnie. Ustawienie jest wspólne dla wszystkich kart i zapamiętywane.
- **Prostowanie przed OCR** (domyślnie włączone, `OcrOptions.Deskew`): kąt do ±5° dla całej strony; OCR zaznaczonego obszaru nie jest prostowany. Pozycje słów warstwy tekstu są przeliczane do układu strony jako prostokąty otaczające. Na prawdziwych skanach nie sprawdzano – tylko na stronach wygenerowanych i obróconych w teście.
- **Profile redakcji** (okno Szukaj i redaguj, krok Kreatora „Redakcja według profilu”): zapisane w `settings.json` w profilu użytkownika Windows – frazy w profilu mogą same być danymi wrażliwymi. Krok Kreatora od razu stosuje redakcję (trwale), bez podglądu; limit 50 profili.

## 31. Aktualizacje i funkcje z audytu (2026-12-26)

### 31.1 Aktualizacje programu
- Źródłem są publiczne wydania projektu na GitHub. Wydanie musi mieć plik `ZetPDF-Setup-<wersja>.exe` i podaną przez GitHub sumę SHA-256; inne są pomijane. Wersje testowe są proponowane tylko w wersji testowej.
- **Instalator nie jest podpisany cyfrowo.** Suma kontrolna chroni przed uszkodzonym pobraniem, ale nie przed przejęciem konta, z którego pochodzą wydania. Windows może pokazać ostrzeżenie SmartScreen.
- GitHub zobaczy adres IP użytkownika. Wersja programu i dane komputera nie są wysyłane.
- Wersja przenośna tylko otwiera stronę pobierania; plik trzeba podmienić samodzielnie.
- Sprawdzono w testach na atrapie serwera oraz raz naprawdę: aktualizacja z 0.4.0-test do 0.4.1-test z okna programu, przy instalacji dla wszystkich użytkowników (Windows 11). Nie sprawdzono instalacji tylko dla bieżącego użytkownika.

### 31.2 Raport po redakcji i OCR przed redakcją
- Raport szuka zredagowanych fraz w tekście i danych pliku. Nie rozpoznaje treści obrazów, więc nie zastępuje obejrzenia dokumentu.
- Wzorce REGON i numeru dowodu sprawdzają cyfrę kontrolną, ale przypadkowy ciąg cyfr też może ją spełnić. Listę trafień trzeba zatwierdzić.

### 31.3 Kontrola po optymalizacji
- Strony są porównywane w małej rozdzielczości (48 DPI). Drobne różnice, na przykład w cienkich liniach, mogą zostać niezauważone. Przy różnicy wynik jest odrzucany w całości.

### 31.4 Uszkodzone pliki
- Program proponuje nowy dokument z czytelnych stron. Zakładki i działanie pól formularza nie są przenoszone. Dla plików zabezpieczonych pokazuje tylko numery nieczytelnych stron.

### 31.5 Dopisywanie zmian do podpisanego pliku
- Dotyczy wypełnionych pól i komentarzy, w granicach ustawionych przez podpisującego (DocMDP, FieldMDP). Przy każdej innej zmianie albo wątpliwości program wraca do pełnego zapisu z ostrzeżeniem.
- Poprawność podpisu po dopisaniu sprawdza sam ZetPDF. Wyniku nie sprawdzano w programie Adobe Acrobat.
- Usunięte komentarze i zastąpione wartości pól zostają w podpisanej części pliku i można je odczytać. Program ostrzega o tym przed zapisem i podpisaniem.
- Niezmieniony, podpisany plik z hasłem jest zapisywany bez ponownego szyfrowania, więc zachowuje też starsze szyfrowanie RC4.

### 31.6 Seryjne wypełnianie formularzy
- Nagłówek kolumny musi być nazwą pola. Z XLSX czytany jest pierwszy arkusz, z ostatnio zapisanymi wynikami formuł. Limity: 20 000 wierszy i 1000 kolumn. Dawny format XLS nie jest obsługiwany.
- Pola podpisu i przyciski są pomijane. Dokument chroniony hasłem jest odrzucany, a podpis z wzoru nie jest ważny w nowych plikach.

### 31.7 Krok „Podpisz cyfrowo”
- Musi być ostatni. Podpis jest niewidoczny na stronie i nie ma danych długoterminowych. Karta kryptograficzna może pytać o PIN przy każdym pliku.

### 31.8 Odświeżanie indeksu
- Folder jest sprawdzany przy wyszukiwaniu, najwyżej raz na 30 sekund. Wyszukiwanie czeka do 3 sekund, potem pokazuje wyniki z dotychczasowego indeksu i informację, że trwa uzupełnianie. Między wyszukiwaniami nic się nie dzieje.

## 32. Poprawki i funkcje z audytu (2026-12-30)

### 32.1 Dziennik i kopie odzyskiwania
- Dziennik zapisuje zamiast ścieżek identyfikatory `dok-xxxxxxxx`. Ten sam plik ma ten sam identyfikator tylko do zamknięcia programu, więc wpisów z różnych uruchomień nie da się połączyć. Pełne ścieżki pojawią się dopiero po włączeniu w Ustawieniach.
- Kopie odzyskiwania to teraz jeden plik z opisem i treścią. Program czyta też kopie z wersji 0.6.0, ale wersja 0.6.0 nie odczyta nowych.

### 32.2 Historia wersji
- Zapisywany jest stan sprzed pierwszej zmiany po otwarciu lub zapisie oraz sprzed zmian układu stron i zabezpieczeń. Nie jest to kopia każdej zmiany.
- Domyślnie do 500 MB łącznie i 30 wersji dokumentu; najstarsze znikają pierwsze. Bardzo duże pliki (ponad połowę limitu) są pomijane.
- **Prywatność:** wersje leżą w profilu użytkownika, chronione DPAPI. Pozostają tam także po redakcji i po usunięciu pliku, dopóki ich nie skasujesz. Zapisanie wersji jako kopii wymaga prawa do zmiany i kopiowania treści; przy dokumencie z hasłem program ostrzega, że kopia go nie ma. Liczą się także uprawnienia z chwili zapisania wersji, więc wersji zapisanej przy ograniczeniach nie skopiuje ani nie przywróci nawet późniejsze otwarcie hasłem właściciela. Wpisy z 0.7.0 i 0.7.1 nie mają tych danych; przy nich program zawsze pyta przed skopiowaniem i przywróceniem. Pyta też, gdy wersja z dokumentu z hasłem ma trafić do dokumentu bez hasła. Wersja dokumentu z hasłem jest zapisana bez tego hasła, więc odczyta ją każdy, kto korzysta z tego konta Windows.

### 32.3 Zmniejszanie do rozmiaru
- Zmniejszane są obrazy. Pliku z samym tekstem i czcionkami może się nie dać zmniejszyć do podanego limitu; program podaje wtedy najmniejszy osiągnięty rozmiar.

### 32.4 Poprawianie skanów
- Zmieniane są tylko strony, które są jednym obrazem bez zwykłego tekstu. Obrót rozpoznaje OCR, więc na stronach bez tekstu nie zadziała. Sprawdzono na skanach wygenerowanych w testach, nie na dokumentach z prawdziwego skanera.

### 32.5 Monitorowane foldery
- Działają tylko przy otwartym programie; w tle nic nie zostaje. Folder jest przeglądany co kilka sekund. Oryginał zostaje na miejscu.
- Niedostępne są działania, które pytają o hasło lub certyfikat.

### 32.6 Profile eksportu i wydruku
- Profil nie zapamiętuje drukarki ani zakresu stron. Druk w najwyższej jakości jest ograniczony do 600 DPI.

### 32.7 Zapis jako audio
- MP3 tworzy koder wbudowany w Windows (Media Foundation). W Windows N bez pakietu multimedialnego dostępny jest tylko WAV.
- **Nagrania głosami Wilga wolno wykorzystywać tylko niekomercyjnie (CC BY-NC 4.0).** Głosy Windows mają własne warunki.
- Nagłówki i stopki są rozpoznawane po powtarzaniu się na stronach, więc pojedynczy nagłówek może zostać przeczytany.

### 32.8 Asystent AI
- Wymaga programu Ollama i pobranego modelu. ZetPDF ich nie zawiera i sam nie pobiera. Gdy po kliknięciu asystenta nie znajdzie Ollamy (plik `ollama.exe` w typowych folderach lub w PATH albo działający proces), raz na uruchomienie proponuje otwarcie strony ollama.com/download w przeglądarce. Ollama zainstalowana w nietypowym miejscu i niewłączona nie zostanie wykryta. Jakość i szybkość zależą od modelu oraz komputera.
- Bez zgody użytkownika program łączy się tylko z adresami tego komputera (`localhost`, `127.0.0.1`, `::1`). Zgoda na inny serwer oznacza wysyłanie tam tekstu dokumentów. Modele, które Ollama uruchamia w chmurze, też wymagają tej zgody: bez niej nie ma ich na liście i program nic do nich nie wysyła (rozpoznaje je po oznaczeniu od Ollamy albo po końcówce „cloud” w nazwie). Program prosi model o odpowiedź bez „myślenia”, bo na komputerze bez karty graficznej potrafiło ono trwać wiele minut.
- Model może się mylić. Program sprawdza tylko, czy wskazane strony naprawdę trafiły do modelu i czy dane faktury występują w tekście. Nie sprawdza, czy są przypisane do właściwego pola.
- Pytanie obejmuje fragmenty najlepiej pasujące do jego słów, a nie cały długi dokument. Dane faktury są czytane z początku dokumentu.
- Skan wymaga wcześniejszego OCR. Testy automatyczne używają atrapy serwera; z prawdziwym modelem asystenta sprawdzono ręcznie (2026-12-30).

### 32.9 Skalowanie ekranu
- Okno, które nie mieści się na ekranie przy skalowaniu 125–200%, jest zmniejszane razem z treścią. Główne okno i panele nie są pomniejszane.

## 33. Funkcje dodane po wersji 0.7.3
- **Linia poleceń** (`--run-action`): działania wymagające hasła lub certyfikatu nie są uruchamiane; folder jako wejście obejmuje tylko pliki PDF bez podfolderów. Kod wyjścia: 0 sukces, 1 część plików nieudana, 2 błędne wywołanie.
- **Powiadomienia monitorowanych folderów** pokazują się tylko przy otwartym programie; Windows może je wyciszyć (tryb skupienia).
- **Obrót o dowolny kąt** strony obraca jej treść; komentarze, łącza i pola formularza zostają na miejscu.
- **Dodatkowe języki OCR** wymagają jednorazowego pobrania z GitHub (tessdata_fast, przypięty commit, sprawdzana suma kontrolna). Pobrania z prawdziwego serwera nie sprawdzono w testach automatycznych.
- **Odczyt faktur z wielu plików** korzysta z lokalnego modelu (Ollama); wartości niepotwierdzone w tekście są oznaczone i trzeba je sprawdzić.
