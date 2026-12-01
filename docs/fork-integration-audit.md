# Integracja zmian z forków MU Online

Punkt odniesienia to `c5168716bbcb469a8aaab10c3200fbd1b76a204a`. Porównałem publiczne forki GitHuba i ich gałęzie zawierające ten commit z lokalnym `main` przy `43c89114`. Trzy gałęzie zawierały istotne zmiany poza `main`. Integracja jest na `integration/fork-progress`.

| Fork | Gałąź w audycie | Wynik |
| --- | --- | --- |
| [Andrey759](https://github.com/Andrey759/muonline/tree/48d793465414064c915caf09b25eda5fa67b369e) | `feat/openmu-packets-0.11`, 23 zmiany | Poprawki sesji, Blood Castle, ekwipunku, doświadczenia i obiektów na ziemi oraz pakowanie i rozpakowywanie klejnotów u Lahapa. |
| [keeepsimple](https://github.com/keeepsimple/muonline/tree/407a3b7b089fcb6d10e27a0c997553ee7a2b7e52) | `main`, 4 duże commity | Zadania, gildie, Gens, eventy, oblężenie, MU Helper, Cash Shop, rzemiosło, teleporty, modele i efekty walki. |
| [bachtuan469-dev](https://github.com/bachtuan469-dev/muonline/tree/8415e6c8) | `main`, 5 zmian | OpenMU 0.11.0, nazwy rodzajów obrażeń i odczyt kierunku są już w `main`. Pozostałe zmiany dotyczyły obejścia dla starszych bibliotek i adresu serwera. |

Próby pełnego scalenia wykazały konflikty w renderowaniu modeli, dźwięku i testach. Diff `keeepsimple` obejmuje też funkcje, które korzystają z nowych pakietów lub wymagają sprawdzenia zachowania na mapie. Zmiany poniżej mają niezależne commity. Integracja obejmuje kod klienta, testy i ten audyt.

## Przeniesione zmiany

| Zmiana | Pochodzenie | Weryfikacja |
| --- | --- | --- |
| Odrodzenie po śmierci, `F3/04` | [eea64f4f](https://github.com/Andrey759/muonline/commit/eea64f4fcaafc9bba495bdfb88cf3b197b9cba33) | Wysyłka w `RespawnAfterDeathPlugIn` i `RespawnAfterDeathExtendedPlugIn` w OpenMU. Pakiety Season 6 rozróżniamy po długości. Pole doświadczenia trafia do doświadczenia zwykłego lub mistrzowskiego według klasy. Uzupełniono też rozpoznawanie starszych formatów i odrzucanie pakietów o nieznanej długości. |
| Natychmiastowy awans klasy, `A3` | [fe16fcf4](https://github.com/Andrey759/muonline/commit/fe16fcf4a75ade87870c8485c22ca20fbe008309) | OpenMU `LegacyQuestRewardPlugIn` wysyła nową klasę przesuniętą o trzy bity. `SourceMain5.2/source/WSclient.cpp` w `ReceiveQuestPrize` odczytuje to pole i sprawdza stopień klasy. Klient stosuje tę samą regułę, po czym aktualizuje wygląd gracza przez istniejący mechanizm odświeżania ekwipunku. |
| Odpowiedzi serwera w czacie, `0D` | [ac6ae3ca](https://github.com/Andrey759/muonline/commit/ac6ae3ca831924fc63847654d39e333ff67334f1) | OpenMU `ChatCommandPlugInBase` wysyła odpowiedzi jako `BlueNormal`. `ReceiveNotice` w SourceMain5.2 kieruje typ 1 do logu. Istniejący kontroler klienta już potrafi go wyświetlić. |
| Durability i liczba sztuk w stosie | [b82833ca](https://github.com/Andrey759/muonline/commit/b82833ca) | `ItemSerializerExtended` OpenMU przechowuje poziom pod indeksem 2, a durability pod indeksem 3. Skrzynka miksowania, sklep NPC, magazyn i handel korzystają ze wspólnego parsera, który obsługuje też starszy format. |
| Podgląd mieszania, `88` | [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49abe4ab18f5802d9d4ea3cd13a8301243b) | Pakiet `ItemCraftingPreviewExtended` z OpenMU 0.11.0 i `ShowItemCraftingPreviewExtendedPlugIn`. Przy zgodnym ID receptury pokazujemy cenę i szansę podaną przez serwer. Zmiana zawartości skrzynki unieważnia stary podgląd. |
| Dziennik zadań Season 6 pod `T` i dialogi NPC | [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49abe4ab18f5802d9d4ea3cd13a8301243b), [c8b2a854](https://github.com/keeepsimple/muonline/commit/c8b2a854) | OpenMU 0.11.0 i serwerowe implementacje `ShowAvailableQuestsPlugIn`, `QuestProgressExtendedPlugIn`, `QuestStateResponseExtendedPlugIn`. Dziennik pokazuje grupę, numer, warunki i nagrody. Weryfikacja obejmuje żądania wyboru, przyjęcia, odrzucenia, oddania i anulowania. Dialogi Gens są pomijane przez ścieżkę zadań. |
| Kalima, 37 brakujących wariantów | [407a3b7b](https://github.com/keeepsimple/muonline/commit/407a3b7b089fcb6d10e27a0c997553ee7a2b7e52) | Wszystkie identyfikatory porównano z tabelami `Kalima1.cs`–`Kalima7.cs` OpenMU i z `SourceMain5.2/source/_enum.h`. `GMHellas.cpp` przypisuje wspólne modele rodzinom. Rogue Centurion korzysta z istniejącego modelu Death Centuriona w skali 1,0. |
| Naprawa testu śladów rozmycia | [8c93d058](https://github.com/keeepsimple/muonline/commit/8c93d0585a2badc98044c8ebe08fffa8c422849e) | Test `SkillEffectsChecks` podaje pojemność jako jawny argument konstruktora, dzięki czemu dochodzi do sprawdzenia limitu, wygaśnięcia i ponownego użycia bufora. |

Nowsze kontrakty serwera porównano z [OpenMU przy 526ced72](https://github.com/MUnique/OpenMU/tree/526ced72f0671ddee40ee4f8d1d1d8c7d7ea9c94/src) i z definicjami pakietów w zależności 0.11.0. Lokalne katalogi `OpenMU` i `SourceMain5.2` posłużyły jako źródła odniesienia.

## Dalsza integracja

| Zmiana | Pochodzenie | Weryfikacja |
| --- | --- | --- |
| Jedno żądanie logowania i powrót do wyboru postaci | [58c35a60](https://github.com/Andrey759/muonline/commit/58c35a60), [7df2e4ea](https://github.com/Andrey759/muonline/commit/7df2e4ea) | Test połączenia sprawdza duplikaty, ponowienie logowania po odmowie oraz wylogowanie zainicjowane przez serwer bez zrywania sesji konta. |
| Cele, most i brama w Blood Castle | [48d79346](https://github.com/Andrey759/muonline/commit/48d79346) | Kolejność celów i stan bramy pochodzą z OpenMU. Pakiet `46` aktualizuje przejścia, a test sprawdza osobno blokady braku gruntu i ruchu. |
| Gens, wojny gildii, sojusze i Battle Soccer | [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49a), [c8b2a854](https://github.com/keeepsimple/muonline/commit/c8b2a854) | Testy routingu obejmują ranking, członkostwo, znaczniki Gens, sojusze, czas i wyniki rozgrywek. `F9` obsługuje wspólny dialog zadań i Gens. |
| Kanturu, Crywolf, Raklion, Illusion Temple, Doppelganger, Imperial Guardian, event chips i Lucky Coins | [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49a), [c8b2a854](https://github.com/keeepsimple/muonline/commit/c8b2a854), [407a3b7b](https://github.com/keeepsimple/muonline/commit/407a3b7b) | Ramki sprawdzają okna wejścia, odmowy, rundy, czas, wyniki i żądania gracza. Kliknięcie ołtarza Crywolf prowadzi do właściwego pola i wysyła `BD/03` z ID NPC, tak jak wymaga `CrywolfContractRequestHandlerPlugIn`. |
| Castle Siege i Land of Trials | [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49a), [c8b2a854](https://github.com/keeepsimple/muonline/commit/c8b2a854), [407a3b7b](https://github.com/keeepsimple/muonline/commit/407a3b7b) | Testy rejestracji, obrony, podatków, bram, korony i dostępu. OpenMU wykrywa gracza przy koronie i przełącznikach na podstawie pozycji. |
| MU Helper, Cash Shop i daty ważności przedmiotów | [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49a), [c8b2a854](https://github.com/keeepsimple/muonline/commit/c8b2a854) | Sprawdzono stan pomocnika, układ jego ustawień, dostęp do Cash Shop, trzy salda, wybór wersji katalogu i usuwanie daty ważności po zniknięciu przedmiotu. Pełny katalog korzysta z lokalnego `InGameShopScript` w wersji wskazanej przez serwer. |
| Ekwipunek, owoce i rzemiosło | [dea4f3e2](https://github.com/Andrey759/muonline/commit/dea4f3e2), [28cde962](https://github.com/Andrey759/muonline/commit/28cde962), [f5ec25d9](https://github.com/Andrey759/muonline/commit/f5ec25d9), [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49a) | Zakładanie z magazynu i Chaos Mix, użycie owoców `C3 26`, właściwy typ magazynu u NPC rzemiosła, wybór gniazda w recepturach 44 i 45 oraz podstawowe operacje Lahapa `BC`. Opłaty i ID klejnotów zweryfikowano w `ItemStackAction` i konfiguracji Season 6. |
| Formuła doświadczenia i podnoszenie przedmiotów | [f5ec25d9](https://github.com/Andrey759/muonline/commit/f5ec25d9) | Krzywa z `GameConfigurationInitializerBase` OpenMU oraz test usunięcia i ponownego użycia ID przed końcem ładowania modelu. |
| Rozszerzona lista teleportów | [3cebc49a](https://github.com/keeepsimple/muonline/commit/3cebc49a) | `F5/09` i `F5/0B` z `ShowWarpListExtendedPlugIn`. Klient uwzględnia poziom mistrzowski, pokazuje wymaganą liczbę resetów i wraca do listy lokalnej po zamknięciu sesji postaci. Resety sprawdza serwer. |
| Umiejętności i efekty walki | [8c93d058](https://github.com/keeepsimple/muonline/commit/8c93d058), [407a3b7b](https://github.com/keeepsimple/muonline/commit/407a3b7b) | Umiejętności Illusion Temple używają `BF/02`, punktów eventu i właściwej kolejności bajtów. Testy obejmują także atak Rage Fightera, animacje umiejętności mistrzowskich i czas życia efektów Mayi. Rozmieszczenie i czas trwania efektów Mayi w MonoGame różnią się od tych w oryginalnym kliencie. |
| Kolejne 70 identyfikatorów potworów, NPC i obiektów | [407a3b7b](https://github.com/keeepsimple/muonline/commit/407a3b7b) | 39 NPC i potworów z map, 14 przeciwników Chaos Castle, 10 obiektów Crywolf, oblężenia i Battle Soccer oraz 7 wariantów Aida/Kanturu. `Monsters.json`, `Models.json` i `ZzzOpenData.cpp` z SourceMain5.2 przypisują m.in. Scout Hero do `Monster99.bmd`, Chaos Castle do modeli 71–73 i piłkę do `Skill/Ball01.bmd`. Ścieżki zasobów sprawdzono w lokalnym archiwum 1.20.61. |

## Decyzje o pozostałych zmianach

| Zakres | Decyzja |
| --- | --- |
| Prywatny protokół i ustawienia Andrey759 | Sortowanie `F3/60`, dziesięć zakładek magazynu, prywatne receptury owoców, adres serwera i automatyczne logowanie z hasłem w konfiguracji wymagają innego kontraktu albo zmieniają sposób przechowywania danych użytkownika. |
| Równoległy auto-farm i zmiany renderowania | Oficjalny MU Helper pokrywa podstawowe zadania auto-farmu. Zmiany animacji ruchu, renderowania addytywnego i obrysów z forka dotykają nowszej implementacji klienta. Skróty szybkiej sprzedaży i przenoszenia wymagają prób w grze, w tym odrzuconych żądań. |
| Receptury i wymuszony czas pracy Chaos Mix | Receptury oraz wynik określa serwer. Opóźnianie żądania o czas trwania pliku audio wydłuża obsługę i utrudnia rozpoznanie braku odpowiedzi. |
| Opcjonalne pakiety `F5` | Metadane komend, linkowanie Discorda i RTT wymagają kompletnego przepływu UI lub inicjowania żądań. Domyślna obsługa czatu OpenMU przekazuje wiadomości z Discorda zwykłą ścieżką, gdy klient nie zamawia rozszerzenia. |
| Dźwięk i efekty bossów | Bieżące mapy mają własną logikę audio i animacji. Heurystyka podziału pięter Lost Tower według współrzędnych nie identyfikuje piętra w całym obszarze. Nightmare i Maya dostały potwierdzone ścieżki pakietów. |

## Wyniki weryfikacji offline

| Zestaw | Zaliczono |
| --- | ---: |
| GameplayPacketChecks | 115 |
| QuestPacketChecks | 35 |
| GuildWarPacketChecks | 33 |
| CastleSiegePacketChecks | 33 |
| EventPacketChecks | 254 |
| ItemTooltipChecks | 19 |
| SkillEffectsChecks | 130 |
| MuHelperChecks | 30 |
| Łącznie | 649 |

`PlayerShopProtocolChecks` i `PlayerShopIntegrationChecks` także zakończyły się powodzeniem. Te programy raportują wynik całego zestawu bez licznika. Build Debug przeszedł na WindowsDX i DesktopGL.

```powershell
$checks = 'GameplayPacketChecks', 'QuestPacketChecks', 'GuildWarPacketChecks',
    'CastleSiegePacketChecks', 'EventPacketChecks', 'ItemTooltipChecks', 'SkillEffectsChecks',
    'MuHelperChecks', 'PlayerShopProtocolChecks', 'PlayerShopIntegrationChecks'
foreach ($check in $checks) {
    dotnet run --project "tests/$check" -c Release -p:RestoreMonoGameTools=false
    if ($LASTEXITCODE -ne 0) { throw "$check failed" }
}
dotnet build MuWinDX/MuWinDX.csproj -c Debug -m:1 -p:RestoreMonoGameTools=false -p:MonoGameFramework=MonoGame.Framework.WindowsDX
dotnet build MuWinGL/MuWinGL.csproj -c Debug -m:1 -p:RestoreMonoGameTools=false -p:MonoGameFramework=MonoGame.Framework.DesktopGL
```

Weryfikacja obejmuje `PacketRouter`, bajty żądań klienta, dane zasobów z archiwum 1.20.61 oraz ścieżki ruchu i cykl życia efektów w testach offline. Lokalny Connect Server i Game Server nie nasłuchiwały. Nadal brakuje próby obu klientów na żywym OpenMU z pełnym przepływem wydarzeń, rzemiosła, dziennika i zakupów. W lokalnym archiwum zabrakło `InGameShopScript` do wizualnej próby pełnego katalogu.
