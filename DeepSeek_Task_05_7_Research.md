# Задание №5.7 — Сквозной аудит корректности фундаментальных данных Intel (INTC)

**Проект:** FinanceApp  
**Ветка:** `main`  
**HEAD:** `f5c41167c57e4ec9313380d9b87074443cc6f720`  
**Дата аудита:** 30.12.2026  
**Режим:** только исследование. Исходный код, тесты, EF-модели, миграции, схема БД, DTO, API и конфигурация не изменялись. Commit / push / deploy не выполнялись.

> **Ключевой вывод.** Проблема с INTC — не ошибка арифметики TTM и не ошибка конкретной формулы FCF. Основная причина — сочетание трёх факторов:
> 1. `quoteSummary`-модули Yahoo для INTC не содержат валюту в legacy-отчётах (`currencyCode`/`reportedCurrency` отсутствуют), а `financialData.financialCurrency = USD`.
> 2. `YahooFundamentalsService.MergeTimeseriesPeriods` при существующем legacy-периоде с `ReportedCurrency = null` и значимыми данными **полностью пропускает** значения Timeseries, включая OCF, CapEx, FCF, Operating Income, Total Assets/Liabilities/Debt.
> 3. Из-за этого TTM Net Income отклоняется `TtmCurrencyGuard` (`PeriodCurrencyUnknown`) и становится `null`, а TTM Revenue/EBITDA/FCF подменяются непрозрачными скалярами `financialData` (`totalRevenue`, `ebitda`, `freecashflow`), которые не согласуются с официальной отчётностью Intel и квартальными рядами Yahoo.

---

## 1. Executive Summary

### 1.1. Итоговая оценка

| Показатель | Старый снимок БД (2026-12-19) | Поведение текущего кода на данных INTC | Официальная отчётность Intel | Вердикт |
|---|---:|---:|---:|---|
| TTM Revenue | 59,892,000,000 | `financialData.totalRevenue` = 59,891,998,720 | 59,892 млн (Q4'25–Q3'26) | Корректно по значению, но источник — fallback |
| TTM Net Income | -12,032,000,000 | **`null`** после refresh: TTM отклонён guard'ом | -12,032 млн (attributable to Intel) | **Критический дефект**: корректное значение теряется |
| TTM EBITDA | 19,135,000,576 | `financialData.ebitda` = 19,135,000,576 | GAAP-derived EBITDA ≈ 14,381 млн | **Существенное расхождение / неопределённая семантика** |
| TTM FCF | 806,499,968 | `financialData.freecashflow` = 806,499,968 | 3,768 млн (OCF 17,472 − CapEx 13,704) | **Существенное расхождение** |
| Total Assets | `null` | Q3 2025: 204,514 млн (устаревший период) | Q3 2026: 228,574 млн | **Устаревшее значение** |
| Total Liabilities | `null` | Q3 2025: 87,784 млн (устаревший период) | Q3 2026: 97,018 млн | **Устаревшее значение** |
| Total Debt | 50,133,999,616 | 50,133,999,616 | 50,134 млн (46,317 + 3,817) | Корректно по значению |
| Cash | 54,004,998,144 | 54,004,998,144 | Cash & equivalents 21,846 + ST investments 32,159 = 54,005 млн | Число корректно как «cash + ST investments», но подпись «Cash» вводит в заблуждение |
| Enterprise Value | 325,293,015,040 (старая цена) / 318,383,489,024 (текущий Yahoo) | Берётся готовый `enterpriseValue` | Формула с Minorities 16,642 млн сходится | Число Yahoo воспроизводимо, но Minority Interest не хранится и не показывается |
| AsOfDate | 2027-12-31 | 2027-12-31 | Актуальный отчётный период — 2026-09-26/30 | **Будущая дата в UI/API** |
| Квартальные OCF / CapEx / FCF / Operating Income | В старом снимке отсутствуют | Заполнены только для 2025-09-30; за 2025-12-31…2026-09-30 отсутствуют | Доступны за все кварталы | **Потеря данных Timeseries** |
| Квартальный EBITDA | `null` у всех периодов | `null` у всех периодов | Intel GAAP EBITDA не публикует; расчётно доступна | Колонка не заполняется; наблюдение «EBITDA = Net Income» текущим кодом не подтверждается |

### 1.2. Главные выводы

1. **Критический дефект слияния источников.** Для INTC legacy-периоды `quoteSummary` не имеют валюты. В `MergeTimeseriesPeriods` ветка `existingCurrency is null && HasMeaningfulPeriodData(existing)` (строки 855–866) считает такие периоды «непереназначаемыми» и игнорирует провайдерские значения Timeseries. В результате:
   - годовые периоды 2022–2025 и кварталы 2025-12-31…2026-09-30 не получают OCF/CapEx/FCF, Operating Income, Total Assets/Liabilities/Debt из Timeseries;
   - новый период 2025-09-30 (которого нет в legacy-выборке из 4 кварталов) создаётся из Timeseries с валютой USD;
   - `SelectLatestBalancePeriod` выбирает **2025-09-30** и тянет в снимок устаревшие Total Assets/Liabilities вместо 2026-09-30;
   - TTM Net Income отклоняется из-за отсутствия валюты у выбранных legacy-кварталов;
   - `OperatingIncomeTtm` остаётся `null`;
   - `CalculateFreeCashFlowTtm` видит только один квартал с Cash Flow (2025-09-30) и возвращает `null`, после чего срабатывает fallback на `financialData.freecashflow`.

2. **TTM Net Income был корректен в старом снимке, но текущий refresh его обнулит.** В БД от 2026-12-19 сохранено `-12,032,000,000` (совпадает с официальным `NetIncomeLoss` Intel). Текущий код при refresh отклоняет расчёт guard'ом `PeriodCurrencyUnknown`, возвращает `(null, RejectedCurrencyConflict)` и через `ResolveMergedValue` очищает сохранённое значение.

3. **TTM FCF и TTM EBITDA — это не расчёт приложения, а скаляры `financialData`.** Для INTC:
   - `financialData.ebitda` = 19,135,000,576, тогда как GAAP-derived EBITDA (OperatingIncomeLoss + D&A) = 14,381 млн, а Yahoo `NormalizedEBITDA` TTM = 20,453 млн;
   - `financialData.freecashflow` = 806,499,968, тогда как официальный TTM FCF = 3,768 млн и сумма квартальных Yahoo FCF = 3,768 млн;
   - `financialData.operatingCashflow` = 17,472 млн, что совпадает с официальным TTM OCF.
   Методология скаляров Yahoo не документирована и не воспроизводится из доступных квартальных/годовых рядов.

4. **Квартальный/годовой `FinancialPeriod.Ebitda` всегда `null` для INTC.** Legacy `ebitda` в ответе Yahoo отсутствует/пустой, а текущий Timeseries-запрос вообще не запрашивает EBITDA и D&A. Наблюдение, что в колонке EBITDA отображаются значения `3.32 / -11.03 / -3.73 / -0.59`, совпадающие с Net Income, **не подтверждается** текущим кодом, DTO, UI-маппингом и старым снимком БД. Это вынесено в раздел неподтверждённых наблюдений.

5. **Критический риск семантики Yahoo Operating Income.** `quarterlyOperatingIncome` Yahoo существенно расходится с официальным GAAP `OperatingIncomeLoss` (особенно Q1 2026: 934 млн Yahoo против -3,136 млн GAAP; разница 4,070 млн). Если исправить только дефект слияния, `OperatingIncomeTtm` станет 6,026 млн вместо официальных 1,762 млн. Это отдельный высокий риск, который нельзя игнорировать при исправлении D1.

6. **Производные/косметические проблемы:** `AsOfDate = 2027-12-31` из прогнозных `earningsTrend`; `Cash` в UI на самом деле `totalCash` (cash + short-term investments); Minority Interest (16,642 млн) не хранится и не отображается, из-за чего видимые компоненты EV не сходятся; fiscal identity теряется; за 2025-09-30 нет Revenue/Net Income в текущем наборе.

### 1.3. Классификация дефектов (кратко)

| ID | Severity | Дефект | Статус |
|---|---|---|---|
| D1 | **Critical** | Потеря Timeseries-значений при слиянии с legacy-периодом без валюты; каскад: NULL Net Income TTM, отсутствие cash flow/balance/OI, устаревший баланс | Подтверждён |
| D2 | **High** | Persistence merge `MergePeriod` не заполняет существующие периоды с `ReportedCurrency = null`, даже если провайдер даёт корректную валюту | Подтверждён |
| D3 | **High** | TTM FCF = `financialData.freecashflow` (806,5 млн) вместо расчёта 3,768 млрд; нет cross-check | Подтверждён |
| D4 | **High** | TTM EBITDA = `financialData.ebitda` (19,135 млрд) без проверки и согласования с GAAP-derived/Normalized | Подтверждён |
| D5 | **Medium** | `FinancialPeriod.Ebitda` никогда не заполняется; Timeseries не запрашивает EBITDA/D&A | Подтверждён |
| D6 | **High (риск данных)** | `OperatingIncome` Yahoo расходится с GAAP `OperatingIncomeLoss`; TTM OI при исправлении D1 будет неверным | Подтверждённое расхождение |
| D7 | **Medium** | Семантика Cash/EV: `Cash` включает ST investments; Minority Interest не хранится; EV только готовый скаляр | Подтверждён |
| D8 | **Medium** | `AsOfDate = 2027-12-31` из-за прогнозных `earningsTrend` | Подтверждён |
| D9 | **Low/Medium** | Потеря FiscalYear/FiscalQuarter; календарные month-end даты Yahoo вместо fiscal dates Intel; риск при mixed identity | Подтверждён |
| D10 | **Low** | Нет Revenue/Net Income за 2025-09-30 в текущем merged-наборе | Подтверждён |
| D11 | **Medium** | Снимок может считаться `Fresh`, несмотря на NULL NetIncomeTtm и устаревший баланс; completeness не проверяет ключевые TTM-метрики | Подтверждён |

---

## 2. Методика, источники и ограничения

### 2.1. Что проверено

- Исходный код на `main` HEAD `f5c41167`:
  - `FinanceApp.API/Services/YahooFundamentalsService.cs`
  - `FinanceApp.API/Services/YahooFundamentalsTimeseries.cs`
  - `FinanceApp.API/Services/FundamentalsService.cs`
  - `FinanceApp.API/Services/TtmCalculator.cs`
  - `FinanceApp.API/Services/TtmCurrencyGuard.cs`
  - `FinanceApp.API/Services/FundamentalsCompleteness.cs`
  - `FinanceApp.API/Controllers/FundamentalsController.cs`
  - `FinanceApp.API/Models/FundamentalsDtos.cs`
  - `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor`
  - `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx`
  - тесты `FinanceApp.Core.Tests/*`
- Реальные ответы Yahoo Finance для INTC:
  - `quoteSummary` с модулями `summaryDetail,financialData,defaultKeyStatistics,incomeStatementHistory,incomeStatementHistoryQuarterly,earningsHistory,earningsTrend,cashflowStatementHistory,cashflowStatementHistoryQuarterly,balanceSheetHistory,balanceSheetHistoryQuarterly,calendarEvents`;
  - `fundamentals-timeseries` с расширенным диагностическим набором из 48 типов (включая Net Income, Total Revenue, Normalized EBITDA, D&A, Cash, Minority Interest, Long/Current Debt).
- Официальная отчётность Intel:
  - SEC EDGAR `companyfacts` CIK `0000050863`: `https://data.sec.gov/api/xbrl/companyfacts/CIK0000050863.json`;
  - SEC EDGAR `submissions`: `https://data.sec.gov/submissions/CIK0000050863.json`;
  - формы 10-K/10-Q за FY2025, Q3 2025, Q1–Q3 2026.
- Локальная MySQL `FinanceApp_dev` — **только чтение**, снимок INTC `Id = 37`, `StockId = 7`, `FetchedAtUtc = 2026-12-19 18:55:01`.

### 2.2. Ограничения

1. Локальная dev-БД отстаёт от текущих миграций:
   - в `fundamentalssnapshots` нет колонок `QuoteCurrency`, `FinancialCurrency`;
   - в `financialperiods` нет `OperatingCashFlow`, `CapitalExpenditures`.
   Поэтому старый снимок 2026-12-19 используется как исторический факт, а поведение текущего кода для обновлённого снимка определяется трассировкой кода и реальных входных данных, без запуска destructive-запросов к БД.
2. Полный HTTP-запрос к защищённому API FinanceApp с авторизацией не выполнялся; вывод о результате refresh INTC сделан по детерминированной цепочке парсинга/расчёта/сохранения.
3. Yahoo Timeseries отдаёт только 5 последних кварталов и 4 последних года; legacy `quoteSummary` — 4 квартала и 4 года. Более глубокая история в этом аудите не проверялась.
4. Intel не публикует готовый GAAP EBITDA в отчётности. Все значения GAAP EBITDA в отчёте **расчётные** (`OperatingIncomeLoss + Depreciation + AmortizationOfIntangibleAssets`) и явно помечены как derived.
5. Q4 2025 официальные значения **выведены** как FY2025 минус 9 месяцев 2025 (по данным SEC XBRL).
6. Даты периода Yahoo — календарные концы месяца (`2026-03-31`, `2026-06-30`, `2026-09-30`, `2025-12-31`), официальные fiscal period end Intel — `2026-03-28`, `2026-06-27`, `2026-09-26`, `2025-12-27`. Значения при этом совпадают; это отдельно отмечено в D9.

---

## 3. Архитектура получения Fundamentals

### 3.1. Поток данных

```text
UI (Blazor StockFundamentalsPanel / React StockFundamentalsDrawer)
  -> GET /api/Stocks/{id}/fundamentals  или  POST /api/Stocks/{id}/fundamentals/refresh
    -> FundamentalsController
      -> FundamentalsService.GetFundamentalsAsync / RefreshFundamentalsAsync
        -> YahooFundamentalsService.GetFundamentalsAsync(symbol)
          1. quoteSummary (legacy):
             incomeStatementHistory (+Quarterly),
             balanceSheetHistory (+Quarterly),
             cashflowStatementHistory (+Quarterly),
             earningsHistory, earningsTrend, calendarEvents,
             summaryDetail, financialData, defaultKeyStatistics
          2. fundamentals-timeseries:
             annual/quarterly TotalAssets, TotalLiabilitiesNetMinorityInterest,
             TotalDebt, OperatingCashFlow, CapitalExpenditure, FreeCashFlow,
             OperatingIncome
             (14 типов; NetIncome/Revenue/EBITDA/D&A/Cash/MI не запрашиваются)
          3. ParseFundamentals:
             BuildPeriods(legacy)
               -> MergeIncomeStatements / MergeBalanceSheets / MergeCashflows
             BuildEarningsEvents (earningsHistory + earningsTrend + calendarEvents)
             MergeTimeseriesPeriods(legacyPeriods, timeseriesPeriods)
             TTM:
               RevenueTtm/NetIncomeTtm/EbitdaTtm — только по legacyPeriods + TtmCurrencyGuard
               OperatingIncomeTtm — legacy + merged periods, где есть OperatingIncome
               FreeCashFlowTtm — все merged periods с cash flow + TtmCurrencyGuard
             Fallback: financialData.totalRevenue / ebitda / freecashflow
             Snapshot: MarketCap/EV/Debt/Cash из summaryDetail/financialData/defaultKeyStatistics
             TotalAssets/TotalLiabilities: SelectLatestBalancePeriod(periods)
             AsOfDate = ResolveAsOfDate(periods, earningsEvents)
        -> UpsertSnapshotAsync
           -> обновление полей снимка (ResolveMergedValue + UpdateMetadata)
           -> MergePeriods / MergePeriod (строгая проверка валют)
        -> CompanyFundamentalsSnapshot + FinancialPeriod + EarningsEvent
      -> FundamentalsController.ToResponse -> FundamentalsResponse DTO
    -> UI: карточки, годовые/квартальные таблицы, earnings
```

### 3.2. Ключевые точки кода

| Этап | Файл / метод | Строки | Роль |
|---|---|---|---|
| Запрос legacy-модулей | `YahooFundamentalsService.cs`, `Modules` | 69–71 | Список модулей `quoteSummary` |
| Запрос Timeseries | `YahooFundamentalsTimeseries.cs`, `RequestedTypesCsv` | 76–77 | Только 14 типов: Assets, Liabilities, Debt, OCF, CapEx, FCF, OI |
| Парсер Timeseries | `YahooFundamentalsTimeseriesParser`, `KnownTypes` | 80–113 | Маппинг только этих 14 типов |
| Legacy-парсинг | `YahooFundamentalsService.BuildPeriods` | 1234–1250 | 6 legacy-модулей |
| Income legacy | `MergeIncomeStatements` | 1252–1277 | `Revenue`, `OperatingIncome`, `NetIncome`, `Ebitda` (строки 1272–1275) |
| Balance legacy | `MergeBalanceSheets` | 1279–1305 | `TotalDebt`, `TotalAssets`, `TotalLiabilities` |
| Cash Flow legacy | `MergeCashflows` | 1307–1339 | `OperatingCashFlow`, `CapitalExpenditures`, `FreeCashFlow` |
| Fiscal identity | `ResolveFiscalIdentity` | 1456–1480 | Только явные `fiscalYear`/`fiscalQuarter`, иначе `null` |
| Слияние Timeseries | `MergeTimeseriesPeriods` | 773–911 | Ключевой дефект D1: строки 835–866 |
| TTM Income/EBITDA | `CalculateIncomeTtm` | 1033–1058 | `TtmCurrencyGuard` + лог |
| TTM FCF | `CalculateFreeCashFlowTtm` | 1060–1094 | Только периоды с cash flow |
| FCF формула | `ResolveFreeCashFlow` | 976–995 | Direct FCF, иначе `OCF + CapEx` |
| Fallback `financialData` | `ParseFundamentals` | 518–585 | Revenue/EBITDA/FCF fallback |
| Balance aggregate | `SelectLatestBalancePeriod` | 766–771 | Берёт самый свежий период, где есть Assets/Liabilities |
| EV / MarketCap | `ParseFundamentals` | 631–632 | Берётся готовый `enterpriseValue` |
| AsOfDate | `ResolveAsOfDate` | 2251–2276 | Максимум по периодам и всем earnings-событиям |
| Persistence merge | `FundamentalsService.MergePeriod` | 586–667 | Строки 601–614: пропуск при unknown currency |
| DTO | `FundamentalsController.ToResponse` | 69–135 | Проброс полей без MinorityInterest/Cash split |
| UI Blazor | `StockFundamentalsPanel.razor` | 34–38, 60–67 | Карточки и таблица; `Ebitda` отдельной колонкой |
| UI React | `StockFundamentalsDrawer.tsx` | 361–363, 369–389, 107–163 | `As of`, карточки, колонки таблицы |

---

## 4. Исходные поля Yahoo для INTC

### 4.1. Legacy `quoteSummary`

| Модуль | Фактическое содержимое INTC | Валюта | Fiscal identity |
|---|---|---|---|
| `incomeStatementHistory` (Annual) | 4 периода (2022–2025): заполнены `totalRevenue` и `netIncome`; `operatingIncome`, `ebitda`, `ebit`, `grossProfit` и др. — `{}`/0/отсутствуют | `currencyCode`/`reportedCurrency` отсутствуют | `fiscalYear`/`fiscalQuarter` отсутствуют |
| `incomeStatementHistoryQuarterly` | 4 периода (2025-12-31, 2026-03-31, 2026-06-30, 2026-09-30): заполнены только `totalRevenue` и `netIncome`; `operatingIncome` = `{}`, `ebitda` = `null`, `ebit` = 0 | отсутствует | отсутствует |
| `balanceSheetHistory` / `Quarterly` | Только `endDate` (4 периода), без Assets/Liabilities/Debt | отсутствует | отсутствует |
| `cashflowStatementHistory` / `Quarterly` | Только `endDate` и `netIncome`; `totalCashFromOperatingActivities`, `capitalExpenditures`, `freeCashFlow` отсутствуют | отсутствует | отсутствует |
| `earningsHistory` | 4 фактических квартала с EPS/Revenue estimate/actual и `currency = USD` | USD в `earningsHistory` | `quarter` — календарный конец |
| `earningsTrend` | Прогнозы `0q`, `+1q`, `0y`, `+1y`; у `+1y` `endDate = 2027-12-31` | USD | календарные даты |
| `calendarEvents` | `earningsDate = 2027-01-28` (estimate) | — | — |

**Пример фактического ответа `incomeStatementHistoryQuarterly` (Q3 2026):**

```json
{
  "endDate": {"raw": 1790726400, "fmt": "2026-09-30"},
  "operatingIncome": {},
  "ebitda": null,
  "ebit": {"raw": 0, "fmt": null, "longFmt": "0"},
  "grossProfit": {"raw": 0, "fmt": null, "longFmt": "0"},
  "netIncome": {"raw": 3320000000, "fmt": "3.32B"},
  "totalRevenue": {"raw": 16513000000, "fmt": "16.51B"}
}
```

**Важно:** `TryReadStatementCurrency` (`YahooFundamentalsService.cs:1341–1355`) читает только `currencyCode`/`reportedCurrency` из самого statement. Поскольку в legacy-отчётах INTC этих полей нет, все legacy-периоды создаются с `ReportedCurrency = null`.

### 4.2. `financialData`, `defaultKeyStatistics`, `summaryDetail`

| Поле | Значение INTC | Примечание |
|---|---:|---|
| `summaryDetail.currency` | USD | QuoteCurrency |
| `financialData.financialCurrency` | USD | FinancialCurrency |
| `summaryDetail.marketCap` | 305,612,488,704 | На момент текущего запроса (цена 57.50 × 5.315 млрд акций) |
| `defaultKeyStatistics.enterpriseValue` | 318,383,489,024 | Готовый скаляр |
| `financialData.totalDebt` | 50,133,999,616 | Совпадает с официальным Q3 2026 |
| `financialData.totalCash` | 54,004,998,144 | Включает ST investments |
| `financialData.totalRevenue` | 59,891,998,720 | Совпадает с официальным TTM |
| `financialData.ebitda` | 19,135,000,576 | Не совпадает с GAAP-derived 14,381 млн |
| `financialData.freeCashflow` | 806,499,968 | Не совпадает с официальным TTM 3,768 млн |
| `financialData.operatingCashflow` | 17,472,000,000 | Совпадает с официальным TTM OCF |
| `financialData.revenueGrowth` | 0.209 | — |
| `financialData.ebitdaMargins` | 0.31949 | Согласовано с `ebitda / totalRevenue` |
| `financialData.profitMargins` | -0.20089 | — |
| `defaultKeyStatistics.sharesOutstanding` | 5,315,000,000 | — |
| `defaultKeyStatistics.mostRecentQuarter` | 2026-09-26 | Официальная дата fiscal quarter end |
| `defaultKeyStatistics.lastFiscalYearEnd` | 2025-12-27 | Официальная дата FY2025 |

### 4.3. Timeseries: что есть в Yahoo и что реально запрашивает приложение

**Текущий код запрашивает только 14 типов** (`YahooFundamentalsTimeseries.cs:76–77`):
`TotalAssets`, `TotalLiabilitiesNetMinorityInterest`, `TotalDebt`, `OperatingCashFlow`, `CapitalExpenditure`, `FreeCashFlow`, `OperatingIncome` (annual + quarterly).

**Не запрашиваются и не парсятся:** `NetIncome`, `NetIncomeCommonStockholders`, `TotalRevenue`, `NormalizedEBITDA`, `EBITDA`, `DepreciationAndAmortization`, `CashAndCashEquivalents`, `CashCashEquivalentsAndShortTermInvestments`, `MinorityInterest`, `LongTermDebt`, `CurrentDebt`.

#### 4.3.1. Квартальные значения Timeseries Yahoo (диагностический расширенный запрос)

Все суммы — млн USD, знак `-` означает отрицательное значение. `CapEx` в Yahoo отрицательный.

| Период | NetIncome / NetIncomeCommonStockholders | OperatingIncome | NormalizedEBITDA | D&A | OCF | CapEx | FCF |
|---|---:|---:|---:|---:|---:|---:|---:|
| 2025-09-30 | 4,063 | 858 | 3,943 | 2,992 | 2,546 | -2,425 | 121 |
| 2025-12-31 | -591 | 550 | 4,046 | 3,027 | 4,288 | -3,488 | 800 |
| 2026-03-31 | -3,728 | 934 | 4,686 | 3,136 | 1,096 | -3,636 | -2,540 |
| 2026-06-30 | -11,033 | 1,966 | 5,464 | 3,224 | 7,006 | -2,556 | 4,450 |
| 2026-09-30 | 3,320 | 2,576 | 6,257 | 3,232 | 5,082 | -4,024 | 1,058 |
| **TTM Q4'25–Q3'26** | **-12,032** | **6,026** | **20,453** | **12,619** | **17,472** | **-13,704** | **3,768** |

| Период | TotalAssets | TotalLiabilities (net of MI) | TotalDebt | Cash & Equivalents | Cash + ST Investments | MinorityInterest | LongTermDebt | CurrentDebt |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 2025-09-30 | 204,514 | 87,784 | 46,553 | 11,141 | 30,935 | 10,354 | 44,057 | 2,496 |
| 2025-12-31 | 211,429 | 85,069 | 46,585 | 14,265 | 37,416 | 12,079 | 44,086 | 2,499 |
| 2026-03-31 | 205,332 | 80,343 | 45,031 | 17,247 | 32,789 | 13,595 | 43,027 | 2,004 |
| 2026-06-30 | 202,439 | 99,296 | 50,537 | 12,874 | 29,727 | 15,601 | 48,549 | 1,988 |
| 2026-09-30 | 228,574 | 97,018 | 50,134 | 21,846 | 54,005 | 16,642 | 46,317 | 3,817 |

#### 4.3.2. Годовые значения Timeseries Yahoo

| Год | NetIncome | OperatingIncome | NormalizedEBITDA | D&A | OCF | CapEx | FCF | TotalAssets |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 2022 | 8,014 | 2,336 | 16,033 | 13,035 | 15,433 | -24,844 | -9,411 | 182,103 |
| 2023 | 1,689 | 31 | 11,140 | 9,602 | 11,471 | -25,750 | -14,279 | 191,572 |
| 2024 | -18,756 | -4,708 | 8,686 | 11,379 | 8,288 | -23,944 | -15,656 | 196,485 |
| 2025 | -267 | -23 | 12,503 | 11,706 | 9,697 | -14,646 | -4,949 | 211,429 |

**Наблюдения по исходным полям:**
- `quarterlyNetIncome` и `quarterlyNetIncomeCommonStockholders` для INTC совпадают во всех проверенных периодах; annual-значения также совпадают.
- `quarterlyTotalRevenue` и `quarterlyTotalRevenue`/`annualTotalRevenue`, `quarterlyEBITDA`/`annualEBITDA` в ответе Yahoo были **meta-only** (без значений), поэтому Revenue и EBITDA в таблицы выше не включены как Timeseries-ряды.
- `NormalizedEBITDA` есть, но его семантика не совпадает ни с GAAP-derived EBITDA, ни с `financialData.ebitda`.
- Все значения Timeseries имеют `currencyCode = USD` и `periodType = 3M` для кварталов / `12M` для годов.

---

## 5. Проверка Net Income

### 5.1. Семантика

Нужно строго разделять три показателя:

1. **Net Income attributable to Intel** — SEC XBRL `NetIncomeLoss`. Это чистая прибыль, относящаяся к акционерам Intel (после вычета доли неконтролирующих акционеров, но до поправки на привилегированные дивиденды, если они есть).
2. **Net Income including NCI** — SEC XBRL `ProfitLoss`. Включает долю неконтролирующих акционеров.
3. **Net Income attributable to common stockholders** — SEC `NetIncomeLossAvailableToCommonStockholdersBasic` / Yahoo `NetIncomeCommonStockholders`. После вычета привилегированных дивидендов.

Для INTC в проверенных периодах:
- Yahoo `netIncome` (legacy), Yahoo Timeseries `NetIncome` и `NetIncomeCommonStockholders` совпадают с SEC `NetIncomeLoss`;
- `ProfitLoss` отличается на величину NCI и **не должен** использоваться как Net Income;
- привилегированные дивиденды Intel в проверенных периодах не выявлены, поэтому `NetIncome` = `NetIncomeCommonStockholders`. Это свойство конкретной компании, а не общая гарантия для всех тикеров.

### 5.2. Сверка официальной отчётности, Yahoo и FinanceApp

Суммы — млн USD. Официальные значения — SEC XBRL; Q4 2025 — derived (FY2025 − 9M 2025).

| Период | SEC `NetIncomeLoss` (attributable Intel) | SEC `ProfitLoss` (incl. NCI) | Yahoo legacy `netIncome` | Yahoo Timeseries NetIncome | Старый снимок FinanceApp | Текущий код после refresh |
|---|---:|---:|---:|---:|---:|---|
| FY2025 | -267 | 26 | -267 | -267 | -267 (Annual) | -267 (legacy, валюта null) |
| Q3 2025 (2025-09-27/30) | 4,063 | 4,270 | — (нет в 4 кварталах) | 4,063 | нет периода | нет NetIncome у Q3 2025 (Timeseries NetIncome не парсится) |
| Q4 2025 (2025-12-27/31) | -591 (derived) | -333 | -591 | -591 | -591 | -591 (legacy) |
| Q1 2026 (2026-03-28/31) | -3,728 | -4,281 | -3,728 | -3,728 | -3,728 | -3,728 (legacy) |
| Q2 2026 (2026-06-27/30) | -11,033 | -10,848 | -11,033 | -11,033 | -11,033 | -11,033 (legacy) |
| Q3 2026 (2026-09-26/30) | 3,320 | 3,520 | 3,320 | 3,320 | 3,320 | 3,320 (legacy) |
| **TTM (Q4'25–Q3'26)** | **-12,032** | **-11,942** | **-12,032** (сумма) | **-12,032** | **-12,032** | **`null`** |

### 5.3. Почему текущий код получает `NetIncomeTtm = null`

Последовательность по коду:

1. `BuildPeriods` создаёт legacy-кварталы Q4'25…Q3'26 из `incomeStatementHistoryQuarterly`. Вstatement нет `currencyCode`/`reportedCurrency`, поэтому `FinancialPeriod.ReportedCurrency = null`.
2. `MergeTimeseriesPeriods` не может добавить валюту/значения Timeseries к этим периодам (D1): legacy-период имеет meaningful data и `existingCurrency = null`, срабатывает `continue` (строки 855–866).
3. `financialData.financialCurrency = USD`, поэтому `financialCurrency = "USD"`.
4. `CalculateIncomeTtm(legacyPeriods, x => x.NetIncome, "USD", ...)`:
   - `TtmCalculator` выбирает 4 квартала и суммирует `-12,032 млн`;
   - `TtmCurrencyGuard` проверяет валюты выбранных периодов: у всех `ReportedCurrency = null`;
   - возвращается `TtmCurrencyRejectionReason.PeriodCurrencyUnknown` (строки 73–99 `TtmCurrencyGuard.cs`);
   - `CalculateIncomeTtm` логирует warning и возвращает `(null, RejectedCurrencyConflict)` (строки 1049–1057).
5. Для `NetIncomeTtm` в `ParseFundamentals` **нет fallback** на `financialData` (есть только для Revenue, EBITDA, FCF). `financialData` не содержит поля Net Income.
6. `FundamentalsService.UpsertSnapshotAsync` через `UpdateMetadata` видит `RejectedCurrencyConflict` и присваивает `existing.NetIncomeTtm = null` (через `ResolveMergedValue`, строки 387–390 и 435–439).

**Фактическое поведение:**
- старый снимок БД (до currency guard) хранит `-12,032,000,000` — корректное значение;
- текущий refresh INTC сделает `NetIncomeTtm = null` и покажет TTM Net Income = «—», хотя все исходные значения корректны и совпадают с официальной отчётностью.

**Ожидаемое поведение:** TTM Net Income = -12,032 млн USD, рассчитанный по 4 кварталам с подтверждённой валютой USD, либо явно помеченный как недоступный только при реальном конфликте валют.

---

## 6. Проверка EBITDA и Operating Income

### 6.1. Официальная GAAP EBITDA Intel

Intel не публикует строку «EBITDA» в GAAP-отчётности. Расчётная GAAP EBITDA = `OperatingIncomeLoss + Depreciation + AmortizationOfIntangibleAssets`. Все значения ниже — **derived**, млн USD.

| Период | OperatingIncomeLoss (SEC) | D&A (SEC: Depreciation + Amortization) | GAAP EBITDA (derived) |
|---|---:|---:|---:|
| FY2025 | -2,214 | 11,706 (10,757 + 949) | **9,492** |
| Q4 2025 (derived) | 580 | 3,027 | **3,607** |
| Q1 2026 | -3,136 | 3,136 (2,902 + 234) | **0** |
| Q2 2026 | 1,796 | 3,224 (2,989 + 235) | **5,020** |
| Q3 2026 | 2,522 | 3,232 (3,042 + 190) | **5,754** |
| **TTM Q4'25–Q3'26** | **1,762** | **12,619** | **14,381** |

### 6.2. Сравнение определений EBITDA

| Источник / показатель | FY2025 | TTM Q4'25–Q3'26 | Комментарий |
|---|---:|---:|---|
| GAAP EBITDA derived (SEC OI + D&A) | 9,492 | 14,381 | Прозрачная формула; не является официальной строкой Intel |
| Yahoo Timeseries `NormalizedEBITDA` (сумма кварталов) | 12,503 (annual) | 20,453 (4,046 + 4,686 + 5,464 + 6,257) | Семантика «Normalized» не документирована Yahoo |
| Yahoo Timeseries `OperatingIncome + D&A` | — | 18,645 (6,026 + 12,619) | Использует Yahoo OI, который отличается от GAAP |
| `financialData.ebitda` | — | 19,135.000576 | Скаляр Yahoo; совпадает с `ebitdaMargins × revenue` |
| Старый снимок FinanceApp `EbitdaTtm` | — | 19,135.000576 | Фактически скопирован из `financialData.ebitda` |
| Текущий код после refresh | — | 19,135.000576 | Fallback `financialData.ebitda`, так как расчёт по legacy даёт `null` |

**Вывод:** TTM EBITDA FinanceApp (19,135 млн) не совпадает ни с GAAP-derived (14,381 млн), ни с Yahoo Normalized (20,453 млн), ни с Yahoo OI + D&A (18,645 млн). Это не ошибка арифметики TTM приложения — это использование непрозрачного скаляра провайдера без объяснения и проверки. При этом расчёт по legacy-периодам не работает: `FinancialPeriod.Ebitda` у legacy INTC отсутствует.

### 6.3. Расхождение Operating Income Yahoo vs GAAP

| Период | GAAP `OperatingIncomeLoss` (SEC) | Yahoo Timeseries `OperatingIncome` | Разница (Yahoo − GAAP) |
|---|---:|---:|---:|
| Q3 2025 | 683 | 858 | +175 |
| Q4 2025 | 580 | 550 | -30 |
| Q1 2026 | **-3,136** | **934** | **+4,070** |
| Q2 2026 | 1,796 | 1,966 | +170 |
| Q3 2026 | 2,522 | 2,576 | +54 |
| **TTM Q4'25–Q3'26** | **1,762** | **6,026** | **+4,264** |
| FY2025 | -2,214 | -23 | +2,191 |

Причины расхождения по доступным данным не установлены: Yahoo не раскрывает методологию. Это может быть иная нормализация/классификация, но выдавать предположение за факт нельзя. **Подтверждённый факт:** значения Yahoo `quarterlyOperatingIncome`/`annualOperatingIncome` не равны GAAP `OperatingIncomeLoss` Intel.

**Последствие для FinanceApp:** если исправить только D1 (начать принимать Timeseries в merged-периоды), `OperatingIncomeTtm` станет **6,026 млн** вместо официальных **1,762 млн**. Это отдельный высокий риск D6, требующий проверки семантики провайдера до включения Operating Income в расчётные метрики.

### 6.4. Квартальный EBITDA в FinanceApp

- Legacy `incomeStatementHistory`/`Quarterly` INTC не содержат `ebitda` (поле `null`/отсутствует).
- `MergeIncomeStatements` читает только `statement.ebitda` (`YahooFundamentalsService.cs:1275`).
- `YahooFundamentalsTimeseries.KnownTypes` не содержит `NormalizedEBITDA`, `EBITDA`, `DepreciationAndAmortization`; `RequestedTypesCsv` их не запрашивает.
- Следовательно, `FinancialPeriod.Ebitda = null` у всех периодов INTC; в старом снимке БД `Ebitda = null` у всех строк.

**Наблюдение, требующее отдельной проверки:** если в UI в колонке EBITDA видели `3.32 / -11.03 / -3.73 / -0.59`, это в точности значения Net Income (Q3'26, Q2'26, Q1'26, Q4'25). В текущем коде:
- Blazor (`StockFundamentalsPanel.razor:63,66`) выводит `row.NetIncome` и `row.Ebitda` в разных колонках;
- React (`StockFundamentalsDrawer.tsx:129–140`) использует разные `dataIndex: 'netIncome'` и `dataIndex: 'ebitda'`;
- в DTO (`FundamentalsDtos.cs:48,51`) это разные поля;
- в старом снимке БД `Ebitda = null`;
- в git history не найдено маппинга `netIncome -> ebitda`.

Поэтому это **не подтверждённый дефект текущего кода**, аlikely-гипотеза: неверное считывание соседней колонки, старый билд, другой снимок или иной источник. Подробнее — раздел 11.

---

## 7. Проверка FCF / Cash Flow

### 7.1. Официальные, Yahoo и FinanceApp значения

Суммы — млн USD. Для Yahoo CapEx отрицательный, поэтому `FCF = OCF + CapEx` (эквивалентно `OCF − |CapEx|`). Официальный Intel FCF = OCF − CapEx.

| Период | SEC OCF | SEC CapEx | SEC FCF | Yahoo OCF | Yahoo CapEx | Yahoo FCF | Текущий FinanceApp (period) | Текущий FinanceApp TTM |
|---|---:|---:|---:|---:|---:|---:|---|---|
| FY2025 | 9,697 | 14,646 | -4,949 | 9,697 | -14,646 | -4,949 | `null` (Timeseries annual отброшен D1; legacy CF пуст) | — |
| Q3 2025 | 2,546 | 2,425 | 121 | 2,546 | -2,425 | 121 | 2,546 / -2,425 / 121 (единственный период из Timeseries) | — |
| Q4 2025 | 4,288 | 3,488 | 800 | 4,288 | -3,488 | 800 | `null` (D1) | — |
| Q1 2026 | 1,096 | 3,636 | -2,540 | 1,096 | -3,636 | -2,540 | `null` (D1) | — |
| Q2 2026 | 7,006 | 2,556 | 4,450 | 7,006 | -2,556 | 4,450 | `null` (D1) | — |
| Q3 2026 | 5,082 | 4,024 | 1,058 | 5,082 | -4,024 | 1,058 | `null` (D1) | — |
| **TTM Q4'25–Q3'26** | **17,472** | **13,704** | **3,768** | **17,472** | **-13,704** | **3,768** | `CalculateFreeCashFlowTtm` → `null` (только 1 квартал) | **806.499968** (`financialData.freecashflow`) |

### 7.2. Арифметика FCF корректна

Для Q3 2025:
- Yahoo OCF = 2,546;
- Yahoo CapEx = -2,425;
- Yahoo direct FCF = 121;
- `2,546 + (-2,425) = 121`.

`ResolveFreeCashFlow` (`YahooFundamentalsService.cs:976–995`) реализует:
1. если есть `reportedFreeCashFlow` — вернуть его;
2. иначе если есть `operatingCashFlow` и `capitalExpenditures` — вернуть `operatingCashFlow + capitalExpenditures`;
3. иначе `null`.

Для INTC оба варианта совпадают. Двойного отрицания или потери знака CapEx в коде нет. Аналогично `FundamentalsService.ResolveProviderFreeCashFlow` (`674–687`) использует ту же логику.

### 7.3. Почему TTM FCF = 806,5 млн

1. `CalculateFreeCashFlowTtm(periods, ...)` фильтрует только периоды с `HasCashFlowIndicator` (OCF/CapEx/FCF).
2. Из-за D1 в merged-наборе INTC cash flow есть только у периода 2025-09-30.
3. `TtmCalculator` не может выбрать 4 последовательных квартала с FCF → возвращает `null` без currency rejection.
4. `ParseFundamentals` делает `freeCashFlowTtm ??= financialDataFreeCashFlow` (строка 585), где `rawFinancialDataFreeCashFlow = financialData.freecashflow = 806,499,968`.
5. Проверка `if (freeCashFlowTtm.HasValue && financialDataFreeCashFlow.HasValue && ...)` не срабатывает, потому что до fallback `freeCashFlowTtm` был `null`.

**Факт:** 806,5 млн не равно ни 3,768 млрд (сумма кварталов и официальный TTM), ни -4,949 млрд (FY2025). При этом `financialData.operatingCashflow` = 17,472 млн точно совпадает с TTM OCF, а TTM CapEx = 13,704 млн. Методология `financialData.freecashflow` Yahoo не воспроизводится из доступных полей; вероятно, скаляр устаревший/нормализованный/иной методики, но это гипотеза, а не установленный факт.

### 7.4. Наблюдение о «смещённых» колонках

Если наблюдались значения «OCF = 0.86, CapEx = 2.55, FCF = 0.12» (млрд), то они не соответствуют фактическим Yahoo-полям Q3 2025:

| Показатель | Фактическое Yahoo Q3 2025 | Наблюдаемое значение | Комментарий |
|---|---:|---:|---|
| Operating Income | 858 млн = 0.858 | 0.86 | Совпадает с OI, а не с OCF |
| Operating Cash Flow | 2,546 млн = 2.546 | 2.55 | Совпадает с OCF, а не с CapEx |
| Free Cash Flow | 121 млн = 0.121 | 0.12 | Совпадает с FCF |

Это похоже на смещение колонок/неверное считывание (OI принят за OCF, OCF за CapEx) либо на отображение старого/другого набора данных, а не на ошибку формулы FinanceApp. В текущем коде `ResolveFreeCashFlow` и UI-маппинг колонок корректны; подробнее — раздел 11.

---

## 8. Проверка Balance Sheet и Enterprise Value

### 8.1. Баланс на 2026-09-30 (Q3 2026)

| Показатель | Официально Intel (SEC, 2026-09-26) | Yahoo Timeseries (2026-09-30) | Старый снимок FinanceApp | Текущий код после refresh |
|---|---:|---:|---:|---:|
| Total Assets | 228,574 | 228,574 | `null` | **204,514** (Q3 2025, stale) |
| Total Liabilities (net of MI) | 97,018 | 97,018 | `null` | **87,784** (Q3 2025, stale) |
| Total Debt | 50,134 = 46,317 + 3,817 | 50,134 | 50,134 (`financialData.totalDebt`) | 50,134 (`financialData.totalDebt`) |
| Cash & Equivalents | 21,846 | 21,846 | не хранится отдельно | не хранится отдельно |
| Short-term Investments | 32,159 | 32,159 (в составе Cash+STI) | — | — |
| Cash + ST Investments | 54,005 | 54,005 | 54,004.998144 (`financialData.totalCash`) | 54,004.998144 |
| Minority Interest | 16,642 | 16,642 | не хранится | не хранится |
| Long-term Debt | 46,317 | 46,317 | — | не в snapshot, но в Q3 2025 периоде 44,057 |
| Current Debt | 3,817 | 3,817 | — | не в snapshot |

### 8.2. Механизм выбора устаревшего баланса

- В legacy `balanceSheetHistory`/`Quarterly` для INTC только `endDate`, значений нет.
- Timeseries даёт TotalAssets/TotalLiabilities/TotalDebt за 5 кварталов (Q3 2025–Q3 2026) и 4 года.
- Из-за D1 слияние сохраняет значения Timeseries только для периода 2025-09-30 (его нет среди legacy income-периодов).
- `SelectLatestBalancePeriod` (`YahooFundamentalsService.cs:766–771`) выбирает период с максимальной `PeriodEndDate`, где есть `TotalAssets` или `TotalLiabilities`. Это **2025-09-30**.
- В снимок попадают `TotalAssets = 204,514,000,000`, `TotalLiabilities = 87,784,000,000` вместо Q3 2026 `228,574` / `97,018`.

В старом снимке БД этих полей нет совсем (`null`), потому что он был создан до интеграции Timeseries/до текущих изменений. Текущий refresh заполнит их устаревшими значениями — это хуже, чем явный `null`, так как выглядит как актуальный баланс.

### 8.3. EV и компоненты

На момент текущего запроса Yahoo:

- MarketCap = 305,612,488,704 (цена 57.50 × 5,315,000,000 акций);
- TotalDebt = 50,133,999,616;
- Cash (totalCash, включая ST investments) = 54,004,998,144;
- MinorityInterest = 16,642,000,000 (официально 16,642 млн);
- EV Yahoo = 318,383,489,024.

Проверка формулы:

```text
305,612,488,704
+ 50,133,999,616
+ 16,642,000,000
- 54,004,998,144
= 318,383,490,176
```

Расхождение с Yahoo EV = 1,152 USD (округление MinorityInterest/долей), т.е. формула сходится.

**Проблемы FinanceApp:**
1. `EnterpriseValue` берётся напрямую из `defaultKeyStatistics.enterpriseValue` (`YahooFundamentalsService.cs:632`), не рассчитывается и не проверяется.
2. `CashAndEquivalents` заполняется из `financialData.totalCash` (`YahooFundamentalsService.cs:521`), который включает краткосрочные инвестиции. В UI подпись — «Cash» / `cashAndEquivalents`, что вводит в заблуждение: реальные cash & equivalents = 21,846 млн, а 32,159 млн — ST investments.
3. Minority Interest (16,642 млн) отсутствует в модели снимка, DTO и UI. Поэтому пользователь, пытающийся проверить EV по видимым компонентам `MarketCap + TotalDebt − Cash`, получает расхождение ~16,6 млрд и не видит объяснения.
4. Старый снимок имеет другие MarketCap/EV (312,522 / 325,293 млрд) из-за другой цены на 2026-12-19; это не дефект, а разница времени/цены, но подчёркивает, что EV — моментный скаляр и должен трактоваться вместе с датой.

---

## 9. Сверка с официальной отчётностью Intel

### 9.1. Использованные формы SEC

| Отчёт | Period end | Filing date | Accession number |
|---|---|---|---|
| 10-K FY2025 | 2025-12-27 | 2026-01-23 | `0000050863-26-000011` |
| 10-Q Q1 2026 | 2026-03-28 | 2026-04-24 | `0000050863-26-000079` |
| 10-Q Q2 2026 | 2026-06-27 | 2026-07-24 | `0000050863-26-000157` |
| 10-Q Q3 2026 | 2026-09-26 | 2026-10-30 | `0000050863-26-000191` |
| 10-Q Q3 2025 | 2025-09-27 | 2025-11-06 | `0000050863-25-000179` |

Источники: SEC EDGAR `companyfacts` и `submissions` для CIK `0000050863`. Q4 2025 значения — derived (FY2025 − 9M 2025). GAAP EBITDA — derived (OperatingIncomeLoss + D&A).

### 9.2. Сводная таблица официальных значений (млн USD)

| Метрика | FY2025 | Q3 2025 | Q4 2025 (derived) | Q1 2026 | Q2 2026 | Q3 2026 | TTM Q4'25–Q3'26 |
|---|---:|---:|---:|---:|---:|---:|---:|
| Revenue | 52,853 | 13,653 | 13,674 | 13,577 | 16,128 | 16,513 | 59,892 |
| OperatingIncomeLoss | -2,214 | 683 | 580 | -3,136 | 1,796 | 2,522 | 1,762 |
| NetIncomeLoss (attributable Intel) | -267 | 4,063 | -591 | -3,728 | -11,033 | 3,320 | -12,032 |
| ProfitLoss (incl. NCI) | 26 | 4,270 | -333 | -4,281 | -10,848 | 3,520 | -11,942 |
| D&A | 11,706 | 2,992 | 3,027 | 3,136 | 3,224 | 3,232 | 12,619 |
| GAAP EBITDA (derived) | 9,492 | 3,675 | 3,607 | 0 | 5,020 | 5,754 | 14,381 |
| OCF | 9,697 | 2,546 | 4,288 | 1,096 | 7,006 | 5,082 | 17,472 |
| CapEx | 14,646 | 2,425 | 3,488 | 3,636 | 2,556 | 4,024 | 13,704 |
| FCF (OCF − CapEx) | -4,949 | 121 | 800 | -2,540 | 4,450 | 1,058 | 3,768 |

**Балансовые значения Q3 2026 (2026-09-26):** Total Assets 228,574; Total Liabilities 97,018; Cash & Equivalents 21,846; ST Investments 32,159; Total Debt 50,134 (Long-term 46,317 + Current 3,817); Minority Interest 16,642.

### 9.3. Что совпадает, а что нет

| Метрика | Совпадение Yahoo ↔ Intel | Совпадение FinanceApp ↔ Intel | Вывод |
|---|---|---|---|
| Revenue quarterly/annual/TTM | Да (legacy и Timeseries) | Да по значению (RevenueTtm 59,892), но через `financialData` fallback | Значение корректно, путь хрупкий |
| Net Income (attributable Intel) | Да (legacy, Timeseries, все проверенные периоды) | Старый снимок — да; текущий код — `null` после refresh | **Критическая потеря корректного значения** |
| ProfitLoss (incl. NCI) | Не смешивается в Yahoo NetIncome | Не используется | Семантика верна |
| Operating Income | **Нет** (Q1 2026: 934 vs -3,136; FY2025: -23 vs -2,214) | В старом снимке null; текущий TTM null; при исправлении D1 будет неверно | Риск семантики Yahoo |
| D&A | Да (кварталы и FY2025) | Не используется для EBITDA | Доступно для прозрачного расчёта |
| EBITDA | `financialData.ebitda` не совпадает; `NormalizedEBITDA` не совпадает с GAAP | 19,135 vs 14,381 derived | **Неопределённая/неверная метрика** |
| OCF | Да | Только Q3 2025 в периодах; TTM fallback не использует OCF | Потеря периодов |
| CapEx | Да | Только Q3 2025 | Потеря периодов |
| FCF | Quarterly/FY да; `financialData.freecashflow` — нет | 806,5 млн vs 3,768 млн | **Неверный TTM FCF** |
| Total Debt | Да | Да (50,134) | Корректно |
| Cash & Equivalents | Yahoo Timeseries да (21,846) | `totalCash` 54,005 подписан как Cash | Семантика/подпись |
| Total Assets/Liabilities | Да в Timeseries | Текущий код берёт Q3 2025 | **Устаревшие значения** |
| Minority Interest | Да в Timeseries/официально | Не хранится | Пробел данных/EV |

---

## 10. Дефекты

### D1 — Critical: потеря Timeseries-периодов при слиянии с legacy-периодом без валюты

- **Файл:** `FinanceApp.API/Services/YahooFundamentalsService.cs`
- **Класс/метод:** `YahooFundamentalsService.MergeTimeseriesPeriods`
- **Участок:** строки 773–911, ключевая ветка 835–866 (проверка `existingCurrency is null` → `HasMeaningfulPeriodData(existing)` → `continue`)
- **Причина:** для legacy-периодов INTC `ReportedCurrency = null` (в `quoteSummary` нет `currencyCode`/`reportedCurrency`). При наличии любого meaningful legacy-поля (Revenue/NetIncome) метод сохраняет legacy-период и **не применяет** к нему ни валюту, ни значения Timeseries, даже если Timeseries-период явно содержит `currencyCode = USD`.
- **Фактическое поведение:**
  - annual 2022–2025 и quarterly 2025-12-31…2026-09-30 остаются только с legacy Revenue/NetIncome и `ReportedCurrency = null`;
  - Timeseries OCF/CapEx/FCF, TotalAssets/Liabilities/Debt, OperatingIncome для этих периодов теряются;
  - создаётся только новый период 2025-09-30 (нет legacy-квартала) с полным Timeseries-набором и USD;
  - `SelectLatestBalancePeriod` выбирает 2025-09-30, а не 2026-09-30;
  - TTM Net Income отклоняется guard'ом; TTM Operating Income и TTM FCF не считаются; TTM EBITDA/Revenue/FCF уходят в fallback на `financialData`.
- **Ожидаемое поведение:** при известной финансовой валюте снимка (`financialData.financialCurrency = USD`) и явной валюте Timeseries (`USD`) значения Timeseries должны приниматься для совпадающего периода (с сохранением legacy-полей, которых нет в Timeseries). Нельзя смешивать разные валюты, но отсутствие валюты в legacy-модуле не должно блокировать известную валюту Timeseries, если нет конфликта.
- **Влияние:** систематическая потеря основных финансовых данных для INTC-подобных тикеров; NULL TTM Net Income; устаревший баланс; неверные fallback-метрики. **Critical.**

### D2 — High: persistence merge не исправляет существующие периоды с `ReportedCurrency = null`

- **Файл:** `FinanceApp.API/Services/FundamentalsService.cs`
- **Класс/метод:** `FundamentalsService.MergePeriod` (вызывается из `MergePeriods`, строки 529–584)
- **Участок:** строки 586–667, проверка 601–614
- **Причина:** слияние разрешено только если **обе** стороны имеют известную нормализованную валюту и они равны. Если у существующей строки БД `ReportedCurrency = null`, а у провайдера (после исправления D1) `USD`, слияние полностью пропускается и пишется warning `Skipping currency-conflicting financial period merge`.
- **Фактическое поведение:** даже если провайдер начнёт отдавать корректные USD-периоды, старые строки снимка INTC с `ReportedCurrency = null` не обновятся: OCF/CapEx/FCF/Assets/Liabilities/OperatingIncome/OI останутся пустыми/старыми. Это также означает, что простой фикс D1 не вылечит уже сохранённые снимки без миграции/backfill.
- **Ожидаемое поведение:** безопасное «заполнение» отсутствующей валюты существующего периода, если провайдерская валюта известна и совпадает с валютой снимка/финансовой валютой, без изменения уже_conflicting значений; либо явная миграция/пересборка снимков. При реальном конфликте (USD vs EUR, GBp vs GBP) поведение должно остаться строгим.
- **Влияние:** невозможность самоизлечения старых снимков; сохранение неполных данных после исправления парсера. **High.**

### D3 — High: TTM FCF берётся из неподтверждённого `financialData.freecashflow`

- **Файл:** `FinanceApp.API/Services/YahooFundamentalsService.cs`
- **Класс/метод:** `ParseFundamentals` (строки 507–512, 576–585), `CalculateFreeCashFlowTtm` (1060–1094), `ResolveFreeCashFlow` (976–995); также `FundamentalsService.ResolveProviderFreeCashFlow` (674–687)
- **Причина:** из-за D1 `CalculateFreeCashFlowTtm` не видит четырёх кварталов с cash flow и возвращает `null`; срабатывает `freeCashFlowTtm ??= financialDataFreeCashFlow`. Скаляр `financialData.freecashflow` не сверяется с `operatingCashflow`/квартальными FCF; при наличии primary-расчёта код только логирует расхождение, но при `null` — молча принимает fallback.
- **Фактическое поведение:** FinanceApp показывает TTM FCF = 806,499,968 (0,806 млрд), тогда как:
  - официальный TTM FCF = 3,768 млн;
  - сумма квартальных Yahoo FCF = 3,768 млн;
  - FY2025 FCF = -4,949 млн;
  - `financialData.operatingCashflow` = 17,472 млн (совпадает с TTM OCF), TTM CapEx = 13,704 млн.
- **Ожидаемое поведение:** TTM FCF должен считаться по 4 согласованным кварталам (direct FCF или OCF + CapEx) с проверкой валюты. Fallback на `financialData.freecashflow` допустим только как явно помеченное приближение после sanity-check (например, сверки с OCF − CapEx); при расхождении — не подменять молча.
- **Влияние:** существенное искажение ключевого cash-flow показателя и производных метрик. **High.**

### D4 — High: TTM EBITDA — непрозрачный fallback `financialData.ebitda` без проверки

- **Файл:** `FinanceApp.API/Services/YahooFundamentalsService.cs`
- **Класс/метод:** `ParseFundamentals` (строки 490, 523, 570–584)
- **Причина:** `CalculateIncomeTtm(legacyPeriods, x => x.Ebitda, ...)` даёт `null`, потому что `FinancialPeriod.Ebitda` у INTC отсутствует. Затем `ebitdaTtm ??= financialDataEbitda` принимает `financialData.ebitda = 19,135,000,576` без определения методологии и без сверки с D&A/Operating Income/официальными данными.
- **Фактическое поведение:** FinanceApp TTM EBITDA = 19,135 млн. Расхождения:
  - GAAP-derived EBITDA (SEC OI + D&A) = 14,381 млн;
  - Yahoo NormalizedEBITDA TTM = 20,453 млн;
  - Yahoo OI + D&A TTM = 18,645 млн;
  - `financialData.ebitda` не воспроизводится ни из одного из этих рядов.
- **Ожидаемое поведение:** явно определить, что такое EBITDA в FinanceApp (GAAP-derived, Normalized, Adjusted), считать её прозрачно из подтверждённых компонентов и/или хранить источник/методологию; не выдавать скаляр Yahoo за согласованную GAAP-метрику без проверки.
- **Влияние:** искажение EBITDA, EV/EBITDA, долговых и маржинальных метрик. **High.**

### D5 — Medium: `FinancialPeriod.Ebitda` никогда не заполняется для INTC

- **Файлы/методы:**
  - `YahooFundamentalsService.MergeIncomeStatements` (строка 1275) — читает только legacy `statement.ebitda`;
  - `YahooFundamentalsTimeseries.RequestedTypesCsv` (76–77) и `KnownTypes` (97–113) — не запрашивают и не парсят `NormalizedEBITDA`/`D&A`.
- **Причина:** legacy `ebitda` у INTC отсутствует (`null`/нет поля), а Timeseries-интеграция ограничена 14 типами без EBITDA.
- **Фактическое поведение:** `Ebitda = null` во всех периодах INTC и в старом снимке, и при текущем парсинге. UI показывает «—» в колонке EBITDA.
- **Ожидаемое поведение:** либо заполнять EBITDA из явно выбранного определения (например, OI + D&A, если семантика OI подтверждена, или `NormalizedEBITDA` с подписью «Normalized»), либо документировать, что периодическая EBITDA не поддерживается. Нельзя оставлять пользователя с пустой колонкой без объяснения.
- **Влияние:** неполные таблицы, невозможность анализа динамики EBITDA по кварталам. **Medium.**

### D6 — High (риск данных): Yahoo Operating Income расходится с GAAP

- **Файлы/методы:** `YahooFundamentalsTimeseries` (типы `OperatingIncome`), `YahooFundamentalsService.MergeTimeseriesPeriods`/`BuildOperatingIncomeTtmPeriods` (1002–1031), `CalculateIncomeTtm` (1033–1058).
- **Причина:** Yahoo Timeseries `quarterlyOperatingIncome`/`annualOperatingIncome` использует иную (недокументированную) методологию, отличную от GAAP `OperatingIncomeLoss` Intel. FinanceApp не проверяет это расхождение и не хранит provenance/definition.
- **Фактическое поведение (подтверждено):**
  - Q3 2025: 858 vs 683;
  - Q4 2025: 550 vs 580;
  - Q1 2026: 934 vs -3,136 (разница 4,070 млн);
  - Q2 2026: 1,966 vs 1,796;
  - Q3 2026: 2,576 vs 2,522;
  - FY2025: -23 vs -2,214.
- **Ожидаемое поведение:** не использовать Yahoo Operating Income как GAAP без валидации/пометки; определить политику источника (например, `OperatingIncomeLoss` из SEC/провайдера с подтверждённой семантикой) и не смешивать определения в TTM и производных.
- **Влияние:** потенциально неверный `OperatingIncomeTtm` (6,026 млн вместо 1,762 млн) и все производные (маржа, покрытие процентов, EBITDA при расчёте через OI). **High** (латентный, проявится при исправлении D1). **Причина расхождения провайдера не установлена** — это подтверждённое расхождение значений, а не утверждение о конкретной формуле Yahoo.

### D7 — Medium: семантика Cash и EV; отсутствие Minority Interest

- **Файлы/методы:**
  - `YahooFundamentalsService.ParseFundamentals`, строки 520–526, 631–632;
  - `FundamentalsDtos.cs`, `FundamentalsSnapshotDto` (13–36);
  - `StockFundamentalsPanel.razor:34–37`, `StockFundamentalsDrawer.tsx:369–389`.
- **Причина:** `CashAndEquivalents` заполняется из `financialData.totalCash`, который Yahoo считает как cash + short-term investments; `MinorityInterest` не моделируется; `EnterpriseValue` берётся готовым скаляром.
- **Фактическое поведение:**
  - «Cash» = 54,005 млн, хотя cash & equivalents = 21,846 млн, а ST investments = 32,159 млн;
  - Minority Interest 16,642 млн отсутствует в snapshot/DTO/UI;
  - EV = 318,383 млн показывается без возможности проверить формулу по видимым полям; при попытке `MarketCap + Debt − Cash` получается расхождение ~16,6 млрд.
- **Ожидаемое поведение:** хранить и отображать раздельно Cash & Equivalents и Short-Term Investments (или подписывать «Cash & ST investments»); хранить Minority Interest; рассчитывать/проверять EV по компонентам либо показывать состав EV и источник.
- **Влияние:** вводящая в заблуждение подпись, невозможность аудита EV, неверное восприятие долговой нагрузки. **Medium.**

### D8 — Medium: `AsOfDate = 2027-12-31` (будущая дата)

- **Файлы/методы:**
  - `YahooFundamentalsService.BuildEarningsEvents` (1574–1752; `earningsTrend` 1616–1699);
  - `ResolveAsOfDate` (2251–2276);
  - `ParseFundamentals` (667);
  - React `StockFundamentalsDrawer.tsx:361–363` (тег `As of`).
- **Причина:** `BuildEarningsEvents` добавляет прогнозные строки `earningsTrend` (`0q`, `+1q`, `0y`, `+1y`) в тот же список `EarningsEvents`, что и фактические события. У `+1y` `endDate = 2027-12-31`. `ResolveAsOfDate` берёт максимум из `ReportDate ?? FiscalPeriodEnd` по **всем** событиям, включая прогнозы.
- **Фактическое поведение:** `AsOfDate = 2027-12-31` в старом снимке БД и в текущем расчёте; React показывает `As of 31.12.2027`. Blazor `AsOfDate` не отображает, но API его отдаёт.
- **Ожидаемое поведение:** `AsOfDate` должен отражать дату последнего фактического отчётного периода/данных (для INTC — 2026-09-30/2026-09-26), а не прогнозную дату. Прогнозы должны иметь отдельное поле/признак и не влиять на «as of».
- **Влияние:** подрыв доверия к свежести данных, неверная датировка снимка, возможные ошибки потребителей API. **Medium.**

### D9 — Low/Medium: потеря fiscal identity и различие календарных/fiscal дат

- **Файлы/методы:**
  - `YahooFundamentalsService.ResolveFiscalIdentity` (1456–1480);
  - `MergeTimeseriesPeriods` (создание периода 816–831 — FiscalYear/FiscalQuarter не задаются);
  - `TtmCalculator.ResolveQuarterSequence` (150–198), строки 195–197.
- **Причина:** `quoteSummary` statement-модули INTC не содержат `fiscalYear`/`fiscalQuarter`, а `ResolveFiscalIdentity` принципиально не выводит их из даты. Timeseries-периоды также не получают fiscal identity.
- **Фактическое поведение:** у текущих периодов `FiscalYear = null`, `FiscalQuarter = null` (в старом снимке БД они были заполнены). Yahoo использует календарные month-end даты (`2026-03-31`, `2026-06-30`, `2026-09-30`), официальные fiscal dates Intel — `2026-03-28`, `2026-06-27`, `2026-09-26`. Для INTC TTM работает по date-only пути `TtmCalculator` (все 4 периода без identity), но при смешении периодов с identity и без неё (`identifiedCount` 1–3) возвращается `null`.
- **Ожидаемое поведение:** по возможности сохранять fiscal labels/period end из подтверждённого источника или документировать, что FinanceApp использует календарные даты; не допускать смешанного состояния identity в одном TTM-наборе.
- **Влияние:** API/UI теряют fiscal-контекст; потенциальные NULL TTM при смешанных данных; несовпадение дат с отчётностью Intel. **Low/Medium.**

### D10 — Low: отсутствие Revenue и Net Income за 2025-09-30

- **Файлы/методы:** `YahooFundamentalsService.BuildPeriods` (1234–1250) — только 4 legacy-квартала; `YahooFundamentalsTimeseries.RequestedTypesCsv` (76–77) — не запрашивает TotalRevenue/NetIncome.
- **Причина:** `incomeStatementHistoryQuarterly` Yahoo содержит только Q4'25–Q3'26; Q3 2025 попадает в набор только через Timeseries (balance/cashflow/OI), но Revenue/NetIncome из Timeseries не запрашиваются/не парсятся.
- **Фактическое поведение:** в merged-наборе есть период 2025-09-30 с балансом/CF/OI, но без Revenue и Net Income. Официально: Revenue 13,653 млн, Net Income 4,063 млн.
- **Ожидаемое поведение:** либо расширить Timeseries-запрос на Revenue/NetIncome (если Yahoo отдаёт значения; в диагностическом запросе `quarterlyTotalRevenue` был meta-only, а `quarterlyNetIncome` — с значениями), либо явно ограничить отображаемую историю 4 кварталами и не показывать неполный Q3 2025 как полноценный период.
- **Влияние:** неполная историческая таблица, отсутствие Q3 2025 в сравнениях. **Low.**

### D11 — Medium: `Fresh`/completeness не отражает деградацию ключевых метрик

- **Файлы/методы:**
  - `FinanceApp.API/Services/FundamentalsCompleteness.cs`, `YahooFundamentalsModuleReport.IsComplete` (39–43), `FundamentalsCompleteness.IsComplete` (60–71);
  - `FundamentalsService.RefreshFundamentalsAsync` (125–145).
- **Причина:** полнота оценивается по наличию категорий (valuation, financialData, income statement, balance sheet), а не по наличию конкретных TTM-метрик и их согласованности. Для INTC income statement считается usable благодаря legacy Revenue/NetIncome, balance sheet — благодаря Timeseries (хотя в snapshot попадает устаревший Q3 2025).
- **Фактическое поведение:** refresh может вернуть `State = Fresh` и `advanceFetchedAt = true`, хотя `NetIncomeTtm = null`, `FreeCashFlowTtm` — сомнительный fallback, а `TotalAssets/TotalLiabilities` взяты из устаревшего периода. Пользователь видит «Свежие данные».
- **Ожидаемое поведение:** ключевые TTM-метрики должны участвовать в критерии полноты/предупреждении, либо UI должен показывать предупреждение о частичной деградации; «Fresh» не должен маскировать потерю Net Income и устаревший баланс.
- **Влияние:** маскировка D1/D3/D4 под успешное обновление, риск принятия решений на неполных данных. **Medium.**

---

## 11. Неподтверждённые наблюдения и гипотезы

Следующие пункты **не подтверждены** текущим кодом, DTO, UI или старым снимком БД и требуют отдельного воспроизведения (скриншот/лог/версия сборки) перед классификацией как дефект.

1. **«В колонке EBITDA отображаются 3.32 / -11.03 / -3.73 / -0.59».**
   - Эти значения в точности равны Net Income за Q3 2026 / Q2 2026 / Q1 2026 / Q4 2025.
   - В текущем коде: `FinancialPeriod.Ebitda` заполняется только из legacy `statement.ebitda` (строка 1275); у INTC legacy `ebitda` = `null`/отсутствует. Timeseries EBITDA не парсится. В старом снимке БД `Ebitda = null` у всех периодов.
   - В Blazor (`StockFundamentalsPanel.razor:63,66`) и React (`StockFundamentalsDrawer.tsx:129–140`) Net Income и EBITDA — отдельные колонки/поля; в git history не найдено маппинга `NetIncome -> Ebitda`.
   - **Гипотеза:** значения были прочитаны из соседней колонки Net Income, либо отображение шло из другого/старого билда или другого снимка. Это не воспроизводится на текущем `main` и текущей БД.

2. **«OCF = 0.86, CapEx = 2.55, FCF = 0.12» для Q3 2025.**
   - Фактические Yahoo-значения Q3 2025: OCF = 2,546 млн, CapEx = -2,425 млн, FCF = 121 млн; OI = 858 млн.
   - Наблюдаемые 0.86 / 2.55 / 0.12 совпадают с OI / OCF / FCF соответственно.
   - **Гипотеза:** смещение колонок при считывании или иной набор данных. Формула `ResolveFreeCashFlow` и маппинг полей в текущем коде корректны; арифметика Yahoo согласована.

3. **Причина отличия `financialData.ebitda` и `financialData.freecashflow` от квартальных рядов.**
   - Подтверждён факт расхождения значений.
   - Методология Yahoo для этих скаляров не документирована; возможны иная нормализация, устаревший срез, иной период/состав. Это **гипотезы**, не установленные факты. В отчёте они не используются как доказательство конкретной формулы.

4. **Причина расхождения Yahoo Operating Income с GAAP.**
   - Подтверждены значения и расхождения (раздел 6.3).
   - Конкретная причина (реклассификация, нормализация, ошибка провайдера, иная трактовка операционных доходов/расходов) по доступным данным не установлена. Требуется отдельная сверка с методикой Yahoo или альтернативным источником.

5. **Работа текущего кода на «живом» API после refresh INTC.**
   - Вывод о `NetIncomeTtm = null`, устаревшем балансе и fallback основан на детерминированной трассировке кода и реальных входных данных Yahoo.
   - Полный авторизованный HTTP-вызов `POST /Stocks/7/fundamentals/refresh` в рамках аудита не выполнялся, чтобы не изменять локальную БД. При проверке на стенде ожидаемые симптомы: `NetIncomeTtm = null`, `EbitdaTtm = 19,135,000,576`, `FreeCashFlowTtm = 806,499,968`, `TotalAssets = 204,514,000,000`, `TotalLiabilities = 87,784,000,000`, `AsOfDate = 2027-12-31`.

---

## 12. Рекомендации

> Все рекомендации — для последующих задач; в рамках 5.7 код не изменялся.

### 12.1. Приоритет 1 — исправить слияние валют и источников (D1, D2)

1. **Ввести явное правило для legacy-периодов без валюты:**
   - если `financialData.financialCurrency` известен и Timeseries-период имеет ту же валюту, разрешить использовать Timeseries-значения для соответствующего периода;
   - legacy-поля без валюты либо сохранять как «untrusted/unknown currency» с отдельным provenance, либо не смешивать с подтверждёнными USD-полями;
   - не переназначать вслепую неизвестную валюту, но и не терять подтверждённые USD-данные Timeseries.
2. **Разделить понятия «legacy-период существует» и «legacy-период имеет приоритет».** Сейчас наличие legacy Revenue/NetIncome блокирует любые Timeseries-поля. Нужно заполнять отсутствующие поля (OCF, CapEx, FCF, Assets, Liabilities, Debt, OI) из Timeseries, сохраняя legacy-поля.
3. **Исправить persistence merge (D2):** разрешить заполнение `ReportedCurrency` и отсутствующих полей существующего периода, если провайдерская валюта известна и совпадает с финансовой валютой снимка/подтверждённой валютой; при реальном конфликте — по-прежнему отклонять. Для уже сохранённых снимков предусмотреть явный backfill/refresh (миграция данных, не обязательно схемы).
4. **Добавить тесты на реальный INTC-паттерн** (см. раздел 13), а также проверить существующие тесты, которые сейчас закрепляют пропуск:
   - `YahooFundamentalsCurrencySplitTests.GetFundamentalsAsync_TimeseriesKnownCurrencyOnUnknownLegacyPeriod_DoesNotRelabelOrMerge` (`:559`);
   - `YahooFundamentalsOperatingIncomeTests.GetFundamentalsAsync_LegacyPeriodWithUnknownCurrency_IsNotRelabeledByTimeseriesOi` (`:623`);
   - `FundamentalsServicePeriodCurrencyMergeTests.MergePeriod_RequiresBothKnownEqualNormalizedCurrencies` (`:38`).
   Их логика безопасности верна для реального конфликта, но должна быть уточнена для случая «legacy без валюты + известная валюта снимка/провайдера».

### 12.2. Приоритет 2 — навести порядок в TTM-метриках и определениях (D3–D6)

1. **FCF:** считать TTM FCF из 4 кварталов с подтверждённой валютой (`direct FCF` или `OCF + CapEx`). `financialData.freecashflow` использовать только как fallback с обязательным cross-check против `operatingCashflow`/квартальных сумм; при существенном расхождении не подменять молча, а помечать поле как недоступное/деградировавшее.
2. **EBITDA:** зафиксировать определение:
   - GAAP-derived = `OperatingIncomeLoss + D&A`;
   - Normalized/Adjusted = отдельная метрика с явной подписью.
   Не смешивать их в одном поле `EbitdaTtm`. Если источник Operating Income Yahoo не совпадает с GAAP, либо использовать подтверждённый GAAP OI, либо явно помечать EBITDA как Normalized/Adjusted и не использовать в строгих сравнениях.
3. **Периодическая EBITDA:** либо расширить Timeseries-запрос (`NormalizedEBITDA`, `DepreciationAndAmortization`), либо считать из подтверждённых OI + D&A, либо явно документировать отсутствие; не оставлять пустую колонку без объяснения.
4. **Operating Income:** ввести проверку семантики/провенанса. Как минимум, не выдавать Yahoo OI за GAAP без оговорки; для INTC расхождение Q1 2026 (934 vs -3,136) критично. Рассмотреть альтернативный источник или хранить `OperatingIncomeSource`/`OperatingIncomeDefinition`.
5. **Fallback-логика:** не принимать скаляр `financialData` молча, если расчётный TTM отсутствует из-за потери периодов/валюты. Лучше вернуть `null` + предупреждение, чем показать недостоверное число.

### 12.3. Приоритет 3 — баланс, EV, даты, полнота (D7–D11)

1. **Cash / EV:**
   - хранить раздельно `CashAndCashEquivalents` и `ShortTermInvestments`;
   - в UI подписывать «Cash & ST investments», если показывается `totalCash`;
   - добавить `MinorityInterest` в snapshot/DTO/UI (потребует изменения EF-модели и миграции — отдельная задача с явным предупреждением пользователю);
   - рассчитывать EV по компонентам и/или показывать формулу и источник.
2. **AsOfDate:** исключить прогнозные `earningsTrend` из расчёта `AsOfDate`; использовать последний фактический период/отчёт. Прогнозные события хранить отдельно или помечать `IsForecast`.
3. **Fiscal identity:** сохранять подтверждённые fiscal labels, если провайдер их даёт; не смешивать периоды с identity и без неё; документировать использование календарных month-end дат Yahoo.
4. **История Q3 2025:** расширить Timeseries-запрос на `quarterlyNetIncome`/`annualNetIncome` (и, если появится значение, `TotalRevenue`) либо явно ограничить историческую таблицу 4 кварталами.
5. **Completeness/Fresh:** учитывать ключевые TTM-метрики и доверие к валюте периодов; при `NetIncomeTtm = null` или устаревшем балансе не показывать «Свежие данные» без предупреждения.

### 12.4. Приоритет 4 — наблюдаемость и документация

- Логировать не только причину отклонения, но и итоговый источник каждого поля (`Timeseries`, `Legacy`, `financialData`, `Derived`).
- В UI/help явно описать: что такое TTM, какие поля берутся у Yahoo, чем GAAP-derived EBITDA отличается от Normalized, что «Cash» может включать ST investments.
- Для аудита сохранять диагностический снимок входа/выхода (без секретов) или хотя бы счётчики: сколько периодов принято из Timeseries, сколько отклонено по валюте, какие fallback сработали.

---

## 13. Необходимые тесты

### 13.1. Обязательные новые тесты

1. **INTC legacy без валюты + Timeseries USD (end-to-end парсер):**
   - вход: `quoteSummary` INTC-паттерна (legacy income без `currencyCode`/`reportedCurrency`, `financialData.financialCurrency = USD`, timeseries OCF/CapEx/FCF/Assets/Liabilities/OI с USD);
   - ожидать: периоды Q4'25–Q3'26 получают OCF/CapEx/FCF/Assets/Liabilities/OI и `ReportedCurrency = USD`; Q3 2025 также заполнен; нет потери Timeseries.
2. **TTM Net Income для INTC:**
   - ожидать `NetIncomeTtm = -12,032,000,000` (или `-12,032m`), `UpdateMetadata.NetIncomeTtm = Present`, `FinancialCurrency = USD`; отсутствие `PeriodCurrencyUnknown`.
3. **TTM FCF для INTC:**
   - ожидать `FreeCashFlowTtm = 3,768,000,000` по 4 кварталам; проверить, что `financialData.freecashflow = 806,499,968` не подменяет расчёт; при отсутствии 4 кварталов — `null` + предупреждение, а не молчаливый fallback.
4. **TTM EBITDA / политика определения:**
   - тест на выбранную политику: если GAAP-derived — `14,381m`; если Normalized — `20,453m` с явной пометкой; проверить, что значения не смешиваются и `EbitdaTtm` не берётся из `financialData.ebitda` без проверки.
5. **Периодическая EBITDA:**
   - проверить заполнение `FinancialPeriod.Ebitda` из выбранного источника (Timeseries или derived OI+D&A) либо явное `null` с документированным поведением; регрессия: `NetIncome` не попадает в `Ebitda`.
6. **Operating Income semantic guard:**
   - на данных INTC Q1 2026 (Yahoo 934m vs SEC -3,136m) проверить, что приложение не выдаёт Yahoo OI за GAAP без пометки/проверки; тест на политику источника и на отсутствие «тихого» использования в TTM.
7. **Persistence merge старого снимка (D2):**
   - существующий snapshot с периодами `ReportedCurrency = null` и старыми значениями; провайдер с USD-периодами и новыми OCF/FCF/Assets; ожидать безопасное заполнение/обновление (или явно заданное поведение с миграцией) и отсутствие потери данных.
8. **Защита от реальных конфликтов валют (регрессия):**
   - existing USD vs provider EUR → значения не смешиваются;
   - GBp/GBX/GBP остаются различными;
   - provider без валюты → пропуск/ошибка, как предусмотрено.
9. **Balance / EV / Cash / Minority Interest:**
   - snapshot Q3 2026: Assets 228,574m, Liabilities 97,018m, Debt 50,134m;
   - Cash & Equivalents 21,846m и ST investments 32,159m раздельно (или явная подпись totalCash);
   - Minority Interest 16,642m сохраняется и участвует в проверке EV;
   - EV-формула `MarketCap + TotalDebt + MinorityInterest − Cash` сходится с провайдером в допуске округления.
10. **AsOfDate:**
    - вход с фактическими периодами до 2026-09-30 и `earningsTrend +1y endDate = 2027-12-31`; ожидать `AsOfDate = 2026-09-30` (или дату последнего фактического отчёта), не 2027-12-31.
11. **Fiscal identity / TTM date-only:**
    - все 4 квартала без identity → TTM считается по датам (как сейчас для INTC);
    - смешанные identity/null → TTM блокируется (сохранить безопасность);
    - при наличии подтверждённой identity она сохраняется в API/БД.
12. **Completeness / Fresh:**
    - snapshot с `NetIncomeTtm = null` или устаревшим балансом не должен считаться полноценно `Fresh` без предупреждения; проверить `FundamentalsCompleteness` и `RefreshFundamentalsAsync`.
13. **UI/контракт:**
    - DTO сериализует раздельные поля `netIncome`/`ebitda`, `cashAndEquivalents` (или новые поля), `minorityInterest`, `asOfDate`;
    - Blazor/React: пустая EBITDA отображается «—», Net Income не дублируется; дата `As of` не будущая; подпись Cash корректна.
14. **Реальный fixture INTC:**
    - сохранить в тестовых данных обезличенный/полный fixture `quoteSummary` + Timeseries INTC и проверять ключевые значения из таблиц раздела 9.2. Это предотвратит регрессию на реальном паттерне Yahoo.

### 13.2. Существующие тесты, требующие пересмотра

- `FundamentalsServicePeriodCurrencyMergeTests.MergePeriod_RequiresBothKnownEqualNormalizedCurrencies` — закрепляет отказ при `existingCurrency = null` и `providerCurrency = USD`; нужно разделить «реальный конфликт» и «заполнение отсутствующей валюты».
- `YahooFundamentalsCurrencySplitTests.GetFundamentalsAsync_TimeseriesKnownCurrencyOnUnknownLegacyPeriod_DoesNotRelabelOrMerge` (`:559`) — закрепляет пропуск Timeseries при unknown legacy currency; требуется новый сценарий с известной `FinancialCurrency` и согласованной валютой провайдера.
- `YahooFundamentalsOperatingIncomeTests.GetFundamentalsAsync_LegacyPeriodWithUnknownCurrency_IsNotRelabeledByTimeseriesOi` (`:623`) — аналогично; плюс нужен тест семантики Yahoo OI vs GAAP.
- Тесты `YahooFundamentalsTimeseriesTests`, `YahooFundamentalsCashFlowIntegrationTests`, `TtmCurrencyGuardTests` — добавить INTC-подобный кейс с 5 кварталами Timeseries и 4 legacy-кварталами без валюты.

---

## 14. Оценка риска

### 14.1. Матрица рисков

| ID | Severity | Вероятность проявления | Влияние | Приоритет исправления |
|---|---|---|---|---|
| D1 | Critical | Высокая (уже проявляется на INTC) | Потеря TTM Net Income, cash flow, баланса, OI; неверные fallback-метрики | P0 |
| D2 | High | Высокая при обновлении существующих снимков | Старые снимки не самоизлечиваются после фикса D1 | P0 |
| D3 | High | Высокая (уже проявляется: 0,806 млрд вместо 3,768 млрд) | Искажение FCF и производных | P1 |
| D4 | High | Высокая (уже проявляется: 19,135 млрд вместо 14,381 млрд GAAP-derived) | Искажение EBITDA, EV/EBITDA, маржи | P1 |
| D5 | Medium | Высокая (все периоды INTC) | Пустая колонка EBITDA, неполный анализ | P2 |
| D6 | High | Средняя/высокая после исправления D1 | Потенциально неверный OperatingIncomeTtm (6,026 vs 1,762) и производные | P1 (до включения OI в расчёты) |
| D7 | Medium | Высокая | Вводит в заблуждение Cash/EV, невозможность сверки | P2 |
| D8 | Medium | Высокая (уже в БД/API) | Неверная дата «As of», подрыв доверия | P2 |
| D9 | Low/Medium | Средняя | Потеря fiscal-контекста, риск mixed identity | P3 |
| D10 | Low | Средняя | Неполная история Q3 2025 | P3 |
| D11 | Medium | Высокая (INTC refresh будет Fresh) | Маскировка деградации данных | P1/P2 |

### 14.2. Совокупная оценка

- **Риск для пользователей INTC:** **высокий**. На текущем коде после refresh пользователь получит:
  - TTM Net Income = «—» (при том что в старом снимке было корректное -12,032 млрд);
  - TTM EBITDA 19,135 млрд (не GAAP и не Normalized; методология неясна);
  - TTM FCF 0,806 млрд (вместо 3,768 млрд);
  - Total Assets/Liabilities за Q3 2025 вместо Q3 2026;
  - пустую колонку EBITDA и отсутствие OCF/CapEx/FCF/OI в квартальной таблице за последние 4 квартала;
  - `As of 2027-12-31`.
- **Риск для других тикеров:** дефект D1 воспроизводится для любого эмитента, у которого legacy `quoteSummary` не содержит валюту в statement-модулях, а Timeseries содержит корректные данные. Это не специфика только INTC.
- **Риск исправления:** основной риск — поспешно разрешить слияние любых unknown-периодов с известной валютой, что может смешать реальные разные валюты. Нужно сохранить строгие проверки для конфликтов и покрыть их тестами. Исправление D1 без D6 может сделать `OperatingIncomeTtm` формально заполненным, но семантически неверным (6,026 vs 1,762).
- **Необходимость миграции/backfill:** для D2 (и для D7 при добавлении MinorityInterest / раздельного Cash / ST investments) потребуется обновление данных и, возможно, миграция EF для новых полей. В рамках 5.7 миграции не создавались и не применялись; при реализации изменений нужно будет явно сообщить пользователю о необходимости миграции на сервере.

---

## 15. Приложение: воспроизводимость и артефакты

### 15.1. Временные файлы диагностики

Все диагностические файлы созданы вне репозитория, в `C:\Users\GR\AppData\Local\Temp\opencode`:

- `intc_quotesummary.json` — реальный ответ Yahoo `quoteSummary` для INTC;
- `intc_timeseries.json` — реальный ответ Yahoo `fundamentals-timeseries` по расширенному набору типов;
- `intc_companyfacts.json` — SEC EDGAR companyfacts Intel;
- `intc_submissions.json` — SEC EDGAR submissions Intel;
- `yfcookies.txt` — cookies/crumb для повторного запроса Yahoo (не содержит секретов приложения);
- `query_intc.py`, `query2.py`, `query3.py`, `query4.py`, `sec1.py`, `sec2.py`, `sec3.py`, `sec_verify.py`, `qs_fin.py` — вспомогательные read-only скрипты.

### 15.2. Проверочные формулы

- TTM Net Income = сумма 4 последовательных кварталов `NetIncomeLoss` (attributable to Intel); для INTC: `-591 - 3,728 - 11,033 + 3,320 = -12,032 млн`.
- TTM Revenue = `13,674 + 13,577 + 16,128 + 16,513 = 59,892 млн`.
- GAAP EBITDA (derived) = `OperatingIncomeLoss + Depreciation + AmortizationOfIntangibleAssets`; TTM = `1,762 + 12,619 = 14,381 млн`.
- FCF = `OCF − CapEx`; TTM = `17,472 − 13,704 = 3,768 млн`.
- Yahoo CapEx отрицательный, поэтому в коде `FCF = OCF + CapEx`; для Q3 2025: `2,546 + (-2,425) = 121 млн`.
- EV = `MarketCap + TotalDebt + MinorityInterest − CashAndShortTermInvestments`; для текущего Yahoo: `305,612.489 + 50,134.000 + 16,642.000 − 54,004.998 = 318,383.491 млн` (расхождение с Yahoo 318,383.489 — округление ~0,001 млн / 1,152 USD).

### 15.3. Состояние рабочей копии

На момент завершения аудита исходные файлы репозитория не изменялись; `git status` содержит только untracked-документы и существующие служебные каталоги (`FinanceApp.Blazor/build-check-*`, `_build/`, `publish-blazor-tablefix/` и т.п.). Создан только исследовательский отчёт `DeepSeek_Task_05_7_Research.md`.
