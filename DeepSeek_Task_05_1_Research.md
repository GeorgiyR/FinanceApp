# Исследование №5.1 — разделение валюты биржевой котировки (Quote Currency) и валюты финансовой отчётности (Reported Currency) в подсистеме Fundamentals

**Дата:** 2026-12-28  
**База (HEAD):** `7cb416b59370c77c1a94bc33a49da5e8de4b1513` (`main`, `тест`)  
**Режим:** только исследование. Исходный код, модели, DTO, EF-конфигурация, миграции, БД, React, Blazor не изменялись; commit/push/deploy не выполнялись.

---

## 1. Краткое резюме

1. В подсистеме Fundamentals сейчас есть только одно поле валюты на снимок — `CompanyFundamentalsSnapshot.Currency` — и одно поле на период — `FinancialPeriod.ReportedCurrency`.
2. `Snapshot.Currency` фактически заполняется **валютой биржевой котировки**: приоритет `summaryDetail.currency` → `financialData.financialCurrency` → `defaultKeyStatistics.financialCurrency` (`YahooFundamentalsService.cs:467-470`). При этом `Snapshot.Currency` подписывает **все** денежные поля снимка, включая фундаментальные показатели из `financialData` и TTM-метрики из отчётности.
3. Для компаний, у которых валюта котировки не совпадает с валютой отчётности (эталонный пример — SAP: ADR/листинг в USD, отчётность в EUR), это приводит к смешению валют:
   - `TotalDebt` и `CashAndEquivalents` из `financialData` (EUR) попадают в снимок и подписываются `Snapshot.Currency` (USD);
   - `TotalAssets`/`TotalLiabilities` из timeseries (EUR) **не попадают** в снимок, потому что сравниваются с `Snapshot.Currency` (USD), а не с валютой отчётности;
   - fallback-показатели `financialData` (`totalRevenue`, `ebitda`, `freecashflow`, EUR) отбрасываются из-за несовпадения с `Snapshot.Currency` (USD);
   - TTM `RevenueTtm`/`NetIncomeTtm`/`EbitdaTtm`/`OperatingIncomeTtm`, рассчитанные из legacy-отчётности (EUR), **не проверяются** на совместимость с `Snapshot.Currency` и при наличии 4 кварталов попадут в снимок с подписью USD;
   - `FreeCashFlowTtm` проверяется на совместимость с `Snapshot.Currency` (USD), то есть корректная EUR-отчётность о Cash Flow тоже отбрасывается.
4. В коде уже есть частичные, но разрозненные механизмы разделения валют:
   - `YahooQuoteService` читает `meta.currency` (котировка) и `meta.financialCurrency` (отчётность/оценки) раздельно (`YahooQuoteService.cs:230-231`);
   - `QuoteCurrencyMetadata` (`StockQuoteConversionService.cs:183-212`) и `StockHistoricalPrice` (`QuoteCurrency`, `FinancialCurrency`, `NormalizedQuoteCurrency`) — пример раздельного хранения;
   - `YahooFundamentalsTimeseriesParser` строго требует `currencyCode` у каждого факта и отбрасывает конфликтующие значения/периоды;
   - в `FundamentalsService.MergePeriod` есть защита от конфликта валют при слиянии периода.
   Однако эти механизмы не сведены к единой модели валют и используют `Snapshot.Currency` как «универсальную» валюту снимка.
5. Рекомендуемая целевая архитектура — **две независимые валютные группы снимка**:
   - `QuoteCurrency` — валюта рыночных/котировочных метрик (`MarketCap`, `EnterpriseValue`);
   - `FinancialCurrency` — валюта фундаментальных/отчётных метрик снимка (`TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm`, `FreeCashFlowTtm`, `TotalAssets`, `TotalLiabilities`);
   - `FinancialPeriod.ReportedCurrency` остаётся валютой всех денежных полей периода; вводится строгая проверка согласованности валют между legacy-модулями (income/balance/cashflow) и нормализация кодов;
   - для `EarningsEvent` добавляется собственная валюта отчётных/прогнозных доходов (Yahoo отдаёт `currency` в `earningsHistory`, сейчас поле игнорируется);
   - API сохраняет обратную совместимость: старое поле `currency` остаётся (deprecated), добавляются `quoteCurrency` и `financialCurrency`;
   - UI (React и Blazor) используют `quoteCurrency` для рыночных карточек, `financialCurrency` для фундаментальных карточек и `reportedCurrency` для периодов; при отсутствии валюты число показывается без кода валюты, при конфликте — без «переклеивания» ярлыка;
   - при смене валюты в БД обновляется только вся группа целиком (значения + валюта), старые значения никогда не переподписываются новой валютой.

---

## 2. Границы и методика

**Входит в исследование:**
- модели `CompanyFundamentalsSnapshot`, `FinancialPeriod`, `EarningsEvent`;
- EF-конфигурация и миграции Fundamentals;
- парсинг Yahoo Finance: `quoteSummary` (`summaryDetail`, `financialData`, `defaultKeyStatistics`, `price`), legacy-модули (`incomeStatementHistory`, `balanceSheetHistory`, `cashflowStatementHistory` и quarterly-варианты), `fundamentals-timeseries`;
- сборка снимка, расчёт TTM, слияние периодов и сохранение в БД;
- API DTO/контроллер Fundamentals;
- отображение Fundamentals в React и Blazor;
- существующие тесты и фикстуры.

**Не входит:** изменение кода, миграций, БД, production-окружения; конвертация валют (FX) как продуктовая функция.

**Методика:** статический анализ исходников, Git-истории, тестов и фикстур (`SAP_timeseries.json`). Публичные запросы к Yahoo Finance не выполнялись; семантика источников подтверждена кодом, комментариями, тестами и фикстурами репозитория.

---

## 3. Фактическое состояние (as-is)

### 3.1 Модели и база данных

**`CompanyFundamentalsSnapshot`** (`FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs:10-43`):
- денежные поля: `MarketCap`, `EnterpriseValue`, `TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm`, `FreeCashFlowTtm`, `TotalAssets`, `TotalLiabilities` — все `decimal?`;
- мультипликаторы: `PeRatio`, `ForwardPeRatio`, `PbRatio`, `DividendYield` — `decimal?` (безразмерные);
- валюта: `public string? Currency { get; set; }` — **nullable**, одна строка на весь снимок, без XML-документации о семантике;
- метаданные: `SourceSymbol`, `Source`, `AsOfDate`, `FetchedAtUtc`;
- навигация: `Periods`, `EarningsEvents`.

**`FinancialPeriod`** (`FinanceApp.Core/Models/FinancialPeriod.cs:9-46`):
- денежные поля: `Revenue`, `OperatingIncome`, `NetIncome`, `Ebitda`, `TotalDebt`, `TotalAssets`, `TotalLiabilities`, `OperatingCashFlow`, `CapitalExpenditures`, `FreeCashFlow` — `decimal?`;
- на акцию: `EpsReported`, `EpsEstimate` — `decimal?` (валюта отчётности на акцию);
- валюта: `public string? ReportedCurrency { get; set; }` — **nullable**, одна строка на период;
- XML-комментарии для OCF/CapEx/FCF явно указывают `in ReportedCurrency` (`FinancialPeriod.cs:27-40`); для остальных денежных полей комментариев о валюте нет, но фактически они используют ту же `ReportedCurrency`;
- `Source`, `AsOfDate`, `FetchedAtUtc`, `SnapshotId`.

**`EarningsEvent`** (`FinanceApp.Core/Models/EarningsEvent.cs:10-31`):
- `EpsEstimate`, `EpsReported`, `RevenueEstimate`, `RevenueReported` — `decimal?`;
- **поля валюты отсутствуют**; при парсинге `earningsHistory` поле `currency` из Yahoo не читается (`YahooFundamentalsService.cs:1257-1288`).

**EF-конфигурация** (`FinanceApp.Data/Data/AppDbContext.cs:872-953`):
- `FundamentalsSnapshots.Currency`: `HasMaxLength(8)`, nullable (`AppDbContext.cs:876`); длина `varchar(8)`.
- Денежные поля снимка: `decimal(28,2)` (`AppDbContext.cs:883-899`); мультипликаторы `decimal(18,4)`, `DividendYield` `decimal(18,6)`.
- `FinancialPeriods.ReportedCurrency`: `HasMaxLength(8)`, nullable (`AppDbContext.cs:911`); денежные поля `decimal(28,2)`, EPS `decimal(18,4)`.
- Уникальный индекс `(SnapshotId, PeriodType, PeriodEndDate)` (`AppDbContext.cs:909`).
- `EarningsEvents`: денежные поля `RevenueEstimate`/`RevenueReported` `decimal(28,2)`, EPS `decimal(18,4)`; валютных колонок нет (`AppDbContext.cs:939-953`).

**Миграции:**
- `FinanceApp.Data/Migrations/20260814000000_AddFundamentals.cs`: создаёт `FundamentalsSnapshots.Currency varchar(8) null` (строка 39) и `FinancialPeriods.ReportedCurrency varchar(8) null` (строка 103).
- `FinanceApp.Data/Migrations/20261227132534_AddCashFlowComponentsToFinancialPeriods.cs`: добавляет только `CapitalExpenditures` и `OperatingCashFlow` (`decimal(28,2) null`), валютные колонки не затрагивает.
- Других миграций, меняющих валютные поля Fundamentals, нет.

### 3.2 Источники Yahoo Finance и их семантика

#### 3.2.1 `quoteSummary` — запрашиваемые модули

`YahooFundamentalsService.cs:65-67`:
```
summaryDetail, financialData, defaultKeyStatistics,
incomeStatementHistory, incomeStatementHistoryQuarterly,
earningsHistory, earningsTrend,
cashflowStatementHistory, cashflowStatementHistoryQuarterly,
balanceSheetHistory, balanceSheetHistoryQuarterly,
calendarEvents
```
Модуль **`price` не запрашивается**. Значит, `price.currency` / `price.financialCurrency` (если присутствуют в ответе Yahoo) сейчас недоступны сервису.

Фактическая семантика используемых полей:

| Источник | Поле | Семантика | Как используется сейчас |
|---|---|---|---|
| `summaryDetail` | `currency` | **Quote Currency** — валюта биржевой котировки | главный источник `Snapshot.Currency` (`YahooFundamentalsService.cs:467-470`) |
| `summaryDetail` | `marketCap`, `enterpriseValue` | рыночные метрики в Quote Currency (расчёт от цены котировки) | `Snapshot.MarketCap`, `Snapshot.EnterpriseValue` (`:553-554`) |
| `defaultKeyStatistics` | `enterpriseValue` | Quote Currency (рыночная метрика) | fallback для `Snapshot.EnterpriseValue` (`:554`) |
| `defaultKeyStatistics` | `financialCurrency` | **Reported/Financial Currency** (fallback) | только fallback для `Snapshot.Currency` (`:470`) |
| `financialData` | `financialCurrency` | **Reported/Financial Currency** — валюта отчётности | источник `Snapshot.Currency` при отсутствии `summaryDetail.currency` (`:469`), а также `financialDataCurrency` для проверок (`:484`) |
| `financialData` | `totalDebt`, `totalCash` | отчётные показатели в `financialCurrency` | `Snapshot.TotalDebt`, `Snapshot.CashAndEquivalents` **без проверки валюты** (`:555-556`) |
| `financialData` | `totalRevenue`, `ebitda`, `freecashflow` | отчётные/TTM показатели в `financialCurrency` | fallback для `RevenueTtm`/`EbitdaTtm`/`FreeCashFlowTtm` **с проверкой** `IsFinancialDataCurrencyCompatible` (`:484-531`) |
| `summaryDetail` | `trailingPE`, `forwardPE`, `priceToBook`, `dividendYield` | безразмерные / доходность | `Snapshot.PeRatio`, `ForwardPeRatio`, `PbRatio`, `DividendYield` |

Важно: `summaryDetail.currency` и `financialData.financialCurrency` — это **разные валюты по смыслу**, а не взаимозаменяемые fallback-и. Код же выстраивает их в одну цепочку `summaryDetail.currency ?? financialData.financialCurrency ?? defaultKeyStatistics.financialCurrency` и получает одно значение на все показатели.

#### 3.2.2 Legacy-модули отчётности

Запрашиваются:
- `incomeStatementHistory`, `incomeStatementHistoryQuarterly`
- `balanceSheetHistory`, `balanceSheetHistoryQuarterly`
- `cashflowStatementHistory`, `cashflowStatementHistoryQuarterly`

Парсинг (`YahooFundamentalsService.cs:1029-1134`):
- доходы: `totalRevenue`, `operatingIncome`, `netIncome`, `ebitda` (`:1067-1070`);
- баланс: `totalDebt`, `totalAssets`, `totalLiab` ?? `totalLiabilities` (`:1094-1098`);
- cash flow: `totalCashFromOperatingActivities`, `capitalExpenditures`, `freeCashFlow`; FCF = `freeCashFlow` ?? `OCF + CapEx` (`:1122-1132`);
- валюта периода: `period.ReportedCurrency ??= GetOptionalString(statement, "currencyCode") ?? GetOptionalString(statement, "reportedCurrency")` — одинаковая строка в income (`:1066`), balance (`:1093`) и cashflow (`:1121`).

Свойства:
- `??=` означает **first-wins**: так как `BuildPeriods` сначала обрабатывает income, затем balance, затем cashflow, валюта income statement имеет приоритет. Если balance или cashflow для того же периода вернул другой `currencyCode`, это **никак не обнаруживается** и не логируется.
- отсутствие `currencyCode`/`reportedCurrency` допустимо: `ReportedCurrency` остаётся `null`, значения всё равно сохраняются;
- `GetOptionalString` (`YahooFundamentalsService.cs:1854-1877`) не делает `Trim()` и не нормализует регистр: строка берётся как есть (или `fmt` из объекта);
- fiscal identity извлекается только если явно присутствует `fiscalYear`/`fiscalQuarter` (`:1170-1194`).

#### 3.2.3 `fundamentals-timeseries`

Запрос (`YahooFundamentalsTimeseries.cs:67-70`):
- `annual/quarterly` × `TotalAssets`, `TotalLiabilitiesNetMinorityInterest`, `TotalDebt`, `OperatingCashFlow`, `CapitalExpenditure`, `FreeCashFlow`.

Парсинг (`YahooFundamentalsTimeseries.cs`):
- каждая запись содержит `asOfDate`, `periodType` (`12M`/`3M`), `currencyCode`, `reportedValue.raw`;
- `currencyCode` обязателен: пустое/отсутствующее значение помечает запись как malformed и запись игнорируется (`:306-315`, `TryReadCurrency` `:696-713`); `Trim()` есть, но регистр не нормализуется;
- `reportedValue.raw` — числовое значение в валюте `currencyCode` (`TryReadRawValue` `:642-667`);
- ключ периода: `(PeriodType, PeriodEndDate.Date)` (`:317-322`);
- конфликты внутри периода (`PeriodAccumulator`, `:726-851`):
  - balance sheet поля в разных валютах → `HasBalanceCurrencyConflict = true`, **весь период отбрасывается** (`:343-356`, `:385-388`);
  - cash flow поля в разных валютах → конфликт cash flow, **cash flow значения отбрасываются**, balance сохраняется (`:326-339`);
  - cash flow валюта не совпадает с balance валютой → cash flow отбрасывается независимо от порядка (`TryDiscardCashFlowForBalanceCurrencyMismatch` `:798-814`);
  - `Currency => BalanceCurrency ?? CashFlowCurrency` (`:738-740`);
- `ResolveFreeCashFlow`: прямой `FreeCashFlow` приоритетнее, иначе `OCF + CapEx`, иначе `null` (`YahooFundamentalsService.cs:784-803`).

#### 3.2.4 Существующее разделение валют в котировках (для образца)

`YahooQuoteService.cs:230-231`:
```csharp
var currency = GetOptionalString(meta, "currency");            // Quote Currency
var estimateCurrency = GetOptionalString(meta, "financialCurrency"); // Financial Currency (оценки/отчётность)
```
`StockHistoricalPrice` хранит `QuoteCurrency`, `FinancialCurrency`, `NormalizedQuoteCurrency` (`FinanceApp.Core/Models/StockHistoricalPrice.cs:41-43`).
`QuoteCurrencyMetadata.Parse` (`StockQuoteConversionService.cs:183-212`) нормализует `GBp`/`GBX` → `GBP` с множителем `0.01`, остальные коды — `Trim().ToUpperInvariant()`. Это подтверждает, что в проекте уже принят принцип раздельного хранения валют для котировок и отчётности, но Fundamentals от него отстаёт.

### 3.3 Сборка снимка в `YahooFundamentalsService`

Ключевой метод `ParseFundamentals` (`YahooFundamentalsService.cs:430-593`):

1. Legacy-периоды строятся из `result` (`BuildPeriods`, `:444`).
2. TTM по МСФО/income statement считается **только из legacy-периодов** (`TtmCalculator.Calculate` для `Revenue`, `NetIncome`, `Ebitda`, `OperatingIncome`, `:452-458`). `TtmCalculator` не принимает и не проверяет валюту.
3. Периоды timeseries сливаются с legacy (`MergeTimeseriesPeriods`, `:460-464`, `:620-719`):
   - если период совпал по ключу и обе валюты непусты и различны — provider-период пропускается, существующие значения сохраняются (`:669-680`);
   - если у существующего периода валюта пуста — ему присваивается валюта provider (`:682-685`), после чего значения provider применяются поверх legacy-значений;
   - значения provider для TotalAssets/TotalLiabilities/TotalDebt заменяют legacy с логом конфликта (`ApplyBalanceSheetValue` `:943-969`);
   - Cash Flow значения применяются через `ApplyCashFlowValues` (`:721-782`), FCF пересчитывается по правилам задачи 4.6.
4. `snapshotCurrency = summaryDetail.currency ?? financialData.financialCurrency ?? defaultKeyStatistics.financialCurrency` (`:467-470`).
5. `FreeCashFlowTtm` считается из периодов с Cash Flow и проверяется на совместимость с `snapshotCurrency` (`:475-479`, `CalculateFreeCashFlowTtm` `:824-900`):
   - для квартального TTM: последние 4 квартала должны быть совместимы с `snapshotCurrency` и иметь одну валюту; иначе `null` + warning в лог;
   - для годового fallback: проверяется выбранный годовой период;
   - `IsPeriodCurrencyCompatibleWithSnapshot` (`:805-817`): если валюта периода пуста → `true` (legacy-совместимость); если `snapshotCurrency` пуст, а валюта периода задана → `false`.
6. `financialData`-показатели (`totalRevenue`, `ebitda`, `freecashflow`) используются как fallback только если `IsFinancialDataCurrencyCompatible(financialDataCurrency, snapshotCurrency)` (`:484-508`, `:595-611`): валюта `financialData` пуста → совместимо; иначе требуется, чтобы `snapshotCurrency` была задана и совпадала без учёта регистра. Иначе значения обнуляются и пишется лог.
7. Балансовые агрегаты снимка (`TotalAssets`, `TotalLiabilities`) берутся из `SelectLatestBalancePeriod` (`:613-618`) **только если** `snapshotCurrency` задана, валюта последнего балансового периода задана и совпадает с `snapshotCurrency` без учёта регистра (`:532-548`). Иначе — `null` + лог.
8. Создание снимка (`:550-574`):
   - `MarketCap`, `EnterpriseValue` — из `summaryDetail`/`defaultKeyStatistics`;
   - `TotalDebt` = `financialData.totalDebt`, `CashAndEquivalents` = `financialData.totalCash` — **без проверки валюты**;
   - `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm` — из legacy TTM **без проверки валюты**;
   - `FreeCashFlowTtm` — проверен на `snapshotCurrency`;
   - `TotalAssets`/`TotalLiabilities` — проверены на `snapshotCurrency`;
   - `Currency = snapshotCurrency`.
9. Нормализация: `NormalizeCurrency` (`:940-941`: `Trim().ToUpperInvariant()`) используется только для подсчёта `distinctCurrencies` в FCF TTM; сохраняемые в БД строки не нормализуются.

### 3.4 Сохранение и обновление в `FundamentalsService`

**`UpsertSnapshotAsync`** (`FundamentalsService.cs:246-333`):
- новый снимок сохраняется как есть (`:262-282`);
- при обновлении существующего снимка каждое денежное поле берётся как `provider ?? existing` (`:290-312`), то есть если провайдер не вернул поле, остаётся старое значение;
- `FreeCashFlowTtm`: если провайдер прислал Cash Flow данные — значение провайдера (включая `null`) заменяет сохранённое; если нет — `provider ?? existing` (`:299-306`);
- `Currency`: `if (!string.IsNullOrWhiteSpace(providerSnapshot.Currency)) existing.Currency = providerSnapshot.Currency;` (`:313-316`) — **безусловная перезапись** без проверки смены валюты и без очистки/замены старых полей;
- `AsOfDate` и `FetchedAtUtc` обновляются по правилам completeness (`:323-327`).

Следствие: если у существующего снимка валюта была одна (например, USD), а новый ответ дал другую (например, EUR или изменился регистр/пробелы), старые поля, отсутствующие в новом ответе, остаются и **переподписываются** новой валютой. Проверки согласованности валюты на уровне снимка нет.

**`MergePeriod`** (`FundamentalsService.cs:391-467`):
- если обе валюты (`existing.ReportedCurrency` и `provider.ReportedCurrency`) непусты и различаются без учёта регистра — период **полностью пропускается**, существующие значения сохраняются, пишется warning (`:399-412`);
- иначе:
  - `provider.ReportedCurrency` непустая → `existing.ReportedCurrency = provider.ReportedCurrency` (`:417-420`);
  - значения income statement берутся `provider ?? existing` (`:422-427`);
  - балансовые значения — `provider ?? existing` с логом конфликта при различии (`:429-446`);
  - OCF/CapEx — `provider ?? existing`; если у provider есть любой Cash Flow индикатор, FCF периода полностью пересчитывается (включая `null`) по правилу `ResolveProviderFreeCashFlow` (`:448-456`, `:470-488`).

Следствия:
- если у существующего периода валюта пуста, а provider прислал валюту, то старые значения (income/balance) **переподписываются** валютой provider;
- если у provider валюта пуста, а у existing известна, значения provider **сливаются** в период с известной валютой без проверки (потенциальное смешение);
- при совпадении валют (в т.ч. по регистру) `ReportedCurrency` перезаписывается написанием provider без нормализации;
- конфликт валюты проверяется только на уровне периода, но не на уровне снимка/TTM.

### 3.5 API, DTO и контроллер

- `FundamentalsSnapshotDto` (`FinanceApp.API/Models/FundamentalsDtos.cs:13-36`): содержит одно поле `string? Currency`.
- `FinancialPeriodDto` (`:38-61`): содержит `string? ReportedCurrency`.
- `EarningsEventDto` (`:63-77`): валютных полей нет.
- `FundamentalsController.ToResponse` (`FinanceApp.API/Controllers/FundamentalsController.cs:69-135`): прямое отображение `snapshot.Currency` → `Currency` (`:98`) и `x.ReportedCurrency` → `ReportedCurrency` (`:115`); earnings events маппятся без валюты (`:145-159`).
- `FundamentalsResponse` содержит `State`, `WarningMessage`, `Snapshot`, `Periods`, `EarningsEvents`.

`WarningMessage` заполняется только для stale/incomplete/ошибочных ответов (`FundamentalsService.cs:103-140`, `:34-41`); валютные конфликты и пропущенные из-за валюты значения отражаются **только в серверных логах**, в API-предупреждение не попадают.

### 3.6 UI (React и Blazor)

**React** — `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx`:
- `formatCompactFinancialValue(value, currency)` (`:30-51`): форматирует в млрд; если `currency` непустая — добавляет код через пробел, иначе выводит число без кода;
- карточки снимка (`:369-413`): `MarketCap`, `EnterpriseValue`, `TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `FreeCashFlowTtm` — все с `snapshot.currency` (`:384`);
- вкладка «Мультипликаторы» (`:398-404`): `TotalAssets`, `TotalLiabilities` — тоже с `snapshot.currency`;
- таблицы периодов (`FINANCIAL_COLUMNS`, `:107-163`): `Revenue`, `OperatingIncome`, `NetIncome`, `Ebitda`, `OperatingCashFlow`, `CapitalExpenditures`, `FreeCashFlow` — с `record.reportedCurrency`;
- earnings (`EARNINGS_COLUMNS`, `:165-228`): `RevenueEstimate`, `RevenueReported` форматируются **без валюты** (`:219`, `:226`); EPS — числом без валюты.

**Blazor** — `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor`:
- те же правила: карточки и `TotalAssets`/`TotalLiabilities` — `Financial(..., snapshot.Currency)` (`:34-37`, `:50`);
- таблицы периодов — `Financial(..., row.ReportedCurrency)` (`:66`);
- earnings: `RevenueEstimate`/`RevenueReported` — `Financial(..., null)` (`:79`), EPS — `Number(...)`;
- `Financial` (`:141-146`): при пустой валюте возвращает `"{billions} млрд"`, при непустой — `"{billions} млрд {currency}"`.

**Мёртвый дубль:** `FinanceApp.Blazor/Components/Pages/PortfolioDetail.razor:1233-1275` содержит private-классы `FundamentalsResponse`, `FundamentalsSnapshot` (с `Currency`), `FinancialPeriod` (с `ReportedCurrency`), которые нигде не используются (поиск по файлу находит только объявления). Фактический UI Fundamentals — `StockFundamentalsPanel.razor`.

**Справка:** `FinanceApp.Frontend/src/help/content.ts:99-113` (`quick-start-fundamentals-and-currency`) описывает только отображение в EUR и недоступность курса; разделения Quote/Reported Currency и правил для мультивалютных компаний нет.

### 3.7 Существующие тесты и фикстуры

Ключевые тесты, фиксирующие текущее поведение:

- `FinanceApp.Core.Tests/YahooFundamentalsServiceTests.cs`:
  - `GetFundamentalsAsync_FinancialDataCurrencyMismatch_DoesNotMixValues` (`:1125-1155`) — при `summaryDetail.currency=USD` и `financialCurrency=EUR` fallback-поля `financialData` (revenue/ebitda/fcf) обнуляются; `TotalDebt`/`Cash` при этом остаются;
  - `GetFundamentalsAsync_FinancialDataKnownCurrencyAndEmptySnapshotCurrency_DoesNotMixValues` (`:1185-1205`) — при пустой `summaryDetail.currency` и `financialCurrency=EUR` fallback-индикаторы обнуляются, `Snapshot.Currency` пустая;
  - `GetFundamentalsAsync_FinancialDataMatchingEurCurrency_MapsFallbackIndicators` (`:1208-1230`);
  - `GetFundamentalsAsync_FinancialDataWithoutCurrency_UsesExistingSnapshotCurrencyBehavior` (`:1233-1254`);
  - `GetFundamentalsAsync_FinancialDataEurCurrencyWithMissingSummaryCurrency_KeepsSnapshotCurrencyFallback` (`:1257-1278`) — при отсутствии `summaryDetail.currency` `Snapshot.Currency` становится `EUR` из `financialCurrency`;
  - `ApplyFinancialDataCurrencyCompatibility` (`:1157-1183`) — таблица кейсов совместимости.
- `FinanceApp.Core.Tests/YahooFundamentalsTimeseriesTests.cs`:
  - `GetFundamentalsAsync_SapFixture_UsesReportedCurrencyAndKeepsSnapshotCurrencyAndDebtSemantics` (`:399-434`) — SAP-фикстура: `summaryDetail.currency=USD`, `financialData.financialCurrency=EUR`; проверяется `Snapshot.Currency == "USD"`, `TotalAssets/TotalLiabilities == null`, `TotalDebt == 12345`, `RevenueTtm/EbitdaTtm/FreeCashFlowTtm == null`, все периоды `EUR`; тест фактически закрепляет текущее смешение (TotalDebt из EUR-отчётности остаётся под USD-снимком);
  - тесты валюты/агрегатов: `:539`, `:556`, `:662`, `:806`;
  - парсинг отсутствующей/несовпадающей валюты и fallback.
- `FinanceApp.Core.Tests/YahooFundamentalsTimeseriesCashFlowTests.cs`:
  - `Parser_SapLikeResponse_PreservesEurCurrencyAndCashFlowValues` (`:277`);
  - `Parser_CashFlowCurrencyConflict_DiscardsCashFlowButPreservesBalanceSheet` (`:349-405`);
  - `Parser_CashFlowCurrencyDiffersFromBalance_DiscardsCashFlowAndPreservesBalanceSheetRegardlessOfOrder` (`:408+`).
- `FinanceApp.Core.Tests/YahooFundamentalsCashFlowIntegrationTests.cs`:
  - `GetFundamentalsAsync_SapEurCashFlow_PersistedWithEurReportedCurrency` (`:282-300`) — `Snapshot.Currency == "USD"`, `FreeCashFlowTtm == null`, период `EUR` с OCF/CapEx/FCF;
  - `GetFundamentalsAsync_StoredCurrencyConflict_DoesNotMixCashFlowValues` (`:303-329`);
  - `GetFundamentalsAsync_EurAnnualFallbackWithUsdSnapshot_DoesNotCalculateTtm` (`:600`);
  - `GetFundamentalsAsync_UsdAnnualFallbackWithOlderEurPeriod_CalculatesTtm` (`:618`).
- Фикстура `FinanceApp.Core.Tests/Fixtures/YahooFundamentalsTimeseries/SAP_timeseries.json`: все записи `currencyCode: "EUR"` (TotalDebt, TotalLiabilities, TotalAssets и т.д.).

---

## 4. Все места чтения и записи валютных полей

### 4.1 `CompanyFundamentalsSnapshot.Currency`

| Место | Операция | Семантика/особенность |
|---|---|---|
| `YahooFundamentalsService.cs:467-470` | вычисление `snapshotCurrency` | `summaryDetail.currency ?? financialData.financialCurrency ?? defaultKeyStatistics.financialCurrency`; смешивает Quote и Financial |
| `YahooFundamentalsService.cs:568` | запись в новый снимок | `Currency = snapshotCurrency` |
| `YahooFundamentalsService.cs:486, 503-508` | проверка `financialData` fallback | сравнение `financialDataCurrency` с `snapshotCurrency` |
| `YahooFundamentalsService.cs:532-536` | проверка балансовых агрегатов | сравнение `latestBalancePeriod.ReportedCurrency` с `snapshotCurrency` |
| `YahooFundamentalsService.cs:475-479`, `:847-868`, `:889-897` | проверка FCF TTM | сравнение валют Cash Flow периодов с `snapshotCurrency` |
| `YahooFundamentalsService.cs:805-817` | `IsPeriodCurrencyCompatibleWithSnapshot` | пустая валюта периода → `true`; пустой snapshot + заданная период → `false` |
| `FundamentalsService.cs:313-316` | обновление существующего снимка | перезапись, если provider non-whitespace; без проверки смены валюты |
| `FinanceApp.API/Controllers/FundamentalsController.cs:98` | чтение в DTO | `Currency = snapshot.Currency` |
| `FinanceApp.API/Models/FundamentalsDtos.cs:32` | DTO | `string? Currency` |
| `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx:384, 403-404` | чтение UI | подпись всех карточек снимка (рыночных и фундаментальных) |
| `FinanceApp.Frontend/src/types/index.ts` (интерфейс `FundamentalsSnapshotDto`, поле `currency`) | тип UI | одно поле |
| `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor:34-37, 50, 155` | чтение UI | то же; DTO-класс `FundamentalsSnapshot.Currency` |
| `FinanceApp.Blazor/Components/Pages/PortfolioDetail.razor:1243-1262` | мёртвый дубль | не используется |

Другие чтения `FundamentalsSnapshots` (`StocksController.cs:140-174, 295-305`, `CatalogFundamentalsRefreshHostedService.cs:569-579`, `StockTechnicalAnalysisService.cs:73-100`) **не читают** `Currency`, но используют числовые поля:
- `StocksController`: `MarketCap`, `PeRatio` (без валюты);
- `StockTechnicalAnalysisService`: `NetIncomeTtm`, `FreeCashFlowTtm`, `TotalDebt`, `EbitdaTtm`, `PeRatio`, `PbRatio`, `DividendYield`, `TotalAssets`, `TotalLiabilities`, `FetchedAtUtc` — в том числе отношение `TotalDebt / EbitdaTtm` (`:839-842`), которое требует одинаковой валюты числителя и знаменателя.

### 4.2 `FinancialPeriod.ReportedCurrency`

| Место | Операция | Семантика/особенность |
|---|---|---|
| `YahooFundamentalsService.cs:1066` | legacy income | `??= currencyCode ?? reportedCurrency`; first-wins |
| `YahooFundamentalsService.cs:1093` | legacy balance | `??= ...`; не проверяет конфликт с income |
| `YahooFundamentalsService.cs:1121` | legacy cashflow | `??= ...`; не проверяет конфликт с income/balance |
| `YahooFundamentalsService.cs:655` | новый период из timeseries | `ReportedCurrency = providerPeriod.Currency` (обязательная валюта из парсера) |
| `YahooFundamentalsService.cs:669-685` | слияние timeseries с legacy | конфликт → пропуск; пустая у existing → присвоить валюту provider; без нормализации |
| `YahooFundamentalsService.cs:724-781` | применение Cash Flow | значения применяются только после проверки валюты периода; FCF пересчитывается |
| `YahooFundamentalsService.cs:847-868` | FCF TTM | проверка совместимости и единства валюты последних 4 кварталов |
| `YahooFundamentalsService.cs:889-897` | FCF annual fallback | проверка валюты выбранного годового периода |
| `YahooFundamentalsTimeseries.cs:306-315, 696-713` | парсер timeseries | `currencyCode` обязателен, `Trim()`, без upper |
| `YahooFundamentalsTimeseries.cs:324-366, 726-814` | парсер timeseries | конфликты валют внутри периода, правила отбрасывания |
| `FundamentalsService.cs:399-412` | слияние периода | конфликт непустых валют → пропуск периода |
| `FundamentalsService.cs:417-420` | слияние периода | перезапись валюты без нормализации |
| `FinanceApp.API/Controllers/FundamentalsController.cs:115` | DTO | `ReportedCurrency = x.ReportedCurrency` |
| `FinanceApp.API/Models/FundamentalsDtos.cs:45` | DTO | `string? ReportedCurrency` |
| `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx:119-161` | UI периоды | подпись 7 денежных колонок |
| `FinanceApp.Frontend/src/types/index.ts:337` | тип UI | `reportedCurrency: string | null` |
| `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor:66, 156` | UI периоды | то же |

### 4.3 `EarningsEvent`

Валюта не хранится и не читается. В `YahooFundamentalsService.BuildEarningsEvents` (`:1257-1288`) `earningsHistory` парсится без поля `currency`, хотя тестовые фикстуры (`YahooFundamentalsServiceTests.cs:112`) содержат `"currency":"USD"` в элементе `earningsHistory`.

---

## 5. Денежные поля и их валюты

### 5.1 Снимок (`CompanyFundamentalsSnapshot`)

| Поле | Источник Yahoo | Фактическая валюта значения | Как подписывается сейчас | Как должно быть в целевой модели |
|---|---|---|---|---|
| `MarketCap` | `summaryDetail.marketCap` | Quote Currency (валюта котировки) | `Snapshot.Currency` | `QuoteCurrency` |
| `EnterpriseValue` | `defaultKeyStatistics.enterpriseValue` ?? `summaryDetail.enterpriseValue` | Quote Currency (рыночная метрика) | `Snapshot.Currency` | `QuoteCurrency` |
| `TotalDebt` | `financialData.totalDebt` | Financial Currency (`financialCurrency`) | `Snapshot.Currency` (ошибочно, если ≠ Financial) | `FinancialCurrency` |
| `CashAndEquivalents` | `financialData.totalCash` | Financial Currency | `Snapshot.Currency` (ошибочно) | `FinancialCurrency` |
| `RevenueTtm` | TTM из legacy income (`TtmCalculator`); fallback `financialData.totalRevenue` | валюта legacy-периодов (TTM) или `financialCurrency` (fallback) | `Snapshot.Currency` (без проверки для TTM!) | `FinancialCurrency`, только при совпадении валют всех участвующих периодов/источника |
| `NetIncomeTtm` | TTM из legacy income | валюта legacy-периодов | `Snapshot.Currency` (без проверки) | `FinancialCurrency` при совпадении валют |
| `EbitdaTtm` | TTM из legacy income / `financialData.ebitda` | валюта legacy-периодов или `financialCurrency` | `Snapshot.Currency` (без проверки для TTM) | `FinancialCurrency` при совпадении |
| `OperatingIncomeTtm` | TTM из legacy income | валюта legacy-периодов | `Snapshot.Currency` (без проверки) | `FinancialCurrency` при совпадении |
| `FreeCashFlowTtm` | TTM Cash Flow периодов / `financialData.freecashflow` | валюта Cash Flow периодов / `financialCurrency` | `Snapshot.Currency` (с проверкой; для SAP EUR-периоды отбрасываются) | `FinancialCurrency` при совпадении |
| `TotalAssets` | последний balance period (legacy/timeseries) | `ReportedCurrency` периода (Financial) | `Snapshot.Currency` (с проверкой; для SAP EUR-периоды отбрасываются) | `FinancialCurrency` при совпадении с валютой периода |
| `TotalLiabilities` | последний balance period (legacy/timeseries) | `ReportedCurrency` периода (Financial) | `Snapshot.Currency` (с проверкой) | `FinancialCurrency` при совпадении |
| `PeRatio` | `summaryDetail.trailingPE` | безразмерный | — | — |
| `ForwardPeRatio` | `summaryDetail.forwardPE` | безразмерный | — | — |
| `PbRatio` | `summaryDetail.priceToBook` ?? `defaultKeyStatistics.priceToBook` | безразмерный | — | — |
| `DividendYield` | `summaryDetail.dividendYield` | безразмерный/процент | — | — |
| `Currency` | — | **смешанная** (Quote с fallback на Financial) | — | Заменить/дополнить: `QuoteCurrency` + `FinancialCurrency` (старое `Currency` — deprecated) |

### 5.2 Период (`FinancialPeriod`)

| Поле | Источник Yahoo | Валюта |
|---|---|---|
| `Revenue` | legacy income `totalRevenue` | `ReportedCurrency` |
| `OperatingIncome` | legacy income `operatingIncome` | `ReportedCurrency` |
| `NetIncome` | legacy income `netIncome` | `ReportedCurrency` |
| `Ebitda` | legacy income `ebitda` | `ReportedCurrency` |
| `TotalDebt` | legacy balance `totalDebt`; timeseries `TotalDebt` | `ReportedCurrency` |
| `TotalAssets` | legacy balance `totalAssets`; timeseries `TotalAssets` | `ReportedCurrency` |
| `TotalLiabilities` | legacy balance `totalLiab`/`totalLiabilities`; timeseries `TotalLiabilitiesNetMinorityInterest` | `ReportedCurrency` |
| `OperatingCashFlow` | legacy cashflow `totalCashFromOperatingActivities`; timeseries `OperatingCashFlow` | `ReportedCurrency` |
| `CapitalExpenditures` | legacy cashflow `capitalExpenditures`; timeseries `CapitalExpenditure` | `ReportedCurrency` |
| `FreeCashFlow` | legacy `freeCashFlow` ?? OCF+CapEx; timeseries `FreeCashFlow` ?? OCF+CapEx | `ReportedCurrency` |
| `EpsReported`, `EpsEstimate` | legacy/period (ам. EPS) | валюта отчётности на акцию (`ReportedCurrency`; в UI не подписывается) |
| `ReportedCurrency` | legacy `currencyCode`/`reportedCurrency`; timeseries `currencyCode` | итоговая валюта периода |

### 5.3 События отчётности (`EarningsEvent`)

| Поле | Источник Yahoo | Валюта |
|---|---|---|
| `RevenueEstimate` | `earningsHistory.revenueEstimate` / `earningsTrend.revenueEstimate.avg` | валюта отчётности/прогноза; сейчас не хранится |
| `RevenueReported` | `earningsHistory.revenueActual` | валюта отчётности периода; сейчас не хранится |
| `EpsEstimate`, `EpsReported` | `earningsHistory.epsEstimate/epsActual`, `earningsTrend.earningsEstimate.avg` | валюта отчётности на акцию; сейчас не хранится и не отображается |

---

## 6. Обработка отсутствующих и противоречивых валют (as-is)

| Сценарий | Текущее поведение | Проблема |
|---|---|---|
| `summaryDetail.currency` нет, `financialData.financialCurrency` есть | `Snapshot.Currency` = financial currency (`:469`) | Случайно «правильная» валюта для фундаментальных полей, но `MarketCap`/`EV` подписываются финансовой валютой, хотя являются котировочными |
| `summaryDetail.currency` есть, `financialData.financialCurrency` отсутствует | `Snapshot.Currency` = quote currency; `IsFinancialDataCurrencyCompatible` считает `financialData` совместимыми (`financialDataCurrency` пуст → `true`) | Финансовые значения `financialData` подписываются валютой котировки без основания |
| обе валюты пусты | `Snapshot.Currency = null`; `financialData` совместимы (`true`); TTM считается; балансовые агрегаты — `null` (требуется непустая `snapshotCurrency`) | Числа без валюты; балансовые агрегаты теряются |
| `summaryDetail.currency=USD`, `financialData.financialCurrency=EUR` | `Snapshot.Currency=USD`; fallback revenue/ebitda/fcf обнуляются; `TotalDebt`/`Cash` остаются EUR под USD; balance/TTM без проверки | Смешение валют (SAP-кейс) |
| legacy income `currencyCode=EUR`, balance `currencyCode=USD` для одного периода | `ReportedCurrency` остаётся `EUR` (first-wins), значения balance записываются как есть, конфликт не логируется | Значения баланса в USD под подписью EUR |
| legacy `currencyCode` отсутствует | `ReportedCurrency = null`, значения сохраняются | Нет валюты; при слиянии later provider currency может переподписать старые значения |
| timeseries `currencyCode` отсутствует/пуст | запись игнорируется как malformed (`:306-315`) | Строго и безопасно; но факт теряется |
| timeseries balance поля в разных валютах | весь период отбрасывается | Безопасно (нет смешения) |
| timeseries cash flow поля в разных валютах или ≠ balance | cash flow отбрасывается, balance сохраняется | Безопасно |
| период уже есть с валютой USD, provider timeseries пришёл в EUR | период пропускается (`:669-680`) | Безопасно, но данные provider теряются; только лог |
| период уже есть с валютой `null`, provider пришёл в EUR | `ReportedCurrency` становится EUR, значения provider применяются к legacy-значениям | Старые legacy-значения неизвестной валюты переподписываются EUR |
| период уже есть с валютой USD, provider пришёл с пустой валютой | значения provider сливаются в USD-период | Возможное смешение |
| снимок был USD, новый provider вернул EUR; часть полей provider = null | `existing.Currency = EUR`, старые поля сохраняются (`?? existing`) и переподписываются EUR | Переподпись старых значений; нет истории/аудита |
| снимок был USD, новый provider вернул `null` валюту | `existing.Currency` сохраняется (USD), поля обновляются | Если provider реально сменил валюту на неизвестную — смешение не обнаруживается |
| `IsPeriodCurrencyCompatibleWithSnapshot`: валюта периода `null` | возвращает `true` | Значения неизвестной валюты учитываются как совместимые с любой (в т.ч. для FCF TTM) |
| смена регистра/пробелов (`usd` vs `USD `) | сравнения `OrdinalIgnoreCase` работают, но в БД сохраняется исходное написание без `Trim` | Мусор в кодах валют, разное отображение; `MaxLength(8)` может обрезать/упасть на длинных строках |

---

## 7. Разбор SAP

### 7.1 Данные

SAP — компания, торгующаяся на бирже в США (ADR, тикер `SAP`), котировка в **USD**, финансовая отчётность в **EUR**. Это отражено в тестовой фикстуре:
- `summaryDetail.currency = "USD"` (`YahooFundamentalsTimeseriesTests.cs:402`);
- `financialData.financialCurrency = "EUR"` (`:403`);
- `SAP_timeseries.json`: все `currencyCode` = `"EUR"` (TotalDebt, TotalLiabilities, TotalAssets, Cash Flow).

### 7.2 Что происходит сейчас (по тесту `:399-434` и коду)

Входные данные теста:
- `summaryDetail`: `marketCap=1000`, `trailingPE=20`, `currency=USD`;
- `financialData`: `totalDebt=12345`, `totalCash=50`, `totalRevenue=999`, `ebitda=888`, `freecashflow=777`, `financialCurrency=EUR`;
- legacy income quarterly: `endDate=2026-09-30` (1790726400), `currencyCode=EUR`, `totalRevenue=100`, `operatingIncome=20`, `netIncome=10`;
- timeseries `SAP_timeseries.json`: 9 периодов, все EUR.

Результат сейчас:

| Поле снимка | Значение | Подпись `Snapshot.Currency` | Оценка |
|---|---|---|---|
| `MarketCap` | 1000 | USD | Корректно (quote currency) |
| `EnterpriseValue` | нет/из fixture | USD | Корректно при трактовке как quote |
| `TotalDebt` | 12345 (EUR) | USD | **Неверная подпись валюты** |
| `CashAndEquivalents` | 50 (EUR) | USD | **Неверная подпись валюты** |
| `RevenueTtm` | `null` (в тесте EUR financialData отброшен; 4 кварталов legacy нет) | USD | При 4 кварталах EUR попадёт в снимок с подписью USD — **баг** |
| `NetIncomeTtm` | `null` (аналогично) | USD | То же |
| `EbitdaTtm` | `null` (EUR financialData 888 отброшен) | USD | То же |
| `OperatingIncomeTtm` | `null` | USD | То же |
| `FreeCashFlowTtm` | `null` (EUR Cash Flow периоды несовместимы с USD) | USD | Корректно оборвано, но причина — сравнение с quote currency, а не с financial currency |
| `TotalAssets` | `null` (последний balance период EUR ≠ USD) | USD | Потеря корректных EUR-данных |
| `TotalLiabilities` | `null` | USD | То же |

Периоды (9 штук) сохраняются с `ReportedCurrency = EUR`, включая EUR Cash Flow и balance sheet значения. То есть **периоды хранятся корректно**, но снимок использует их непоследовательно.

Логи сервиса в этом кейсе: `financialData indicators omitted ... snapshotCurrency=USD financialCurrency=EUR` и `snapshot balance sheet aggregates omitted ... snapshotCurrency=USD balanceCurrency=EUR` (`YahooFundamentalsService.cs:495-499`, `:539-547`); в API `WarningMessage` это не попадает.

### 7.3 Что должно быть в целевой модели

- `Snapshot.QuoteCurrency = "USD"` → `MarketCap`, `EnterpriseValue` (USD);
- `Snapshot.FinancialCurrency = "EUR"` → `TotalDebt` (12345), `CashAndEquivalents` (50), `TotalAssets`/`TotalLiabilities` из последнего EUR-периода, TTM Revenue/NetIncome/Ebitda/OperatingIncome из EUR-периодов, `FreeCashFlowTtm` из EUR Cash Flow периодов (все EUR);
- `FinancialPeriod.ReportedCurrency = "EUR"` для всех периодов;
- на UI: рыночные карточки показывают `USD`, фундаментальные — `EUR`; никакого пересчёта и никакой подписи EUR-чисел как USD.

---

## 8. Выявленные смешения и проблемы

### P1 — критичные (искажение смысла данных)

1. **Смешение Quote и Financial Currency в `Snapshot.Currency`.** Одно поле используется и для рыночных, и для фундаментальных показателей; для SAP и других ADR/мультилистинговых компаний фундаментальные значения подписываются валютой котировки.
2. **`financialData.totalDebt`/`totalCash` без валютного гарда.** В отличие от `totalRevenue`/`ebitda`/`freecashflow`, эти два поля переносятся в снимок без проверки `IsFinancialDataCurrencyCompatible` (`YahooFundamentalsService.cs:555-556`).
3. **TTM по income statement без проверки валюты.** `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm` считаются через `TtmCalculator` без проверки валют периодов и без сверки с `Snapshot.Currency` (`:455-458`, `TtmCalculator.cs`). При 4 кварталах в EUR и `Snapshot.Currency=USD` значения попадут в снимок под USD. Кроме того, `TtmCalculator` не проверяет единство валюты четырёх кварталов — при смене валюты отчётности внутри года возможно суммирование разнородных значений.
4. **Барьер `snapshotCurrency` vs `latestBalancePeriod.ReportedCurrency` отбрасывает корректные данные.** При SAP `TotalAssets`/`TotalLiabilities` не попадают в снимок, хотя валюта периода (EUR) корректна и совпадает с `financialData.financialCurrency` (EUR). То же с fallback `financialData` и `FreeCashFlowTtm`.

### P2 — существенные (потеря/искажение при обновлении и слиянии)

5. **`UpsertSnapshotAsync` переподписывает старые значения.** `existing.Currency = providerSnapshot.Currency` без проверки смены валюты; поля, отсутствующие у provider, остаются (`?? existing`) и получают новую валюту. Нет истории изменений и аудита смены валюты.
6. **`MergePeriod` переподписывает legacy-значения.** Если у existing `ReportedCurrency == null`, а provider прислал валюту, старые значения периода получают валюту provider. Если у provider валюта пуста, его значения сливаются в период с известной валютой без проверки.
7. **Legacy-модули не проверяют конфликт валют.** `ReportedCurrency ??= ...` first-wins: валюта income statement побеждает balance/cashflow без лога и без отбрасывания конфликтующих значений.
8. **Отсутствие нормализации кодов валют при сохранении.** `Trim`/`ToUpperInvariant` не применяются ни к `Snapshot.Currency`, ни к `ReportedCurrency` (кроме локального `NormalizeCurrency` для подсчёта distinct в FCF). Возможны `usd`, `USD `, `GBp`/`GBX`-проблемы.
9. **Валютные конфликты не доходят до пользователя.** Они пишутся только в лог; `WarningMessage`/`ModuleReport` не отражают потерю значений из-за валюты, UI показывает `—` без объяснения.
10. **`EarningsEvent` без валюты.** `currency` из `earningsHistory` игнорируется; `RevenueEstimate`/`RevenueReported` отображаются без кода валюты, хотя это денежные величины.

### P3 — технический долг / сопутствующие риски

11. **Мёртвые дубли классов** в `PortfolioDetail.razor:1233-1275` с полями `Currency`/`ReportedCurrency` — риск, что будущие правки пойдут не в тот класс.
12. **Разнобой именования:** `YahooQuoteService` использует `EstimateCurrency` для `financialCurrency`, `StockHistoricalPrice` — `FinancialCurrency`, Fundamentals — `Currency`/`ReportedCurrency`; единого словаря нет.
13. **`StockTechnicalAnalysisService`** использует `TotalDebt / EbitdaTtm` (`:839-842`) и другие снимковые величины без проверки валютной согласованности; после исправления снимка это станет безопаснее, но ревизия потребителей нужна.
14. **`GetOptionalString` не нормализует строки** (`:1854-1877`), а `MaxLength(8)` в БД не является валидацией ISO-кода.
15. **`AsOfDate` снимка** берётся как максимум по всем периодам/earnings (`:1879+`) независимо от валюты и источника.

---

## 9. Рекомендуемая целевая архитектура

### 9.1 Принципы

1. **Одно значение — одна валюта.** Каждое денежное значение имеет явную валюту; запрещено подписывать значение валютой другого происхождения.
2. **Разделение групп:**
   - **Quote Currency** — валюта биржевой котировки (рыночные метрики: `MarketCap`, `EnterpriseValue`);
   - **Financial/Reported Currency** — валюта финансовой отчётности (все фундаментальные метрики снимка и все денежные поля периодов).
3. **Никакой неявной конвертации.** При несовпадении валют значение либо относится к своей группе (например, `TotalDebt` — к `FinancialCurrency`), либо обнуляется с предупреждением; пересчёт по курсу — отдельная продуктовая задача.
4. **Консервативность при неопределённости.** Если валюта источника неизвестна, предпочтительно не подписывать значение чужой валютой: показать без кода валюты/обнулить и записать предупреждение.
5. **Смена валюты в БД — атомарная замена группы.** Нельзя обновлять только код валюты, оставляя старые числа.
6. **Обратная совместимость API.** Старое поле `currency` сохраняется на переходный период; новые клиенты используют `quoteCurrency` и `financialCurrency`.

### 9.2 Модель данных и миграция

**`CompanyFundamentalsSnapshot` (целевые поля):**
- `QuoteCurrency` — `string?`, maxLength 8 (нормализованный ISO-код, например `USD`, `EUR`, `GBP`; для котировок — с учётом `GBp`/`GBX` правил `QuoteCurrencyMetadata`);
- `FinancialCurrency` — `string?`, maxLength 8;
- `Currency` — оставить как **deprecated legacy-поле** на переходный период (для совместимости БД/API), не использовать в новой логике; после периода поддержки — удалить отдельной миграцией;
- при необходимости **per-field currency** (если бизнес потребует одновременно разные валюты для разных фундаментальных полей) — но для типового случая достаточно двух групп; группа «Financial» едина, потому что `financialData` и все периоды отчётности обычно в одной валюте.

**`FinancialPeriod`:**
- `ReportedCurrency` остаётся валютой всех денежных полей периода; нормализуется `Trim().ToUpperInvariant()` (с отдельной обработкой `GBp`/`GBX`, если такие встретятся в отчётности — маловероятно, но правило должно быть единым);
- при желании можно добавить `QuoteCurrency` в период? Нет — котировка к периоду не относится; не нужно.

**`EarningsEvent`:**
- добавить `ReportedCurrency` (`string?`, maxLength 8) — валюту `RevenueEstimate`/`RevenueReported` (источник — `earningsHistory.currency`, при наличии; при отсутствии — `null`, не подставлять валюту котировки);
- EPS — в той же валюте отчётности на акцию; отдельного поля не требует, но в UI можно подписывать/документировать.

**Миграция EF (рекомендация):**
- добавить nullable-колонки `QuoteCurrency varchar(8) null`, `FinancialCurrency varchar(8) null` в `FundamentalsSnapshots`; при необходимости `ReportedCurrency varchar(8) null` в `EarningsEvents`;
- существующие данные:
  - для `Snapshot.Currency` невозможно достоверно определить, была ли это Quote или Financial (из-за fallback на `financialCurrency` при отсутствии `summaryDetail.currency`), поэтому **не выполнять слепой backfill** `QuoteCurrency = Currency` и `FinancialCurrency = Currency` одновременно; рекомендуется аудит существующих значений (SQL-выборка по `SourceSymbol`/рынку, проверка кросс-курсов) либо оставить обе новые колонки `null` до следующего refresh, сохранив старое `Currency` для старых клиентов;
  - периоды: `ReportedCurrency` уже хранит валюту отчётности — backfill не требуется; можно нормализовать регистр/пробелы отдельным скриптом после аудита;
- продовая БД не обновляется деплоем автоматически (см. `AGENTS.md`): миграцию применять на сервере вручную/отдельной командой; при ручном SQL обязательно добавить запись в `__EFMigrationsHistory`.

### 9.3 Правила определения валют

**Quote Currency снимка:**
1. `price.currency` — если добавить модуль `price` в запрос (рекомендуется, но только после проверки реальных ответов Yahoo на отсутствие/форму);
2. `summaryDetail.currency`;
3. если оба отсутствуют — `null` (не подставлять `financialCurrency` как quote: это разные сущности; для рыночных метрик без quote currency значение показывается без кода валюты/с предупреждением).

**Financial Currency снимка:**
1. `financialData.financialCurrency`;
2. `price.financialCurrency` (если доступно в модуле `price`);
3. `defaultKeyStatistics.financialCurrency` (текущий fallback);
4. если все ещё пусто — вывести из валюты отчётных периодов, но только если все участвующие периоды согласованы (одна и та же непустая валюта); иначе `null`.
- **Не** использовать `summaryDetail.currency` как fallback для `FinancialCurrency`.
- После определения обе строки нормализовать (`Trim().ToUpperInvariant()`, единое правило для `GBp`/`GBX` при необходимости).

**Валюты отдельных показателей (правила приёма значения):**

| Группа/показатель | Требуемая валюта значения | Если валюта источника не совпадает/неизвестна |
|---|---|---|
| `MarketCap`, `EnterpriseValue` | `QuoteCurrency` | если `QuoteCurrency` известна и значение из quote-модуля — принять; если `QuoteCurrency` неизвестна — значение можно сохранить, но UI показывает без кода валюты (либо не заполнять — решение зафиксировать до реализации; рекомендуется не заполнять при явном конфликте) |
| `TotalDebt`, `CashAndEquivalents` | `FinancialCurrency`, значение из `financialData` | принимать только если `financialDataCurrency` пуста? **Нет:** если `financialDataCurrency` пуста, валюта значения неизвестна; принимать только при независимо установленной `FinancialCurrency` и отсутствии противоречий; если `financialDataCurrency` задана и ≠ `FinancialCurrency` — не принимать/обнулить + лог/предупреждение |
| `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm` | `FinancialCurrency`; все периоды, участвующие в TTM, должны иметь одну и ту же непустую валюту = `FinancialCurrency` (либо допустимое явное legacy-правило для пустых валют) | при несовпадении/смешении — `null` + лог/предупреждение; никогда не подписывать чужой валютой |
| `FreeCashFlowTtm` | `FinancialCurrency`; последние 4 квартала / выбранный годовой период — одна валюта = `FinancialCurrency` | `null` + лог/предупреждение (текущая логика проверки сохраняется, но сравнивает с `FinancialCurrency`, а не с `QuoteCurrency`) |
| `TotalAssets`, `TotalLiabilities` | `FinancialCurrency`; валюта выбранного последнего balance period должна совпадать с `FinancialCurrency` | иначе `null` + лог/предупреждение; не использовать более старый период другой валюты как замену |
| Поля периода | `ReportedCurrency` периода | значения с другой валютой не смешивать; период с конфликтом не сливать/не принимать конфликтующие поля |
| `EarningsEvent.Revenue*` | `ReportedCurrency` события | при отсутствии — `null`, без подстановки quote currency |

**Правило для пустых валют периода (legacy-совместимость):**
- валюта периода `null` трактуется как «неизвестная»; для TTM/FCF такое значение не должно молча считаться совместимым с любой валютой;
- рекомендуемый строгий вариант: если у участвующих периодов есть `null` хотя бы у одного, TTM не рассчитывается (или рассчитывается только при явной настройке совместимости и логируется как предположение); перед внедрением нужно оценить, у скольких акций legacy-модули реально отдают пустой `currencyCode`, чтобы не потерять TTM массово;
- для `FinancialPeriod` с `ReportedCurrency = null` при слиянии с provider, у которого валюта задана, **не переподписывать** старые значения: либо не сливать значения provider в эту строку (консервативно, с логом), либо полностью заменить строку значениями provider и обнулить непригодные legacy-поля (решение зафиксировать в реализации; рекомендуется первый вариант как не разрушающий данные).

### 9.4 Правила парсинга источников

**Legacy-модули (`MergeIncomeStatements` / `MergeBalanceSheets` / `MergeCashflows`):**
- читать `currencyCode`/`reportedCurrency` для каждого statement;
- нормализовать;
- если у периода уже есть валюта и новый statement даёт другую непустую валюту — **не смешивать**: либо пропустить значения этого statement с логом, либо сохранить их в отдельные поля невозможно → рекомендуется пропускать значения конфликтующего statement (income/balance/cashflow) и логировать конфликт; при этом данные уже принятой валюты сохраняются;
- если у периода валюта пуста, а statement даёт валюту — установить её, если у периода ещё нет значений, или если все ранее принятые значения не имели валюты? Если ранее были приняты значения с `null`-валютой, установка валюты переподпишет их. Строгий вариант: до появления валюты копить значения в периоде с `ReportedCurrency = null`, а при первом непустом `currencyCode` считать, что значения того же statement имеют эту валюту; значения других statement с пустой валютой оставить под вопросом (или тоже считать совместимыми только если все statement одного периода пришли с пустой валютой). Минимум: при смешении пустой и непустой валют в одном периоде не переподписывать пустые значения без лога.

**Timeseries:**
- текущая строгая схема (`currencyCode` обязателен, конфликты внутри периода отбрасываются) сохраняется;
- нормализовать валюту (`Trim` + upper) до сравнений и сохранения;
- при слиянии с legacy-периодом с пустой валютой — см. правило выше (не переподписывать legacy-значения молча);
- при слиянии с legacy-периодом с известной валютой — только при совпадении (уже реализовано, сохранить).

**`quoteSummary` `financialData`:**
- ввести общую функцию проверки «значение из `financialData` допустимо для `FinancialCurrency`»: валюта значения (`financialDataCurrency`) должна быть известна и совпадать с `FinancialCurrency` (или, при отсутствии `financialDataCurrency`, должно быть независимое подтверждение `FinancialCurrency` и отсутствие противоречий);
- применять её **ко всем** `financialData`-показателям: `totalDebt`, `totalCash`, `totalRevenue`, `ebitda`, `freecashflow`;
- `summaryDetail`/`defaultKeyStatistics` рыночные поля проверять на соответствие `QuoteCurrency` (при наличии валюты).

**TTM:**
- расширить `TtmCalculator` или обёртку так, чтобы для каждого из `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm` проверялись валюты выбранных периодов (4 квартала или выбранный annual fallback) — по аналогии с `CalculateFreeCashFlowTtm`: одна валюта у всех участвующих периодов и совпадение с `FinancialCurrency`;
- для annual fallback проверять только фактически выбранный период (как уже сделано для FCF).

### 9.5 Persistence / слияние

**Снимок (`UpsertSnapshotAsync`):**
- разделить поля на две группы обновления:
  - **Quote-группа:** `QuoteCurrency`, `MarketCap`, `EnterpriseValue`;
  - **Financial-группа:** `FinancialCurrency`, `TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm`, `FreeCashFlowTtm`, `TotalAssets`, `TotalLiabilities`.
- Для каждой группы:
  - если provider валюта задана и совпадает с existing (case-insensitive, после нормализации) — обычное обновление полей `provider ?? existing`;
  - если provider валюта задана и **отличается** от existing — заменить группу целиком: установить новую валюту и присвоить все поля группы из provider (включая `null`), чтобы старые значения не переподписывались; залогировать смену валюты;
  - если provider валюта пуста:
    - если provider не содержит значений группы — оставить existing без изменений;
    - если provider содержит значения группы — не смешивать с existing с известной валютой: либо пропустить значения группы с логом, либо (если existing валюта тоже пуста) обновить как раньше; выбор зафиксировать, рекомендуется не смешивать при известной existing-валюте;
  - если existing валюта пуста, а provider валюта задана — заменить группу значениями provider и установить валюту (старые значения неизвестной валюты не переподписывать).
- `FreeCashFlowTtm` сохраняет особое правило полноты (authoritative Cash Flow response replaces, иначе preserve), но внутри своей группы и с учётом валюты.
- Нормализовать валюты при записи.
- Опционально: писать warning в `WarningMessage`, если валюта изменилась/конфликт.

**Периоды (`MergePeriod`):**
- сравнивать нормализованные валюты;
- конфликт непустых валют → пропуск периода (как сейчас), лог;
- existing `null` + provider известная → **не сливать** значения provider в строку с неизвестной валютой (консервативно: пропуск + лог; либо полная замена строки — обосновать отдельно);
- existing известная + provider `null` → не сливать значения provider (пропуск значений с логом или только безопасные метаданные);
- оба `null` → слияние как раньше;
- совпадение валют → обновление полей по текущим правилам (с сохранением логики FCF из №4.6) и нормализация `ReportedCurrency`.

**Историчность:** не удалять старые периоды при смене валюты; периоды разных лет могут иметь разные `ReportedCurrency`, UI показывает валюту по строке. Для снимка хранится только текущая группа; при смене валюты старое значение заменяется новым, история не ведётся (если потребуется аудит — отдельная таблица истории, вне рамок этой задачи).

### 9.6 API / DTO

- `FundamentalsSnapshotDto`:
  - добавить `string? QuoteCurrency`, `string? FinancialCurrency`;
  - оставить `string? Currency` как deprecated (для обратной совместимости); правило заполнения: `Currency = QuoteCurrency ?? FinancialCurrency` (или прежняя логика fallback, если нужно сохранить поведение старых клиентов; рекомендуется явно задокументировать deprecated-семантику);
- `FinancialPeriodDto.ReportedCurrency` без изменений;
- `EarningsEventDto`: добавить `string? ReportedCurrency` (из `EarningsEvent.ReportedCurrency`);
- `FundamentalsController.ToResponse`: маппинг новых полей;
- при валютных конфликтах/пропусках — по возможности отражать это в `WarningMessage` (например, «Часть фундаментальных показателей скрыта из-за несопоставимых валют») или в расширенном `ModuleReport`; минимум — не молчать в логах;
- Swagger/документация: описать семантику `quoteCurrency` (рыночные метрики) и `financialCurrency` (отчётные метрики), deprecated `currency`.

### 9.7 UI (React и Blazor)

- **React `StockFundamentalsDrawer.tsx`:**
  - карточки `MarketCap`, `EnterpriseValue` → `snapshot.quoteCurrency`;
  - карточки `TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `NetIncomeTtm`, `EbitdaTtm`, `FreeCashFlowTtm` и (если отображаются) `OperatingIncomeTtm` → `snapshot.financialCurrency`;
  - `TotalAssets`, `TotalLiabilities` → `snapshot.financialCurrency`;
  - таблицы периодов → `record.reportedCurrency` (без изменений);
  - earnings `RevenueEstimate`/`RevenueReported` → `record.reportedCurrency` (новое поле);
  - в `formatCompactFinancialValue` поведение при `null` оставить: число без кода валюты (возможно, добавить tooltip «валюта не указана»);
  - при смешанных валютах (SAP) карточки естественно покажут USD для MarketCap и EUR для фундаментальных показателей.
- **Blazor `StockFundamentalsPanel.razor`:** те же правила; обновить private-классы `FundamentalsSnapshot` (`QuoteCurrency`, `FinancialCurrency`, legacy `Currency`) и `FinancialPeriod` (без изменений), `EarningsEvent` (`ReportedCurrency`); `Financial(value, currency)` оставить с текущим поведением при `null`.
- Удалить неиспользуемые private-классы Fundamentals из `PortfolioDetail.razor:1233-1275`, чтобы не было расхождений.
- `FinanceApp.Frontend/src/types/index.ts`: обновить `FundamentalsSnapshotDto` (`quoteCurrency`, `financialCurrency`, deprecated `currency`), `EarningsEventDto` (`reportedCurrency`).
- Справка `help/content.ts`: добавить раздел о различии валюты котировки и валюты отчётности, примере SAP/ADR, отсутствии автоконвертации и правилах отображения при несовпадении.

### 9.8 Тесты (целевые)

- **Обновить существующие:**
  - SAP-тест `YahooFundamentalsTimeseriesTests.cs:399-434`: ожидать `QuoteCurrency == "USD"`, `FinancialCurrency == "EUR"`, `TotalDebt = 12345` и `Cash = 50` в EUR-группе, `TotalAssets`/`TotalLiabilities` заполнены из последнего EUR-периода, EUR TTM/FCF рассчитываются (если есть 4 квартала); `Snapshot.Currency` (legacy) проверить отдельно;
  - тесты `YahooFundamentalsServiceTests.cs:1125-1278` и `YahooFundamentalsCashFlowIntegrationTests.cs`: разделить ожидания по `QuoteCurrency`/`FinancialCurrency`, сохранить проверки «не смешивать значения»;
  - тесты `MergeTimeseriesPeriods`/`MergePeriod` и stored-currency conflict — дополнить случаями смены валюты снимка и пустых валют.
- **Добавить:**
  - парсинг `price`-модуля и приоритеты `QuoteCurrency`/`FinancialCurrency` (если модуль добавляется);
  - полный SAP-кейс с 4 кварталами EUR legacy и EUR timeseries: TTM и FCF TTM в EUR, без USD-подписи;
  - `financialData` с `financialCurrency=EUR`, `summaryDetail.currency=USD`: `totalDebt`/`totalCash` принимаются как EUR, а не USD;
  - несовпадение валют balance-периода и `FinancialCurrency` → `TotalAssets/TotalLiabilities = null` + warning;
  - TTM с кварталами в разных валютах → TTM = null;
  - смена валюты снимка при upsert: старая группа не переподписывается, группа заменяется целиком;
  - `MergePeriod`: existing null + provider known → значения не сливаются/логируется; provider null + existing known → не сливаются;
  - legacy-конфликт валют income/balance/cashflow в одном периоде;
  - нормализация `Trim`/`ToUpperInvariant` (и `GBp`/`GBX`, если применимо);
  - `EarningsEvent.ReportedCurrency` из `earningsHistory.currency`;
  - API-контракт: наличие `quoteCurrency`, `financialCurrency`, deprecated `currency`, `reportedCurrency` у earnings;
  - UI-тесты React/JSDOM и Blazor-разметка: рыночные карточки — quote currency, фундаментальные — financial currency, периоды — reportedCurrency, earnings — своя валюта.
- **Совместимость:** старые тесты на `Snapshot.Currency` либо перевести на новый контракт, либо сохранить как проверку deprecated-поля — зафиксировать в плане реализации.

---

## 10. Предлагаемая этапность внедрения

1. **Этап 0 — согласование и аудит данных.**
   - Утвердить модель: `QuoteCurrency` + `FinancialCurrency` на снимке, `ReportedCurrency` на периоде, `ReportedCurrency` на `EarningsEvent`.
   - Провести аудит продовой БД (только чтение): распределение `FundamentalsSnapshots.Currency`, `FinancialPeriods.ReportedCurrency`, наличие пустых/нестандартных кодов, долю акций с расхождением валют (например, SAP, ADR, UK `GBp`).
   - Решить вопросы: добавлять ли модуль `price`; правило для `null`-валют в legacy TTM; судьба `financialData` при отсутствии `financialCurrency`.
2. **Этап 1 — модель и миграция (аддитивно).**
   - Добавить nullable-поля `QuoteCurrency`, `FinancialCurrency` (и `EarningsEvent.ReportedCurrency`).
   - Миграция EF; на проде применить вручную с записью в `__EFMigrationsHistory`.
   - Старое `Currency` оставить deprecated; backfill не делать вслепую (или выполнить по результатам аудита).
3. **Этап 2 — сбор Yahoo.**
   - Раздельное определение Quote/Financial Currency; нормализация.
   - Добавить `price`-модуль (если решено) и fallback-цепочки.
   - Валютные проверки для `financialData` (включая `totalDebt`/`totalCash`), TTM income-метрик, балансовых агрегатов, FCF TTM относительно `FinancialCurrency`.
   - Строгая проверка валют legacy-модулей в пределах периода; правила слияния timeseries/legacy без переподписи.
4. **Этап 3 — сохранение/обновление.**
   - Групповая замена при смене валюты снимка; запрет переподписи старых значений.
   - Правила `MergePeriod` для пустых/несовпадающих валют; нормализация.
   - Предупреждения о валютных конфликтах (лог + по возможности `WarningMessage`).
5. **Этап 4 — API/DTO.**
   - Новые поля, маппинг, deprecated `currency`; обновить Swagger/документацию.
6. **Этап 5 — UI/справка.**
   - React и Blazor: разнести валюты по карточкам/таблицам/earnings; удалить мёртвые классы; обновить типы и справку.
7. **Этап 6 — тесты и проверка.**
   - Обновить и добавить тесты (backend, React, Blazor-разметка/Playwright desktop/tablet по `AGENTS.md`).
   - После деплоя — принудительно обновить Fundamentals по проблемным тикерам (SAP и др.) и визуально проверить.
8. **Этап 7 — очистка (позже).**
   - Удалить deprecated `Currency` из БД/API после отказа старых клиентов; при необходимости — таблица истории смены валют.

---

## 11. Риски и открытые вопросы

1. **Семантика `price`-модуля Yahoo.** Состав полей и наличие `financialCurrency` в `price` нужно проверить на реальных ответах (в т.ч. для SAP, британских бумаг с `GBp`, швейцарских, японских). Сервис сейчас модуль `price` не запрашивает; добавление должно быть безопасным при его отсутствии.
2. **`enterpriseValue` и `marketCap`.** Принято, что это Quote Currency; перед реализацией стоит подтвердить на реальных ответах для ADR/мультилистинговых компаний, что Yahoo не отдаёт эти поля в валюте отчётности.
3. **`GBp`/`GBX` и минорные единицы.** Для Fundamentals это в основном касается `MarketCap`/`EnterpriseValue`; нужно согласовать с существующей логикой `QuoteCurrencyMetadata` (нормализация `GBp`/`GBX` → `GBP` ×0.01 или хранение исходного кода). В отчётности компаний обычно целые единицы валюты, но правило должно быть явным.
4. **Backfill существующих данных.** Одно поле `Currency` смешивало Quote и Financial; без источника невозможно однозначно восстановить обе валюты для старых строк. Варианты: оставить новые поля пустыми до refresh, либо заполнить `QuoteCurrency`/`FinancialCurrency` по результатам ручного аудита и рыночных данных.
5. **Пустые `currencyCode` в legacy-модулях.** Если ужесточить правило (не считать `null` совместимым с любой валютой), часть бумаг может потерять TTM до исправления данных; нужен замер по БД и, возможно, мягкий переходный период с логированием.
6. **Смена валюты отчётности компанией.** Периоды разных лет могут иметь разные `ReportedCurrency`; TTM на стыке валют должен быть `null` (без конвертации), а UI периода — показывать валюту в каждой строке. Нужно решить, как отображать снимок в момент смены (`FinancialCurrency` от `financialData` берётся из текущего ответа).
7. **Обратная совместимость API.** Старое `currency` будет deprecated; нужно определить срок и поведение (`quoteCurrency ?? financialCurrency`) и убедиться, что старые версии React/Blazor не сломаются во время деплоя.
8. **Продовая миграция.** По `AGENTS.md` миграция на прод не применяется автоматически; нужен ручной шаг с записью в `__EFMigrationsHistory` и проверкой.
9. **Потребители Fundamentals.** `StockTechnicalAnalysisService` и другие места, использующие числовые поля снимка, стоит проверить на валютные допущения после изменения семантики; сейчас `TotalDebt / EbitdaTtm` может быть смешанным при старом поведении.
10. **Тесты, закрепляющие старое поведение.** SAP-тест и тесты `Snapshot.Currency` придётся осознанно переписать; важно не «подогнать» их под новую логику, а зафиксировать новые контракты.

---

## 12. Приложение: ключевые ссылки

### Исходники
- `FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs:10-43`
- `FinanceApp.Core/Models/FinancialPeriod.cs:9-46`
- `FinanceApp.Core/Models/EarningsEvent.cs:10-31`
- `FinanceApp.Data/Data/AppDbContext.cs:872-953`
- `FinanceApp.Data/Migrations/20260814000000_AddFundamentals.cs:39,103`
- `FinanceApp.Data/Migrations/20261227132534_AddCashFlowComponentsToFinancialPeriods.cs:11-36`
- `FinanceApp.API/Services/YahooFundamentalsService.cs`:
  - `:65-67` — список модулей quoteSummary (без `price`);
  - `:430-593` — `ParseFundamentals` (сборка снимка, валютные проверки);
  - `:595-611` — `IsFinancialDataCurrencyCompatible` / `ApplyFinancialDataCurrencyCompatibility`;
  - `:620-719` — `MergeTimeseriesPeriods`;
  - `:721-803` — применение Cash Flow и `ResolveFreeCashFlow`;
  - `:805-817` — `IsPeriodCurrencyCompatibleWithSnapshot`;
  - `:824-900` — `CalculateFreeCashFlowTtm`;
  - `:940-941` — `NormalizeCurrency`;
  - `:1029-1134` — парсинг legacy-периодов и `ReportedCurrency`;
  - `:1257-1288` — `BuildEarningsEvents` (поле `currency` не читается);
  - `:1854-1877` — `GetOptionalString` (без нормализации).
- `FinanceApp.API/Services/YahooFundamentalsTimeseries.cs:67-70, 306-366, 696-713, 726-851`
- `FinanceApp.API/Services/FundamentalsService.cs:246-333, 391-488`
- `FinanceApp.API/Services/TtmCalculator.cs` (нет валютных проверок)
- `FinanceApp.API/Controllers/FundamentalsController.cs:69-135`
- `FinanceApp.API/Models/FundamentalsDtos.cs:13-77`
- `FinanceApp.API/Services/YahooQuoteService.cs:230-231`
- `FinanceApp.API/Services/StockQuoteConversionService.cs:168-212`
- `FinanceApp.Core/Models/StockHistoricalPrice.cs:41-43`
- `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx:30-51, 107-228, 369-413`
- `FinanceApp.Frontend/src/types/index.ts:331-…` (DTO-интерфейсы)
- `FinanceApp.Frontend/src/help/content.ts:99-113`
- `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor:33-50, 66, 79, 141-146, 155-157`
- `FinanceApp.Blazor/Components/Pages/PortfolioDetail.razor:1233-1275` (неиспользуемые дубли)

### Тесты/фикстуры
- `FinanceApp.Core.Tests/YahooFundamentalsServiceTests.cs:112-112, 1125-1278`
- `FinanceApp.Core.Tests/YahooFundamentalsTimeseriesTests.cs:399-434, 539-…, 556-…, 662-…, 806-…`
- `FinanceApp.Core.Tests/YahooFundamentalsTimeseriesCashFlowTests.cs:277-…, 349-405, 408-…`
- `FinanceApp.Core.Tests/YahooFundamentalsCashFlowIntegrationTests.cs:282-329, 600-…, 618-…`
- `FinanceApp.Core.Tests/Fixtures/YahooFundamentalsTimeseries/SAP_timeseries.json`

### Глоссарий
- **Quote Currency** — валюта, в которой торгуется бумага и выражены рыночные метрики (цена, `MarketCap`, `EnterpriseValue`).
- **Reported / Financial Currency** — валюта, в которой компания составляет финансовую отчётность; в ней выражены выручка, прибыль, долг, денежные средства, баланс, денежные потоки.
- **`currencyCode`** — код валюты факта в `fundamentals-timeseries` и legacy-модулях отчётности.
- **`reportedValue`** — числовое значение факта в `fundamentals-timeseries` (в валюте `currencyCode`).
- **`financialCurrency`** — поле Yahoo, обозначающее валюту отчётности (в `financialData`/`price`/`chart.meta`), в отличие от `currency` — валюты котировки.

---

## 13. Итоговый вывод

Текущая реализация Fundamentals смешивает две разные сущности — валюту биржевой котировки и валюту финансовой отчётности — в одном поле `CompanyFundamentalsSnapshot.Currency`. Для бумаг с совпадающими валютами (большинство локальных листингов) это незаметно, но для ADR/мультилистинговых компаний (SAP и аналогичных) приводит к неверным подписям фундаментальных показателей, потере корректных балансовых/TTM-данных и к потенциальному смешению валют при TTM и обновлении снимка.

Целевое решение — добавить раздельные `QuoteCurrency` и `FinancialCurrency` на снимке, оставить `ReportedCurrency` на периоде и `ReportedCurrency` на earnings-событиях, нормализовать коды валют, проверять валюту каждого источника относительно её группы, атомарно заменять группу при смене валюты и обновить API/UI/тесты. Это устраняет SAP-дефект без конвертации валют и сохраняет обратную совместимость API.
