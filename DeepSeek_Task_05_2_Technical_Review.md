# Техническое ревью №5.2 — проверка исследования №5.1 и план разделения валют Fundamentals

**Дата:** 2026-12-28  
**Базовое исследование №5.1:** `7cb416b59370c77c1a94bc33a49da5e8de4b1513` (`main`)  
**Актуальный HEAD (база №5.2):** `4d1389b60444d4d4896b5bda5ccdc6290d57eea2` (`main`)  
**Проверка рабочей копии:** `git status --porcelain --untracked-files=no` пуст; `git show --stat HEAD` показывает только добавление `DeepSeek_Task_05_1_Research.md`; код, миграции, DTO, React и Blazor совпадают с базой №5.1.  
**Режим №5.2:** только технический анализ и подготовка этого документа. Код, модели, EF-конфигурация, миграции, БД, API-контракты, React, Blazor и тесты не изменялись; commit/push/deploy не выполнялись; публичные запросы к Yahoo Finance не выполнялись.  
**Статус названий:** `QuoteCurrency`, `FinancialCurrency`, `ReportedCurrency` (включая валюту `EarningsEvent`) — проверяемые рабочие названия, а не окончательно утверждённый контракт. Автоматическая конвертация валют (FX) и пересчёт котировочных единиц в рамках задачи не предусматриваются.

---

## 1. Краткое резюме

1. **Основные выводы №5.1 подтверждены текущим кодом.** В Fundamentals есть одна валюта снимка — `CompanyFundamentalsSnapshot.Currency` (`FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs:32`), одна валюта периода — `FinancialPeriod.ReportedCurrency` (`FinanceApp.Core/Models/FinancialPeriod.cs:17`) и нет валюты у `EarningsEvent` (`FinanceApp.Core/Models/EarningsEvent.cs:10-31`). `Snapshot.Currency` вычисляется как `summaryDetail.currency ?? financialData.financialCurrency ?? defaultKeyStatistics.financialCurrency` (`FinanceApp.API/Services/YahooFundamentalsService.cs:467-470`) и затем подписывает и рыночные, и фундаментальные поля снимка (`:550-574`).
2. **SAP-дефект подтверждён.** При `summaryDetail.currency=USD`, `financialData.financialCurrency=EUR` и EUR-периодах timeseries: `TotalDebt`/`CashAndEquivalents` из `financialData` попадают в снимок как EUR-значения под USD-подписью; `TotalAssets`/`TotalLiabilities` и FCF TTM отбрасываются из-за сравнения с валютой котировки; fallback-поля `financialData` отбрасываются; income TTM не проверяется на валюту (`YahooFundamentalsService.cs:455-479, 484-568, 824-900`; тест `YahooFundamentalsTimeseriesTests.cs:398-434`).
3. **Подтверждены ключевые дефекты обновления и слияния:** `UpsertSnapshotAsync` перезаписывает `existing.Currency` без проверки смены и сохраняет старые поля через `provider ?? existing` (`FundamentalsService.cs:290-316`); `MergePeriod` может переподписать legacy-значения валютой provider или слить provider без валюты в период с известной валютой (`:399-420`); legacy-модули используют first-wins `ReportedCurrency ??=` без проверки конфликтов (`YahooFundamentalsService.cs:1066, 1093, 1121`); `MergeEarningsEvent` также копирует денежные значения без проверки валюты (`FundamentalsService.cs:657-681`).
4. **Найдены важные уточнения и ошибки №5.1.** В частности: `StockTechnicalAnalysisService` не читает `TotalAssets`/`TotalLiabilities` (в его проекции их нет: `StockTechnicalAnalysisService.cs:73-89`); нормализация в проекте не полностью отсутствует — timeseries-парсер делает `Trim()` (`YahooFundamentalsTimeseries.cs:696-713`), а FCF использует локальный `NormalizeCurrency` (`YahooFundamentalsService.cs:940-941`), но единой нормализации при сохранении действительно нет. Кроме того, №5.1 не отметил, что текущая проверка FCF TTM пропускает смесь `null` + одна валюта, а `GetLatestConsecutiveQuarters(cashFlowPeriods)` вызывается без `asOfUtc` (`YahooFundamentalsService.cs:846`; `TtmCalculator.cs:31-38`), и что `IsPeriodCurrencyCompatibleWithSnapshot(null, ...)` возвращает `true` (`:805-817`).
5. **Подтверждённые архитектурные риски:** не только неверная подпись SAP-показателей, но и «ложная безопасность» валютных проверок относительно валюты котировки, отсутствие валютной проверки income TTM, переподпись старых значений при смене валюты, отсутствие валюты у earnings, неполная нормализация, отсутствие валютных конфликтов в `WarningMessage`/`ModuleReport`, а также потребители `Stock.MarketCap` и технического скоринга без валютного контекста.
6. **Целевое решение:** две независимые валютные группы снимка — `QuoteCurrency` для `MarketCap`/`EnterpriseValue` и `FinancialCurrency` для всех фундаментальных полей снимка; `FinancialPeriod.ReportedCurrency` для всех денежных полей периода; отдельный `ReportedCurrency` у `EarningsEvent`. Старый `Currency` остаётся deprecated для обратной совместимости. При смене валюты группа заменяется целиком, старые значения не переподписываются; TTM/FCF TTM считаются только по фактически выбранным периодам с одной известной валютой, равной `FinancialCurrency`; FX-конвертации нет.
7. **План** разбит на миграцию БД (аддитивные nullable-колонки, без слепого backfill), изменения backend/API/React/Blazor, обновление существующих и добавление новых тестов, затем поэтапную реализацию и ручное применение миграции на сервере согласно `AGENTS.md`.

---

## 2. Границы, методика и фактически изученные файлы

### 2.1 Границы

Вошло в проверку:

- модели `CompanyFundamentalsSnapshot`, `FinancialPeriod`, `EarningsEvent`, `Stock` и их EF-конфигурация/миграции;
- `YahooFundamentalsService` (запрос модулей, парсинг `quoteSummary`, timeseries, сборка снимка, income TTM, FCF TTM, earnings, completeness);
- `YahooFundamentalsTimeseries` (парсинг/конфликты валют);
- `TtmCalculator` (выбор кварталов, annual fallback, дубликаты, future dates);
- `FundamentalsService` (refresh, upsert снимка, merge периодов, merge earnings, freshness/warning);
- API DTO/контроллеры и всех найденных потребителей Fundamentals;
- React и Blazor-отображение, типы, справка, существующие тесты/фикстуры, поиск экспортов и CSV.

Не входило: изменение кода/БД, FX-конвертация, публичные запросы к Yahoo, проверка продовой БД.

### 2.2 Методика

Статический анализ по HEAD `4d1389b60444d4d4896b5bda5ccdc6290d57eea2`: чтение исходников, `git grep` по валютам и денежным полям, сверка утверждений №5.1 с фактическими строками кода и тестами, разбор поведения по коду (без запуска внешних сервисов). Для больших выборок использовался `git grep` с ограничением путей; `Get-Content` PowerShell для UTF-8 с кириллицей не применялся.

### 2.3 Реально изученные файлы

Полностью или в указанных ключевых участках:

- `DeepSeek_Task_05_1_Research.md` — полностью (739 строк), для сверки каждого вывода.
- `FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs` — полностью.
- `FinanceApp.Core/Models/FinancialPeriod.cs` — полностью.
- `FinanceApp.Core/Models/EarningsEvent.cs` — полностью.
- `FinanceApp.Core/Models/Stock.cs` — участок `:100-124` (`MarketCap`, `PeRatio` как `[NotMapped]` без валюты).
- `FinanceApp.Data/Data/AppDbContext.cs` — `:872-966` (EF-конфигурация Fundamentals и `EarningsEvents`).
- `FinanceApp.Data/Migrations/20260814000000_AddFundamentals.cs` — колонки `Currency`/`ReportedCurrency`, индексы.
- `FinanceApp.Data/Migrations/20261227132534_AddCashFlowComponentsToFinancialPeriods.cs` — добавление OCF/CapEx.
- `FinanceApp.API/Services/YahooFundamentalsService.cs` — запрос модулей (`:60-90`), обработка ответа/ошибок (`:91-193`), `ParseFundamentals` (`:426-620`), `MergeTimeseriesPeriods` (`:620-719`), `ApplyCashFlowValues`/`ResolveFreeCashFlow` (`:721-803`), currency helpers и FCF TTM (`:805-941`), `BuildPeriods` и legacy merge (`:1029-1220`), `BuildEarningsEvents` (`:1257-1380`), `AssessFundamentalsModules` (`:1382-1499`), `GetOptionalString`/`ResolveAsOfDate` (`:1854-1913`).
- `FinanceApp.API/Services/YahooFundamentalsTimeseries.cs` — запрос/типы (`:1-90`), разбор записей и валют (`:190-430`), `TryReadCurrency` (`:696-713`), `PeriodAccumulator` (`:726-851`).
- `FinanceApp.API/Services/TtmCalculator.cs` — полностью (`:1-536`): `GetLatestConsecutiveQuarters`, `CalculateQuarterly`, `Calculate`, `ResolveQuarterSequence`, `CreateQuarterGroup`, fiscal validation, `GetQuarterValue`/`GetConsistentValue`, `CalculateAnnualFallback`, `IsAnnualCurrentAgainstQuarterlyData`, `GetAnnualValue`.
- `FinanceApp.API/Services/FundamentalsService.cs` — refresh/freshness (`:69-216`), `UpsertSnapshotAsync` (`:246-334`), `MergePeriods`/`MergePeriod` (`:336-488`), `MergeEarningsEvents`/`FindMatchingEarningsEvent`/`MergeEarningsEvent` (`:505-691`), константы incomplete (`:38-45`).
- `FinanceApp.API/Services/FundamentalsCompleteness.cs` — полностью.
- `FinanceApp.API/Models/FundamentalsDtos.cs` — полностью.
- `FinanceApp.API/Controllers/FundamentalsController.cs` — полностью (`:1-206`).
- `FinanceApp.API/Controllers/StocksController.cs` — earnings calendar (`:139-193`), каталог/`PrepareStocksForResponse` (`:285-315`), ручное обновление котировки (`:1448-1470`), очистка производных (`:1215-1259`, `:1898-1922`).
- `FinanceApp.API/Services/CatalogFundamentalsRefreshHostedService.cs` — `:565-624` (`IsFreshEnoughAsync`, `ApplyResultAsync`).
- `FinanceApp.API/Services/StockTechnicalAnalysisService.cs` — загрузка Fundamentals (`:60-135`), `FundamentalsSnapshotInput` (`:165-176`), скоринг (`:780-919`).
- `FinanceApp.API/Services/YahooQuoteService.cs` — `:215-261` (чтение `meta.currency`/`meta.financialCurrency`).
- `FinanceApp.API/Services/StockQuoteConversionService.cs` — `:47-51`, `:84-86`, `:152-212` (раздельное хранение/нормализация котировочных валют, `QuoteCurrencyMetadata.Parse`).
- `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx` — полностью (`:1-469`).
- `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.test.tsx`, `StockFundamentalsDrawer.interaction.test.tsx` — ключевые проверки форматирования/взаимодействия; `interaction` содержит фикстуры с `reportedCurrency`.
- `FinanceApp.Frontend/src/types/index.ts` — `:300-377` (`FundamentalsSnapshot`, `FinancialPeriodDto`, `EarningsEventDto`, `FundamentalsResponse`).
- `FinanceApp.Frontend/src/services/api.ts` — `:170-173` (эндпоинты Fundamentals).
- `FinanceApp.Frontend/src/help/content.ts` — `:99-113` (справка по валютам).
- `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor` — полностью (`:1-158`).
- `FinanceApp.Blazor/Components/Pages/PortfolioDetail.razor` — `:1228-1282` (мёртвые private-классы Fundamentals).
- `FinanceApp.Core.Tests/TtmCalculatorTests.cs` — полный список тестов и ключевые кейсы; валютных тестов нет.
- `FinanceApp.Core.Tests/YahooFundamentalsTimeseriesTests.cs` — SAP-тест (`:398-434`), currency/aggregate тесты (`:535-595`), real-fixtures (`:655-…`), отсутствие/несовпадение валюты, `BuildQuarterlyTimeseries`/`BuildLegacyPayload`.
- `FinanceApp.Core.Tests/YahooFundamentalsTimeseriesCashFlowTests.cs` — SAP-like, cash-flow currency conflicts.
- `FinanceApp.Core.Tests/YahooFundamentalsServiceTests.cs` — currency-тесты (`:1124-1313`): mismatch, empty snapshot, matching EUR, missing financial currency, summary fallback, `ApplyFinancialDataCurrencyCompatibility`.
- `FinanceApp.Core.Tests/YahooFundamentalsCashFlowIntegrationTests.cs` — FCF TTM currency scope (`:443-654`) и SAP cash-flow integration (`:282-329`).
- `FinanceApp.Core.Tests/FundamentalsServiceTests.cs` — partial refresh, missing modules, currency-conflict merge (`:523-604`).
- `FinanceApp.Core.Tests/FundamentalsControllerCashFlowTests.cs` — JSON-контракт `currency`/`reportedCurrency` (`:30-176`).
- `FinanceApp.Core.Tests/Fixtures/YahooFundamentalsTimeseries/{AAPL,JPM,KO,MSFT,SAP,STX}_timeseries.json` — использованы/проверены как тестовые данные (SAP — все `currencyCode` = EUR).

---

## 3. Проверка выводов исследования №5.1

### 3.1 Подтверждённые выводы

| № | Вывод №5.1 | Статус | Доказательство в текущем коде |
|---|---|---|---|
| 1 | У снимка одно поле валюты; у периода одно `ReportedCurrency`; у `EarningsEvent` валюты нет | **Подтверждено** | `CompanyFundamentalsSnapshot.cs:32`, `FinancialPeriod.cs:17`, `EarningsEvent.cs:10-31`; EF: `AppDbContext.cs:876, 911, 939-953` |
| 2 | `Snapshot.Currency` — смешанная валюта: quote с fallback на financial | **Подтверждено** | `YahooFundamentalsService.cs:467-470` (`summaryDetail.currency ?? financialData.financialCurrency ?? defaultKeyStatistics.financialCurrency`); запись `:568` |
| 3 | `MarketCap`/`EnterpriseValue` — рыночные поля, но подписываются тем же `Snapshot.Currency` | **Подтверждено** | `YahooFundamentalsService.cs:553-554, 568`; UI: `StockFundamentalsDrawer.tsx:371-404`, `StockFundamentalsPanel.razor:34` |
| 4 | `financialData.totalDebt`/`totalCash` переносятся без валютной проверки, в отличие от `totalRevenue`/`ebitda`/`freecashflow` | **Подтверждено** | `YahooFundamentalsService.cs:484-531` (проверка fallback) vs `:555-556` (без проверки); тест `YahooFundamentalsServiceTests.cs:1125-1155` прямо фиксирует, что `TotalDebt=12345`, `Cash=50` остаются при `financialCurrency=EUR` |
| 5 | Income TTM считается из legacy-периодов без валютных проверок | **Подтверждено** | `YahooFundamentalsService.cs:452-458`; `TtmCalculator.Calculate` (`TtmCalculator.cs:90-108`) не принимает валюту; `ResolveQuarterSequence` (`:110-158`) и `CalculateQuarterly` (`:54-83`) валюту не читают |
| 6 | FCF TTM проверяется относительно `snapshotCurrency`, а не отдельной валюты отчётности | **Подтверждено** | `YahooFundamentalsService.cs:475-479` (передаётся `snapshotCurrency`), проверки `:846-868` и `:883-897` |
| 7 | Балансовые агрегаты снимка берутся только при совпадении с `snapshotCurrency` | **Подтверждено** | `YahooFundamentalsService.cs:532-548` (`useBalanceSheetForSnapshot`), `SelectLatestBalancePeriod` `:613-618` |
| 8 | Timeseries-парсер строго требует `currencyCode`, отбрасывает конфликты внутри периода | **Подтверждено** | `YahooFundamentalsTimeseries.cs:306-366`, `TryReadCurrency` `:696-713`, `PeriodAccumulator` `:742-814`; при конфликте balance период отбрасывается, cash flow — отбрасывается отдельно |
| 9 | `MergePeriod` пропускает конфликт непустых валют, но переподписывает/сливает при пустой валюте | **Подтверждено** | `FundamentalsService.cs:399-412` (конфликт → `return`), `:417-420` (запись валюты provider), `:422-456` (слияние значений `provider ?? existing`) |
| 10 | `UpsertSnapshotAsync` перезаписывает валюту снимка и сохраняет старые поля при отсутствии новых | **Подтверждено** | `FundamentalsService.cs:290-316` (`?? existing` и безусловная запись non-whitespace `Currency`); `FreeCashFlowTtm` — особое правило `:299-306` |
| 11 | Legacy-модули используют first-wins `ReportedCurrency ??=` без обнаружения конфликта | **Подтверждено** | `YahooFundamentalsService.cs:1066` (income), `:1093` (balance), `:1121` (cashflow); `GetOptionalString` `:1854-1877` |
| 12 | UI использует одну валюту снимка для всех карточек; earnings revenue без валюты | **Подтверждено** | React: `StockFundamentalsDrawer.tsx:384, 403-404` (все карточки `snapshot.currency`), `:219, 226` (earnings без валюты); Blazor: `StockFundamentalsPanel.razor:34-37, 50, 79`; типы: `types/index.ts:325, 337, 355-368` |
| 13 | Валютные конфликты не попадают в API-warning | **Подтверждено** | `FundamentalsService.cs:103-140` формирует `WarningMessage` только для stale/incomplete; валютные пропуски логируются в `YahooFundamentalsService.cs:495-499, 539-547, 672-679, 850-866, 892-896` и `FundamentalsService.cs:403-410`, но не сохраняются и не возвращаются |
| 14 | `EarningsEvent` не читает `currency` из `earningsHistory`; `Revenue*` отображаются без валюты | **Подтверждено** | `YahooFundamentalsService.cs:1264-1287` (нет чтения `currency`), `EarningsEvent.cs:21-24`; React `:219, 226`; Blazor `:79` |
| 15 | Мёртвые private-классы Fundamentals есть в `PortfolioDetail.razor` | **Подтверждено** | `PortfolioDetail.razor:1233-1275`; поиск по файлу не находит использования этих типов; рабочий UI — `StockFundamentalsPanel.razor` |

### 3.2 Найденные ошибки, неточности и требующие уточнения формулировки №5.1

1. **Ошибка в перечне полей, читаемых `StockTechnicalAnalysisService`.** В №5.1 (раздел 4.1, строка 294) сказано, что сервис читает `TotalAssets`, `TotalLiabilities`, `FetchedAtUtc` и другие поля, включая отношение `TotalDebt / EbitdaTtm`. Фактически проекция (`StockTechnicalAnalysisService.cs:73-89`) читает `FetchedAtUtc`, `AsOfDate`, `MarketCap`, `TotalDebt`, `CashAndEquivalents`, `EbitdaTtm`, `NetIncomeTtm`, `FreeCashFlowTtm`, `PeRatio`, `PbRatio`, `DividendYield`. `TotalAssets`/`TotalLiabilities` в неё не входят; `FetchedAtUtc` используется только для сортировки/выбора снимка. Отношение `TotalDebt / EbitdaTtm` действительно есть (`:839-842`) и требует одинаковой валюты, но после разделения снимка оба поля будут принадлежать `FinancialCurrency`.
2. **Неточность про полное отсутствие нормализации.** В №5.1 (P2 №8) сказано, что `Trim`/`ToUpperInvariant` не применяются ни к `Snapshot.Currency`, ни к `ReportedCurrency`. Точнее: `YahooFundamentalsTimeseries.TryReadCurrency` делает `Trim()` (`YahooFundamentalsTimeseries.cs:705`), локальный `NormalizeCurrency` в `YahooFundamentalsService` делает `Trim().ToUpperInvariant()` (`:940-941`), но только для подсчёта `distinctCurrencies` в FCF; `GetOptionalString` (`:1854-1877`) не обрезает и не нормализует, а сохранённые `Snapshot.Currency`/`ReportedCurrency` действительно могут содержать регистр/пробелы (кроме timeseries, где пробелы по краям уже удалены). Проблема остаётся, но формулировка «нормализации нет вообще» неверна.
3. **Неполное описание текущей проверки FCF TTM.** №5.1 (раздел 3.3, п. 5) говорит, что последние 4 квартала «должны быть совместимы и иметь одну валюту». В текущем коде это не гарантирует известность валюты: `IsPeriodCurrencyCompatibleWithSnapshot(null, snapshotCurrency)` возвращает `true` (`YahooFundamentalsService.cs:805-817`), а `NormalizeCurrency(null)` даёт `""` (`:940-941`). Поэтому:
   - смесь `null` и `USD` действительно отсекается: `Distinct` даёт два значения (`""` и `"USD"`), `distinctCurrencies > 1` → `null` (`:857-867`);
   - но набор из четырёх периодов с `ReportedCurrency = null` проходит как одна «пустая валюта» и возвращает числовой FCF TTM без валюты;
   - при `snapshotCurrency = null` и одном ненулевом `USD` совместимость уже `false` (`:815-816`), то есть четыре USD-квартала не дадут FCF TTM для снимка без валюты, а четыре `null`-квартала дадут.
   Это ограничение в №5.1 не описано; строгое правило должно требовать непустую валюту у всех выбранных периодов.
4. **Проверка выбранных кварталов в FCF может расходиться с фактически просуммированными.** `CalculateQuarterly` вызывается с `fetchedAtUtc` (`YahooFundamentalsService.cs:838-841`), а `GetLatestConsecutiveQuarters` — без `asOfUtc` (`:846`; внутри `TtmCalculator.cs:31-38` передаётся `null`). При наличии future-dated quarterly-периодов `ResolveQuarterSequence` с `asOfUtc` вернёт `null` (отказ TTM), но если бы расчёт прошёл, проверка валюты брала бы другой набор. Кроме того, `GetLatestConsecutiveQuarters` возвращает `group.Periods[0]` для каждой даты (`TtmCalculator.cs:44-46`), тогда как сумма берётся через `GetConsistentValue` по всем дубликатам (`:294-323`). При дубликате одной даты с разными валютами, но одинаковым значением, проверяется только валюта первого элемента. Это не отмечено в №5.1.
5. **Смешение уровней слияния в таблице №5.1 (раздел 6).** Строка «период уже есть с валютой USD, provider пришёл с пустой валютой → значения provider сливаются» верна для `FundamentalsService.MergePeriod` (legacy-периоды provider могут иметь `ReportedCurrency = null`), но **не** для `MergeTimeseriesPeriods`: timeseries-парсер не создаёт период с пустой валютой (`TryReadCurrency` обязателен, `YahooFundamentalsTimeseries.cs:306-315`), поэтому `providerPeriod.Currency` там всегда непустой. Это разные пути, и правила для них надо описывать отдельно.
6. **Оговорка про SAP-тест и 4 квартала.** В SAP-тесте `YahooFundamentalsTimeseriesTests.cs:398-434` legacy income содержит только один квартал (`2026-09-30`), поэтому `RevenueTtm`/`EbitdaTtm` в нём `null` не только из-за валюты, но и из-за отсутствия 4 кварталов. №5.1 в таблице SAP это учитывает («при 4 кварталах…»), но формулировку «TTM не проверяются и попадут в снимок с подписью USD» следует читать как условную: в самом SAP-тесте 4 кварталов нет. Для проверки дефекта нужен отдельный тест с 4 EUR-кварталами.
7. **Утверждение о `MaxLength(8)` как о «может обрезать/упасть».** В №5.1 (раздел 6) сказано, что `MaxLength(8)` может обрезать/упасть на длинных строках. Это не подтверждено кодом: `HasMaxLength(8)` — только конфигурация EF/схемы (`AppDbContext.cs:876, 911`), а поведение при превышении зависит от провайдера/режима БД. Корректная формулировка: длина ограничена схемой, валидации ISO-кода и нормализации нет; риск ошибки записи/усечения нужно проверять на конкретной БД.
8. **Уточнение про `??` и пустые строки.** Цепочка `summaryDetail.currency ?? financialData.financialCurrency ?? defaultKeyStatistics.financialCurrency` (`YahooFundamentalsService.cs:467-470`) не делает fallback, если поле присутствует, но содержит пустую строку: `GetOptionalString` вернёт `""` (`:1871-1876`), а `??` срабатывает только на `null`. Тогда `Snapshot.Currency` может стать `""`, и последующие проверки `IsNullOrWhiteSpace(snapshotCurrency)` поведут себя как при отсутствии валюты. Это отдельный крайний случай, который нужно покрыть тестом и нормализацией.
9. **Неточность в описании `EarningsEvent` как только «без валюты».** Помимо отсутствия поля, `MergeEarningsEvent` (`FundamentalsService.cs:657-681`) копирует `RevenueEstimate`/`RevenueReported` через `provider ?? existing` без валютной проверки, а `FundamentalsController.BuildEarningsEvents` (`:164-191`) при переносе значений с fiscal-period строки в calendar-only строку не переносит валюту (её пока нет). После добавления поля обе точки потребуют изменений; №5.1 упоминает только парсинг и отображение.

### 3.3 Существенные дополнения к №5.1 (не отмеченные или слабо отмеченные)

1. **`MergeEarningsEvent` — такой же источник переподписи, как `MergePeriod`/`UpsertSnapshotAsync`.** При смене валюты отчётных доходов старые `Revenue*` могут быть переподписаны новой валютой; календарная строка без значений, заполненная из fiscal-строки в контроллере, также должна получить валюту источника (`FundamentalsService.cs:657-681`; `FundamentalsController.cs:164-191`).
2. **`FundamentalsCompleteness` не учитывает валюты.** Полнота проверяет только наличие групп/полей (`FundamentalsCompleteness.cs:39-43, 60-96`; `YahooFundamentalsService.cs:1465-1498`). Снимок может считаться `Fresh`/`complete`, даже если его фундаментальные поля смешаны по валюте или валюта неизвестна. Это нужно учесть в warning-политике и тестах.
3. **Каталожный `Stock.MarketCap` не имеет валюты.** `StocksController` заполняет `Stock.MarketCap` из снимка (`StocksController.cs:295-305`), `Stock.MarketCap` — `[NotMapped]` без валютного поля (`Stock.cs:117-123`), а Blazor-каталог использует `stock.MarketCap` для фильтра/гистограммы (`StockCatalog.razor:769, 805-817`). После разделения валют снимка рыночная капитализация в каталоге останется числом без валюты; для мультивалютных бумаг фильтрация по «сырым» значениям USD/EUR станет ещё заметнее. Это отдельный потребительский риск.
4. **`TtmCalculator` имеет собственные пограничные правила, которые нужно сохранить/проверить:**
   - `ResolveQuarterSequence` отклоняет **всю** последовательность, если есть хотя бы один future-dated quarterly group (`TtmCalculator.cs:126-133`);
   - annual fallback рассматривает только самый свежий annual group (`:346-369`) и не пробует более старый, если свежий не прошёл проверку;
   - `IsAnnualCurrentAgainstQuarterlyData` учитывает **все** quarterly-периоды, включая те, у которых нет значения выбранного показателя (`:428-488`);
   - дубликаты одной даты допустимы только при одинаковой валидной fiscal identity (`:160-199`), но значения берутся `GetConsistentValue` без проверки валют (`:294-323`);
   - `GetLatestConsecutiveQuarters` не принимает `asOfUtc` (`:31-38`).
   Эти правила не являются ошибками сами по себе, но при добавлении валютной логики их нельзя случайно обойти.
5. **API-предупреждения и `ModuleReport` не имеют канала для валютных проблем.** `YahooFundamentalsModuleReport` содержит только статусы и булевы `Has*` (`FundamentalsCompleteness.cs:22-52`); `FundamentalsResult.WarningMessage` формируется только для stale/incomplete (`FundamentalsService.cs:103-140`). Чтобы показать пользователю причину `—` из-за валюты, потребуется либо расширить `ModuleReport`/`WarningMessage` и сохранять причину, либо явно принять решение «только лог» (открытый вопрос №8).
6. **`Snapshot.Currency` в существующих данных невозможно однозначно разложить на Quote/Financial.** Значение могло прийти из `summaryDetail.currency`, из `financialData.financialCurrency` или из `defaultKeyStatistics.financialCurrency` (`YahooFundamentalsService.cs:467-470`); источник не сохраняется. Поэтому №5.1 прав, что слепой backfill обеих колонок из `Currency` недопустим; это же означает, что старые строки до refresh будут иметь `QuoteCurrency=null`/`FinancialCurrency=null` и должны корректно отображаться без валюты (см. раздел 10).

---

## 4. Подтверждённые архитектурные риски и дефекты

Ниже разделены подтверждённое поведение (факт), проблема (почему это риск) и место в коде. Нумерация R1–R15 используется далее в плане тестов.

### R1. Одно поле `Snapshot.Currency` смешивает Quote и Financial

- **Факт:** `snapshotCurrency` — единая цепочка `summaryDetail.currency → financialData.financialCurrency → defaultKeyStatistics.financialCurrency` (`YahooFundamentalsService.cs:467-470`); этим значением подписываются `MarketCap`, `EnterpriseValue`, `TotalDebt`, `CashAndEquivalents`, TTM-поля, `TotalAssets`, `TotalLiabilities` (`:550-568`); API отдаёт его как `currency` (`FundamentalsController.cs:98`; `FundamentalsDtos.cs:32`); React/Blazor используют его для всех карточек (`StockFundamentalsDrawer.tsx:384, 403-404`; `StockFundamentalsPanel.razor:34-37, 50`).
- **Проблема:** для SAP-подобных бумаг фундаментальные EUR-значения показываются как USD; для бумаг без `summaryDetail.currency` рыночные метрики, наоборот, подписываются финансовой валютой; один ярлык не может быть верным для обеих групп одновременно.

### R2. `financialData.totalDebt`/`totalCash` без валютного гарда

- **Факт:** `TotalDebt = GetRawDecimal(financialData, "totalDebt")`, `CashAndEquivalents = GetRawDecimal(financialData, "totalCash")` (`YahooFundamentalsService.cs:555-556`). В отличие от `totalRevenue`/`ebitda`/`freecashflow`, они не проходят `IsFinancialDataCurrencyCompatible` (`:484-531`).
- **Проблема:** при `financialCurrency=EUR` и `Snapshot.Currency=USD` значения долга/кэша попадают в снимок как EUR-числа под USD-подписью (подтверждено тестом `YahooFundamentalsServiceTests.cs:1125-1155`). Даже после введения `FinancialCurrency` эти два поля должны проверяться на валюту `financialData` так же строго, как fallback-показатели.

### R3. Income TTM считается без валютной проверки

- **Факт:** `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm` считаются `TtmCalculator.Calculate(legacyPeriods, ..., fetchedAtUtc)` (`YahooFundamentalsService.cs:452-458`). `TtmCalculator` оперирует только `PeriodType`, датами, fiscal identity и значениями; `ReportedCurrency` не читается (`TtmCalculator.cs:54-108, 110-199, 294-323, 325-370`).
- **Проблема:** 4 EUR-квартала при `Snapshot.Currency=USD` дадут TTM, подписанный USD; 4 квартала с разными валютами (если период-даты прошли fiscal-проверку) могут быть просуммированы; при смене валюты отчётности внутри года TTM смешает единицы. Тест `TtmCalculatorTests.cs` валютных кейсов не содержит.

### R4. FCF TTM и балансовые агрегаты сравниваются с валютой котировки, а не отчётности

- **Факт:** `CalculateFreeCashFlowTtm` получает `snapshotCurrency` (`YahooFundamentalsService.cs:475-479`); проверка совместимости `:846-868, 889-897`; балансовые агрегаты — `snapshotCurrency.Equals(latestBalancePeriod.ReportedCurrency, ...)` (`:532-536`).
- **Проблема:** с одной стороны, корректные EUR-данные SAP отбрасываются (`TotalAssets`/`TotalLiabilities = null`, `FreeCashFlowTtm = null`), хотя `financialData.financialCurrency=EUR` и периоды EUR согласованы. С другой — при отсутствии `summaryDetail.currency` и наличии `financialData.financialCurrency` снимок случайно получает финансовую валюту, и тогда проверки «работают», но рыночные метрики подписаны неверно. Проверка должна идти относительно `FinancialCurrency`, а не `Snapshot.Currency`/quote.

### R5. Пограничные дефекты FCF TTM: выбранные периоды, `null`, дубликаты

- **Факт:**
  - `CalculateQuarterly(cashFlowPeriods, ..., fetchedAtUtc)` (`YahooFundamentalsService.cs:838-841`) и затем `GetLatestConsecutiveQuarters(cashFlowPeriods)` без `asOfUtc` (`:846`; `TtmCalculator.cs:31-38`).
  - `GetLatestConsecutiveQuarters` берёт `group.Periods[0]` (`TtmCalculator.cs:44-46`), а сумма — `GetQuarterValue`/`GetConsistentValue` по всем дубликатам (`:294-323`).
  - `IsPeriodCurrencyCompatibleWithSnapshot(null, snapshotCurrency) == true` (`YahooFundamentalsService.cs:809-813`).
  - `NormalizeCurrency(null) == ""` (`:940-941`).
- **Проблема:** проверка валюты должна применяться к **тому же** набору периодов, который реально участвовал в сумме, с тем же `asOfUtc`; дубликаты одной даты должны проверяться все, а не только первый; четыре `null`-периода сейчас дают FCF TTM без валюты (см. 3.2 №3); future-dated quarterly group может изменить поведение между расчётом и проверкой.

### R6. `UpsertSnapshotAsync` переподписывает старые значения и молча меняет валюту

- **Факт:** при обновлении `existing.* = provider.* ?? existing.*` (`FundamentalsService.cs:290-312`); `existing.Currency = providerSnapshot.Currency` при non-whitespace без сравнения (`:313-316`); `FreeCashFlowTtm` заменяется на `provider` только при наличии Cash Flow данных, иначе `provider ?? existing` (`:299-306`); `advanceFetchedAt=false` для incomplete ответа (`:124-140`, `:262-278`, `:324-327`, `:379-384`, `:528-531`).
- **Проблема:** если старый снимок USD, а новый provider вернул EUR и часть полей `null`, старые USD-значения остаются, но получают ярлык EUR. Если provider не прислал валюту, старый `Currency` сохраняется, и новые значения неизвестной валюты смешиваются со старыми. Incomplete-ответ может изменить валюту снимка, не становясь `Fresh`. Нет аудита смены валюты.

### R7. `MergePeriod` переподписывает/смешивает значения при пустых валютах

- **Факт:** конфликт двух непустых валют → пропуск периода (`FundamentalsService.cs:399-412`). Если existing `ReportedCurrency` пуст, а provider непуст — валюта присваивается (`:417-420`), после чего старые значения остаются (`provider ?? existing`, `:422-456`). Если provider пуст, а existing известен — проверка конфликта не срабатывает, значения provider сливаются (`:399-401`: условие требует обе непустые валюты).
- **Проблема:** оба случая меняют смысл старых/новых значений без подтверждения валюты. Для legacy-периодов provider (income/balance/cashflow) `ReportedCurrency` может быть `null`, поэтому путь реально достижим.

### R8. Legacy-модули не обнаруживают конфликт валют внутри периода

- **Факт:** `BuildPeriods` обрабатывает income → balance → cashflow в один словарь по ключу `(PeriodType, EndDate)` (`YahooFundamentalsService.cs:1029-1044`); в каждом модуле `period.ReportedCurrency ??= GetOptionalString(statement, "currencyCode") ?? GetOptionalString(statement, "reportedCurrency")` (`:1066, 1093, 1121`); `GetOptionalString` не нормализует (`:1854-1877`).
- **Проблема:** если income EUR, а balance USD для той же даты, `ReportedCurrency` останется EUR (first-wins), а USD-значения баланса запишутся без лога и без отбрасывания. Если income без валюты, а balance с валютой, balance-значения получат валюту income? Нет: income не установил валюту, balance установит свою — но income-значения, уже лежащие в периоде с `null`, окажутся под итоговой валютой balance. Это переподпись «задним числом» внутри одного прохода `BuildPeriods`.

### R9. Слияние timeseries/legacy переподписывает legacy-значения

- **Факт:** новый период из timeseries создаётся с `ReportedCurrency = providerPeriod.Currency` (`YahooFundamentalsService.cs:651-665`); при совпадении ключа и непустой существующей валюте с несовпадением — пропуск (`:669-680`); при пустой существующей валюте присваивается валюта provider (`:682-685`), затем значения provider применяются поверх legacy (`:687-711`). `providerPeriod.Currency` из парсера всегда непустой (`YahooFundamentalsTimeseries.cs:306-315, 401-410`).
- **Проблема:** legacy-период с `ReportedCurrency=null` и значениями неизвестной валюты после merge получает валюту provider и смешивает свои старые значения с provider-значениями. Для `TotalDebt`/`TotalAssets`/`TotalLiabilities` и Cash Flow значения provider перезаписывают legacy с логом (`ApplyBalanceSheetValue` `:943-969`; `ApplyCashFlowValues` `:721-782`), но income-поля (`Revenue`, `NetIncome`, `Ebitda`, `OperatingIncome`) остаются legacy и теперь подписаны чужой валютой. Особенно опасно, если provider принёс только balance/cashflow (income-поля не перезаписываются).

### R10. `EarningsEvent` без валюты и с потенциальной переподписью при merge

- **Факт:** модель не содержит валюты (`EarningsEvent.cs:10-31`); `BuildEarningsEvents` не читает `currency` из `earningsHistory` (`YahooFundamentalsService.cs:1264-1287`), хотя тестовая фикстура содержит `"currency":"USD"` (`YahooFundamentalsServiceTests.cs:112`); `MergeEarningsEvent` копирует `Revenue*` через `provider ?? existing` (`FundamentalsService.cs:657-681`); контроллер переносит значения в calendar-only строку без валюты (`FundamentalsController.cs:164-191`).
- **Проблема:** доходы/прогнозы показываются без валюты; при добавлении поля без правил слияния возникнет та же переподпись старых `Revenue*`; календарная строка, получившая значения из fiscal-строки, должна получить и валюту этой строки.

### R11. Неполная и неединообразная нормализация

- **Факт:** `YahooFundamentalsTimeseries.TryReadCurrency` — `Trim()` без upper (`YahooFundamentalsTimeseries.cs:705`); `YahooFundamentalsService.GetOptionalString` — без trim/upper (`:1854-1877`); `NormalizeCurrency` — `Trim().ToUpperInvariant()`, но только локально для FCF (`:940-941`); сравнения в основном `OrdinalIgnoreCase` (`:536, 600, 670, 816`; `FundamentalsService.cs:401`; `YahooFundamentalsTimeseries.cs:756, 775, 788, 807`); в БД сохраняется исходное написание.
- **Проблема:** `usd`, `USD `, `GBp`/`GBX` могут попадать в БД и отображаться по-разному; сравнения иногда «терпимы», но API/UI и будущие проверки на равенство строк будут расходиться. Для `GBp`/`GBX` нельзя просто заменять на `GBP` без множителя 0.01 — это исказит значение (см. раздел 5.4).

### R12. Валютные конфликты не доходят до пользователя и не влияют на Fresh/Completeness

- **Факт:** предупреждения о пропуске значений пишутся только в `ILogger` (`YahooFundamentalsService.cs:495-499, 539-547, 672-679, 850-866, 892-896`; `FundamentalsService.cs:403-410`); `WarningMessage` формируется только для stale/incomplete (`FundamentalsService.cs:103-140`); `IsFresh` опирается на `FundamentalsCompleteness.IsComplete` и таймеры (`:197-216`), который валюты не проверяет (`FundamentalsCompleteness.cs:39-43, 60-96`).
- **Проблема:** пользователь видит `—` без объяснения, почему показатель отсутствует; снимок может быть `Fresh`, несмотря на валютные пропуски/неизвестную валюту. Это не обязательно делать блокирующим для `Fresh`, но решение о warning-канале нужно зафиксировать.

### R13. Потребители Fundamentals: технический скоринг и каталог

- **Факт:**
  - `StockTechnicalAnalysisService` читает `MarketCap`, `TotalDebt`, `CashAndEquivalents`, `EbitdaTtm`, `NetIncomeTtm`, `FreeCashFlowTtm`, `PeRatio`, `PbRatio`, `DividendYield` без валют (`StockTechnicalAnalysisService.cs:73-89`); использует `TotalDebt / EbitdaTtm` (`:839-842`) и знаки `NetIncomeTtm`/`FreeCashFlowTtm` (`:809-836`). Абсолютные денежные значения между собой не сравниваются, кроме отношения долг/EBITDA.
  - `StocksController` заполняет `Stock.MarketCap`/`Stock.PeRatio` из снимка (`StocksController.cs:295-305`); `Stock.MarketCap` — `[NotMapped]`, без валюты (`Stock.cs:117-123`); Blazor-каталог фильтрует/строит гистограмму по `stock.MarketCap` (`StockCatalog.razor:769, 805-817`).
  - `CatalogFundamentalsRefreshHostedService.IsFreshEnoughAsync` использует только `FundamentalsCompleteness.IsComplete` и `FetchedAtUtc` (`CatalogFundamentalsRefreshHostedService.cs:565-579`).
  - Экспортов Fundamentals (CSV/XLSX/download) в API/React/Blazor не найдено; найденные CSV относятся к конституентам индекса (`Sp500ConstituentsProvider.cs`) и не связаны с Fundamentals.
- **Проблема:** после исправления групп `TotalDebt / EbitdaTtm` станет корректным по построению (оба поля — `FinancialCurrency`), но для старых смешанных снимков до refresh риск сохраняется. Каталожный `MarketCap` без валюты — отдельный риск корректности фильтрации/отображения, не входящий напрямую в отображение Fundamentals, но являющийся потребителем того же поля.

### R14. `TtmCalculator` не имеет валютного контракта и содержит правила, которые легко нарушить

- **Факт:** `Calculate`/`CalculateQuarterly` не принимают валюту и не возвращают выбранные периоды (`TtmCalculator.cs:54-108`); `GetLatestConsecutiveQuarters` возвращает только `Periods[0]` групп и не принимает `asOfUtc` (`:31-47`); annual fallback использует только самый свежий annual group (`:325-370`); future-dated quarterly group отклоняет всю последовательность (`:126-133`); `IsAnnualCurrentAgainstQuarterlyData` учитывает все quarterly-периоды (`:428-488`).
- **Проблема:** обёртка в `YahooFundamentalsService` не может надёжно проверить валюту, если калькулятор не сообщает, какие именно периоды/группы он выбрал. Нужно либо расширить `TtmCalculator` результатом выбора (группы/периоды), либо повторить выбор в обёртке с теми же параметрами; второй вариант хрупок (уже привёл к расхождению `asOfUtc` в FCF).

### R15. Старые данные и обратная совместимость

- **Факт:** существующие строки имеют только `Snapshot.Currency`/`FinancialPeriod.ReportedCurrency`; источник `Snapshot.Currency` не сохранён (`YahooFundamentalsService.cs:467-470`); API/UI сейчас читают `currency`/`reportedCurrency` (`FundamentalsDtos.cs`; `types/index.ts:325, 337`); при этом `ReportedCurrency` уже заполняется для периодов, а для снимка — нет отдельных полей.
- **Проблема:** после миграции без refresh старые снимки не будут иметь `QuoteCurrency`/`FinancialCurrency`; если UI жёстко перейдёт на новые поля без fallback, карточки потеряют подписи, а если подставит старый `Currency` в оба поля — воспроизведёт смешение. Нужна явная политика отображения legacy-строк и поэтапное обновление.

---

## 5. Целевые правила разделения валют и денежных полей

Раздел фиксирует **предлагаемые правила** (решения для реализации). Пункты, требующие согласования до кодирования, вынесены в раздел 13.4.

### 5.1 Определения и инварианты

1. **Quote Currency** — валюта биржевой котировки и рыночных метрик (`MarketCap`, `EnterpriseValue`, цена в котировочных данных). Не является валютой отчётности.
2. **Financial Currency** — валюта финансовой отчётности, в которой выражены фундаментальные метрики снимка (`TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm`, `FreeCashFlowTtm`, `TotalAssets`, `TotalLiabilities`).
3. **Reported Currency** — валюта конкретного периода/события (`FinancialPeriod.ReportedCurrency`, `EarningsEvent.ReportedCurrency`). Периоды разных лет могут иметь разные `ReportedCurrency`.
4. **Инвариант «одно значение — одна валюта»:** денежное значение не может быть подписано валютой другого происхождения. При смене валюты группы старые значения не переподписываются: группа либо заменяется целиком значениями provider, либо обновление отклоняется (см. раздел 7).
5. **Никакой автоматической FX-конвертации и никакого пересчёта котировочных единиц** (включая `GBp`/`GBX`) в рамках этой задачи. `TotalDebt` в EUR и `MarketCap` в USD остаются числами в своих валютах; отношения между валютами не вычисляются.
6. **Неизвестная валюта (`null`/whitespace) — это не «любая валюта».** Значение с неизвестной валютой может храниться как историческое/legacy, но не должно молча использоваться в TTM/FCF/агрегатах, подписанных известной валютой, и не должно сливаться в строку с известной валютой как подтверждённое.
7. **Старый `Currency` не является источником истины** для новых полей и не считается автоматически валютой отчётности (см. раздел 10).

### 5.2 Группы полей снимка

| Поле | Группа | Требуемая валюта | Источник Yahoo | Примечание |
|---|---|---|---|---|
| `MarketCap` | Quote | `QuoteCurrency` | `summaryDetail.marketCap` | Рыночная метрика |
| `EnterpriseValue` | Quote | `QuoteCurrency` | `defaultKeyStatistics.enterpriseValue` ?? `summaryDetail.enterpriseValue` | Рыночная метрика |
| `TotalDebt` | Financial | `FinancialCurrency` | `financialData.totalDebt` | Сейчас без проверки |
| `CashAndEquivalents` | Financial | `FinancialCurrency` | `financialData.totalCash` | Сейчас без проверки |
| `RevenueTtm` | Financial | `FinancialCurrency` | TTM legacy income; fallback `financialData.totalRevenue` | Все выбранные периоды TTM — одна валюта |
| `NetIncomeTtm` | Financial | `FinancialCurrency` | TTM legacy income | Только legacy income; без cash-flow/timeseries-подмешивания |
| `EbitdaTtm` | Financial | `FinancialCurrency` | TTM legacy income; fallback `financialData.ebitda` | То же |
| `OperatingIncomeTtm` | Financial | `FinancialCurrency` | TTM legacy income | То же |
| `FreeCashFlowTtm` | Financial | `FinancialCurrency` | TTM Cash Flow периодов; fallback `financialData.freecashflow` | Только периоды с Cash Flow индикаторами |
| `TotalAssets` | Financial | `FinancialCurrency` | последний balance period (legacy или timeseries) | Валюта выбранного периода = `FinancialCurrency` |
| `TotalLiabilities` | Financial | `FinancialCurrency` | последний balance period | То же |
| `PeRatio`, `ForwardPeRatio`, `PbRatio`, `DividendYield` | безразмерные | — | `summaryDetail`/`defaultKeyStatistics` | Не подписываются валютой |
| `Currency` | deprecated | — | legacy | Оставить для старых клиентов; новая логика его не читает |

**Пояснение по `Price`:** в `CompanyFundamentalsSnapshot` поля `Price` нет. Цена акции хранится в котировочных моделях (`Stock.CurrentPrice`, `StockHistoricalPrice`), где уже есть раздельные `QuoteCurrency`/`FinancialCurrency`/`NormalizedQuoteCurrency` (`StockHistoricalPrice.cs:41-43`; `StockQuoteConversionService.cs:84-86`). В рамках Fundamentals `Price` не добавляется; котировочные потребители должны и далее использовать Quote Currency. `Stock.MarketCap`/`PeRatio` в каталоге — отдельный потребительский риск (R13).

### 5.3 Определение `QuoteCurrency` и `FinancialCurrency` при парсинге

Предлагаемый детерминированный порядок (до кодирования проверить реальные ответы Yahoo, особенно `price`):

**QuoteCurrency:**

1. `price.currency` — только если решено добавить модуль `price` в `Modules` (`YahooFundamentalsService.cs:65-67`; сейчас он не запрашивается).
2. `summaryDetail.currency` — текущий основной источник (`:467-468`).
3. Если оба отсутствуют/пусты — `null`. **Не** подставлять `financialData.financialCurrency` или `defaultKeyStatistics.financialCurrency` как Quote: это разные сущности. `MarketCap`/`EnterpriseValue` с неизвестной Quote валютой сохраняются как числа с `QuoteCurrency=null` (UI показывает без кода) либо не заполняются — решение зафиксировать в задаче реализации; по умолчанию предлагается сохранять число без кода, не подписывая чужой валютой.

**FinancialCurrency:**

1. `financialData.financialCurrency`.
2. `defaultKeyStatistics.financialCurrency` — текущий fallback (`:470`).
3. `price.financialCurrency` — если модуль `price` будет добавлен (до этого шага проверить его фактическое наличие).
4. Fallback по согласованным периодам отчётности: если все периоды с денежными значениями, участвующие в определении, имеют одну и ту же непустую нормализованную валюту — использовать её; если есть хотя бы один период с другой валютой или `null` — `null`. Этот fallback не должен затирать явно заданную валюту и не должен применяться для котировок.
5. Если ничего не найдено — `null`; фундаментальные поля с известной валютой источника не принимаются (см. 5.5).

**Важно:** `summaryDetail.currency` **не** является fallback для `FinancialCurrency`, и `financialCurrency` **не** является fallback для `QuoteCurrency`. Пустые строки нормализуются в `null` до сравнения (в отличие от текущего `??`, см. 3.2 №8).

### 5.4 Нормализация кодов

- Общий helper (например, `FundamentalsCurrencyNormalizer`/`CurrencyCode`): для обычных кодов — `Trim().ToUpperInvariant()`, пустая строка → `null`.
- **`GBp`/`GBX`:** для котировочных единиц существующий `QuoteCurrencyMetadata` нормализует `GBp`/`GBX` → `GBP` с множителем `0.01` (`StockQuoteConversionService.cs:189-212`). Нельзя применять только нормализацию кода к значению Fundamentals без множителя: 100 `GBp` ≠ 100 `GBP`. Для Fundamentals предлагается:
  - в `QuoteCurrency`/`FinancialCurrency`/`ReportedCurrency` хранить канонический код, не сворачивая `GBp` в `GBP` без масштабирования; если принята схема существующего `QuoteCurrencyMetadata`, хранить и единицу/множитель отдельно (в снимке сейчас такого поля нет — это открытый вопрос №2);
  - в рамках первой реализации (без FX/масштабирования) сохранять `GBp` как отдельный канонический токен (`GBP` только для целых фунтов), документировать в UI/API; не пересчитывать числа.
- В `FinancialPeriod.ReportedCurrency` и `EarningsEvent.ReportedCurrency` применять тот же helper; для отчётности `GBp` маловероятен, но правило должно быть единым.
- Нормализовать **до** всех сравнений и **до** записи в БД; в БД хранить уже нормализованные значения (для новых записей). Старые записи нормализовать только после аудита (раздел 10).

### 5.5 Правила приёма значений по валюте

Обозначим: `matches(sourceCurrency, groupCurrency)` — обе валюты непусты и равны после нормализации.

| Источник/группа | Когда принимать | Когда не принимать |
|---|---|---|
| `MarketCap`, `EnterpriseValue` (Quote) | `QuoteCurrency` известна и источник этой группы (summaryDetail/defaultKeyStatistics) соответствует Quote; либо `QuoteCurrency=null` и значение сохраняется без подписи | Явный конфликт с `QuoteCurrency` (например, если появятся поля с другой валютой); подставлять `FinancialCurrency` нельзя |
| `financialData.totalDebt/totalCash` | `financialDataCurrency` непуста и `matches(financialDataCurrency, FinancialCurrency)` | `financialDataCurrency` пуста (если не включён документированный legacy-режим) или не совпадает с `FinancialCurrency` → `null` + лог/warning |
| `financialData.totalRevenue/ebitda/freecashflow` (fallback) | То же: `financialDataCurrency` известна и равна `FinancialCurrency` | Иначе `null` + лог/warning (не подписывать чужой валютой) |
| Income TTM (`Revenue`, `NetIncome`, `Ebitda`, `OperatingIncome`) | Все периоды, реально выбранные калькулятором (4 квартала или выбранный annual group), имеют одну непустую `ReportedCurrency`, равную `FinancialCurrency` | Любой выбранный период с `null` или другой валютой; смесь валют → `null` + warning; более старые невыбранные периоды не проверяются и не блокируют |
| `FreeCashFlowTtm` | То же, но только периоды с Cash Flow индикаторами; выбранный набор = фактически просуммированный | То же; отдельно проверить, что для annual fallback проверяется именно выбранный annual group |
| `TotalAssets`, `TotalLiabilities` | Последний balance period имеет непустую `ReportedCurrency`, равную `FinancialCurrency` | Валюта периода пуста/не совпадает → `null` + лог/warning; не искать более старый период другой валюты как замену |
| `FinancialPeriod.*` | Все денежные поля периода относятся к `ReportedCurrency` периода; значения другого statement с иной валютой не смешиваются | Конфликт валют внутри периода → конфликтующие значения отбрасываются/лог (см. раздел 6) |
| `EarningsEvent.RevenueEstimate/RevenueReported` | Валюта события `ReportedCurrency`; если известна — подписывать ею | Валюта неизвестна → числа без кода валюты; не подставлять Quote Currency |
| `FinancialPeriod.Eps*`, `EarningsEvent.Eps*` | Валюта отчётности на акцию (та же `ReportedCurrency`/`EarningsEvent.ReportedCurrency`); в UI сейчас не подписывается | Не подписывать валютой котировки |

**О пустой валюте источника (`financialDataCurrency == null`, `ReportedCurrency == null`):**
- Строгий целевой вариант: значение с неизвестной валютой не принимается в группу с известной валютой; для TTM/FCF такие периоды не участвуют; для `financialData` — `null` + warning.
- Legacy-совместимость: до аудита БД (раздел 10) нужно оценить, у скольких бумаг `currencyCode`/`financialCurrency` реально пуст. Если массово — можно предусмотреть явный режим совместимости с логированием, но **не** молчаливое `true`. Решение вынесено в открытые вопросы №3/№5; по умолчанию предлагается строгий вариант для новых записей и сохранение старых null-периодов без переподписи.

### 5.6 Политика конфликтов и предупреждений

- Валидный конфликт валют → значение не принимается (`null`), факт и причина пишутся в лог (структурированно: symbol, field, sourceCurrency, expectedCurrency).
- Для снимка/периода: при конфликте не менять валюту группы и не переподписывать старые значения; сохранить прежнюю группу (для complete-ответа — см. раздел 7) и зафиксировать предупреждение.
- `WarningMessage`/`ModuleReport`: минимально — не молчать в логах; целевое — отражать в ответе агрегированное предупреждение (например, «Часть фундаментальных показателей скрыта: валюта отчётности не совпадает с валютой источника»). Для этого нужно решить, где хранить причину между запросами (открытый вопрос №8). В любом случае `FundamentalsState.Fresh` не должен означать «все данные корректны по валюте», если валюта неизвестна/конфликтна; как минимум это должно быть видно в предупреждении.

### 5.7 Совместимость API и старого `Currency`

- В БД и модели: `CompanyFundamentalsSnapshot.Currency` остаётся nullable deprecated; новые `QuoteCurrency`/`FinancialCurrency` — nullable `string` (max 8). `FinancialPeriod.ReportedCurrency` не меняет имя/смысл. `EarningsEvent.ReportedCurrency` добавляется nullable.
- При новых записях (новый снимок/обновление) заполнять deprecated `Currency` по формуле `QuoteCurrency ?? FinancialCurrency` (это ближе всего к прежней цепочке, где quote был первым). Старые строки сохраняют прежний `Currency` до refresh.
- API: `FundamentalsSnapshotDto.Currency` остаётся (deprecated), добавляются `QuoteCurrency`, `FinancialCurrency`; `EarningsEventDto.ReportedCurrency` добавляется. Старые клиенты продолжают читать `currency`, не ломаются; новые используют новые поля. Если старый `Currency` отсутствует, а новые есть — API может вернуть `currency = quoteCurrency ?? financialCurrency` как fallback (это аддитивно и безопасно для старых клиентов); для старых строк вернётся сохранённый `Currency`.

---

## 6. Правила слияния legacy/timeseries периодов

### 6.1 Ключ периода, порядок и дубликаты

- Ключ периода — `(PeriodType, PeriodEndDate.Date)`; в БД уникальный индекс `(SnapshotId, PeriodType, PeriodEndDate)` (`AppDbContext.cs:907-909`), в legacy-парсере — строковый `CreatePeriodKey` (`YahooFundamentalsService.cs:1906-1907`), в timeseries — `PeriodKey` (`YahooFundamentalsTimeseries.cs:317-322`), в `MergeTimeseriesPeriods` — `CreatePeriodKey` (`YahooFundamentalsService.cs:640-649`).
- `BuildPeriods` обрабатывает шесть legacy-модулей в фиксированном порядке: annual income, quarterly income, annual balance, quarterly balance, annual cashflow, quarterly cashflow (`YahooFundamentalsService.cs:1033-1038`). Один и тот же ключ может встретиться в income, balance и cashflow; словарь `periods` объединяет их в одну строку (`GetOrCreatePeriod`, `:1136-1168`).
- В `MergePeriods` при чтении существующих строк допускаются дубликаты в памяти: группировка по ключу и обновление **всех** дубликатов с логом (`FundamentalsService.cs:341-374`). В штатной БД дубликатов быть не должно из-за уникального индекса, но защита сохраняется; новые дубликаты не создаются (поиск идёт по ключу до добавления, `:358-387`).
- Дубликаты одной даты в `TtmCalculator` — отдельная тема: допустимы только при одинаковой валидной fiscal identity (`TtmCalculator.cs:160-199`), иначе `IsAmbiguousDuplicate` → TTM `null`. При добавлении валютной проверки нужно проверять **все** периоды выбранной группы, а не `Periods[0]` (`:44-46`), иначе дубликат с другой валютой проскочит.

### 6.2 Legacy-модули: обнаружение конфликтов внутри периода

**Текущее поведение (подтверждено):**
- `ReportedCurrency ??= currencyCode ?? reportedCurrency` в income (`YahooFundamentalsService.cs:1066`), balance (`:1093`), cashflow (`:1121`).
- `GetOptionalString` не нормализует (`:1854-1877`), поэтому сравнение строк будет чувствительно к регистру/пробелам, если не нормализовать заранее.
- При конфликте income EUR / balance USD валюта остаётся EUR (first-wins), balance-значения записываются без лога (`:1094-1098`). При income без валюты и balance с валютой income-значения, уже лежащие в строке, получают валюту balance (переподпись в рамках `BuildPeriods`).

**Целевое правило (предлагается):**
1. Нормализовать валюту каждого statement до сравнения.
2. Для каждого ключа периода собирать вклады statement’ов с их валютами (income/balance/cashflow), прежде чем фиксировать `ReportedCurrency`. Практически: либо промежуточная структура `PeriodContribution { StatementKind, Currency, Values }`, либо проверка при добавлении каждого statement с сохранением `HasUnknownCurrencyValues`/`HasKnownCurrency` флагов.
3. Если все непустые валюты statement’ов совпадают — установить `ReportedCurrency` в эту валюту, принять все значения.
4. Если встречаются две разные непустые валюты:
   - **не смешивать**: принять значения только первой/приоритетной валюты (предпочтительно — income как основа периода, либо все statement’ы с валютой, совпадающей с уже установленной) и отбросить денежные значения конфликтующего statement’а с логом/предупреждением; `ReportedCurrency` не менять на конфликтующую;
   - поля конфликтующего statement’а не должны попасть в строку даже как `null`-перезапись (использовать `??`-подход только для принятых значений);
   - если конфликт затрагивает одни и те же поля — приоритет у statement’а, чья валюта принята; факт конфликта логировать.
5. Если у периода есть значения с неизвестной валютой (`null`), а затем приходит statement с известной валютой:
   - **не переподписывать** уже принятые значения неизвестной валюты; консервативно — сохранить `ReportedCurrency=null` и не принимать денежные значения нового statement’а (либо принимать только в отдельную строку, но unique index по дате не позволит; поэтому отклонение с логом);
   - если у периода ещё нет денежных значений, можно установить валюту первого statement’а и принять его значения; последующие statement’ы с той же валютой — принимать, с другой/неизвестной — отклонять значения.
6. Если все statement’ы периода имеют `null`-валюту — значения можно объединять, `ReportedCurrency=null`; это исторический unknown-период, не подписанный чужой валютой.
7. Для `TotalDebt` (balance) и `FreeCashFlow` (cashflow) сохранять существующие правила разрешения: `freeCashFlow` приоритетнее `OCF + CapEx`, `TotalLiab`/`totalLiabilities` fallback (`YahooFundamentalsService.cs:1094-1098, 1122-1132`; `ResolveFreeCashFlow` `:784-803`). Они не должны зависеть от валютных правил, кроме фильтрации вкладов.

### 6.3 Timeseries-парсер и слияние с legacy

**Парсер (`YahooFundamentalsTimeseries.cs`) — сохранить строгость и добавить нормализацию:**
- `currencyCode` обязателен; отсутствие/пустота → запись игнорируется как malformed (`:306-315, 696-713`).
- Конфликт валют balance-полей → весь период отбрасывается (`:343-356, 385-388`); конфликт cash-flow или несовпадение cash-flow с balance → cash-flow значения отбрасываются, balance сохраняется (`:324-366, 742-814`).
- Нормализовать `currencyCode` общим helper (сейчас только `Trim()`), чтобы `eur`/`EUR` считались одной валютой и в БД писалось каноническое значение.
- `PeriodAccumulator` должен и далее различать balance/cash-flow валюты; при конфликте не отдавать смешанный `Currency`.

**Слияние timeseries с legacy (`MergeTimeseriesPeriods`, `YahooFundamentalsService.cs:620-719`):**
- Provider-период из парсера всегда имеет непустую нормализованную валюту (`providerPeriod.Currency`).
- Если ключа нет — создать новый период с `ReportedCurrency = providerPeriod.Currency`, значениями provider и метаданными (`:651-665`).
- Если ключ есть:
  - **existing валюта известна, provider валюта известна и совпадает** — обновлять значения по текущим правилам: balance-значения provider заменяют legacy с логом конфликта (`ApplyBalanceSheetValue` `:943-969`), cash-flow — `ApplyCashFlowValues` (`:721-782`), FCF пересчитывается по правилу 4.6: прямой FCF provider приоритетнее, иначе OCF+CapEx, иначе `null`; устаревший legacy FCF не сохраняется, если provider прислал авторитетные cash-flow данные (`:767-781`, `FundamentalsService.cs:448-456`).
  - **existing валюта известна, provider валюта отличается** — пропустить весь provider-период, сохранить существующие значения; лог (текущее поведение `:669-680` — сохранить).
  - **existing валюта null, provider валюта известна:**
    - если в existing нет денежных значений (пустая/метаданная строка) — можно установить `ReportedCurrency=provider` и применить значения provider;
    - если в existing есть **любые** денежные значения (income/balance/cashflow) — **не сливать** provider в эту строку и не присваивать ей валюту provider: пропустить provider-период с логом/предупреждением. Иначе legacy-значения неизвестной валюты будут переподписаны (текущий дефект `:682-711`). Альтернатива — полная замена строки provider-значениями с обнулением непригодных legacy-полей, но она разрушает данные и не рекомендуется по умолчанию.
  - **existing валюта известна, provider валюта null** — для timeseries недостижимо (парсер не пропускает); для `FundamentalsService.MergePeriod` описано в 6.4.
- Значения income/EBITDA из legacy не перезаписываются timeseries-периодом (в timeseries нет income-полей), поэтому после слияния `Revenue`, `NetIncome`, `Ebitda`, `OperatingIncome` остаются из legacy. Это ещё одна причина не принимать provider-валюту для legacy-строки с известными income-значениями другой валюты.

### 6.4 Слияние с существующим снимком (`FundamentalsService.MergePeriods`/`MergePeriod`)

Это отдельный путь: provider — это новый снимок от `YahooFundamentalsService`, где legacy-периоды могут иметь `ReportedCurrency=null`, а объединённые периоды могли прийти из timeseries. `MergePeriods` (`FundamentalsService.cs:336-389`) сопоставляет периоды по ключу и вызывает `MergePeriod` (`:391-468`).

**Матрица действий (existing `ReportedCurrency` × provider `ReportedCurrency`):**

| Existing | Provider | Действие |
|---|---|---|
| известна `A` | известна `A` (после нормализации) | Слить поля `provider ?? existing` по текущим правилам; `ReportedCurrency` оставить нормализованным `A`; для Cash Flow индикаторов provider пересчитать FCF (`:448-456`); конфликты balance-значений логировать (`:429-446`) |
| известна `A` | известна `B`, `A != B` | Пропустить период целиком, existing сохранить, лог (текущее `:399-412`) |
| известна `A` | `null` | **Не сливать денежные значения provider**; пропустить период с логом/предупреждением (текущий код ошибочно сливает, т.к. условие `:399-401` требует обе непустые). Можно обновить только безопасные метаданные, но проще пропустить целиком |
| `null` | известна `B` | Если existing не содержит денежных значений — установить `B` и применить provider; если содержит — **не переподписывать**: пропустить с логом (не рекомендуется молча менять `ReportedCurrency`; текущее `:417-420` именно меняет) |
| `null` | `null` | Слить значения `provider ?? existing`; `ReportedCurrency` остаётся `null`; FCF по текущим правилам |

**Дополнительно:**
- Нормализовать обе валюты до сравнения; при совпадении писать нормализованное значение, а не написание provider (устраняет `usd`/`USD`).
- При совпадении валют `Existing` и `Provider` и наличии provider-значений: `provider ?? existing` сохраняет старое значение, если provider поле не прислал. Это допустимо для partial-ответа; для complete-ответа отсутствие необязательного поля не должно обнулять существующее значение, кроме FCF, где действует специальное правило «авторитетные Cash Flow данные заменяют FCF, включая `null`» (`:299-306`, `:448-456`). Это правило сохранить.
- При `advanceFetchedAt=false` (incomplete) не менять валюту периода и не выполнять group-transition; если валюта совпадает — можно заполнять отсутствующие поля; если не совпадает/неизвестна — пропустить с логом (см. раздел 7).
- **Переопубликованные данные:** если provider того же периода и той же валюты присылает новые непустые значения (restatement), они заменяют старые (с логом для balance-конфликтов; для income/cash-flow сейчас без лога). Валюта периода не меняется. Если provider переопубликовал период в **другой** валюте, срабатывает правило конфликта: existing preserved, provider skipped, лог/предупреждение; автоматически пересчитывать/переподписывать старый период нельзя. Если компания сменила валюту отчётности, новые периоды будут созданы с новой валютой (новые даты), а старые останутся со своей валютой; TTM на стыке вернёт `null` (раздел 8).
- Исторические периоды не удаляются при смене валюты; `ReportedCurrency` каждого периода отображается отдельно в UI.

### 6.5 Особый случай: провайдер не прислал период, но прислал снимок

- Если provider вернул только часть периодов, `MergePeriods` не удаляет отсутствующие старые периоды (цикл только по `providerPeriods`, `FundamentalsService.cs:346-388`). Это сохраняется: старые периоды остаются, их валюта не меняется.
- Если provider вернул новый снимок с другой `FinancialCurrency`, старые периоды с прежней валютой не переподписываются; TTM/FCF пересчитываются из новых периодов и не должны смешивать старые периоды другой валюты. Более старые периоды могут оставаться в БД и отображаться в таблице с собственной валютой.

---

## 7. Жизненный цикл `CompanyFundamentalsSnapshot` и сценарии обновления

### 7.1 Текущий жизненный цикл (подтверждённое поведение)

1. `GetFundamentalsAsync` загружает снимок без tracking; если `IsFresh` — возвращает `Fresh`, иначе вызывает `RefreshFundamentalsAsync` (`FundamentalsService.cs:69-79`, `IsFresh` `:197-216`).
2. `RefreshFundamentalsAsync` берёт per-stock semaphore, загружает tracked-снимок с `Periods` и `EarningsEvents`, вызывает `YahooFundamentalsService.GetFundamentalsAsync` (`FundamentalsService.cs:81-92`).
3. Если provider вернул неуспех/`Snapshot is null`: БД не меняется; при наличии tracked-снимка возвращается `Stale` с сообщением, иначе `Unavailable` (`:93-122`). Причина неуспеха классифицируется (`ProviderRateLimited`/`ProviderFailure`).
4. Если provider вернул успех: `responseIsComplete = providerResult.IsComplete`; вызывается `UpsertSnapshotAsync(..., advanceFetchedAt: responseIsComplete)` (`:124-130`). При incomplete возвращается `Stale` с `IncompleteFundamentalsWarning`, при complete — `Fresh` (`:131-143`).
5. `IsFresh` требует `FundamentalsCompleteness.IsComplete` (`FundamentalsCompleteness.cs:39-43, 60-96`), свежести `FetchedAtUtc` и earnings (`FundamentalsService.cs:204-215`); warning заполняется только для stale/incomplete/error (`:103-140`).
6. `UpsertSnapshotAsync` при отсутствии existing добавляет новый снимок; при incomplete ставит `FetchedAtUtc`/периодам/событиям `IncompleteMetadataTimestamp` (UnixEpoch), чтобы снимок не выглядел успешным (`:262-282`). При existing обновляет денежные поля `provider ?? existing`, `FreeCashFlowTtm` по особому правилу, `Currency` при non-whitespace, `AsOfDate`, при complete двигает `FetchedAtUtc`, затем `MergePeriods` и `MergeEarningsEvents` (`:285-333`).
7. `MergePeriods`/`MergePeriod` сливают периоды по ключу (`:336-468`); `MergeEarningsEvents` ищет событие по fiscal identity/report date, при неоднозначности пропускает, иначе сливает или добавляет (`:505-681`).

### 7.2 Целевая модель обновления

**Ключевой принцип:** Quote- и Financial-группы обновляются **независимо**. Для каждой группы отдельно определяется, известна ли валюта у existing и у provider, и принимается решение; нельзя одной операцией `existing.Currency = provider.Currency` менять смысл всех полей.

Обозначим `Q = QuoteCurrency`, `F = FinancialCurrency`; `existing` — сохранённый снимок; `provider` — новый результат `YahooFundamentalsService` (уже с раздельными `QuoteCurrency`/`FinancialCurrency` и проверенными полями).

**Общие правила для existing-снимка:**

1. **Existing — «новая» строка** (есть `QuoteCurrency`/`FinancialCurrency`, хотя бы одна может быть null), не legacy.
2. **Existing — legacy-строка** (обе новые колонки null, старый `Currency` заполнен). Её старый `Currency` **не** трактуем как `QuoteCurrency` или `FinancialCurrency`; денежные поля считаются группой с неизвестной валютой (см. сценарий S6).
3. Для группы с известной существующей валютой:
   - provider валюта известна и равна существующей → обычное обновление полей `provider ?? existing` (для FCF — special rule); валюта группы не меняется.
   - provider валюта известна и **отличается** → **заменить группу целиком**: установить новую валюту и присвоить все поля группы из provider **включая `null`** (старые значения другой валюты не переносить). Логировать смену валюты; при возможности добавить warning.
   - provider валюта пуста → **не обновлять денежные поля этой группы** из provider (валюта значений неизвестна), existing сохранить; лог/предупреждение. Если provider не принёс денежных значений — также просто сохранить existing.
4. Для группы с неизвестной существующей валютой (`null`):
   - provider валюта известна:
     - **complete-ответ:** заменить группу целиком значениями provider и установить валюту (старые значения неизвестной валюты не переподписываем);
     - **incomplete-ответ:** не выполнять переход (сохранить старую неизвестную группу и её значения); иначе старые неизвестные значения либо потеряются, либо будут переподписаны; отметить stale и лог.
   - provider валюта пуста: обе стороны неизвестны — можно обновлять значения по `provider ?? existing` (FCF special rule), валюта остаётся `null`; это не создаёт ложной подписи. Для legacy-строки (п. 2) применять только при явном разрешении; по умолчанию для legacy-строки с заполненным старым `Currency` денежные поля не менять до complete-ответа с известными валютами.
5. **Incomplete-ответ** (`advanceFetchedAt=false`): валюта группы не меняется; group-transition (в т.ч. `unknown → known` и `known A → known B`) не выполняется; для совпадающих известных валют допускается заполнение отсутствующих полей (`provider ?? existing`) и safe-обновление периодов; `FetchedAtUtc` не двигается. Для существующего partial-снимка это сохраняет `Stale`.
6. **Failed-ответ**: никаких записей в БД (как сейчас, `FundamentalsService.cs:93-122`).
7. **Новый снимок** (existing нет): сохранить валидный provider-снимок с его раздельными валютами и полями; при incomplete — `IncompleteMetadataTimestamp` и `Stale` (как сейчас); при этом новые поля уже не смешивают Quote/Financial. Если provider-снимок не содержит meaningful-данных — `YahooFundamentalsService` возвращает failure до upsert (`YahooFundamentalsService.cs:576-582`).
8. **FCF TTM special rule** сохраняется внутри Financial-группы: если provider имеет Cash Flow данные, его `FreeCashFlowTtm` (включая `null`) заменяет существующий; если нет — `provider ?? existing` (`FundamentalsService.cs:299-306`). При смене `FinancialCurrency` это правило не спасает от старого FCF: группа заменяется целиком, старый FCF другой валюты не сохраняется.
9. **Legacy `Currency`:** после успешного обновления пересчитать как `QuoteCurrency ?? FinancialCurrency`; при unchanged-группах — тоже, чтобы legacy-поле соответствовало новым валютам. Старые строки до refresh не трогать.
10. **Периоды:** `MergePeriods` выполняется по правилам раздела 6, независимо от групповой замены снимка. Старые периоды другой валюты не удаляются и не переподписываются; новые периоды сливаются по ключу/валюте. Если Financial-группа заменена на новую валюту, TTM/FCF из provider уже пересчитаны по новым периодам; старые значения TTM не переносятся.

### 7.3 Шесть сценариев независимого обновления Quote/Financial

Ниже `Q` и `F` — валюты existing/provider; «same» — после нормализации; сценарии предполагают **complete**-ответ, если не указано иное. Для каждого сценария указано, какие поля заменяются и что происходит со старым `Currency`.

| # | Existing Q | Provider Q | Existing F | Provider F | Действие по Quote-группе | Действие по Financial-группе | Legacy `Currency` |
|---|---|---|---|---|---|---|---|
| S1 | `Q1` | `Q1` | `F1` | `F1` | Обычный merge: `MarketCap`, `EnterpriseValue` = `provider ?? existing` | Обычный merge всех финансовых полей `provider ?? existing`; FCF special rule; TTM/FCF уже проверены на `F1` | `Q1` |
| S2 | `Q1` | `Q2 != Q1` | `F1` | `F1` | **Замена Quote-группы:** `QuoteCurrency=Q2`; `MarketCap`/`EnterpriseValue` = значения provider, включая `null`; старые `Q1`-значения не сохраняются | Обычный merge в `F1`; старые финансовые значения не переподписываются | `Q2` |
| S3 | `Q1` | `Q1` | `F1` | `F2 != F1` | Обычный merge в `Q1` | **Замена Financial-группы:** `FinancialCurrency=F2`; все финансовые поля = значения provider, включая `null`; старые `F1` TTM/FCF/баланс не сохраняются | `Q1` |
| S4 | `Q1` | `Q2 != Q1` | `F1` | `F2 != F1` | Замена Quote-группы на `Q2` | Замена Financial-группы на `F2` | `Q2` |
| S5 | `Q1` | `null`/нет | `F1` | `F1` (или `F2`) | provider не дал Quote-валюту: **не обновлять** `MarketCap`/`EV`; сохранить `QuoteCurrency=Q1` и старые значения; лог | если `F1` совпадает — обычный merge; если `F2` — замена группы; если `F` provider null — финансовую группу не обновлять | `Q1` (или `Q1 ?? F_new`) |
| S6 | existing — legacy: новые поля null, старый `Currency=C0`; либо existing Q/F = null | `Qp`/`Fp` известны (complete) | — | — | complete: установить `QuoteCurrency=Qp`, заменить `MarketCap`/`EV` значениями provider (включая `null`); старые значения с неизвестной валютой не переносить | complete: установить `FinancialCurrency=Fp`, заменить все финансовые поля значениями provider; старые значения не переносить | `Qp` (после замены); при incomplete/provider null — не менять старую строку и её `Currency` |

**Пояснения к S5/S6 и частичным ответам:**
- S5 покрывает также случай «провайдер вернул одну группу, но не вернул валюту другой». Например, `summaryDetail.currency=USD` есть, `financialData.financialCurrency` отсутствует, а `financialData.totalDebt` есть: Quote-группа обновляется (если Q совпадает), Financial-группа не обновляется, если existing `F` известна; если existing `F=null`, значение с неизвестной валютой не получает подпись, а при complete-ответе группа может остаться пустой/неизвестной — это лучше, чем ложная валюта. Если `FinancialCurrency` выводится из согласованных периодов (см. 5.3), использовать выведенное значение, а не `summaryDetail.currency`.
- S6 для **incomplete**-ответа: групповые переходы не выполняются; legacy-строка сохраняет старые поля и `Currency`; возвращается `Stale`. Для **нового** снимка без existing partial-ответ сохраняется как provider-снимок (с его валютами), `FetchedAtUtc = Epoch`, `Stale` — это не переподпись, старых данных нет.
- Если provider не вернул ни одной валюты, а existing — новая строка с известными `Q1`/`F1`: обе группы сохраняются без изменений; числовые значения provider не применяются (они неизвестной валюты). Исключение — периоды, у которых валюта указана явно: они могут сливаться по правилам раздела 6.
- При замене группы логировать: snapshotId/sourceSymbol, group, oldCurrency, newCurrency, reason=complete-refresh; при пропуске из-за неизвестной валюты — oldCurrency, providerCurrency=null, field/group.
- После замены группы `AsOfDate`/`Source`/`FetchedAtUtc` обновляются по текущим правилам (`FundamentalsService.cs:318-327`); `FetchedAtUtc` двигается только при complete.

---

## 8. Расчёт TTM и FCF TTM

### 8.1 Текущее поведение (подтверждено)

- **Income TTM:** `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm` считаются **только** из `legacyPeriods` (income statement history, включая annual fallback) через `TtmCalculator.Calculate(legacyPeriods, selector, fetchedAtUtc)` (`YahooFundamentalsService.cs:452-458`). Timeseries cash-flow/balance периоды в income TTM не участвуют (комментарий `:452-454`). Валютная проверка отсутствует.
- **FCF TTM:** `CalculateFreeCashFlowTtm` получает `periods` после merge legacy + timeseries, фильтрует `HasCashFlowIndicator` (`YahooFundamentalsService.cs:830-832`), сначала пробует `TtmCalculator.CalculateQuarterly(cashFlowPeriods, x => x.FreeCashFlow, fetchedAtUtc)` (`:838-841`); при успехе проверяет последние 4 квартала через `GetLatestConsecutiveQuarters(cashFlowPeriods)` (`:846`) на совместимость с `snapshotCurrency` (`:847-848`) и единство валюты (`:857-867`); при кварцевом `null` пробует `TtmCalculator.Calculate` (quarterly + annual fallback, `:872-875`), затем `FindSelectedAnnualPeriods` и проверку валюты выбранного annual group (`:883-897`).
- **Квартальный выбор `TtmCalculator`:** `ResolveQuarterSequence` берёт quarterly-периоды, группирует по дате, требует 4 группы (`TtmCalculator.cs:110-124`), при `asOfUtc` отклоняет всю последовательность, если есть future-dated группа (`:126-133`), проверяет последние 4 группы на валидность/неоднозначность дубликатов (`:135-142`), fiscal-последовательность или календарное продвижение (`:144-157`).
- **Annual fallback:** если 4 квартала не дали значения, `Calculate` вызывает `CalculateAnnualFallback` (`TtmCalculator.cs:100-108, 325-370`): берёт annual-группы с валидной датой и `<= referenceDate`, сортирует по убыванию даты, рассматривает **только самый свежий** annual group (`:346-369`), проверяет fiscal year, возраст (`IsCurrentAnnualPeriod`, `:372-381`), согласованность с quarterly-данными (`:428-488`), затем `GetAnnualValue` (`:490-513`). Более старые annual-группы не пробуются.
- **Валюта annual fallback в FCF:** `FindSelectedAnnualPeriods` (`YahooFundamentalsService.cs:902-938`) «пробует» annual-даты через `TtmCalculator.Calculate` на подмножестве периодов, но фактически повторяет выбор; проверяются только периоды выбранного annual group (`:889-897`). Более старые annual другой валюты не блокируют (тест `YahooFundamentalsCashFlowIntegrationTests.cs:617-636`).
- **Старые невыбранные периоды:** для quarterly TTM проверяются только последние 4 группы; более старый период другой валюты не блокирует (тесты `:521-559`). Это правило нужно сохранить.
- **Недостатки текущей реализации:** (а) income TTM без валюты; (б) FCF проверяет `snapshotCurrency` (Quote), а не `FinancialCurrency`; (в) `GetLatestConsecutiveQuarters` без `asOfUtc`, возможное расхождение с `CalculateQuarterly`; (г) проверяется только `Periods[0]` дубликата; (д) 4 `null`-валюты проходят; (е) annual fallback выбирает только самый свежий annual и при несовместимой валюте вернёт `null`, а не возьмёт более старый — это **осознанное** правило (старый annual не является текущим TTM), но его надо явно закрепить тестом.

### 8.2 Целевое правило (единый валютно-безопасный TTM)

Предлагается вынести валютную проверку в общий слой/обёртку (например, `TtmCurrencyGuard`/`CurrencySafeTtmCalculator` в `FinanceApp.API/Services`) и применять её одинаково к income TTM и FCF TTM. Чтобы проверка относилась к **фактически выбранным** периодам, `TtmCalculator` должен возвращать результат выбора (выбранные `QuarterGroup`/периоды или выбранный annual group) вместе со значением, либо предоставлять метод `Select` с теми же параметрами (`asOfUtc`), который затем используется и для значения, и для проверки. Повторный независимый выбор в обёртке не рекомендуется.

**Алгоритм для одного показателя:**

1. Вызвать выбор TTM с `asOfUtc = fetchedAtUtc` (тем же, что используется в `Calculate`/`CalculateQuarterly`).
2. Если выбор вернул значение:
   - определить множество **участвующих периодов**: для quarterly — все периоды всех 4 выбранных групп (включая дубликаты одной даты), для annual — все периоды выбранного annual group;
   - для каждого участвующего периода взять `ReportedCurrency`, нормализовать;
   - **требование:** все участвующие периоды имеют непустую валюту, и все они равны `FinancialCurrency` (нормализованной, непустой). Для annual fallback — то же для выбранного annual group;
   - если условие не выполнено — вернуть `null`, записать структурированный лог (symbol, metric, selected period dates, currencies, expected `FinancialCurrency`) и, при наличии канала, warning. Не пытаться взять другой набор кварталов/более старый annual, если выбранный набор не прошёл валютную проверку: это был бы уже не TTM на ту же дату.
3. Если `FinancialCurrency` неизвестна (`null`), TTM/FCF с известной валютой периода не подписывать: значение `null` + лог/warning. Исключение — если все выбранные периоды имеют одну непустую валюту и принято решение выводить `FinancialCurrency` из периодов (см. 5.3); тогда сначала определяется `FinancialCurrency`, затем проверка идёт против неё. Если валюта выводится из периодов, нельзя одновременно считать её подтверждённой независимо; это должно быть явно отражено в warning/логике (открытый вопрос №3).
4. Если выбранные периоды имеют **разные** непустые валюты — `null` + лог/warning (смешение недопустимо).
5. Если выбранные периоды имеют `null` хотя бы у одного — `null` + лог/warning (строгий целевой вариант). Для переходного периода возможен отдельный флаг совместимости, но он должен быть явным, логируемым и покрытым тестами; по умолчанию — строго.
6. Более старые, **не участвующие** периоды не проверяются и не влияют на результат. Если же выбранный набор содержит период не той валюты, это не повод «пропустить» его и сложить оставшиеся: TTM должен стать `null`.
7. Для `FreeCashFlowTtm` источник периодов — только периоды с Cash Flow индикаторами (`OperatingCashFlow`/`CapitalExpenditures`/`FreeCashFlow`, `YahooFundamentalsService.cs:819-832`). Balance-only периоды не участвуют в выборе и проверке. `FreeCashFlowTtm` также сравнивается с `FinancialCurrency`, а не с `QuoteCurrency`.
8. Для income TTM источник периодов — только legacy-периоды (`legacyPeriods`) до merge с timeseries, как сейчас (`:452-458`); income TTM не должен считаться по timeseries cash-flow/balance или по их валютам.
9. `RevenueTtm`/`EbitdaTtm`/`FreeCashFlowTtm` fallback из `financialData` допускается только при выполнении правила `financialDataCurrency` (раздел 5.5) и **только если рассчитанный TTM отсутствует** (`??=`, как сейчас `:529-531`). Если рассчитанный TTM есть, но не прошёл валютную проверку, он равен `null`; fallback из `financialData` в той же валюте `FinancialCurrency` допустим, если `financialDataCurrency` известна и совпадает; иначе — `null`.
10. **При смене `FinancialCurrency`** все TTM/FCF значения снимка должны быть пересчитаны из новых периодов/нового provider-ответа; старые значения не переносятся при замене группы (раздел 7). В БД старые периоды не удаляются; расчёт при следующем refresh использует только релевантные периоды, а старые периоды другой валюты либо не попадают в выборку последних 4/свежего annual, либо приводят к `null`.

### 8.3 Таблица ожидаемого поведения

Обозначим: `F` — `FinancialCurrency` снимка; «4 квартала» — выбранные `TtmCalculator` последние 4 группы; «выбранный annual» — самый свежий annual group, прошедший правила `TtmCalculator`.

| Сценарий | Ожидаемый TTM/FCF | Комментарий |
|---|---|---|
| 4 последних квартала в USD, `F=USD` | Значение (если все показатели есть) | Базовый кейс |
| 4 квартала в EUR, `F=EUR`, quote USD (SAP) | Значение в EUR; UI подписывает `FinancialCurrency` | Устраняет SAP-дефект |
| 4 квартала в EUR, `F=USD` | `null` + warning | Нельзя подписывать EUR-сумму USD |
| 4 квартала: 3 USD + 1 EUR, `F=USD` | `null` + warning | Смешение валют в выбранном наборе |
| 4 квартала: 4 `null`, `F=USD` | `null` + warning | Строгое правило; сейчас FCF вернул бы число |
| 4 квартала: `null` + 3 USD, `F=USD` | `null` + warning | Неизвестная валюта не считается USD |
| 4 последних квартала USD, более старый квартал EUR, `F=USD` | Значение | Старый невыбранный период не участвует |
| 4 последних квартала USD, более старый annual EUR, `F=USD` | Значение по 4 кварталам | Annual не участвует, если кварталы дали TTM |
| Нет 4 кварталов; выбранный annual USD, `F=USD` | Значение annual | Annual fallback |
| Нет 4 кварталов; выбранный annual EUR, `F=USD` | `null` + warning | Выбранный annual не той валюты; более старый annual не пробовать |
| Нет 4 кварталов; свежий annual USD, старый annual EUR, `F=USD` | Значение свежего USD | Старый annual не участвует (текущий тест `:617-636` для FCF) |
| Нет 4 кварталов; свежий annual USD, старый annual EUR, `F=EUR` | `null` | Свежий annual USD не равен `F=EUR`; старый не подставлять |
| Дубликат одной даты: одинаковое значение, валюты USD и EUR, `F=USD` | `null` | Проверять все периоды группы, а не только `Periods[0]` |
| Future-dated quarterly group | `null` | `ResolveQuarterSequence` отклоняет последовательность целиком (`TtmCalculator.cs:126-133`); проверка должна использовать тот же `asOfUtc` |
| Cash Flow только в EUR-кварталах, `F=EUR`, quote USD | FCF TTM значение | Сравнение с `F`, не с quote |
| Cash Flow только в EUR-кварталах, `F=USD` | `null` + warning | Как сейчас по смыслу, но проверка от `F` |
| FCF рассчитан, `financialData.freecashflow` в другой валюте | FCF из периодов (если прошёл), fallback не применяется | Fallback только при отсутствии/несовместимости |
| 4 квартала income USD, Cash Flow периоды отсутствуют | Income TTM считается, FCF TTM `null` | Разные источники и разные проверки |
| 4 квартала cashflow USD, income периоды отсутствуют | FCF TTM считается, income TTM `null` | Income TTM только из legacy income |
| Income TTM есть, но не прошёл валютную проверку; `financialData.totalRevenue` в `F` совпадает | `RevenueTtm` из `financialData` допустим (по правилу 8.2 п.9), income TTM — `null` | Не смешивать источники; логировать, что расчётный TTM отброшен |

### 8.4 Детали `TtmCalculator`, которые нужно сохранить

- **Квартальная последовательность:** ровно 4 группы, даты убывают строго (`TtmCalculator.cs:135-142, 243-256`); fiscal identity либо у всех 4 валидна и последовательна, либо ни у кого нет (календарная прогрессия ±14 дней); смешанное наличие fiscal identity → отказ (`:144-157`). При добавлении валютной проверки это не менять.
- **Дубликаты:** группа с несколькими периодами на одну дату принимается только при одинаковой валидной fiscal identity (`:160-199`); значения всех дубликатов должны быть согласованы (`GetConsistentValue`, `:306-323`). Для валюты: либо все дубликаты имеют одну и ту же непустую валюту, либо TTM отклоняется. Это нужно закрепить тестом.
- **Future-dated:** `asOfUtc` должен передаваться одинаково в выбор и в расчёт; отказ при любой future-dated quarterly group сохраняется. В FCF сейчас `GetLatestConsecutiveQuarters` вызывается без `asOfUtc` — заменить на общий результат выбора.
- **Annual fallback:** только самый свежий annual group в пределах `MaxAnnualFallbackAgeMonths` (`:346-369, 372-381`); если он не прошёл (в т.ч. валюту), более старый не пробовать. `IsAnnualCurrentAgainstQuarterlyData` (`:428-488`) сохраняет текущую логику; валютная проверка применяется после выбора annual group и не должна менять правила выбора (например, не игнорировать более свежие quarterly-периоды другой валюты, чтобы «подогнать» annual).
- **Выбор периода по показателю:** `CalculateQuarterly` возвращает `null`, если хотя бы у одного из 4 кварталов нет значения показателя (`:70-80`); annual fallback тогда может дать значение, если правила выполнены. Это сохраняется; валютная проверка применяется к выбранному набору для конкретного показателя. Важно: если `Revenue` есть в 4 кварталах, а `NetIncome` только в annual, для `Revenue` проверяется квартальный набор, для `NetIncome` — annual; проверки не должны смешиваться между показателями.
- **Проверка «выбранных» периодов для annual:** `FindSelectedAnnualPeriods` в FCF сейчас фактически подбирает дату через `TtmCalculator.Calculate` (`YahooFundamentalsService.cs:902-938`); при рефакторинге заменить на единый результат выбора, чтобы не было расхождений (например, если `Calculate` вернул annual, а `FindSelectedAnnualPeriods` выбрал другой из-за повторного вычисления). Тесты на расхождение (future/дубликаты/разные валюты) обязательны.

## 9. Полный инвентарь денежных полей и потребителей

### 9.1 Снимок `CompanyFundamentalsSnapshot`

Все денежные поля снимка — nullable `decimal?`; в EF для них задан `decimal(28,2)` (`AppDbContext.cs:883-899`), мультипликаторы — `decimal(18,4)/(18,6)` (`:901-904`). В таблице перечислены все найденные чтения полей (API/DTO, React, Blazor, прочие сервисы).

| Поле снимка | Источник в `YahooFundamentalsService` | Целевая группа валюты | DTO/API (`FundamentalsDtos.cs`) | React (`StockFundamentalsDrawer.tsx`) | Blazor (`StockFundamentalsPanel.razor`) | Прочие потребители |
|---|---|---|---|---|---|---|
| `MarketCap` | `summaryDetail.marketCap` (`:553`) | **QuoteCurrency** | `FundamentalsSnapshotDto:17`; `ToResponse` `FundamentalsController.cs:83` | карточка `:371, 384` — сейчас `snapshot.currency` | карточка `:34` — сейчас `snapshot.Currency` | `StocksController.cs:295-305` → `Stock.MarketCap` (`[NotMapped]`); `StockTechnicalAnalysisService.cs:80` (загружается, но в скоринге не используется) |
| `EnterpriseValue` | `defaultKeyStatistics.enterpriseValue ?? summaryDetail.enterpriseValue` (`:554`) | **QuoteCurrency** | `:18`; `ToResponse:84` | `:372, 384` | `:34` | нет |
| `TotalDebt` | `financialData.totalDebt` (`:555`) | **FinancialCurrency** | `:19`; `:85` | `:373, 384` | `:35` | `StockTechnicalAnalysisService.cs:81, 839-842` (`TotalDebt / EbitdaTtm`) |
| `CashAndEquivalents` | `financialData.totalCash` (`:556`) | **FinancialCurrency** | `:20`; `:86` | `:374, 384` | `:35` | `StockTechnicalAnalysisService.cs:82` (загружается, в скоринге не используется) |
| `RevenueTtm` | income TTM (`:452-458, 557`) + fallback `financialData.totalRevenue` (`:529-531`) | **FinancialCurrency** | `:21`; `:87` | `:375, 384` | `:36` | нет |
| `NetIncomeTtm` | income TTM (`:558`) | **FinancialCurrency** | `:22`; `:88` | `:376, 384` | `:36` | `StockTechnicalAnalysisService.cs:84, 809-819` |
| `EbitdaTtm` | income TTM (`:559`) + fallback `financialData.ebitda` (`:529-531`) | **FinancialCurrency** | `:23`; `:89` | `:377, 384` | `:37` | `StockTechnicalAnalysisService.cs:83, 839-842` |
| `OperatingIncomeTtm` | income TTM (`:560`) | **FinancialCurrency** | `:24`; `:90` | не отображается | не отображается | нет |
| `FreeCashFlowTtm` | FCF TTM (`:475-479, 561`) + fallback `financialData.freecashflow` (`:529-531`) | **FinancialCurrency** | `:25`; `:91` | `:378, 384` | `:37` | `StockTechnicalAnalysisService.cs:85, 824-837` |
| `TotalAssets` | `latestBalancePeriod.TotalAssets` (`:562`) | **FinancialCurrency** | `:26`; `:92` | `:403` (таб «Мультипликаторы») | `:50` (таб `summary`) | нет (в `StockTechnicalAnalysisService` не входит) |
| `TotalLiabilities` | `latestBalancePeriod.TotalLiabilities` (`:563`) | **FinancialCurrency** | `:27`; `:93` | `:404` | `:50` | нет |

Безразмерные поля: `PeRatio`, `ForwardPeRatio`, `PbRatio`, `DividendYield` (`:28-31`; `:564-567`) — собственной валюты не имеют, но `PeRatio`/`ForwardPeRatio`/`PbRatio`/`DividendYield` предполагают, что числитель (цена/капитализация) и знаменатель (прибыль/баланс/дивиденд) корректно соотносятся; после разделения валют это свойство снимка сохраняется, только если Quote- и Financial-группы обе валидны. В текущем коде отношение не проверяется; в `StockTechnicalAnalysisService` используются `PeRatio`/`PbRatio`/`DividendYield` (`:860-895`). В отчёте эти поля не считаются денежными и не подписываются валютой, но в тестах нужно проверить, что они не «спасают» снимок с конфликтными денежными группами.

Старый `CompanyFundamentalsSnapshot.Currency` (`CompanyFundamentalsSnapshot.cs:32`; EF `AppDbContext.cs:876`) — deprecated; DTO `:32`; React-тип `types/index.ts:325`; Blazor private-DTO `StockFundamentalsPanel.razor:155`; используется сейчас всеми карточками снимка (см. таблицу). В целевом UI заменяется: `MarketCap`/`EnterpriseValue` → `quoteCurrency`, остальные денежные поля снимка → `financialCurrency`.

### 9.2 Периоды `FinancialPeriod`

`ReportedCurrency` уже существует (`FinancialPeriod.cs:17`; EF `AppDbContext.cs:911`) и относится ко всем денежным полям периода. В таблице — поля и их потребители.

| Поля периода | Тип/EF | Потребители |
|---|---|---|
| `Revenue`, `OperatingIncome`, `NetIncome`, `Ebitda` | `decimal?`, `decimal(28,2)` (`:918-933`) | DTO `FinancialPeriodDto:46-48, 51`; React `FINANCIAL_COLUMNS:115-140` с `record.reportedCurrency`; Blazor `StockFundamentalsPanel.razor:66` с `row.ReportedCurrency` |
| `TotalDebt`, `TotalAssets`, `TotalLiabilities` | `decimal?`, `decimal(28,2)` (`:918-933`) | DTO `:52-54`; в таблицах React/Blazor периоды этих полей не отображают (в React-колонках их нет `:107-163`, в Blazor-строке `:66` их нет). Используются при записи в БД/снимок (`TotalAssets`/`TotalLiabilities` → снимок, `TotalDebt` периода — только БД/API) |
| `OperatingCashFlow`, `CapitalExpenditures`, `FreeCashFlow` | `decimal?`, `decimal(28,2)` (`:927-929`); контракт знака CapEx — `FinancialPeriod.cs:31-36` | DTO `:55-57`; React `:142-162` с `record.reportedCurrency`; Blazor `:66` с `row.ReportedCurrency`; FCF TTM (`YahooFundamentalsService.cs:824-941`) |
| `EpsReported`, `EpsEstimate` | `decimal?`, `decimal(18,4)` (`:935-936`) | DTO `:49-50`; в React/Blazor-таблицах периодов EPS не выводятся; значение на акцию в валюте отчётности, но в UI не подписывается (сейчас приемлемо; если добавлять отображение — использовать `ReportedCurrency`) |

`FinancialPeriod.ReportedCurrency` не требует изменения схемы и уже нормально проходит через DTO/React/Blazor. Нужна только нормализация при записи/сравнении и валютные правила слияния (разделы 6.3–6.4).

### 9.3 `EarningsEvent`

| Поля | Тип/EF | Текущее поведение | Что добавить |
|---|---|---|---|
| `EpsEstimate`, `EpsReported` | `decimal(18,4)` (`AppDbContext.cs:949-950`) | DTO `EarningsEventDto:70-71`; React `getFundamentalsNumberDisplay` (`StockFundamentalsDrawer.tsx:205, 212`); Blazor `@Number` (`StockFundamentalsPanel.razor:79`); денежной подписи нет | валюта на акцию = `ReportedCurrency` события; UI-подпись не обязательна |
| `RevenueEstimate`, `RevenueReported` | `decimal(28,2)` (`AppDbContext.cs:951-952`) | DTO `:72-73`; React `formatCompactFinancialValue(value)` без валюты (`:219, 226`); Blazor `@Financial(item.Revenue..., null)` (`:79`); `FundamentalsController.BuildEarningsEvents:184-191` переносит `Revenue*` из fiscal-строки в calendar-only событие **без валюты**; `MergeEarningsEvent` (`FundamentalsService.cs:665-666`) копирует `Revenue*` через `??` без проверки валюты | добавить `EarningsEvent.ReportedCurrency` (nullable `varchar(8)`), DTO `:63-77`; React/Blazor подписывать `record.reportedCurrency`/`item.ReportedCurrency`; проверить `MergeEarningsEvent` и `BuildEarningsEvents` по правилам раздела 6/11 |

Нюанс `BuildEarningsEvents` (`FundamentalsController.cs:137-205`): календарное событие без fiscal-строки может получить `RevenueEstimate`/`RevenueReported` из `FinancialPeriod` того же периода (`:184-191`), но при этом не копирует ни `ReportedCurrency` периода, ни валюту события (которой пока нет). После добавления поля:`Revenue*` переносить только если период найден и валюта заполнена; `ReportedCurrency` calendar-only события брать из периода, из которого взяты revenue-значения, иначе оставлять `null`. Не смешивать revenue estimate (обычно в валюте отчётности/прогноза) и reported из разных валют без подписи.

### 9.4 Котировки, каталог и прочие потребители вне Fundamentals

| Объект/потребитель | Где | Валюта сейчас | Влияние/что учесть |
|---|---|---|---|
| `Stock.CurrentPrice`, `CurrentPriceChange`, `CurrentPriceChangePercent` | `Stock.cs:15, 36-47` | у `Stock` своей валюты нет; `CurrentPriceChange` в комментарии объявлен «application/normalized currency» (`:36-37`), `CurrentPrice` — цена провайдера | Вне рамок разделения Fundamentals; в каталоге/списках цена без кода валюты. Не использовать `Stock.CurrentPrice` как Quote Currency для Fundamentals; для `MarketCap` снимка — только `QuoteCurrency` |
| Метаданные котировки | `YahooQuoteService.cs:230-231` (`meta.currency`, `meta.financialCurrency`); `StockQuoteConversionService.cs:183-212` (`QuoteCurrencyMetadata.Parse`: `GBp`/`GBX` → `GBP`×0.01, `Trim`+upper для normalized); `StockQuoteSnapshotPersistenceService.cs:329-350` (нормализация с fallback `"EUR"`) | `StockHistoricalPrice.QuoteCurrency/FinancialCurrency/NormalizedQuoteCurrency` (`StockHistoricalPrice.cs:41-43`) | Готовая модель раздельных валют для котировок; helper нормализации из `QuoteCurrencyMetadata` можно взять за образец, но **не** копировать fallback `"EUR"` для Fundamentals (там неизвестная валюта должна остаться `null`) |
| `Stock.MarketCap` в каталоге | `StocksController.GetAll(includeCatalog: true)` `:291-307`; `Stock.cs:117-123` `[NotMapped]`; Blazor `TrackedStockViewModel.cs:29`; `StockCatalog.razor:769, 805-817`; единица «млрд» без валюты `UiLanguageService.cs:529-530, 1082-1083` | Просто `snapshot.MarketCap` без валюты; смешиваются USD/EUR/GBP и т.п. в фильтре и гистограмме | Прямой потребитель `MarketCap` из Fundamentals. После разделения `MarketCap` относится к `QuoteCurrency`; в каталоге нужно либо вернуть `QuoteCurrency`/`FinancialCurrency` и показывать подпись, либо явно задокументировать, что фильтр/гистограмма — в «сырых» единицах котировки (открытый вопрос №9). |
| Технический скоринг | `StockTechnicalAnalysisService.cs:73-89, 165-176, 768-919` | `FundamentalsSnapshotInput` без валют | После разделения: `TotalDebt`/`EbitdaTtm` — обе FinancialCurrency; `NetIncomeTtm`/`FreeCashFlowTtm` — FinancialCurrency; `PeRatio`/`PbRatio`/`DividendYield` — производные. Рекомендуется передавать `QuoteCurrency`/`FinancialCurrency` (или флаг валидности/legacy) и не применять финансовые метрики, если валюта неизвестна/снимок legacy до refresh; либо явно зафиксировать, что скоринг использует значения как есть (открытый вопрос №10). |
| Календарь earnings | `StocksController.GetEarningsCalendar` `:123-231`; DTO `:2024-2039` | Возвращает только `EpsEstimate/EpsReported` и `SurprisePercent`; revenue/валюту не возвращает | Изменений в API календаря под валюты не требуется, пока revenue не выводится; если позже добавлять revenue — добавить `ReportedCurrency` |
| `BuildEarningsEvents` | `FundamentalsController.cs:137-205` | См. 9.3 | Требует валютной логики при переносе revenue |
| `CatalogFundamentalsRefreshHostedService` | `:465-486, 565-580` | `IsFreshEnoughAsync` смотрит `FetchedAtUtc`, `IsComplete`, периоды/earnings; валюты не проверяет | После миграции legacy-строки не должны считаться fresh (раздел 11): иначе фоновое обновление пропустит их и они навсегда останутся с неразделённой валютой |
| Экспорты | Поиск по `Export`/`Csv`/`Fundamentals` в API/Blazor/React | Экспортов Fundamentals не найдено; есть только CSV конституентов индексов (`Sp500ConstituentsProvider.cs` и аналоги) | Изменений нет |

### 9.5 Выводы по инвентарю

1. **Новых денежных полей в коде нет** — все существующие перечислены выше; миграция нужна только для валютных колонок (`QuoteCurrency`, `FinancialCurrency`, `EarningsEvent.ReportedCurrency`), не для денежных значений.
2. **React и Blazor для периодов уже используют `ReportedCurrency`** (все 7 отображаемых денежных полей); для снимка — одну `Currency`; для earnings revenue — вообще без валюты.
3. **Основные внешние потребители снимка:** `StockTechnicalAnalysisService` (FinancialCurrency-поля), `StocksController` каталог (`MarketCap`/`PeRatio`), earnings calendar (EPS-only), фоновое обновление. Экспортов нет.
4. **Blazor `PortfolioDetail.razor:1233-1289`** содержит неиспользуемые private-классы `FundamentalsResponse`/`FundamentalsSnapshot`/`FinancialPeriod`/`EarningsEvent` — их нужно удалить, чтобы не обновлять мёртвые DTO (или синхронизировать, но лучше удалить после проверки ссылок).

---

## 10. План миграции базы данных

### 10.1 Целевые изменения схемы

| Таблица | Колонка | Тип | Nullable | Изменение | Backfill |
|---|---|---|---|---|---|
| `FundamentalsSnapshots` | `QuoteCurrency` | `varchar(8)` | да | новая | **нет** |
| `FundamentalsSnapshots` | `FinancialCurrency` | `varchar(8)` | да | новая | **нет** |
| `FundamentalsSnapshots` | `Currency` | `varchar(8)` | да | остаётся без изменений (deprecated) | нет |
| `FinancialPeriods` | `ReportedCurrency` | `varchar(8)` | да | остаётся без изменений | нет |
| `EarningsEvents` | `ReportedCurrency` | `varchar(8)` | да | новая | **нет** |

- Длина `8` согласована с существующими `Currency`/`ReportedCurrency` (`AppDbContext.cs:876, 911`); для новых колонок также задать `HasMaxLength(8)` в EF-конфигурации.
- Новых индексов, внешних ключей, check-constraints и каскадов не требуется: валюты не участвуют в поиске/уникальности; уникальные индексы периодов/событий остаются прежними (`AppDbContext.cs:909, 941`).
- Значение по умолчанию (`HasDefaultValue`) не задавать: `NULL` — осмысленное «валюта неизвестна/legacy».
- **Backfill из `Currency` в `QuoteCurrency`/`FinancialCurrency` не выполнять.** Старый `Currency` — смешанная величина (`summaryDetail.currency ?? financialData.financialCurrency ?? defaultKeyStatistics.financialCurrency`, `YahooFundamentalsService.cs:467-470`); автоматическое присвоение его обеим группам воспроизвело бы дефект SAP и ложную подпись.

### 10.2 Миграция EF

- Команда создания (по `AGENTS.md`): `dotnet ef migrations add AddCurrencySplitToFundamentals --project FinanceApp.Data --startup-project FinanceApp.API`.
- Ожидаемое содержимое `Up`: три `AddColumn<string>(..., maxLength: 8, nullable: true)` — `FundamentalsSnapshots.QuoteCurrency`, `FundamentalsSnapshots.FinancialCurrency`, `EarningsEvents.ReportedCurrency`. `Down`: три `DropColumn`.
- Обновить `AppDbContext.cs`:
  - в конфигурации `CompanyFundamentalsSnapshot` (`:872-905`) добавить `QuoteCurrency`/`FinancialCurrency` с `HasMaxLength(8)` рядом с `Currency`;
  - в конфигурации `EarningsEvent` (`:939-953`) добавить `ReportedCurrency` с `HasMaxLength(8)`.
- После генерации проверить, что в миграции нет неожиданных `AlterColumn`/индексов из-за несвязанных изменений модели; при наличии — разобраться до применения.
- Миграция не содержит SQL-обновлений данных; `Designer.cs`/`AppDbContextModelSnapshot.cs` обновляются стандартно.

### 10.3 Порядок выкатки и ручное применение на сервере

1. **Сначала миграция БД, затем деплой кода.** Новый код читает/пишет новые колонки; до миграции он получит SQL-ошибку. Старый код после миграции продолжает работать: он игнорирует новые nullable-колонки, пишет только старый `Currency`; такие строки новый код классифицирует как legacy/частично заполненные и обновит при ближайшем refresh (см. 10.4).
2. **Автоматического применения миграций на сервере нет** (соглашение `AGENTS.md`: деплой-скрипт собирает API и React, EF-миграции не применяет). Миграцию нужно применить отдельно на сервере.
3. Если применяется вручную SQL, обязательно добавить запись в `__EFMigrationsHistory` с тем же `MigrationId`/`ProductVersion`, что в сгенерированной миграции; иначе EF попытается повторить миграцию. Предпочтительно — `dotnet ef database update --project FinanceApp.Data --startup-project FinanceApp.API --connection "<строка подключения>"` (для локального dev — строка из `FinanceApp.API/appsettings.json`; для прода — на сервере с прод-строкой, без коммита секретов).
4. **Порядок отката:** сначала откатить код API на предыдущую версию, затем (опционально) применить `Down` миграции. Если новые nullable-колонки оставить, старый код не ломается; удалять их можно только после отката кода, чтобы не получить ошибку «unknown column» в новом коде.
5. **Окно выкатки:** между применением миграции и деплоем API возможны refresh'и старым кодом; они пишут только `Currency` и не заполняют новые поля. Это безопасно: классификация legacy/partial должна трактовать строку как требующую refresh, а не как валидную новую. Не запускать ручной refresh через новый код до завершения миграции.

### 10.4 Классификация существующих строк и проверка данных до/после миграции

Перед выкаткой рекомендуется выполнить read-only аудит (не входит в код миграции):

- распределение `FundamentalsSnapshots.Currency` (NULL/пусто/USD/EUR/…);
- число снимков, где `Currency` не совпадает с большинством `FinancialPeriod.ReportedCurrency`;
- распределение `FinancialPeriods.ReportedCurrency` (NULL/пусто/значения разного регистра);
- число и примеры снимков с `Currency IS NULL` и с пустыми значениями;
- наличие дублей/странных валют в периодах (например, `null` вперемешку с `USD`), чтобы оценить масштаб потерь TTM после строгой проверки.

Правила классификации строк после миграции:

- **Legacy-снимок:** `QuoteCurrency IS NULL AND FinancialCurrency IS NULL AND Currency IS NOT NULL` (старая строка до первого refresh новым кодом). Его `Currency` **не** используется как валюта ни одной группы; денежные значения считаются «валютно неизвестными». Такой снимок не должен считаться `Fresh` (см. 11.3), чтобы фоновый/ручной refresh выполнил одноразовый complete-refresh и заполнил новые поля (сценарий S6).
- **Новый снимок с одной известной группой:** хотя бы одно из `QuoteCurrency`/`FinancialCurrency` не NULL — соответствующая группа валидна, вторая — неизвестна (S5-подобное состояние до получения данных).
- **Снимок без валют:** все три поля NULL — неизвестная валюта; не legacy с `C0`, а «новая строка без валюты» (например, provider не вернул валюту). Не подписывать поля старым `Currency` (его нет).
- **Периоды и earnings:** `ReportedCurrency IS NULL` — историческое значение с неизвестной валютой; не переподписывать при слиянии (раздел 6.4), участвует в TTM только по строгому правилу (станет `null` для TTM, если выбранный набор содержит `null`).

Старый `Currency` для новых/обновлённых строк заполнять как `QuoteCurrency ?? FinancialCurrency` (см. раздел 5.7); для legacy-строк до refresh не менять.

### 10.5 Риски миграции и меры

- **Аддитивность:** только nullable-колонки → блокировок/перезаписи данных нет; откат кода безопасен. MySQL-специфика: `varchar(8)` совместим с `utf8mb4` как у существующих колонок (`20260814000000_AddFundamentals.cs`).
- **Смешанные версии кода:** новый код не должен падать на строках, где новые колонки NULL (проверить EF-материализацию и маппинг DTO); старый `Currency` остаётся в модели.
- **Массовый refresh после включения:** если считать legacy-снимки не-fresh, фоновый сервис `CatalogFundamentalsRefreshHostedService` начнёт обновлять их партиями (`BatchSize=40`, конкуренция 1, задержки — `CatalogFundamentalsRefreshHostedService.cs:9-24`). Это ожидаемо, но нужно оценить нагрузку/лимиты Yahoo и, при необходимости, растянуть по расписанию; ручной refresh конкретной акции также обновит её. Не делать миграционных UPDATE-запросов к Yahoo.
- **Потеря TTM у части бумаг:** после строгой валютной проверки часть старых TTM/FCF станет `null` при refresh (если периоды без валюты или смешаны). Старые значения не переносятся при замене группы; UI покажет «—»/прочерк, пока не появятся валидные данные. Это ожидаемое следствие, его нужно отразить в предупреждении/логах.

## 11. План изменений Backend/API/React/Blazor

Ниже — конкретные файлы/методы и целевое поведение. Обязательное условие: все изменения API аддитивны, старый `Currency` сохраняется; сначала миграция БД, затем код API, затем UI (раздел 10.3).

### 11.1 Модели, helper, EF и миграция

1. **`FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs`** (`:10-43`):
   - добавить `public string? QuoteCurrency { get; set; }` и `public string? FinancialCurrency { get; set; }` рядом с `Currency`;
   - `Currency` оставить `string?` с XML-комментарием `deprecated: legacy; для новых записей = QuoteCurrency ?? FinancialCurrency`; не удалять и не помечать `[Obsolete]` с ошибкой, чтобы не ломать существующие ссылки/сериализацию.
2. **`FinanceApp.Core/Models/EarningsEvent.cs`** (`:10-31`):
   - добавить `public string? ReportedCurrency { get; set; }` рядом с `Revenue*`/`Eps*`.
3. **Новый helper** (например, `FinanceApp.API/Services/FundamentalsCurrency.cs`, статические методы):
   - `string? Normalize(string? value)`: `null`/whitespace → `null`, `Trim()`, для обычных кодов `ToUpperInvariant()`; отдельная ветка/решение для `GBp`/`GBX` по разделу 5.4 (без FX и без масштабирования чисел);
   - `bool Matches(string? left, string? right)`: обе непусты после `Normalize` и равны `Ordinal`;
   - `bool IsKnown(string? value)`: `Normalize(value) is not null`;
   - `bool IsLegacySnapshot(CompanyFundamentalsSnapshot snapshot)`: `string.IsNullOrWhiteSpace(snapshot.QuoteCurrency) && string.IsNullOrWhiteSpace(snapshot.FinancialCurrency) && !string.IsNullOrWhiteSpace(snapshot.Currency)`;
   - `string? ComposeDeprecatedCurrency(string? quoteCurrency, string? financialCurrency)`: `Normalize(quoteCurrency) ?? Normalize(financialCurrency)`;
   - `bool IsUnknownCurrencyTransition(...)`/`CanReplaceGroup(...)` — по желанию, чтобы не дублировать матрицу S1–S6 в сервисе.
   - Все сравнения валют в `YahooFundamentalsService`, `YahooFundamentalsTimeseries`, `FundamentalsService`, `FundamentalsController` перевести на `Normalize`/`Matches`; **не** использовать `string.Equals` сырых строк.
4. **`FinanceApp.Data/Data/AppDbContext.cs`**:
   - `CompanyFundamentalsSnapshot` (`:872-905`): `QuoteCurrency`, `FinancialCurrency` — `HasMaxLength(8)`; `Currency` оставить как есть;
   - `EarningsEvent` (`:939-953`): `ReportedCurrency` — `HasMaxLength(8)`;
   - сгенерировать миграцию по разделу 10.2 (предлагаемое имя `AddCurrencySplitToFundamentals`), новые колонки nullable, без default/backfill.
5. **`YahooFundamentalsTimeseries.cs`**:
   - `TryReadCurrency` (`:696-713`) заменить `Trim()` на общий `Normalize` (или вызывать helper после `Trim`);
   - `PeriodAccumulator` (`:726-851`) продолжает сравнивать валюты через нормализованные значения; конфликт balance/cash-flow обрабатывается как сейчас (отбрасывание конфликтующих значений), но с нормализованным `Currency`.

### 11.2 `TtmCalculator` и валютно-безопасный слой

1. **`TtmCalculator.cs`** (`:1-536`):
   - ввести публичный результат выбора, например:
     - `public sealed record TtmSelectionResult(decimal? Value, IReadOnlyList<FinancialPeriod> SelectedPeriods, TtmSelectionKind Kind);` (или два метода для quarterly/annual);
     - `Calculate`/`CalculateQuarterly` оставить как обёртки над новыми методами (сохранить существующие сигнатуры/тесты);
   - новые методы `CalculateWithSelection(...)` и `CalculateQuarterlyWithSelection(...)` возвращают `Value` и **фактически выбранные периоды**:
     - для quarterly — все периоды всех 4 выбранных `QuarterGroup` (включая дубликаты одной даты, а не только `Periods[0]`);
     - для annual — все периоды выбранного annual group;
     - выбор выполняется с тем же `asOfUtc`, что и расчёт значения; `ResolveQuarterSequence` (`:110-158`) и `CalculateAnnualFallback` (`:325-370`) не меняют правила, только возвращают выбранные группы;
   - `GetLatestConsecutiveQuarters` (`:31-47`) оставить для совместимости/тестов, но в продакшн-проверке валюты не использовать (сейчас он не принимает `asOfUtc` и возвращает первые периоды групп).
2. **Валютная проверка** (новый `TtmCurrencyGuard` или методы внутри `TtmCalculator`/нового сервиса):
   - метод `CalculateCurrencySafe(IReadOnlyList<FinancialPeriod> periods, Func<FinancialPeriod, decimal?> selector, string? requiredCurrency, DateTime asOfUtc, out ...)`:
     - вызывает `...WithSelection` с `asOfUtc`;
     - если `Value is null` — возвращает `null` (без дополнительной валютной ошибки);
     - если `requiredCurrency` пуст — значение отклоняется (`null`), причина `financial_currency_unknown`;
     - каждый `SelectedPeriods` должен иметь `Normalize(ReportedCurrency) == requiredCurrency`; любой `null`/пустой или отличный код → `Value = null`, причина содержит список дат/валют (лог + warning-канал);
     - пустой `SelectedPeriods` при непустом `Value` — ошибка инварианта (отклонить и залогировать).
   - проверка выполняется **для каждого показателя отдельно** после его выбора (у `Revenue` и `NetIncome` выбранный набор может отличаться, см. 8.4).
3. **`YahooFundamentalsService`**:
   - income TTM (`ParseFundamentals:452-458`): заменить 4 вызова `TtmCalculator.Calculate` на валютно-безопасный вызов с `legacyPeriods`, `financialCurrency` и `fetchedAtUtc`; при отказе писать структурированный лог (symbol, metric, dates, currencies, expectedCurrency) и отдавать `null`;
   - `CalculateFreeCashFlowTtm` (`:824-941`): сигнатура принимает `string? financialCurrency`; внутри:
     - фильтр `HasCashFlowIndicator` (`:830-832`) сохранить;
     - вместо `CalculateQuarterly` + отдельного `GetLatestConsecutiveQuarters` (`:838-848`) и `Calculate` + `FindSelectedAnnualPeriods` (`:872-897`) использовать один вызов валютно-безопасного слоя на `cashFlowPeriods` с `asOfUtc = fetchedAtUtc` и `requiredCurrency = financialCurrency`;
     - убрать проверку `snapshotCurrency`, `.Distinct()` по валютам и `IsPeriodCurrencyCompatibleWithSnapshot` из FCF-пути;
     - `FindSelectedAnnualPeriods` (`:902-938`) и `IsPeriodCurrencyCompatibleWithSnapshot` (`:805-817`) удалить или оставить только для старых тестов после замены; продакшн-код не должен использовать два независимых выбора;
   - при смене `FinancialCurrency` TTM/FCF пересчитываются из новых данных; старые значения не переносятся (см. 11.3).

### 11.3 `YahooFundamentalsService`: определение валют и сборка снимка

1. **Определение валют (`ParseFundamentals:448-479`)**:
   - получить `summaryDetail`, `financialData`, `defaultKeyStatistics` (и опционально `price`, если решено добавить модуль — открытый вопрос №2);
   - `quoteCurrency`: `Normalize(price.currency)` (если модуль есть) → `Normalize(summaryDetail.currency)` → `null`; **не** использовать `financialCurrency` как fallback;
   - `financialCurrency`: `Normalize(financialData.financialCurrency)` → `Normalize(defaultKeyStatistics.financialCurrency)` → `Normalize(price.financialCurrency)` (если модуль есть) → fallback из согласованных периодов по 5.3 (только при принятии решения по открытому вопросу №3) → `null`;
   - пустые строки нормализуются в `null` **до** любых `??`/сравнений (устранить текущую проблему пустой строки в `GetOptionalString`, `:1854-1877`).
2. **`financialData` поля** (`:481-531, 553-556`):
   - `canUseFinancialDataSnapshotValues` считать от `Matches(financialDataCurrency, financialCurrency)` (а не от `snapshotCurrency`);
   - `totalDebt`/`totalCash` (`:555-556`) пропускать через ту же проверку: значение принимается только если `financialDataCurrency` непуста и равна `financialCurrency`; иначе `null` + лог/warning;
   - `totalRevenue`/`ebitda`/`freecashflow` fallback (`:529-531`): та же проверка; fallback применяется только если рассчитанный TTM `null`; при отказе — лог/warning;
   - `ApplyFinancialDataCurrencyCompatibility` (`:502-508` и метод ниже) переименовать/переписать под `financialCurrency`; проверка `revenueTtm`/`ebitdaTtm`/`freeCashFlowTtm` vs `financialData` (`:510-527`) остаётся диагностической.
3. **Balance sheet aggregates** (`:532-548, 562-563`):
   - `useBalanceSheetForSnapshot` = `financialCurrency` непуста, `latestBalancePeriod` не null, `latestBalancePeriod.ReportedCurrency` нормализована, `Matches(latestBalancePeriod.ReportedCurrency, financialCurrency)`;
   - `SelectLatestBalancePeriod` (`:613-618`) не меняет правило выбора (самый свежий период с balance-значениями); если его валюта не совпала — `TotalAssets`/`TotalLiabilities` = `null` + лог, более старый период другой валюты не подставлять.
4. **Сборка снимка** (`:550-574`):
   - `QuoteCurrency = quoteCurrency`, `FinancialCurrency = financialCurrency`, `Currency = ComposeDeprecatedCurrency(quoteCurrency, financialCurrency)`;
   - `MarketCap`/`EnterpriseValue` заполняются из `summaryDetail`/`defaultKeyStatistics` в Quote-группу (если `quoteCurrency` неизвестна — по решению 5.3: либо число без кода, либо `null`; по умолчанию рекомендуется сохранять число с `QuoteCurrency=null`, не подписывая чужой валютой);
   - финансовые поля заполняются только по правилам выше (валютные проверки уже выполнены);
   - `HasMeaningfulFundamentalsData` (`:971-...`) обновить: не считать снимок meaningful, если есть только значения с неизвестной/конфликтной валютой; пустой/невалидный ответ → `Failure` до upsert (`:576-582`), как сейчас.
5. **Legacy-периоды (`BuildPeriods:1029-1168`)**:
   - переписать `MergeIncomeStatements`/`MergeBalanceSheets`/`MergeCashflows` (`:1047-1134`):
     - нормализовать валюту statement (`currencyCode`/`reportedCurrency`) через helper;
     - не использовать `period.ReportedCurrency ??=` без проверки; собирать для каждого ключа `StatementContribution` (или аналогичный accumulator) с валютой и значениями;
     - если у периода уже есть денежные значения с известной валютой `A`, а новый statement пришёл с известной `B != A` — **не принимать** денежные значения этого statement в строку (лог/предупреждение), `ReportedCurrency` оставить `A`;
     - если у периода есть значения, а валюта ещё `null`, и пришёл statement с известной валютой — **не переподписывать** уже накопленные значения; консервативно сохранить `ReportedCurrency=null` и не принимать новые денежные значения (лог); исключение — строка ещё без денежных значений: установить валюту и принять значения;
     - если все statement'ы периода без валюты — значения объединять, `ReportedCurrency=null`;
     - при одинаковой валюте разных statement'ов — объединять как сейчас (`provider ?? existing` внутри одного снимка; `ApplyFiscalIdentity` сохранить);
     - правила `ResolveFreeCashFlow` (`:784-803`: прямой FCF приоритетнее OCF+CapEx) и приоритет `totalLiab`/`totalLiabilities` (`:1096-1098`) не менять.
6. **Слияние timeseries (`MergeTimeseriesPeriods:620-719`)**:
   - нормализовать `providerPeriod.Currency` (уже непустая после парсера);
   - существующий период с известной валютой: при совпадении (`Matches`) обновлять как сейчас (`ApplyBalanceSheetValue:943-969`, `ApplyCashFlowValues:721-782`); при отличии — пропускать provider-период целиком с логом (сохранить текущее `:669-680`);
   - существующий период с `ReportedCurrency = null`:
     - **не** присваивать ему валюту provider, если в нём есть любые денежные значения (`Revenue`, `NetIncome`, `Ebitda`, `OperatingIncome`, `TotalDebt`, `TotalAssets`, `TotalLiabilities`, `OperatingCashFlow`, `CapitalExpenditures`, `FreeCashFlow`); пропустить provider-период с логом/предупреждением;
     - если денежных значений нет (пустая/метаданная строка) — можно установить `ReportedCurrency = provider.Currency` и заполнить значения;
   - новый ключ — создавать как сейчас (`:651-665`) с нормализованной валютой.
7. **Earnings (`BuildEarningsEvents:1257-1380`)**:
   - если Yahoo отдаёт валюту в earnings-модулях/записях — читать и нормализовать в `EarningsEvent.ReportedCurrency`; если не отдаёт — `null` (не выводить из `summaryDetail.currency`/`QuoteCurrency`);
   - не смешивать revenue estimate/reported из разных валют в одном событии; при наличии обоих полей с разными валютами (если источник их различает) — отклонять/логировать конфликтующее поле.
8. **`YahooFundamentalsModuleReport`/`AssessFundamentalsModules` (`:1382-1499`) и `FundamentalsCompleteness`**:
   - модульная полнота (`IsComplete`: valuation + financialData + income + balance) остаётся, но добавить признак валютной полноты (например, `HasRequiredCurrencies`): при наличии финансовых данных `FinancialCurrency` должна быть известна; при наличии `MarketCap`/`EnterpriseValue` — `QuoteCurrency` (по решению 5.3/13.4);
   - `FundamentalsCompleteness.IsComplete(snapshot)` (`:60-71`):
     - возвращать `false` для legacy-снимка (`IsLegacySnapshot`);
     - для новых строк требовать непустую `FinancialCurrency`, если `HasFinancialData`/`HasBalanceSheetData`/`HasIncomeStatementData` истинны (иначе такой снимок не `Fresh`, а `Stale` и будет обновлён);
     - для `HasValuationMetrics` — по аналогии с `QuoteCurrency` (если решено не хранить числа без валюты — `MarketCap`/`EV` без `QuoteCurrency` не считаются метрикой для Fresh; если решено хранить — требовать `QuoteCurrency` только когда есть рыночные метрики либо считать incomplete с предупреждением). Это решение фиксируется тестом.

### 11.4 `FundamentalsService`: upsert, merge, freshness, warning

1. **`UpsertSnapshotAsync` (`:246-334`)** — главное изменение; вместо плоского `provider ?? existing` (`:290-312`) реализовать независимые группы:
   - выделить `UpdateQuoteGroup(CompanyFundamentalsSnapshot existing, CompanyFundamentalsSnapshot provider, bool advanceFetchedAt)` и `UpdateFinancialGroup(...)`;
   - Quote-группа: `QuoteCurrency`, `MarketCap`, `EnterpriseValue`;
   - Financial-группа: `FinancialCurrency`, `TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm`, `FreeCashFlowTtm`, `TotalAssets`, `TotalLiabilities`;
   - **Financial-группа и FCF special rule:** внутри обычного merge (`provider ?? existing`) для `FreeCashFlowTtm` сохранить текущее правило (`:299-306`): если `provider.Periods.Any(HasCashFlowIndicator)`, `provider.FreeCashFlowTtm` (включая `null`) заменяет existing; иначе `provider.FreeCashFlowTtm ?? existing.FreeCashFlowTtm`; при **замене группы** (смена валюты/переход unknown→known) FCF = `provider.FreeCashFlowTtm` (включая `null`), старый не переносится;
   - матрица действий — ровно как S1–S6 в разделе 7.3:
     - оба известны и равны → обычный merge;
     - оба известны и различны → только при `advanceFetchedAt` (complete) заменить группу целиком значениями provider (включая `null`) и установить новую валюту; при incomplete — не менять группу/валюту (сохранить existing), лог;
     - existing известна, provider пуста → не менять группу; существующие значения сохранить; лог (для provider-значений с неизвестной валютой не применять);
     - existing пуста, provider известна → только при complete: заменить группу целиком и установить валюту; при incomplete: не менять группу/валюту; лог;
     - обе пусты: для не-legacy строки можно `provider ?? existing` (FCF special rule) без подписи; для legacy-строки с заполненным `Currency` **ничего не менять** до complete с известной валютой (S6), лог;
     - legacy-строка с пустым provider currency: ничего не менять (старый `Currency` остаётся); если complete с известной provider currency — заменить группу и выставить `QuoteCurrency`/`FinancialCurrency`, затем `Currency = Q ?? F`;
   - при **любом** обновлении существующего снимка (complete или partial, если группы менялись/подтверждались) пересчитать deprecated `existing.Currency = ComposeDeprecatedCurrency(existing.QuoteCurrency, existing.FinancialCurrency)`, но только если existing не legacy или была замена; для legacy без изменений `Currency` не трогать;
   - `SourceSymbol`, `Source`, `AsOfDate`, `FetchedAtUtc` (`:285-288, 318-327`) сохранить; `FetchedAtUtc` двигать только при `advanceFetchedAt`; `AsOfDate` можно обновлять как сейчас;
   - новый снимок (`existing is null`, `:262-283`): валюты/поля сохраняются как пришли; при incomplete — `IncompleteMetadataTimestamp` как сейчас; `Currency` уже сформирован в `YahooFundamentalsService` как `Q ?? F`.
2. **`MergePeriods`/`MergePeriod` (`:336-468`)** — по матрице 6.4:
   - нормализовать `existing.ReportedCurrency`/`provider.ReportedCurrency` до сравнения; при совпадении писать нормализованное значение;
   - existing известна A / provider известна B ≠ A → вернуть/пропустить весь период (как `:399-412`), лог;
   - existing известна A / provider `null` → **пропустить денежные значения provider** (не сливать; сейчас они сливаются, т.к. `:399-401` требует обе непустые); можно не трогать период целиком; лог;
   - existing `null` / provider известна B → если у existing есть любые денежные значения, не переподписывать (`:417-420` сейчас переписывает) — пропустить период с логом; если денежных значений нет — установить B/поля provider;
   - existing `null` / provider `null` → слить `provider ?? existing`, `ReportedCurrency` остаётся `null`;
   - `advanceFetchedAt=false` (incomplete): при несовпадающих/неизвестных валютах не менять валюту и не выполнять переход; при совпадающей известной валюте можно заполнять отсутствующие поля; FCF special rule (`:450-456`) сохранить;
   - при совпадающей известной валюте и переопубликованных непустых значениях provider заменяет existing (restatement), лог для balance-конфликтов (`:429-442, 490-503`) сохранить; income/cash-flow обновляются как сейчас.
3. **`MergeEarningsEvents`/`MergeEarningsEvent` (`:505-681`)**:
   - сопоставление событий (`FindMatchingEarningsEvent:542-612`) не менять;
   - `MergeEarningsEvent` (`:657-681`): добавить правила по `ReportedCurrency` (нормализованной):
     - обе известны и равны → `provider ?? existing` для EPS/Revenue, валюту оставить;
     - обе известны и различны → денежные поля (`EpsEstimate`, `EpsReported`, `RevenueEstimate`, `RevenueReported`) **не сливать** (existing сохранить), лог; метаданные (report date, fiscal period, status, source, fetchedAt) можно обновлять по текущим правилам;
     - existing известна A, provider `null` → денежные поля provider не применять к existing (пропустить с логом), метаданные можно обновить;
     - existing `null`, provider известна B → если в existing есть денежные значения, не переподписывать (пропустить денежные поля, лог); если денежных значений нет — установить B и применить значения;
     - обе `null` → сливать значения `provider ?? existing`, валюта остаётся `null`;
   - при добавлении нового события (`target is null`, `:526-536`) валюта provider сохраняется; при incomplete — `IncompleteMetadataTimestamp` как сейчас.
4. **Freshness и фоновая служба**:
   - `IsFresh` (`FundamentalsService.cs:197-216`): после обновления `FundamentalsCompleteness.IsComplete` legacy-снимки автоматически не fresh; дополнительно можно проверять валютную полноту (11.3 п.8);
   - `CatalogFundamentalsRefreshHostedService.IsFreshEnoughAsync` (`:565-580`): использует `FundamentalsCompleteness.IsComplete`/периоды/earnings; после изменения `IsComplete` legacy-снимки перестанут пропускаться и будут обновляться партиями; отдельного кода, кроме проверки, не требуется — убедиться тестом, что legacy не skip;
   - `GetFundamentalsAsync` (`:69-79`) при не-fresh legacy выполнит `RefreshFundamentalsAsync` — это и есть одноразовый complete-refresh (S6).
5. **Предупреждения**:
   - сейчас `WarningMessage` формируется только для stale/incomplete/error (`:103-140`); минимально — все валютные отказы/конфликты/смены групп логировать структурированно (symbol/snapshotId, group, field, old/new/provider currency, reason);
   - целевое (рекомендуется): добавить в `FundamentalsResult` (и `FundamentalsResponse`/DTO) аддитивное поле `CurrencyWarning`/`Warnings` (nullable/массив строк), формируемое при валютных пропусках/конфликтах/legacy-снимке; не смешивать с `State` (`Fresh`/`Stale`) и не ломать старых клиентов. Решение о канале — открытый вопрос №6; до его решения достаточно логов + тестов логгера.

### 11.5 `FundamentalsController`, `StocksController`, DTO

1. **`FundamentalsDtos.cs`**:
   - `FundamentalsSnapshotDto`: оставить `Currency` (`:32`, deprecated); добавить `QuoteCurrency`, `FinancialCurrency` (`string?`);
   - `EarningsEventDto`: добавить `ReportedCurrency` (`string?`);
   - `FundamentalsResponse`: при принятии решения — аддитивное `CurrencyWarning`/`Warnings`;
   - имена JSON — стандартный camelCase ASP.NET (`quoteCurrency`, `financialCurrency`, `reportedCurrency`, `currency`), контракт закрепить тестом.
2. **`FundamentalsController.ToResponse` (`:69-135`)**:
   - маппить новые поля: `QuoteCurrency = snapshot.QuoteCurrency`, `FinancialCurrency = snapshot.FinancialCurrency`, `ReportedCurrency = x.ReportedCurrency`;
   - `Currency` для старых клиентов: `snapshot.Currency ?? snapshot.QuoteCurrency ?? snapshot.FinancialCurrency` (для legacy — сохранённый `Currency`; для новых — обычно уже заполнен; fallback безопасен и аддитивен);
   - при наличии — маппить `CurrencyWarning`/`Warnings`.
3. **`FundamentalsController.BuildEarningsEvents` (`:137-205`)**:
   - при прямом маппинге событий (`:145-160`) переносить `ReportedCurrency = x.ReportedCurrency`;
   - при переносе `RevenueEstimate`/`RevenueReported` из fiscal-периода в calendar-only строку (`:184-191`) переносить и валюту периода:
     - если у события валюта уже есть и она не совпадает с валютой периода — не переносить revenue-поля (оставить существующие у события) и залогировать;
     - если у события валюты нет — установить `ReportedCurrency` периода при переносе revenue (или оставить revenue пустым, если валюта периода `null` — по решению; рекомендуется не подписывать числа без валюты и не переносить revenue из неизвестной валюты);
     - не переносить revenue из периода с `ReportedCurrency=null` в событие с известной валютой.
4. **`StocksController`**:
   - `GetAll(includeCatalog: true)` (`:291-307`): в проекцию добавить `snapshot.QuoteCurrency`; для отображения в каталоге можно добавить `[NotMapped]` поле в `Stock` (например, `MarketCapCurrency`) и заполнять им `QuoteCurrency` снимка; `MarketCap`/`PeRatio` остаются; фильтр/гистограмму `StockCatalog` без валютного пересчёта не менять до решения по открытому вопросу №9, но подпись единицы в UI должна явно говорить «в валюте котировки»/показывать валюту;
   - `GetEarningsCalendar` (`:123-231`, DTO `:2024-2039`): изменений под текущий контракт не требует (revenue не возвращается); если в будущем добавится revenue — добавить `ReportedCurrency` из `EarningsEvent`;
   - ручное обновление котировки (`:1448-1462`) уже передаёт раздельные `QuoteCurrency`/`FinancialCurrency`/`NormalizedQuoteCurrency` в `StockQuoteSnapshotPersistenceService` — не менять.
5. **Прочие сервисы**:
   - `StockTechnicalAnalysisService`: в `FundamentalsSnapshotInput` (`:165-176`) и проекцию (`:73-89`) добавить `QuoteCurrency`/`FinancialCurrency` (и при необходимости флаг legacy/unknown); в `ScoreFundamentals` (`:768-919`) не применять финансовые метрики (`NetIncomeTtm`, `FreeCashFlowTtm`, `TotalDebt/EbitdaTtm`) и мультипликаторы, если валюта соответствующей группы неизвестна/legacy — либо явно зафиксировать текущее поведение и покрыть тестом (решение по открытому вопросу №10). `TotalDebt`/`EbitdaTtm` — обе FinancialCurrency; `MarketCap`/`CashAndEquivalents` в скоринге не используются (`:80-85, 809-895`);
   - `CatalogFundamentalsRefreshHostedService`: изменений логики, кроме эффекта от `FundamentalsCompleteness.IsComplete`, не требуется; тест на legacy-skip/refresh.
   - `PortfolioDetail.razor:1233-1289`: удалить неиспользуемые private-классы Fundamentals (после проверки отсутствия ссылок), чтобы не поддерживать мёртвые DTO.

### 11.6 React

1. **`FinanceApp.Frontend/src/types/index.ts`** (`:303-377`):
   - `FundamentalsSnapshot`: добавить `quoteCurrency: string | null`, `financialCurrency: string | null`; `currency` оставить с комментарием deprecated;
   - `EarningsEventDto`: добавить `reportedCurrency: string | null`;
   - при наличии — `currencyWarning`/`warnings` в `FundamentalsResponse`.
2. **`StockFundamentalsDrawer.tsx`**:
   - карточки снимка (`:370-388`): полю `MarketCap`/`EnterpriseValue` передавать `snapshot.quoteCurrency`; полям `TotalDebt`, `Cash`, `TTM Revenue`, `TTM Net Income`, `TTM EBITDA`, `TTM FCF` — `snapshot.financialCurrency`; **не** подставлять `snapshot.currency` в новые поля (для legacy-строки с `currency` и пустыми новыми полями UI показывает числа без кода; при желании — отдельное legacy-предупреждение, см. 13.4);
   - `TotalAssets`/`TotalLiabilities` (`:403-404`) — `snapshot.financialCurrency`;
   - earnings (`:219, 226`): `formatCompactFinancialValue(value, record.reportedCurrency)` для `RevenueEstimate`/`RevenueReported`;
   - `FINANCIAL_COLUMNS` (`:107-163`) уже использует `record.reportedCurrency` — оставить; проверить, что при `null` подпись не выводится (`formatCompactFinancialValue:30-52` уже так делает);
   - показывать `CurrencyWarning`/`Warnings` в существующем блоке предупреждений (найти текущий вывод `warningMessage` в компоненте) и не скрывать stale-предупреждение;
   - обновить/добавить unit-тесты (раздел 12.3): карточки с разными Q/F, earnings с валютой/без, legacy-ответ.
3. **`help/content.ts`** (`:99-113`):
   - обновить текст: рыночные метрики (`MarketCap`, `EV`) — в валюте котировки, фундаментальные — в валюте отчётности; валюта периода — в `ReportedCurrency`; неизвестная валюта отображается без кода; FX-конвертации нет; старые данные обновляются до раздельных валют.
4. **Прочее**: `IndexConstituentsPanel.tsx:1586` использует `StockFundamentalsDrawer` — изменений не требует, кроме обновления типов/фикстур; проверить `npm run build` (tsc) и `npm test`.

### 11.7 Blazor

1. **`StockFundamentalsPanel.razor`**:
   - `:34` (`MarketCap`, `EnterpriseValue`) → `snapshot.QuoteCurrency`;
   - `:35-37` (`TotalDebt`, `Cash`, TTM Revenue/NetIncome/EBITDA/FCF) и `:50` (`TotalAssets`, `TotalLiabilities`) → `snapshot.FinancialCurrency`;
   - `:79` earnings revenue estimate/reported → `item.ReportedCurrency` (если null — `Financial` уже печатает без кода; сейчас передаётся `null`);
   - блок предупреждений (`:32`) при наличии `CurrencyWarning` — вывести дополнительно;
   - private-классы `:154-157`: `FundamentalsSnapshot` добавить `QuoteCurrency`, `FinancialCurrency` (и `Currency` оставить), `EarningsEvent` добавить `ReportedCurrency`;
   - XSS/HTML не затрагивается; форматирование `Financial:141-146` уже корректно работает с `null`.
2. **`PortfolioDetail.razor`**: удалить мёртвые `:1233-1289` (если не используются; сейчас поиск ссылок не находит).
3. **`StockCatalog.razor`/`TrackedStockViewModel.cs`**: при добавлении `MarketCapCurrency` в API — добавить поле в `TrackedStockViewModel` и отображать валюту рядом с капитализацией/в подписи фильтра; пороги `MarketCapBuckets` (`:308`) и гистограмма (`:805-817`) — по решению 13.4; в любом случае не выдавать `MarketCap` за EUR/USD без подписи.
4. **Сборка/проверка**: `dotnet build FinanceApp.Blazor/FinanceApp.Blazor.csproj --nologo -v q`; ручная/Playwright-проверка на desktop/tablet viewport (таблицы, панель Fundamentals, скролл, отсутствие горизонтальной переполненности), после проверки остановить локальные процессы и освободить порты 5000/5057/7005.

### 11.8 Порядок и совместимость

1. Backend-модели/helper/миграция/тесты → применить миграцию локально для тестов (не на прод).
2. `TtmCalculator`/`YahooFundamentalsService`/`YahooFundamentalsTimeseries` + тесты (SAP/AAPL/MSFT/STX/KO/JPM, валюта, TTM/FCF).
3. `FundamentalsService`/completeness/hosted service/controller/DTO + тесты S1–S6, merge, JSON.
4. React/Blazor + тесты; сборка и браузерная проверка.
5. Только после зелёных тестов — миграция на сервере и деплой по регламенту `AGENTS.md` (в рамках задания реализации, не №5.2).
6. Обратная совместимость: старый `currency`/`reportedCurrency` не удаляются; новые поля nullable; старые клиенты не ломаются; новые клиенты при `null` не подписывают числа валютой.

## 12. План тестирования

### 12.1 Подход и команды

- Backend: `dotnet test FinanceApp.Core.Tests --nologo` (при итерациях — `--filter` по классу). Известные 8 date-sensitive тестов `YahooQuoteServiceTests`/`FinanzenNetQuoteServiceTests` не связаны с задачей; для них допустимо исключение фильтром, но новые/изменённые тесты Fundamentals должны проходить все.
- Frontend: `npm test` (vitest), `npm run build` (tsc+vite); при наличии сценариев — `npm run test:browser` (Playwright установлен в devDependencies `FinanceApp.Frontend/package.json`).
- Blazor: `dotnet build FinanceApp.Blazor/FinanceApp.Blazor.csproj --nologo -v q`; отдельных bUnit-тестов в репозитории не найдено, поэтому UI-проверка — сборка + ручная/Playwright-проверка на desktop и tablet viewport (ширина таблиц, `min-width:0`, скролл, отсутствие переполнения).
- Для тестов `YahooFundamentalsService` можно использовать существующие inline-JSON builders (как в `YahooFundamentalsTimeseriesTests`/`YahooFundamentalsServiceTests`) и реальные timeseries-фикстуры `FinanceApp.Core.Tests/Fixtures/YahooFundamentalsTimeseries/{AAPL,JPM,KO,MSFT,SAP,STX}_timeseries.json`; для полного SAP-сценария с `summaryDetail.currency=USD` + `financialData.financialCurrency=EUR` нужен отдельный payload с 4 EUR-кварталами (в текущем SAP-тесте legacy income содержит только 1 квартал, см. 3.2 №6).
- Миграционные тесты — по образцу `FinancialPeriodCashFlowPersistenceTests.cs` (проверка модели/содержимого миграции/round-trip через EF).
- Локальную БД для интеграционных проверок обновлять по разделу 10; на прод/внешние сервисы тесты не ходят.

### 12.2 Обновление существующих тестов

| Файл | Почему требуется изменение | Что сделать |
|---|---|---|
| `YahooFundamentalsTimeseriesTests.cs` | SAP-тест `:398-434` фиксирует старую смешанную семантику (`Snapshot.Currency=USD`, `TotalDebt=12345`); currency-тесты `:539-595` проверяют `Snapshot.Currency`; real-fixtures `:662` | Переписать SAP-ожидания: `QuoteCurrency=USD`, `FinancialCurrency=EUR`, `Currency=USD` (deprecated), `TotalDebt`/`CashAndEquivalents` из `financialData` теперь **EUR** и принимаются (или отклоняются только при конфликте `financialDataCurrency != FinancialCurrency`); балансовые агрегаты EUR принимаются; income TTM в SAP-тесте всё ещё `null` из-за 1 квартала; добавить отдельный тест с 4 EUR-кварталами. В `:539-595` заменить проверки `Snapshot.Currency` на `QuoteCurrency`/`FinancialCurrency`, `:556` разделить на «нет Quote» и «нет Financial». В `:662` для AAPL/JPM/KO/MSFT/SAP/STX проверять согласованность `ReportedCurrency` периодов с `FinancialCurrency`/`QuoteCurrency` соответствующего payload |
| `YahooFundamentalsServiceTests.cs` | Currency-тесты `:1124-1313` ожидают `TotalDebt`/`Cash` при mismatch (`:1125-1155`), fallback на summary и др. | Обновить ожидания под `FinancialCurrency`: при `financialDataCurrency != financialCurrency` `TotalDebt`/`Cash`/TTM-fallback → `null` + лог; `summaryDetail.currency` не используется как `FinancialCurrency`; добавить отдельные проверки `QuoteCurrency` (summary/price) и нормализации; в остальных тестах, ожидающих `Fresh`/значения, добавить валюты в payload/хелперы |
| `YahooFundamentalsCashFlowIntegrationTests.cs` | FCF-тесты валют `:443-654` сравнивают со `snapshotCurrency`; SAP `:282-329`; `:581-600` | Перевести сценарии на `FinancialCurrency`: SAP — Quote USD, Financial EUR, FCF/периоды EUR; `:581-600` разделить на «F=USD, кварталы EUR → null» и «Quote=USD, F=EUR → значение»; `:617-636` сохранить как регрессию «свежий annual USD, старый EUR, F=USD»; добавить обратный случай F=EUR → null; JPM-like direct FCF (`:126`) и `:330-441` проверить с явными валютами |
| `YahooFundamentalsTimeseriesCashFlowTests.cs` | Parser-тесты уже проверяют EUR/конфликты (`:277, 349, 408`), но без нормализации регистра | Добавить тест `currencyCode=" eur "`/`"Eur"` → нормализовано `EUR`; существующие конфликтные тесты сохранить; добавить конфликт cash-flow vs balance после нормализации |
| `YahooFundamentalsBalanceSheetCashFlowSeparationTests.cs` | Inline payload без полноценных валют может стать incomplete после введения валютной полноты | Добавить валюты в payload; добавить тест «только cash-flow без валюты → не complete/Fresh» по принятому решению 13.4 |
| `FundamentalsServiceTests.cs` | `:523-604` (currency conflict merge) ожидает старую частичную логику; хелперы снимков без новых валют могут перестать быть fresh | Адаптировать `:523-604` под матрицу 6.4 (известная A/provider `null` теперь skip); в хелперах/фикстурах проставить `QuoteCurrency`/`FinancialCurrency` там, где тест ждёт `Fresh`/complete; добавить S1–S6, legacy, incomplete-переходы (новый файл или этот класс) |
| `FundamentalsServiceCashFlowMergeTests.cs` | Снимки без валют; FCF special rule тестируется только в одной валюте | Добавить валюты в фикстуры; сохранить существующие 6 тестов (same currency); добавить смену `FinancialCurrency` с очисткой старого FCF TTM и периодами другой валюты |
| `FundamentalsControllerCashFlowTests.cs` | JSON-контракт `:17-176` не содержит новых полей | Добавить `quoteCurrency`, `financialCurrency` в snapshot, `reportedCurrency` в earnings; проверить сохранение старого `currency` и null-сериализацию; обновить golden JSON |
| `CatalogFundamentalsRefreshHostedServiceTests.cs` | `SeedSnapshotAsync` (`:406`) создаёт снимок без валют; тест `Run_FreshFundamentals_AreSkipped...` relies on `IsComplete` | Проставить валюты для fresh-снимка; добавить тест «legacy-снимок не skip, вызывает провайдера/refresh»; проверить, что после refresh становится fresh |
| `FinancialPeriodCashFlowPersistenceTests.cs` | Тест миграции проверяет только cash-flow колонки | Добавить проверки новых колонок/модели (см. 12.3 H) |
| `TtmCalculatorTests.cs` | Все текущие тесты выбора должны остаться зелёными; валютных тестов нет | Не менять существующие ожидания; добавить тесты `Selection`/guard (12.3 C) |
| `StockFundamentalsDrawer.test.tsx` / `.interaction.test.tsx` | Фикстуры `snapshot`/`earnings` не содержат новых полей, TS-типы поменяются | Обновить фикстуры (`quoteCurrency`, `financialCurrency`, `reportedCurrency`), добавить тесты (12.3 I) |
| React-моки `IndexConstituentsPanel.*.test.tsx` | Мокают `StockFundamentalsDrawer` (`:65`/`:36`) и типы | Проверить компиляцию/тесты после изменения типов; при необходимости обновить фикстуры |

### 12.3 Новые тесты Backend

**A. Helper нормализации (`FundamentalsCurrencyTests`, новый файл):**
- `Normalize`: `null`/`""`/`"  "` → `null`; `" usd "` → `"USD"`; `"Eur"` → `"EUR"`; `GBp`/`GBX` — по зафиксированному решению (отдельный токен/канонический код), без молчаливого превращения в `GBP` с прежним числом.
- `Matches`: обе непусты и равны; `null` не равен `USD`; `null`/`null` не «матч» для приёма значений.
- `IsLegacySnapshot`: `QuoteCurrency=null, FinancialCurrency=null, Currency="USD"` → true; любое из новых полей заполнено → false; все три null → false.
- `ComposeDeprecatedCurrency`: `USD/EUR → USD`; `null/EUR → EUR`; `null/null → null`.

**B. `YahooFundamentalsService` — определение валют и сборка (`YahooFundamentalsServiceCurrencyTests`):**
1. **SAP full:** `summaryDetail.currency=USD`, `financialData.financialCurrency=EUR`, 4 EUR legacy income-квартала, EUR timeseries balance/cashflow: `QuoteCurrency=USD`, `FinancialCurrency=EUR`, `Currency=USD`; `MarketCap`/`EV` — Quote USD; `TotalDebt`/`CashAndEquivalents` — Financial EUR; income TTM (`RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm`) — суммы EUR; `FreeCashFlowTtm` — EUR; `TotalAssets`/`TotalLiabilities` — EUR; fallback `financialData.totalRevenue/ebitda/freecashflow` EUR принимается, если расчётный TTM отсутствует; ни одно EUR-значение не подписано USD.
2. **SAP-конфликт:** `summaryDetail.currency=USD`, `financialData.financialCurrency=USD`, timeseries-периоды EUR → `FinancialCurrency=USD`, `financialData` USD-значения принимаются, balance EUR → `TotalAssets`/`TotalLiabilities=null` + лог, FCF EUR → `FreeCashFlowTtm=null` (или fallback USD из `financialData` только если TTM null), Quote USD не влияет на финансовую проверку.
3. **SAP с `totalDebt` при mismatch:** `financialDataCurrency=EUR`, `FinancialCurrency=USD` (из `defaultKeyStatistics` или периодов) → `TotalDebt`/`Cash=null` + лог; проверка не зависит от `QuoteCurrency`.
4. **AAPL/KO/MSFT/STX/JPM:** параметризованные тесты на основе реальных timeseries-фикстур + inline quoteSummary (USD/USD): `QuoteCurrency=FinancialCurrency=USD`, периоды сохраняют `ReportedCurrency=USD`, снимок complete/Fresh (по критериям), значения FCF/баланса/периодов соответствуют текущим регрессиям (AAPL exponent/asOfDate, JPM direct FCF без CapEx `:126` и JPM completeness `:437`, KO/STX/MSFT — без дублей и без смешения).
5. **Нет `summaryDetail.currency`:** `QuoteCurrency=null`; `financialData.financialCurrency` **не** становится Quote; `MarketCap`/`EV` — по принятому решению (рекомендуется число с `QuoteCurrency=null`, без подписи; альтернатива — `null`), financial-группа может быть заполнена при известной `FinancialCurrency`.
6. **Нет `financialData.financialCurrency`:** fallback на `defaultKeyStatistics.financialCurrency`; если нет и там — `FinancialCurrency=null`; `financialData`-значения отклоняются (`null` + лог); fallback из периодов — только если принято решение 5.3/13.4 (тест по выбранному варианту).
7. **`price` модуль (если добавляется):** приоритет `price.currency` для Quote и `price.financialCurrency` для Financial; отсутствие `price` не ломает парсинг.
8. **Нормализация из payload:** `" eur "`, `"usd"` в summary/financial/legacy/timeseries → в снимке/периодах нормализованные коды (`EUR`/`USD`), сравнения не ломаются.
9. **Fallback `FinancialCurrency` из периодов (если включён):** все денежные периоды с одной непустой валютой → берётся; есть период с другой валютой или `null` → `null`; не применяется для `QuoteCurrency`; не затирает явный `financialData.financialCurrency`.
10. **Пустой/невалидный ответ:** нет meaningful-данных с известной валютой → `Failure`, upsert не вызывается; снимок только с quote при отсутствии финансовой валюты — не `Fresh`/incomplete по принятому решению.

**C. TTM/FCF валютные тесты** (расширение `TtmCalculatorTests`/`YahooFundamentalsCashFlowIntegrationTests` + новый `TtmCurrencyGuardTests`):
- Все строки таблицы 8.3 — отдельные кейсы:
  - 4 квартала USD, F=USD → значение; 4 квартала EUR, F=EUR, Quote USD → значение EUR;
  - 4 квартала EUR, F=USD → `null` + причина;
  - 3 USD + 1 EUR, F=USD → `null`;
  - 4 `null`, F=USD → `null` (фиксирует отличие от старого FCF-поведения);
  - `null` + 3 USD → `null`;
  - 4 последних USD + более старый EUR-квартал → значение (старый не проверяется);
  - 4 USD-квартала + более старый annual EUR → значение по кварталам;
  - annual fallback USD/F=USD → значение; annual EUR/F=USD → `null`; свежий annual USD + старый annual EUR/F=USD → значение; тот же набор при F=EUR → `null` (старый annual не пробуется);
  - дубликат даты с одинаковым значением и валютами USD/EUR (в любом порядке в группе, в т.ч. не первый элемент) → `null`;
  - future-dated quarterly group → `null`, при этом проверка использует тот же `asOfUtc`, что и расчёт (регрессия на отсутствие `asOfUtc` в старом `GetLatestConsecutiveQuarters`);
  - per-metric выбор: `Revenue` есть в 4 кварталах USD, `NetIncome` отсутствует в одном квартале и берётся из annual EUR → `RevenueTtm` значение, `NetIncomeTtm=null`; проверить, что валютные наборы не смешиваются между метриками;
  - FCF: те же кейсы на периодах с Cash Flow индикаторами; balance-only периоды (включая самый свежий) не участвуют; cash-flow только EUR при F=EUR и Quote USD → значение; при F=USD → `null`; FCF annual fallback проверяет валюту выбранного annual group; fallback `financialData.freecashflow` применяется только при `financialDataCurrency == F` и только когда расчётный FCF `null` (в т.ч. если расчётный отклонён по валюте); при несовпадении — `null` + лог;
  - income TTM не использует timeseries cash-flow/balance (регрессия).
- Проверка логов: структурированные сообщения содержат symbol/metric/dates/currencies/expected; проверка через тестовый logger (как в существующих тестах).

**D. Периоды, legacy/timeseries merge (`FundamentalsPeriodCurrencyMergeTests` + обновление существующих):**
- `BuildPeriods` legacy:
  - income EUR + balance USD на одном ключе → income-значения и `ReportedCurrency=EUR` сохранены, balance-значения отклонены + лог;
  - income без валюты + balance USD (income-значения уже есть) → значения не переподписаны, `ReportedCurrency=null`, balance отклонён + лог;
  - period без значений + statement USD → валюта устанавливается, значения принимаются;
  - income/balance/cashflow все EUR → объединены, `ReportedCurrency=EUR`;
  - все `null` → объединены, `ReportedCurrency=null`;
  - `currencyCode=" eur "` и `"EUR"` → одна валюта, нормализованное хранение;
  - `ResolveFreeCashFlow` (direct FCF > OCF+CapEx) и fallback `totalLiab`/`totalLiabilities` не зависят от валютных правил;
  - конфликт валют `income EUR + cashflow USD` → cashflow-значения отклонены, income сохранён.
- `MergeTimeseriesPeriods`:
  - existing known USD / provider USD → обновление balance/cash-flow, конфликты логируются (`ApplyBalanceSheetValue`);
  - existing known USD / provider EUR → provider-период пропущен целиком, existing сохранён, лог;
  - existing `ReportedCurrency=null` с legacy-значениями (Revenue/NetIncome) / provider USD → пропуск, значения и `null` не меняются, лог (регрессия на текущую переподписку `:682-711`);
  - existing `ReportedCurrency=null` без денежных значений / provider USD → валюта установлена, значения заполнены;
  - новый ключ → период создаётся с нормализованной валютой provider;
  - `eur`/`EUR` — совпадение после нормализации.
- `FundamentalsService.MergePeriod` (матрица 6.4) — отдельный тест на каждую строку:
  - known A / provider A: merge, restatement заменяет непустые значения, FCF special rule, лог balance-конфликтов;
  - known A / provider B: skip, existing без изменений;
  - known A / provider `null`: денежные значения provider не применяются (текущий дефект);
  - `null` + existing-значения / provider B: skip, `ReportedCurrency` остаётся `null`;
  - `null` без значений / provider B: валюта B, значения приняты;
  - `null` / `null`: merge, валюта `null`;
  - incomplete (`advanceFetchedAt=false`): переходы валют запрещены, при совпадающей валюте можно дозаполнить отсутствующие поля;
  - нормализация `usd`/`USD`;
  - переопубликованные данные того же периода в той же валюте заменяют старые значения; переопубликованные в другой валюте — skip + лог;
  - `RefreshFundamentalsAsync_DuplicateExistingPeriods...` (`:955`) остаётся зелёным; добавить вариант с дубликатами разных валют.

**E. Earnings currency:**
- `MergeEarningsEvent` (`:657-681`): обе валюты same → merge всех полей; A/B разные → `Eps*`/`Revenue*` existing сохранены, метаданные обновлены, лог; existing A/provider null → денежные поля provider не применяются; existing null с денежными значениями/provider B → не переподписано; existing null без значений/provider B → валюта B + значения; обе null → merge.
- `BuildEarningsEvents` контроллера (`:137-205`): calendar-only событие получает revenue из fiscal-периода → получает `ReportedCurrency` периода; период с `null` валютой → revenue не переносится (или переносится без подписи — по решению, зафиксировать тестом); конфликт валют события и периода → revenue не переносится; прямое событие с `ReportedCurrency` маппится в DTO.
- `YahooFundamentalsService.BuildEarningsEvents`: если в payload есть валюта earnings — читается и нормализуется; если нет — `null`, не берётся из Quote/Financial.

**F. Жизненный цикл снимка S1–S6 (`FundamentalsServiceCurrencySplitTests`, новый файл):**
- S1–S6 (complete) — по строке таблицы 7.3: проверить итоговые `QuoteCurrency`, `FinancialCurrency`, `Currency`, значения обеих групп, что старые значения заменённой группы (включая `null` в provider) не сохранились, неизменённая группа обновилась по `provider ?? existing`, периоды слиты отдельно.
- S5: provider без Quote (Q существовала) → `MarketCap`/`EV` и `QuoteCurrency` не меняются; provider без Financial → финансовые поля и `FinancialCurrency` не меняются; provider без обеих валют, но с числами → числа не применяются; provider только с периодами с явной валютой → периоды могут слиться по правилам раздела 6.
- S6 legacy: `QuoteCurrency=null, FinancialCurrency=null, Currency="EUR"`; complete с Q=USD/F=EUR → обе группы заменены значениями provider, `Currency=USD`, старые значения не перенесены; incomplete → поля/валюты/`Currency` не изменены, state `Stale`; provider с валютой только одной группы → переход только этой группы; provider с обеими `null` → без изменений; `GetFundamentalsAsync` на legacy не считает его fresh и вызывает провайдера; `CatalogFundamentalsRefreshHostedService` не skip-ает legacy.
- Новый снимок (existing=null): complete — валюты/поля сохранены, `Currency=Q ?? F`; incomplete — `FetchedAtUtc`/периоды/события = Epoch, `Stale`, валюты сохранены.
- Partial/existing same known currency: отсутствующие поля provider `null` сохраняют existing; FCF special rule (provider cash-flow периоды → FCF заменяется включая `null`; без cash-flow — existing сохраняется); `FetchedAtUtc` не двигается.
- Partial/existing другая валюта: группа не меняется, валюта не меняется, `FetchedAtUtc` не двигается; лог.
- Failed provider: снимок и валюты без изменений; `Unavailable`/`Stale` как сейчас.
- Warning/логи: проверить структурированные записи логгера для каждого перехода/пропуска; при введении `CurrencyWarning` — проверить его наличие/содержимое для legacy и конфликтов.

**G. API/JSON:**
- `FundamentalsController` ответ содержит `snapshot.currency`, `snapshot.quoteCurrency`, `snapshot.financialCurrency`, `periods[].reportedCurrency`, `earningsEvents[].reportedCurrency`, `state`, `warningMessage`; null-поля присутствуют/сериализуются по текущему контракту (как в `Get_SerializesCashFlowFieldsWithExpectedJsonContract`); старые ключи не переименованы/не удалены.
- `Snapshot.Currency` fallback: при `Currency=null, QuoteCurrency="USD"` DTO отдаёт `currency="USD"`, при legacy — сохранённый `Currency`.
- `StocksController.GetAll(includeCatalog:true)`: если добавляется `MarketCapCurrency`, проверить значение из `snapshot.QuoteCurrency` и отсутствие утечки валюты отчёности в `MarketCap`.
- `GetEarningsCalendar`: регрессия — контракт не изменился (нет revenue/валюты).

**H. Миграция/модель:**
- `AppDbContext` model: `QuoteCurrency`, `FinancialCurrency`, `EarningsEvent.ReportedCurrency` — nullable, max length 8; `Currency`/`ReportedCurrency` прежние.
- Миграция: `Up` содержит только три `AddColumn<string>` nullable maxLength 8, без `defaultValue`, без `migrationBuilder.Sql`/UPDATE/backfill; `Down` удаляет только эти три колонки; `FinancialPeriods.ReportedCurrency` не затрагивается.
- EF round-trip (по образцу `FinancialPeriod_CashFlowComponents_RoundTripThroughEfCore`): сохранение/чтение снимка с `QuoteCurrency=USD/FinancialCurrency=EUR/Currency=USD`, события с `ReportedCurrency=EUR`, снимка legacy (`Currency` заполнен, новые `null`).

### 12.4 Frontend/Blazor тесты

**React (`StockFundamentalsDrawer.test.tsx`, `.interaction.test.tsx`):**
- `formatCompactFinancialValue` / `getFundamentalsNumberDisplay`: `null`/`undefined` → «—», значение с валютой/без валюты, отрицательные значения (существующие тесты сохранить).
- Снимок с `quoteCurrency="USD"`, `financialCurrency="EUR"`: карточки `MarketCap`/`Enterprise Value` показывают «USD», карточки `Total Debt`, `Cash`, `TTM Revenue/Net Income/EBITDA/FCF`, `Total Assets/Liabilities` — «EUR» (не `snapshot.currency`).
- `snapshot.currency="USD"` (legacy), `quoteCurrency=null`, `financialCurrency=null`: новые поля показываются без кода валюты (не подставлять старый `Currency`), предупреждение/legacy-состояние — по принятому решению.
- Earnings: `RevenueEstimate`/`RevenueReported` форматируются с `record.reportedCurrency` (USD/EUR), при `null` — без кода; смешанные периоды (annual USD, quarterly EUR) в таблице периодов подписаны каждый своей валютой (регрессия `FINANCIAL_COLUMNS`).
- Warning: `warningMessage`/`currencyWarning` отображаются; stale/incomplete тексты не сломаны.
- Моки API-ответов/фикстуры обновлены под новые поля; `npm run build` (tsc) проходит.

**Blazor:**
- Сборка `FinanceApp.Blazor` без предупреждений/ошибок.
- Ручная/Playwright-проверка панели Fundamentals (каталог/отслеживаемые/портфель): карточки Q/F, таблицы периодов с `ReportedCurrency`, earnings revenue с `ReportedCurrency`/без, предупреждение, отсутствие переполнения таблиц на desktop/tablet; удаление мёртвых классов не ломает `PortfolioDetail`.
- Проверка, что старый JSON (`currency` без новых полей) не ломает десериализацию Blazor-классов (новые поля nullable).

### 12.5 Матрица фикстур

| Фикстура | Тип проверки | Ключевые ожидания |
|---|---|---|
| SAP | `SAP_timeseries.json` + отдельный quoteSummary payload (USD quote, EUR financial, 4 EUR legacy-квартала) | Quote USD / Financial EUR; EUR-значения не под USD; TTM/FCF считаются только в EUR; balance aggregates EUR; конфликт `financialDataCurrency` отклоняет поля; SAP legacy 1-квартал — TTM `null` |
| AAPL | `AAPL_timeseries.json` | USD/USD; exponent/asOfDate парсинг; периоды и снимок согласованы; валюта не теряется при merge |
| MSFT | `MSFT_timeseries.json` | USD/USD; complete/Fresh по новым критериям; дубликаты/кварталы без изменений |
| STX | `STX_timeseries.json` | USD/USD; согласованность периодов/снимка, отсутствие ложных конфликтов |
| KO | `KO_timeseries.json` | USD/USD; cash-flow/FCF и balance-периоды; currency checks не ломают TTM |
| JPM | `JPM_timeseries.json` | USD/USD; direct FCF без CapEx сохраняется; completeness по balance criterion; currency split не меняет значения |

### 12.6 Критерии завершения тестирования

- Все новые и обновлённые тесты зелёные; из известных падений допустимы только 8 date-sensitive тестов `YahooQuoteServiceTests`/`FinanzenNetQuoteServiceTests` (явно перечислены в отчёте о выполнении).
- Нет пропущенных/отключённых тестов Fundamentals; тесты покрывают все строки таблиц разделов 7.3, 8.3, 12.3 и матрицу фикстур 12.5.
- `dotnet build` Blazor и `npm run build`/`npm test` проходят; ручная/Playwright-проверка desktop/tablet выполнена; после проверки процессы остановлены, порты 5000/5057/7005 свободны.
- Логи/предупреждения о валютных конфликтах проверены; отсутствуют случаи молчаливой подписи чужой валютой.

## 13. Последовательность следующих заданий, критерии готовности и открытые вопросы

### 13.1 Рекомендуемая последовательность заданий

Задания ниже — предлагаемая нарезка реализации; каждое завершается сборкой и тестами, без push/deploy, если это не указано явно. Между 5.3 и 5.5 нельзя выкатывать промежуточную версию API, которая пишет/читает несогласованные валюты.

1. **Задание 5.3 — Схема, helper, модели, `TtmCalculator` selection.**
   - `CompanyFundamentalsSnapshot.QuoteCurrency/FinancialCurrency`, `EarningsEvent.ReportedCurrency`; helper `FundamentalsCurrency` (нормализация, `Matches`, `IsLegacySnapshot`, `ComposeDeprecatedCurrency`); EF-конфигурация и миграция `AddCurrencySplitToFundamentals` (nullable, без backfill); тесты helper, модели, миграции (разделы 10, 12.3 A/H).
   - `TtmCalculator`: `CalculateWithSelection`/`CalculateQuarterlyWithSelection` (выбранные периоды, единый `asOfUtc`) и `TtmCurrencyGuard`; существующие методы/тесты не ломаются; новые тесты выбора/guard (12.3 C).
   - Критерий выхода: все существующие тесты зелёные (кроме известных date-sensitive), миграция проверена локально, поведение API не изменено.
2. **Задание 5.4 — `YahooFundamentalsService`/`YahooFundamentalsTimeseries`: разделение валют при парсинге и TTM/FCF.**
   - Определение `QuoteCurrency`/`FinancialCurrency` (5.3, с учётом решений по 13.4 №2–№3); `financialData.totalDebt/totalCash` и fallback под проверкой `financialCurrency`; balance aggregates по `financialCurrency`; income TTM и FCF TTM через `TtmCalculator` selection + guard; legacy `BuildPeriods` (6.2), `MergeTimeseriesPeriods` (6.3), `BuildEarningsEvents` (9.3); нормализация timeseries.
   - Минимальный pass-through новых полей в `FundamentalsService.UpsertSnapshotAsync`/`MergePeriod`/`MergeEarningsEvent` (чтобы снимок/периоды/события не теряли валюты уже на этом этапе), без полной матрицы S1–S6; обновить существующие тесты SAP/currency/FCF и добавить тесты 12.3 B–E.
   - Критерий выхода: SAP-дефект закрыт на уровне провайдера, TTM/FCF не смешивают валюты, старые тесты адаптированы и зелёные.
3. **Задание 5.5 — `FundamentalsService`, completeness, API/DTO.**
   - Полная матрица S1–S6 и групповая замена в `UpsertSnapshotAsync` (раздел 7), матрица `MergePeriod` (6.4), валютные правила `MergeEarningsEvent` (11.4), `FundamentalsCompleteness`/Fresh/legacy (11.3 п.8), `CatalogFundamentalsRefreshHostedService` (эффект legacy refresh), `FundamentalsController` DTO/JSON/`BuildEarningsEvents` (11.5), предупреждения/логи (по решению №6).
   - Тесты S1–S6, legacy, partial/incomplete/failed, merge, API JSON, hosted service (12.3 F/G).
   - Критерий выхода: снимок и периоды обновляются по правилам разделов 6–7, legacy не считается Fresh, API аддитивно отдаёт новые поля, все тесты зелёные.
4. **Задание 5.6 — React, Blazor, потребители.**
   - React: типы, `StockFundamentalsDrawer` (Q/F для карточек, `reportedCurrency` для earnings, предупреждения), `help/content.ts`, тесты (12.4).
   - Blazor: `StockFundamentalsPanel`, private DTO, удаление мёртвых классов `PortfolioDetail.razor`, отображение валюты в каталоге (по решению №9), проверка таблиц/скролла на desktop/tablet.
   - Потребители по решениям №9–№10: `StocksController` каталог/`StockCatalog`, `StockTechnicalAnalysisService`; сборка Blazor, `npm test`, `npm run build`, ручная/Playwright-проверка.
   - Критерий выхода: UI не подписывает EUR-значения USD и наоборот; старый `currency` в API сохранён; браузерная проверка пройдена.
5. **Задание 5.7 — Выкатка (после приёмки 5.3–5.6).**
   - Read-only аудит БД (10.4), применение миграции на сервере вручную (`dotnet ef database update ... --connection` или SQL + запись в `__EFMigrationsHistory`), затем деплой API/фронтенда по `.github/workflows/deploy.yml`.
   - Наблюдение за фоновым обновлением legacy-снимков (батчи, логи валютных конфликтов/пропусков), проверка ключевых бумаг (SAP, AAPL, MSFT, STX, KO, JPM) через API/UI; при проблемах — откат кода до отката колонок (10.3).
   - Критерий выхода: миграция применена и отражена в `__EFMigrationsHistory`; новые поля заполняются; SAP/другие бумаги корректны; порты локально свободны.

### 13.2 Критерии приёмки реализации (acceptance criteria)

- **SAP:** при `summaryDetail.currency=USD`, `financialData.financialCurrency=EUR`, EUR-периодах в API/БД `quoteCurrency=USD`, `financialCurrency=EUR`; `MarketCap`/`EnterpriseValue` — USD; `TotalDebt`, `CashAndEquivalents`, TTM-поля, `FreeCashFlowTtm`, `TotalAssets`, `TotalLiabilities` — EUR или `null`; ни одно EUR-значение не отображается как USD; 4 EUR-квартала дают EUR-TTM/FCF (если проходят правила `TtmCalculator`).
- **Периоды:** для каждого периода и earnings-события валюта хранится отдельно; при слиянии невозможно переподписать legacy-значения валютой provider или смешать statement’ы разных валют; переопубликованные данные в той же валюте обновляются, в другой — отклоняются с логом.
- **Снимок:** реализованы S1–S6; при смене валюты группы старые значения не сохраняются; incomplete/failed ответы не выполняют переходы валют и не двигают `FetchedAtUtc`; legacy-снимки не считаются Fresh и обновляются до раздельных валют; новый `Currency` = `QuoteCurrency ?? FinancialCurrency` (только для новых/обновлённых строк).
- **TTM/FCF:** проверяются все фактически выбранные периоды (включая дубликаты), с единым `asOfUtc`; неизвестная валюта (`null`) не проходит строгую проверку; более старые невыбранные периоды не блокируют; annual fallback проверяет только выбранный annual group; income TTM только из legacy income, FCF TTM только из Cash Flow периодов.
- **API:** `currency` сохранён для обратной совместимости; добавлены `quoteCurrency`, `financialCurrency`, `earningsEvents[].reportedCurrency`; JSON-контракт покрыт тестом; старые клиенты не ломаются.
- **UI:** React и Blazor используют Q/F для карточек снимка, `reportedCurrency` для периодов и earnings; неизвестная валюта не подменяется; предупреждения о валютных конфликтах/legacy доступны пользователю (по решению №6); мёртвые классы удалены.
- **Миграция:** только nullable-колонки, без backfill; миграция применяется вручную на сервере с записью в `__EFMigrationsHistory`; порядок «миграция → код»; откат безопасен.
- **Качество:** новые/изменённые тесты покрывают разделы 7.3, 8.3, 12.3–12.5; сборка API/Blazor/React без ошибок; известные 8 date-sensitive тестов не учитываются как регрессия; после проверки локальные процессы остановлены, порты 5000/5057/7005 свободны.

### 13.3 Проверка перед завершением каждого задания

- Остановить локальные `FinanceApp.API`/`FinanceApp.Blazor` перед сборкой (блокируют `bin/`), после проверки — остановить и освободить порты.
- `dotnet build 'C:\Projekts\FinanceApp\FinanceApp.Blazor\FinanceApp.Blazor.csproj' --nologo -v q`; `dotnet test FinanceApp.Core.Tests --nologo` (при необходимости `--filter`); `npm test` и `npm run build` в `FinanceApp.Frontend`; браузерная проверка desktop/tablet для UI-задач.
- Не использовать PowerShell `Get-Content`/`Set-Content` для UTF-8 с кириллицей; править файлы инструментами `edit`/`write`.
- Для заданий с миграцией явно сообщать пользователю: на сервере миграция автоматически не применяется, её нужно применить отдельно и добавить запись в `__EFMigrationsHistory` при ручном SQL.
- Не коммитить/не пушить/не деплоить в рамках исследовательских/локальных заданий; в рабочей копии не удалять чужие незакоммиченные файлы.

### 13.4 Открытые вопросы (согласовать до кодирования)

1. **Финальные имена и контракт полей.** Утвердить `QuoteCurrency`, `FinancialCurrency`, `EarningsEvent.ReportedCurrency` и JSON-имена (`quoteCurrency`, `financialCurrency`, `reportedCurrency`); срок жизни deprecated `currency`/`reportedCurrency` в API; нужно ли когда-либо удалять старый `Currency`.
2. **`GBp`/`GBX` и модуль `price`.** Хранить `GBp`/`GBX` отдельными каноническими токенами без пересчёта чисел (предложение 5.4) или ввести единицу/множитель как в `QuoteCurrencyMetadata`? Добавлять ли модуль `price` в запрос Yahoo для `price.currency`/`price.financialCurrency` и каков приоритет источников?
3. **Fallback `FinancialCurrency` из периодов.** Если `financialData.financialCurrency`/`defaultKeyStatistics.financialCurrency` пусты, выводить ли `FinancialCurrency` из согласованных периодов (5.3 п.4) и считать ли такой снимок complete/Fresh? Не ослабляет ли это проверку при неполном наборе периодов?
4. **Критерии `FundamentalsCompleteness`/`Fresh`.** Должен ли снимок с финансовыми данными без `FinancialCurrency` (или с `MarketCap`/`EV` без `QuoteCurrency`) быть неполным/`Stale`? Считать ли legacy-снимки принудительно требующими refresh; нужно ли ограничивать/планировать массовый фоновый refresh legacy-строк?
5. **Строгий режим для `null`-валюты.** Всегда отклонять значения/TTM с неизвестной валютой (предложение) или на время миграции допускать явный логируемый legacy-режим совместимости? Что делать с периодами, где валюта отсутствует у части statement’ов?
6. **Канал валютных предупреждений.** Добавить аддитивное поле в API (`CurrencyWarning`/`Warnings`) и показывать в React/Blazor, или ограничиться `WarningMessage`/логами? Должен ли `Fresh`-снимок с частично неизвестной валютой иметь предупреждение?
7. **Валюта `EarningsEvent`.** Источник: поле валюты из Yahoo earnings-модулей (если оно реально возвращается), валюта fiscal-периода при переносе `Revenue*`, или всегда `null` до появления источника? Нужно ли показывать валюту EPS?
8. **Хранение причин конфликтов между запросами.** Сохранять ли валютные конфликты/предупреждения в БД (новая таблица/поле) или вычислять/логировать на каждом refresh? Как показывать пользователю после перезагрузки страницы?
9. **`Stock.MarketCap`/`PeRatio` в каталоге.** Добавлять ли `MarketCapCurrency` из `QuoteCurrency` в ответ каталога и UI; оставить фильтр/гистограмму в «сырых» единицах с подписью или переработать пороги/корзины с учётом валюты (без FX-конвертации)?
10. **Технический скоринг.** Отключать ли финансовые факторы и мультипликаторы для legacy/неизвестной валюты, передавать ли Q/F в `FundamentalsSnapshotInput`, как это влияет на Score/Confidence и существующие тесты/пользовательские ожидания?
11. **Backfill/нормализация старых данных.** Оставить старые `Currency`/`ReportedCurrency` без изменений до refresh или выполнить отдельный audited data-fix (нормализация регистра/пробелов, заполнение `ReportedCurrency` там, где это доказуемо безопасно, очистка дублей)? Нужен ли разовый SQL-скрипт после аудита 10.4?
12. **Legacy-отображение и мёртвый код.** Показывать ли в UI старый `Currency` для legacy-снимка до refresh или «—» + предупреждение? Удалять ли неиспользуемые private-классы Fundamentals в `PortfolioDetail.razor:1233-1289` в рамках задания 5.6 (рекомендуется) или отдельно?
