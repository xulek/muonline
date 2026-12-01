# Integracja zmian z forków MU Online

Punkt odniesienia to `c5168716bbcb469a8aaab10c3200fbd1b76a204a`. Porównałem publiczne forki GitHuba i ich gałęzie zawierające ten commit z lokalnym `main` przy `43c89114`. Trzy gałęzie zawierały istotne zmiany poza `main`. Integracja jest na `integration/fork-progress`.

| Fork | Gałąź w audycie | Wynik |
| --- | --- | --- |
| [Andrey759](https://github.com/Andrey759/muonline/tree/48d793465414064c915caf09b25eda5fa67b369e) | `feat/openmu-packets-0.11`, 23 zmiany | Przeniesione odrodzenie, awans klasy, komunikaty serwera i poprawne liczenie trwałości oraz stosów. |
| [keeepsimple](https://github.com/keeepsimple/muonline/tree/407a3b7b089fcb6d10e27a0c997553ee7a2b7e52) | `main`, 4 duże commity | Przeniesiony dziennik i protokół zadań Season 6, podgląd mieszania oraz 37 wariantów potworów Kalimy. |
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

## Pozostałe zmiany

| Zakres | Powód odłożenia |
| --- | --- |
| Blood Castle i powrót do wyboru postaci po poleceniu serwera | Zmianę kolizji z `48d79346` trzeba ograniczyć do właściwych map i przejść po etapach eventu. Zmiana sesji z `7df2e4ea` wymaga sprawdzenia zarówno wymuszonego, jak i ręcznego wylogowania. |
| Logowanie, sortowanie, wyposażanie z magazynu i zmiany w Chaos Mix | Poprawki UI z Andrey759 są wymieszane ze zmianami prywatnego serwera. Sortowanie i przenoszenie wymagają prób z odpowiedziami serwera, pełnym ekwipunkiem i odrzuconym ruchem. Automatyczne logowanie, dziesięć zakładek magazynu i receptury owoców z prywatnego serwera pozostały poza integracją. |
| Wojny gildii, sojusze, oblężenia, Gens, eventy instancjonowane, Cash Shop i MU Helper | `3cebc49a` i `c8b2a854` dodają całe przepływy UI i sieci. Trzeba sprawdzić je osobno z transportem oraz konfiguracją serwera, w tym warunki wejścia, zmianę stanu i odrzucanie żądań. |
| Pozostałe potwory, NPC, efekty, umiejętności i audio | W `8c93d058` i `407a3b7b` występują różnice względem obecnych efektów. Przykładowo fork bazuje Scout Hero na Lance Scout, podczas gdy `GMCrywolf1st.cpp` wybiera osobny `MONSTER_MODEL_SCOUT`. Pozostałe mapowania i dźwięki potrzebują porównania z klientem oraz uruchomienia na mapach. |

## Wyniki weryfikacji offline

| Zestaw | Zaliczono |
| --- | ---: |
| GameplayPacketChecks | 82 |
| QuestPacketChecks | 35 |
| EventPacketChecks | 111 |
| ItemTooltipChecks | 19 |
| SkillEffectsChecks | 53 |
| Łącznie | 300 |

Build Release przeszedł na WindowsDX oraz DesktopGL.

```powershell
dotnet run --project tests/GameplayPacketChecks -c Release -p:RestoreMonoGameTools=false
dotnet run --project tests/QuestPacketChecks -c Release -p:RestoreMonoGameTools=false
dotnet run --project tests/EventPacketChecks -c Release -p:RestoreMonoGameTools=false
dotnet run --project tests/ItemTooltipChecks -c Release -p:RestoreMonoGameTools=false
dotnet run --project tests/SkillEffectsChecks -c Release -p:RestoreMonoGameTools=false
dotnet build MuWinDX/MuWinDX.csproj -c Release -m:1 -p:RestoreMonoGameTools=false -p:MonoGameFramework=MonoGame.Framework.WindowsDX
dotnet build MuWinGL/MuWinGL.csproj -c Release -m:1 -p:RestoreMonoGameTools=false
```

Weryfikacja obejmuje zachowanie klienta po zasileniu `PacketRouter` ramkami zgodnymi z kontraktem oraz porównanie bajtów wysyłanych przez `CharacterService`. Pełna próba z działającą instancją OpenMU, w tym wygląd i sterowanie dziennikiem, pozostaje do wykonania. Podczas audytu lokalny Connect Server i Game Server nie nasłuchiwały.
