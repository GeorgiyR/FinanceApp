# Задание №5.8.2 — Исследование системного смещения показателей квартальной отчётности Q4 2025 (Yahoo Finance Fundamentals)

**Проект:** FinanceApp  
**Режим:** research-only. Исходный код, тесты, DTO, EF-модели, миграции, локальная БД и production не изменялись; массовый refresh Fundamentals не выполнялся; commit/push/deploy не выполнялись.  
**HEAD:** `46a597f5` (`5.7`), ветка `main` совпадает с `origin/main`.  
**Дата исследования:** 30.12.2026.

> **Важно о версиях 5.8 / 5.8.1:** в репозитории нет коммитов, тегов, веток, stash-записей или документов с версиями `5.8` и `5.8.1`. Последняя версия в `main` — `5.7`. Все выводы ниже относятся к фактическому состоянию `HEAD`.

---

## A. Краткое резюме и главный вывод

### A.1. Наблюдение и его проверка

Заявленное наблюдение: в квартальной отчётности Q4 2025 Yahoo Finance Fundamentals у GOOGL и INTC значение **Net Income отображается в колонке Operating Income** (и, возможно, носит системный характер для других компаний).

Проверка по всем доступным звеньям цепочки **Yahoo → БД → API → UI** не подтвердила наличие такого маппинга или системного смещения колонок:

1. **Локальная БД:** во всех 550 строках Q4 2025 (`PeriodType='Quarterly'`, `PeriodEndDate='2025-12-31'`) поле `OperatingIncome` равно `NULL`, а `NetIncome` заполнено. Значений `OperatingIncome = NetIncome` нет ни в одной строке.
2. **SQL-дамп:** во всех 532 строках Q4 2025 и во всех 4789 периодах дампа `OperatingIncome` равно `NULL`; совпадений `OperatingIncome = NetIncome` нет.
3. **Сырой Yahoo legacy `quoteSummary`:** для Q4 2025 у всех проверенных символов (GOOGL, GOOG, ABEA.F, INTC, XOM, UNH, AAPL, AMZN, JPM) поле `incomeStatementHistoryQuarterly[].operatingIncome` приходит как пустой объект `{}`, а `netIncome` заполнен. Парсер корректно превращает `{}` в `null`.
4. **Сырой Yahoo Timeseries:** `quarterlyOperatingIncome` за Q4 2025 присутствует и **не равно** `NetIncome`: GOOGL — OI 35.934 млрд против NI 34.455 млрд; INTC — OI 0.550 млрд против NI −0.591 млрд. Для JPM Operating Income отсутствует у провайдера, а не подменяется Net Income.
5. **Код `HEAD`:** legacy-парсер читает `operatingIncome` и `netIncome` раздельно; Timeseries-парсер пишет `OperatingIncome` в отдельное поле; merge и TTM используют раздельные свойства; API DTO отдаёт `OperatingIncome` и `NetIncome` из соответствующих полей; Blazor и React имеют отдельные колонки с корректными `dataIndex`/свойствами. Ни в одном коммите нет преобразования `netIncome → operatingIncome`.
6. **UI-разметка:** в Blazor-таблице 8 заголовков и 8 ячеек `<td>` в одном порядке; `Operating Income` — третья колонка, `Net Income` — четвёртая. CSS и `tableScroll.js` не сдвигают содержимое ячеек.

**Вывод:** наблюдение «Net Income в колонке Operating Income» не воспроизводится и не подтверждается ни данными, ни кодом. Наиболее вероятны визуальное считывание соседней колонки при пустой колонке Operating Income, старый/закэшированный билд UI или иной снимок/источник, не совпадающий с исследованными артефактами. Для доказательства требуется конкретный снимок экрана, ID запроса, версия сборки и дата/время отображения.

### A.2. Что подтверждено как системная проблема

Подтверждена другая системная проблема — **массовое отсутствие Operating Income (а также EBITDA, FCF, OCF, CapEx) в сохранённых данных**, а не его подмена на Net Income:

- В локальной БД все 5063 периода (2524 Annual, 2539 Quarterly) имеют `OperatingIncome = NULL`, `Ebitda = NULL`, `FreeCashFlow = NULL`; `NetIncome` заполнен. У всех 650 снимков `OperatingIncomeTtm = NULL`.
- Все 650 снимков были получены **19–20.12.2026** (142 + 508), то есть **до** коммитов интеграции Timeseries OI/cash flow (`5.6`, 29–30.12.2026) и валютного разделения (`5.7`, 30.12.2026). На момент снятия данных legacy-источник отдавал `operatingIncome: {}`, а Timeseries OI в конвейер ещё не был включён.
- В production-дампе от 13.09.2026 та же картина: 4789 периодов, `OperatingIncome = NULL` у всех, Q4 2025 — 532 строки, у всех OI `NULL`.
- Локальная БД и SQL-дамп используют старую схему: миграции `20261227132534_AddCashFlowComponentsToFinancialPeriods` и `20261228164305_AddCurrencySplitToFundamentals` не применены; в таблицах отсутствуют `OperatingCashFlow`, `CapitalExpenditures`, `QuoteCurrency`, `FinancialCurrency`, `EarningsEvents.ReportedCurrency`.

### A.3. Дополнительные подтверждённые дефекты и риски

1. **Канонический выбор бумаги GOOGL:** `ResolveCanonicalStockAsync` при совпадении ISIN выбирает запись с меньшим `Id`, поэтому для GOOGL выбирается Frankfurt-листинг `ABEA.F` (`StockId=3`). В результате `GOOGL` (`StockId=138`) имеет `SourceSymbol=ABEA.F`, `Currency=EUR`, хотя фактические значения — в USD. У `GOOG` (`StockId=137`) источник корректный (`GOOG`, USD). Это подтверждённый валютный дефект, не связанный с Operating Income.
2. **Валютная неоднозначность исторических данных:** у всех legacy-периодов `ReportedCurrency = NULL`; в снимках смешаны quote/financial-валюты; например, у AMZN (`StockId=68`) `SourceSymbol=AMZ.F`, `Currency=EUR`, а значения в USD.
3. **`AsOfDate` в будущем:** у исследованных снимков встречаются `AsOfDate = 2027-12-31` (GOOGL, INTC, XOM, UNH, AMZN, JPM) и `2028-09-30` (AAPL), что выглядит некорректным для снимка, полученного в декабре 2026 года.
4. **Отсутствие Q1–Q3 2025 в локальной БД:** legacy `quoteSummary` на момент снимка вернул только 4 последних квартала (Q4 2025–Q3 2026) и 4 года (2022–2025). Поэтому ретроспективное сравнение Q4 2025 с Q1–Q3 2025 выполнено по сырому Yahoo Timeseries с явным окном `period1`/`period2`.
5. **JPM и финансовый сектор:** у JPM Yahoo не предоставляет Operating Income ни за кварталы, ни за годы; это свойство провайдера/методологии, а не ошибка парсера. Подмены на Net Income при этом не происходит.
6. **Ревизии Yahoo:** сырые текущие данные отличаются от декабрьского снимка (например, GOOGL Q3 2026: 26.468 млрд против 26.170 млрд в БД; JPM Q4 2025: 13.025 млрд против 12.689 млрд). Это подтверждает, что снимок не является неизменяемым эталоном.

### A.4. Итог

- **Подтверждено:** системное отсутствие Operating Income в сохранённых периодах из-за комбинации «legacy `operatingIncome: {}`» и исторического снимка до интеграции Timeseries OI; валютные/схемные и `AsOfDate`-дефекты.
- **Не подтверждено:** маппинг `netIncome → operatingIncome` или сдвиг колонок в коде/API/UI.
- **Общая первопричина наблюдаемой картины:** пустая колонка Operating Income (корректный `NULL`) рядом с заполненной колонкой Net Income; при визуальном восприятии/устаревшем UI это могло быть принято за значение NI в колонке OI. Доказательств программного смещения нет.

---

## B. Объём, методика и ограничения

### B.1. Что исследовалось

1. **Локальная БД MySQL** `FinanceApp_dev` на `127.0.0.1:3306` — только read-only `SELECT`/`SHOW`/`DESCRIBE`.
2. **SQL-дамп** `FinanceApp.API/Data/backupfinanceapp.sql` (147 621 632 байт, файл от 13.09.2026; идентичная копия в `FinanceApp.Data/backupfinanceapp.sql`) — потоковый разбор без загрузки в БД и без изменения файла.
3. **Сырые ответы Yahoo Finance:**
   - legacy `quoteSummary` через cookie/crumb для 9 символов: GOOGL, GOOG, ABEA.F, INTC, XOM, UNH, AAPL, AMZN, JPM;
   - Fundamentals Timeseries с явным окном за 2025 год (`period1=1735689600`, `period2=1767225600`) и без окна (для проверки последних кварталов);
   - модули `incomeStatementHistoryQuarterly`, `incomeStatementHistory`, `financialData`, `summaryDetail`.
   Сохранение изменений в репозиторий не выполнялось; raw-ответы использовались только для анализа.
4. **Исходный код** `HEAD`: сервисы Yahoo, FundamentalsService, TTM, DTO, контроллер, EF-модели, миграции, Blazor- и React-таблицы, CSS/JS.
5. **Git-история:** коммиты, ветки, теги, stash, `git log -p -S'operatingIncome'`; проверка наличия 5.8/5.8.1.

### B.2. Ограничения

- **API вживую не запускался:** локальная БД на старой схеме, а `HEAD` ожидает колонки применённых миграций; запуск процесса не требовался и не входил в research-only проверку. Отображение API проверено статически по `FundamentalsController.ToResponse` и DTO.
- **UI вживую не открывался:** проверены разметка, привязки и стили; production-сервер и его фактический закэшированный бандл не исследовались.
- **Q1–Q3 2025 в локальной БД отсутствуют**; сравнение с ними сделано по сырому Yahoo Timeseries.
- **Текущие raw-данные Yahoo могут быть ревизованы** относительно снимка 19–20.12.2026; расхождения зафиксированы отдельно и не трактуются как ошибка БД.
- **Локальная БД и дамп не идентичны:** 650 снимков / 5063 периода локально против 4789 периодов в дампе; это разные моменты и, возможно, разные контуры. Дамп — исторический срез, а не текущая production-БД.

---

## C. Проверка цепочки Yahoo → БД → API → UI

### C.1. Загрузка Yahoo: legacy и Timeseries

**Legacy `quoteSummary`:**

- `YahooFundamentalsService.MergeIncomeStatements` (`FinanceApp.API/Services/YahooFundamentalsService.cs:1268–1293`) читает поля раздельно:

```csharp
period.Revenue = GetRawDecimal(statement, "totalRevenue") ?? period.Revenue;
period.OperatingIncome = GetRawDecimal(statement, "operatingIncome") ?? period.OperatingIncome;
period.NetIncome = GetRawDecimal(statement, "netIncome") ?? period.NetIncome;
period.Ebitda = GetRawDecimal(statement, "ebitda") ?? period.Ebitda;
```

- `GetRawDecimal`/`GetDecimalFromElement` (`YahooFundamentalsService.cs:2167–2200`) для `operatingIncome: {}` не находит `raw`, не является числом/строкой и возвращает `null`. Никакого fallback на `netIncome` нет.
- Следовательно, пустой объект Yahoo корректно превращается в `OperatingIncome = null`; `NetIncome` остаётся собственным значением.

**Timeseries:**

- `YahooFundamentalsTimeseries.RequestedTypesCsv` (`YahooFundamentalsTimeseries.cs:76–77`) запрашивает, в числе прочего, `annualOperatingIncome,quarterlyOperatingIncome`.
- `KnownTypes` (`:97–112`) и `TimeseriesField.OperatingIncome` (`:90`) разносят annual/quarterly OI по отдельному полю; `PeriodAccumulator.BuildValues` (`:985–992`, поле `OperatingIncome` в `YahooBalanceSheetPeriod`) сохраняет значение отдельно от других метрик.
- `MergeTimeseriesPeriods` (`YahooFundamentalsService.cs:775–892`) добавляет периоды с `OperatingIncome` и применяет OI через отдельное присваивание (`:831`, `:916–919`); `NetIncome` там не изменяется.
- `FundamentalsService.MergePeriod` (`FinanceApp.API/Services/FundamentalsService.cs:594–644`, строки 643–644):

```csharp
existing.OperatingIncome = provider.OperatingIncome ?? existing.OperatingIncome;
existing.NetIncome = provider.NetIncome ?? existing.NetIncome;
```

То есть null-preserving merge также раздельный.

### C.2. Модель, БД и миграции

- `FinanceApp.Core/Models/FinancialPeriod.cs` содержит отдельные поля `OperatingIncome` (строка 19) и `NetIncome` (строка 20), `Ebitda` (23), `FreeCashFlow` (40), `ReportedCurrency` (17).
- `CompanyFundamentalsSnapshot` содержит раздельные `NetIncomeTtm` (22), `EbitdaTtm` (23), `OperatingIncomeTtm` (24), `FreeCashFlowTtm` (25), а также `Currency`, `QuoteCurrency`, `FinancialCurrency`.
- `AppDbContext` индексирует/настраивает `OperatingIncome`, `OperatingCashFlow`, `CapitalExpenditures`, `QuoteCurrency`, `FinancialCurrency` раздельно; маппинга между NI и OI в конфигурации EF нет.
- **Фактическая локальная БД на старой схеме:** последняя запись в `__efmigrationshistory` — `20261210095735_AddPriceWatcherIsEnabled`; миграции `20261227132534_AddCashFlowComponentsToFinancialPeriods` и `20261228164305_AddCurrencySplitToFundamentals` отсутствуют. В таблицах нет соответствующих новых колонок.
- **Следствие:** это инфраструктурный разрыв между `HEAD` и БД, но он не создаёт подмену OI на NI. Он объясняет отсутствие OCF/CapEx/валютного разделения в исторических данных.

### C.3. API: DTO и контроллер

`FinanceApp.API/Controllers/FundamentalsController.cs` (`ToResponse`, строки 69–132):

```csharp
NetIncomeTtm = snapshot.NetIncomeTtm,           // 88
OperatingIncomeTtm = snapshot.OperatingIncomeTtm, // 90
...
OperatingIncome = x.OperatingIncome,            // 117
NetIncome = x.NetIncome,                        // 118
```

`FinanceApp.API/Models/FundamentalsDtos.cs` содержит независимые свойства `OperatingIncome` (47) и `NetIncome` (48), а также `OperatingIncomeTtm` (24) и `NetIncomeTtm` (22). Контроллер не переставляет поля и не подставляет NI в OI.

Ожидаемый ответ API для исследованных Q4 2025 строк (по коду, без запуска процесса):

| Компания | `revenue` | `operatingIncome` | `netIncome` |
|---|---:|---:|---:|
| GOOGL (StockId 138, через ABEA.F) | 113.828 млрд | `null` | 34.455 млрд |
| INTC (StockId 7) | 13.674 млрд | `null` | −0.591 млрд |
| XOM | 82.308 млрд | `null` | 6.501 млрд |
| UNH | 113.215 млрд | `null` | 0.010 млрд |
| AAPL | 143.756 млрд | `null` | 42.097 млрд |
| AMZN (StockId 68, через AMZ.F) | 213.386 млрд | `null` | 21.192 млрд |
| JPM | 45.798 млрд | `null` | 12.689 млрд |

Значения в млрд; в БД хранятся в единицах валюты (умножение на 1e9).

### C.4. UI: Blazor и React

**Blazor** — `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor`:

- заголовки (`:63`): Revenue, Operating Income, Net Income, EBITDA, Operating Cash Flow, CapEx, FCF (плюс дата);
- ячейки (`:66`): `row.Revenue`, `row.OperatingIncome`, `row.NetIncome`, `row.Ebitda`, `row.OperatingCashFlow`, `row.CapitalExpenditures`, `row.FreeCashFlow` — 8 заголовков и 8 `<td>` в одинаковом порядке;
- модель строки (`:155–156`) содержит раздельные свойства;
- верхние карточки используют `snapshot.Currency` для форматирования TTM, что важно для валютного дефекта GOOGL/AMZN, но не для OI.

**React** — `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx`:

- колонка Operating Income имеет `dataIndex: 'operatingIncome'`, `key: 'operatingIncome'` (`:122–124`);
- колонка Net Income — `dataIndex: 'netIncome'`, `key: 'netIncome'` (`:129–131`);
- TTM Net Income использует `snapshot.netIncomeTtm` (`:376`), TTM OI — отдельное поле.

**CSS/JS:** `.fundamentals-table` не применяет сдвиг/скрытие ячеек; `tableScroll.js` только дублирует горизонтальный скроллбар (`.table-hscroll`); sticky-позиционирование относится к `th`, а не к переносу значений между колонками. Других таблиц/подписей с Operating Income в проекте не найдено.

### C.5. Сводка по звеньям

| Звено | Что проверено | Результат |
|---|---|---|
| Yahoo legacy | `quoteSummary` 9 символов, Q4 2025 | `operatingIncome: {}`, `netIncome` заполнен, `ebitda` пуст |
| Yahoo Timeseries | 7 компаний, Q1–Q4 2025 | OI присутствует у 6 нефинансовых и отличается от NI; у JPM отсутствует |
| Парсер legacy | `MergeIncomeStatements`, `GetRawDecimal` | `{}` → `null`; поля раздельные, fallback нет |
| Парсер/merge Timeseries | `KnownTypes`, `MergeTimeseriesPeriods` | OI пишется в `OperatingIncome` отдельно от NI |
| Merge в БД | `FundamentalsService.MergePeriod` | `provider.OperatingIncome ?? existing`; NI не перезаписывается OI |
| БД | 550 Q4 2025, 5063 периода, 4789 строк дампа | OI `NULL` у всех; NI заполнен; совпадений OI=NI нет |
| API | Controller/DTO | независимые поля, без подстановки |
| UI | Blazor/React/CSS/JS | отдельные колонки, корректные привязки, без сдвига |

---

## D. Системные факты по Q4 2025 (все компании)

### D.1. Локальная БД: общий срез

- Всего снимков: **650**; периодов: **5063** (2524 Annual, 2539 Quarterly).
- Снимки получены **19–20.12.2026**: 142 и 508 соответственно. Все — до коммитов `5.6`/`5.7`.
- По всем 5063 периодам:
  - `OperatingIncome = NULL` — **5063 из 5063**;
  - `Ebitda = NULL` — **5063 из 5063**;
  - `FreeCashFlow = NULL` — **5063 из 5063**;
  - `NetIncome` заполнен;
  - `OperatingIncome = NetIncome` — **0 строк**.
- По всем 650 снимкам:
  - `OperatingIncomeTtm = NULL` — **650 из 650**;
  - `NetIncomeTtm` пуст у **12** снимков (остальные заполнены).
- В старой схеме колонок `OperatingCashFlow`/`CapitalExpenditures` ещё нет; после миграций они появятся, но исторические снимки их не содержат.

### D.2. Все Q4 2025 в локальной БД

Фильтр: `PeriodType = 'Quarterly' AND PeriodEndDate = '2025-12-31'`.

- **550 строк / 550 снимков / 550 бумаг** (одна строка на бумагу).
- `OperatingIncome = NULL` — 550/550.
- `Ebitda = NULL` — 550/550.
- `FreeCashFlow = NULL` — 550/550.
- `TotalAssets`, `TotalLiabilities`, `TotalDebt` — `NULL` у всех 550.
- `ReportedCurrency = NULL` — 550/550.
- `NetIncome` заполнен — 550/550; `Revenue` заполнен — 550/550.
- Распределение Net Income: **11** строк с нулём, **39** строк с отрицательным значением.
- `Revenue = 0` — **3** строки.
- Биржи: NYSE — 336, NASDAQ — 149, Frankfurt — 65.

Распределение по секторам:

| Сектор | Кол-во |
|---|---:|
| Industrials | 76 |
| Financials | 75 |
| NULL/не указан | 73 |
| Information Technology | 69 |
| Health Care | 55 |
| Consumer Discretionary | 36 |
| Materials | 33 |
| Utilities | 31 |
| Real Estate | 29 |
| Communication Services | 27 |
| Energy | 25 |
| Consumer Staples | 21 |
| **Итого** | **550** |

Сумма сходится: 76+75+73+69+55+36+33+31+29+27+25+21 = 550.

**Интерпретация:** отсутствие OI носит тотальный характер и не зависит от сектора, биржи или знака Net Income. Это не ошибка отдельных компаний и не результат смещения значений.

### D.3. SQL-дамп (production-снимок от 13.09.2026)

- Размер: 147 621 632 байт; разобран read-only.
- Периодов: **4789** (2400 Quarterly, 2389 Annual).
- `OperatingIncome = NULL` — у всех 4789; `OperatingIncome = NetIncome` — 0.
- Q4 2025 (`Quarterly`, `2025-12-31`): **532 строки**; `OperatingIncome = NULL` у всех 532; `NetIncome` заполнен у всех.
- Схема старая: отсутствуют `OperatingCashFlow`, `CapitalExpenditures`, `QuoteCurrency`, `FinancialCurrency`, `EarningsEvents.ReportedCurrency`.

Таким образом, и исторический production-дамп, и локальная БД фиксируют одну и ту же картину: **OI не был загружен вообще**, а не заменён на NI.

### D.4. Почему OI отсутствует: подтверждённая причина

1. В проверенный период снимков (19–20.12.2026) действовал legacy-конвейер `quoteSummary`.
2. Для Q4 2025 Yahoo legacy возвращает `operatingIncome: {}` — пустой объект. Парсер корректно возвращает `null`.
3. Интеграция Timeseries OI (запрос `annualOperatingIncome`/`quarterlyOperatingIncome`, парсинг, merge, TTM) появилась в коммитах `5.6` от 29–30.12.2026, а валютное разделение — в `5.7` от 30.12.2026.
4. Снимки не перезагружались после этих изменений; массовый refresh не выполнялся (и запрещён в рамках задачи).
5. Следовательно, `NULL` в БД — закономерное состояние исторического снимка, а не дефект отображения и не признак подмены на Net Income.

---

## E. Детальный разбор GOOGL/INTC, Q1–Q3 2025 и контрольных компаний

### E.1. GOOGL / GOOG / ABEA.F

**Записи в локальной БД:**

| StockId | Ticker | Биржа | SourceSymbol | Currency | Snapshot |
|---:|---|---|---|---|---|
| 3 | ABEA.F | Frankfurt | ABEA.F | EUR | 18 |
| 137 | GOOG | NASDAQ | GOOG | USD | 130 |
| 138 | GOOGL | NASDAQ | ABEA.F | EUR | 20 |

`ResolveCanonicalStockAsync` (`FundamentalsService.cs:220–245`) при наличии ISIN ищет все бумаги с тем же ISIN и выбирает сначала NYSE, затем минимальный `Id`. Для GOOGL выбирается `ABEA.F` (`Id=3`), поэтому снимок GOOGL имеет `SourceSymbol=ABEA.F` и `Currency=EUR`. При этом значения одинаковы с GOOG/ABEA.F и выражены в USD (Yahoo `financialData.financialCurrency = USD`; `summaryDetail.currency` у ABEA.F = EUR).

**Значения:**

| Период | Revenue, млрд | Operating Income, млрд | Net Income, млрд | Источник |
|---|---:|---:|---:|---|
| Q4 2025, БД (все три записи) | 113.828 | `NULL` | 34.455 | локальная БД |
| Q4 2025, Yahoo Timeseries | — | 35.934 | 34.455 | raw Yahoo |
| Q1 2025, Timeseries | — | 30.606 | 34.540 | raw Yahoo |
| Q2 2025, Timeseries | — | 31.271 | 28.196 | raw Yahoo |
| Q3 2025, Timeseries | — | 31.228 | 34.979 | raw Yahoo |
| FY 2025, Timeseries | — | 129.039 | 132.170 | raw Yahoo |
| FY 2025, БД | 402.836 | `NULL` | 132.170 | локальная БД |

- Q4 OI (35.934) **не равно** Q4 NI (34.455).
- Сумма квартальных OI за 2025: 30.606 + 31.271 + 31.228 + 35.934 = **129.039** — совпадает с FY2025 OI.
- Сумма квартальных NI: 34.540 + 28.196 + 34.979 + 34.455 = **132.170** — совпадает с FY2025 NI.
- В локальной БД Q1–Q3 2025 отсутствуют; есть Q4 2025 и Q1–Q3 2026. TTM NI в снимке = 235.310 млрд = 34.455 + 62.578 + 112.107 + 26.170 (Q4 2025–Q3 2026), то есть это TTM на Q3 2026, а не на 2025.
- `AsOfDate` снимка GOOGL/ABEA.F/GOOG — 2027-12-31 (будущая дата).
- В сыром legacy `quoteSummary` для GOOGL/GOOG/ABEA.F Q4 2025: `operatingIncome: {}`, `netIncome = 34.455`, OI отсутствует. В сыром Timeseries OI корректен и отличен от NI.

### E.2. INTC / INL

**Записи в БД:** StockId 7 (NYSE, `INTC`, USD), StockId 38 (`INL`, Frankfurt, SourceSymbol `INTC`, USD), StockId 141 (NASDAQ, `INTC`, USD). Все используют один источник INTC; валютного расхождения, как у GOOGL, нет.

| Период | Revenue, млрд | Operating Income, млрд | Net Income, млрд | Источник |
|---|---:|---:|---:|---|
| Q4 2025, БД | 13.674 | `NULL` | −0.591 | локальная БД |
| Q4 2025, Timeseries | — | 0.550 | −0.591 | raw Yahoo |
| Q1 2025, Timeseries | — | −0.145 | −0.821 | raw Yahoo |
| Q2 2025, Timeseries | — | −1.286 | −2.918 | raw Yahoo |
| Q3 2025, Timeseries | — | 0.858 | 4.063 | raw Yahoo |
| FY 2025, Timeseries | — | −0.023 | −0.267 | raw Yahoo |
| FY 2025, БД | 52.853 | `NULL` | −0.267 | локальная БД |

- Q4 OI (0.550) **не равно** Q4 NI (−0.591), знаки также различны.
- Сумма квартальных OI: −0.145 − 1.286 + 0.858 + 0.550 = **−0.023** = FY2025 OI.
- Сумма квартальных NI: −0.821 − 2.918 + 4.063 − 0.591 = **−0.267** = FY2025 NI.
- В локальной БД Q1–Q3 2025 отсутствуют; есть Q4 2025 и Q1–Q3 2026. TTM NI = −12.032 = −0.591 − 3.728 − 11.033 + 3.320 (Q4 2025–Q3 2026).
- `AsOfDate` снимков INTC — 2027-12-31.
- В legacy `quoteSummary` Q4 2025: `operatingIncome: {}`, `netIncome = −0.591`; в Timeseries OI = 0.550.

### E.3. Контрольные компании из разных отраслей

Проверены XOM (Energy), UNH (Health Care), AAPL (Information Technology), AMZN (Consumer Discretionary), JPM (Financials).

| Компания (сектор) | Q4 2025 OI (Yahoo TS), млрд | Q4 2025 NI (Yahoo TS), млрд | Q4 2025 OI в БД | Q4 2025 NI в БД | FY2025 OI TS | FY2025 NI TS |
|---|---:|---:|---|---:|---:|---:|
| XOM (Energy) | 6.003 | 6.501 | `NULL` | 6.501 | 33.938 | 28.844 |
| UNH (Health Care) | 0.380 | 0.010 | `NULL` | 0.010 | 18.964 | 12.056 |
| AAPL (IT) | 50.852 | 42.097 | `NULL` | 42.097 | 133.050* | 112.010* |
| AMZN (Cons. Disc.) | 24.977 | 21.192 | `NULL` | 21.192 | 79.975 | 77.670 |
| JPM (Financials) | отсутствует | 13.025 | `NULL` | 12.689 | отсутствует | 57.048 |

\* Для AAPL Yahoo annual относится к фискальному году, закончившемуся 30.09.2025, а календарные кварталы Q1–Q4 2025 включают декабрьский квартал FY2026 Q1 (Revenue 143.756, NI 42.097). Поэтому сумма календарных кварталов не равна FY2025 annual — это нормальная фискальная особенность, а не ошибка маппинга.

Дополнительные наблюдения:

- Во всех нефинансовых компаниях Q4 OI **не равно** Q4 NI: XOM 6.003 vs 6.501; UNH 0.380 vs 0.010; AAPL 50.852 vs 42.097; AMZN 24.977 vs 21.192.
- Для XOM, UNH, AMZN суммы квартальных OI и NI за 2025 совпадают с annual:
  - XOM OI 9.846+8.911+9.178+6.003 = 33.938; NI 7.713+7.082+7.548+6.501 = 28.844;
  - UNH OI 9.119+5.150+4.315+0.380 = 18.964; NI 6.292+3.406+2.348+0.010 = 12.056;
  - AMZN OI 18.405+19.171+17.422+24.977 = 79.975; NI 17.127+18.164+21.187+21.192 = 77.670.
- **JPM:** OI отсутствует во всех кварталах и годах Yahoo; это подтверждает, что отсутствие OI у финансовых компаний — ограничение провайдера. В БД JPM Q4 NI = 12.689 и FY NI = 55.681, тогда как текущий raw Yahoo даёт 13.025 и 57.048 — расхождение снимка/ревизии, а не признак подмены OI.
- Во всех 7 компаниях legacy `quoteSummary` Q4 2025 возвращает `operatingIncome: {}` (либо отсутствует у JPM), а Timeseries возвращает OI (кроме JPM). Это прямо показывает разницу между legacy и Timeseries и объясняет, почему старые снимки пусты.

### E.4. Q4, annual, quarterly и TTM — логика

- **Отдельной «Q4-магии» нет.** Q4 2025 хранится как обычный `Quarterly`-период с `PeriodEndDate = 2025-12-31`; annual FY2025 — отдельная строка с тем же `PeriodEndDate`, но `PeriodType = Annual`.
- Q4 не вычисляется как `Annual − Q1 − Q2 − Q3`; значение берётся напрямую из квартального ответа провайдера.
- TTM считается по последним доступным кварталам (`TtmCalculator`/`TtmCurrencyGuard`), а не по календарному году. В локальных снимках TTM относится к Q3 2026 (4 квартала: Q4 2025–Q3 2026), поэтому не должен использоваться как «TTM 2025».
- В Timeseries с явным окном 2025 для компаний с календарным фискальным годом сумма Q1–Q4 равна annual (GOOGL, INTC, XOM, UNH, AMZN, JPM по NI), что подтверждает отсутствие арифметического сдвига. Для AAPL расхождение объясняется фискальным календарём.
- `GetRawDecimal` для `{}` возвращает `null`; `TtmCurrencyGuard`/`CalculateIncomeTtm` считает TTM по выбранному полю и не подставляет соседнее поле. При отсутствии OI у JPM OI TTM остаётся `null`, а NI TTM считается по NI.

---

## F. Первопричины, git-история, классификация дефектов и неподтверждённое наблюдение

### F.1. Git-история: 5.7, 5.8, 5.8.1

- `HEAD` = `46a597f5` (`5.7`, 30.12.2026). История содержит `5.4`–`5.7`, `5.9.1`/`5.9.2` и отдельный коммит `f88265e3` (`9.5.1`); **коммитов/тегов/веток `5.8` и `5.8.1` нет**.
- `5.6` (`f5c41167`, 30.12.2026; серия `c3cda8f3`/`28c30e4e` 29.12.2026) добавил интеграцию Timeseries Operating Income и cash flow.
- `5.7` (`46a597f5`, серия `38f271a5`/`6aa233d9`, 30.12.2026) добавил валютную совместимость и разделение валют.
- `git log -p -S'operatingIncome'` подтверждает, что во всех изменениях `operatingIncome` и `netIncome` фигурируют как раздельные поля; коммитов с присваиванием `netIncome → operatingIncome` или `netIncome → ebitda` нет.
- В предыдущем отчёте `DeepSeek_Task_05_7_Research.md` уже фиксировалось аналогичное неподтверждённое наблюдение «EBITDA = Net Income»; кодом, БД и git-историей оно также не подтверждается.

### F.2. Подтверждённые дефекты и риски

| ID | Уровень | Дефект | Доказательство | Влияние |
|---|---|---|---|---|
| D1 | High | Массовое отсутствие OI/EBITDA/FCF/OCF/CapEx в исторических периодах | 5063/5063 периода, 4789/4789 дампа, все Q4 2025 | Неполные фундаментальные данные, пустые колонки |
| D2 | High | Legacy Yahoo отдаёт `operatingIncome: {}` для Q4 2025 | 9/9 проверенных символов в `quoteSummary` | `OperatingIncome = null` в legacy-снимках; Timeseries нужен отдельно |
| D3 | High | Снимки сделаны до интеграции Timeseries OI и не обновлены | Даты снимков 19–20.12.2026 против коммитов 29–30.12.2026 | Тотальный `NULL` OI в БД и дампе |
| D4 | High | Не применены миграции cash flow/currency split | `__efmigrationshistory`, отсутствие колонок в локальной БД и дампе | `HEAD` API несовместим со старой схемой; валютное разделение не работает |
| D5 | Medium/High | Канонический выбор GOOGL → `ABEA.F`, `Currency=EUR` при USD-данных | `ResolveCanonicalStockAsync`, StockId 3/137/138, `summaryDetail.currency=EUR`, `financialCurrency=USD` | Неверная валютная подпись/форматирование; риск для карточек и сравнений |
| D6 | Medium | `ReportedCurrency = NULL` у всех legacy-периодов | 550/550 Q4 2025, 5063/5063 периодов | Неизвестна валюта периода; невозможна строгая валютная проверка |
| D7 | Medium | `AsOfDate` в будущем | 2027-12-31, 2028-09-30 у исследованных снимков | Некорректная дата актуальности, риск freshness/UI |
| D8 | Info/Low | OI отсутствует у JPM (Financials) | Yahoo Timeseries и legacy | Null — корректное поведение провайдера, не подмена |
| D9 | Info | Q1–Q3 2025 отсутствуют в локальной БД | 4-квартальное окно legacy на момент снимка | Ретроспектива возможна только через Timeseries с окном |
| D10 | Info | Ревизии Yahoo и различия локальной БД/дампа | GOOGL Q3 2026, JPM Q4 2025 | Снимки не immutable; нужна дата/версия при сверке |
| D11 | Info | В репозитории нет 5.8/5.8.1 | git refs/log/tags/stash | Ожидаемые изменения этих версий отсутствуют в коде |

### F.3. Почему наблюдение «Net Income в Operating Income» не подтверждается

Матрица проверки:

| Проверка | Результат |
|---|---|
| Q4 2025 в БД: OI = NI | 0 из 550 (OI `NULL`) |
| Q4 2025 в дампе: OI = NI | 0 из 532 (OI `NULL`) |
| Legacy Yahoo Q4 2025 OI | `{}` у 9/9 символов |
| Timeseries Q4 2025 OI = NI | Нет: GOOGL 35.934 vs 34.455; INTC 0.550 vs −0.591; XOM, UNH, AAPL, AMZN также различны |
| Код legacy/Timeseries/merge | Раздельные поля, fallback отсутствует |
| DTO/Controller | `OperatingIncome = x.OperatingIncome`, `NetIncome = x.NetIncome` |
| Blazor/React | Раздельные колонки и корректные привязки |
| Git | Нет коммита/строки с `netIncome → operatingIncome` |

**Возможные объяснения наблюдаемой картины (гипотезы, не доказанные):**

1. **Визуальное считывание:** колонка Operating Income пуста (корректный `NULL`), следующая за ней колонка Net Income заполнена; при беглом просмотре или узком viewport значение NI воспринимается как OI. UI при этом не смещает `<td>`.
2. **Старый/закэшированный билд на планшете:** после деплоя мог остаться прежний bundle/кэш сайта; в репозитории текущий код корректен, но фактический бандл на устройстве не проверялся.
3. **Иной источник/снимок:** скриншот мог быть получен из другой среды, более старой версии, другого API-ответа или до исправлений; локальная БД и дамп такой картины не содержат.
4. **Путаница с другим показателем/отчётом:** в отчёте 5.7 уже фиксировалось неподтверждённое наблюдение «EBITDA = Net Income»; возможно сходное визуальное впечатление от пустых колонок OI/EBITDA.

Ни одна из гипотез не является установленным дефектом маппинга. Для воспроизведения нужны скриншот, точное время, StockId/тикер, версия UI и, желательно, HAR/ответ API.

### F.4. Общая первопричина

**Общая первопричина подтверждённой аномалии Q4 2025 — не смещение колонок, а отсутствие Operating Income в legacy-ответе Yahoo (`operatingIncome: {}`) при сохранении снимков до внедрения Timeseries OI.** Поэтому в БД и API в колонке Operating Income стоит `NULL`, а Net Income остаётся в своей колонке. Визуальный эффект «Net Income в Operating Income» может возникать из-за соседнего расположения заполненной колонки NI и пустой OI, старого кэша или иного снимка, но программного маппинга NI→OI не существует.

---

## G. Выводы и рекомендуемые действия

### G.1. Выводы

1. **Маппинг корректен.** Ни в legacy, ни в Timeseries, ни в merge, ни в DTO, ни в UI нет переноса Net Income в Operating Income. Наблюдение не воспроизводится на доступных данных и коде.
2. **Проблема реальна, но это пропуск данных, а не смещение.** Все 550 Q4 2025 в локальной БД и 532 в дампе имеют `OperatingIncome = NULL`; причина — legacy `{}` плюс исторические снимки до `5.6`/`5.7`.
3. **Timeseries на `HEAD` содержит корректный OI.** Для GOOGL, INTC и контрольных компаний OI отличен от NI, а суммы кварталов соответствуют annual (кроме фискального календаря AAPL).
4. **JPM подтверждает отсутствие OI у финансовых компаний** и отсутствие fallback на NI.
5. **Есть отдельные подтверждённые дефекты:** валютный выбор GOOGL→ABEA.F/EUR, отсутствие валюты в legacy-периодах, будущий `AsOfDate`, неприменённые миграции, отсутствие Q1–Q3 2025 в БД и отсутствие версий 5.8/5.8.1 в репозитории.

### G.2. Рекомендации (не выполнялись в рамках research-only)

1. **Не добавлять и не искать исправление маппинга NI→OI** — его нет. Не «чинить» колонки перестановкой.
2. **Перед обновлением приложения применить миграции** `AddCashFlowComponentsToFinancialPeriods` и `AddCurrencySplitToFundamentals` на локальной БД и на сервере (с резервной копией; при ручном SQL обязательно записывать миграции в `__EFMigrationsHistory`). Без этого `HEAD` несовместим со старой схемой.
3. **После миграций выполнить контролируемый (не массовый) refresh** для GOOGL/INTC и затем для затронутых Q4 2025 бумаг; проверить, что Timeseries OI сохраняется в `OperatingIncome`, а NI не меняется.
4. **Добавить/расширить тесты:**
   - Q4 2025 GOOGL/INTC: OI из Timeseries не равен NI и сохраняется отдельно;
   - legacy `operatingIncome: {}` → `null`, без fallback на NI;
   - merge `provider.OperatingIncome ?? existing`, отсутствие затирания;
   - TTM OI и annual/quarterly для календарного и фискального года;
   - JPM / финансовый сектор: OI отсутствует, NI остаётся;
   - канонический выбор GOOGL и валюта (не выбирать ABEA.F для USD-данных);
   - `AsOfDate` не должен уходить в будущее.
5. **Исправить выбор канонической бумаги:** учитывать биржу/листинг и валюту отчётности, а не только минимальный `Id`; для GOOGL не использовать Frankfurt `ABEA.F` при наличии US-листинга.
6. **Разделить quote/financial валюту в API и UI:** отдавать/использовать `QuoteCurrency` и `FinancialCurrency` раздельно; не форматировать TTM-финансовые показатели валютой котировки.
7. **Ввести контроль качества данных:** счётчики non-null OI/EBITDA/FCF/OCF/CapEx, проверка `OI = NI` как аномалии (в норме не должна выполняться), контроль `ReportedCurrency`, `AsOfDate` и свежести снимков.
8. **При повторном наблюдении «NI в OI»** зафиксировать скриншот, время, тикер, StockId, версию сборки, ответ API и очистить кэш сайта (инкогнито / Clear site data) — это позволит отличить визуальное считывание/кэш от реального дефекта.
9. **Учитывать ревизии Yahoo:** для аудита хранить дату получения и версию снимка; не считать текущий raw-ответ абсолютно идентичным декабрьскому снимку.

---

## Приложение. Исследованные файлы

### Код и конфигурация

- `FinanceApp.API/Services/YahooFundamentalsService.cs`
- `FinanceApp.API/Services/YahooFundamentalsTimeseries.cs`
- `FinanceApp.API/Services/FundamentalsService.cs`
- `FinanceApp.API/Services/TtmCalculator.cs`
- `FinanceApp.API/Services/TtmCurrencyGuard.cs`
- `FinanceApp.API/Services/FundamentalsCompleteness.cs`
- `FinanceApp.API/Controllers/FundamentalsController.cs`
- `FinanceApp.API/Models/FundamentalsDtos.cs`
- `FinanceApp.Core/Models/FinancialPeriod.cs`
- `FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs`
- `FinanceApp.Data/Data/AppDbContext.cs`
- `FinanceApp.Data/Migrations/20261227132534_AddCashFlowComponentsToFinancialPeriods.cs`
- `FinanceApp.Data/Migrations/20261228164305_AddCurrencySplitToFundamentals.cs`
- `FinanceApp.Blazor/Components/Shared/StockFundamentalsPanel.razor`
- `FinanceApp.Frontend/src/components/StockFundamentalsDrawer.tsx`
- `FinanceApp.Blazor/wwwroot/tableScroll.js`
- `FinanceApp.Blazor/wwwroot/app.css`

### Данные и предыдущие исследования

- Локальная БД `FinanceApp_dev` (read-only): таблицы `fundamentalssnapshots`, `financialperiods`, `stocks`, `industries`, `sectors`, `__efmigrationshistory`.
- `FinanceApp.API/Data/backupfinanceapp.sql`
- `FinanceApp.Data/backupfinanceapp.sql`
- `DeepSeek_Task_05_7_Research.md`
- `DeepSeek_Task_05_9_1_Research.md`
- `DeepSeek_Task_OperatingIncome_EBITDA_Research.md`
- Сырые ответы Yahoo Finance `quoteSummary` и Fundamentals Timeseries (GOOGL, GOOG, ABEA.F, INTC, XOM, UNH, AAPL, AMZN, JPM) — временно, без сохранения изменений в репозиторий.

### Проверка состояния репозитория

- `git status`: tracked-файлы не изменены; настоящий отчёт создан как untracked.
- `HEAD` `46a597f5` (`5.7`); `main` = `origin/main`.
- Локальные процессы API/Blazor не запускались; порты 5000/5057/7005 оставались свободными.
