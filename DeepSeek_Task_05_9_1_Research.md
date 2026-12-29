# Задание №5.9.1 — Техническое исследование интеграции Operating Income из Yahoo Fundamentals Timeseries

**Проект:** FinanceApp  
**Ветка:** `main`  
**HEAD:** `c3cda8f3` (`5.6`)  
**Режим:** только исследование. Исходный код, EF-модели, DTO, миграции и БД не изменялись.

> **Примечание об исходном задании:** текст задания обрывается на пункте 4.8:
> «8. Legacy-источник содержит значение, а Timeseries не». Имя итогового файла и возможные
> дополнительные требования в задании отсутствуют. Отчёт подготовлен с разумным продолжением:
> имя файла выбрано по аналогии с предыдущими отчётами (`DeepSeek_Task_*`), а пункт 8 и все
> производные сценарии (пункты 8+, конфликты значений, дубликаты периодов, persistence,
> тесты, риски) разобраны ниже.

---

## 1. Исполнительное резюме

### 1.1. Главный вывод

Существующая модель FinanceApp **уже полностью вмещает** требуемую цепочку:

```
Yahoo Fundamentals Timeseries
  annualOperatingIncome / quarterlyOperatingIncome
    -> FinancialPeriod.OperatingIncome (+ FinancialPeriod.ReportedCurrency)
      -> TtmCalculator + TtmCurrencyGuard
        -> CompanyFundamentalsSnapshot.OperatingIncomeTtm
          -> FundamentalsSnapshotUpdateMetadata
            -> FundamentalsService.UpsertSnapshotAsync / MergePeriods / MergePeriod
```

Новых таблиц, колонок, EF-миграций, DTO и полей Snapshot не требуется:

- `FinancialPeriod.OperatingIncome` и `FinancialPeriod.ReportedCurrency` уже есть
  (`FinanceApp.Core/Models/FinancialPeriod.cs`, строки 17 и 19).
- `CompanyFundamentalsSnapshot.OperatingIncomeTtm` уже есть
  (`FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs`, строка 24).
- `FundamentalsSnapshotField.OperatingIncomeTtm` уже есть
  (`FinanceApp.API/Services/FundamentalsSnapshotUpdateMetadata.cs`, строка 32).
- `FundamentalsController` уже отдаёт `OperatingIncomeTtm` и `OperatingIncome` в DTO
  (`FinanceApp.API/Controllers/FundamentalsController.cs`, строки 90 и 117).
- `FundamentalsService.MergePeriod` уже выполняет null-preserving merge для
  `FinancialPeriod.OperatingIncome`:
  `existing.OperatingIncome = provider.OperatingIncome ?? existing.OperatingIncome;`
  (`FinanceApp.API/Services/FundamentalsService.cs`, строка 622).
- `FundamentalsService.UpsertSnapshotAsync` уже обновляет `OperatingIncomeTtm` через
  `ResolveMergedValue(..., requiresFinancialCurrencyTrust: true)`
  (`FundamentalsService.cs`, строки 445–449).

То есть **persistence-слой для Operating Income уже готов**. Разрыв находится только в
Yahoo-конвейере: Timeseries не запрашивает income-поля, парсер их не знает,
`MergeTimeseriesPeriods` их не переносит в `FinancialPeriod`, а `ParseFundamentals`
считает `OperatingIncomeTtm` только по `legacyPeriods`.

### 1.2. Почему Timeseries OI сейчас не участвует в TTM — пять разрывов

| № | Место в коде | Фактическое состояние `main` | Следствие |
|---|---|---|---|
| 1 | `YahooFundamentalsTimeseries.RequestedTypesCsv` (`YahooFundamentalsTimeseries.cs:70–71`) | Запрашиваются только 12 balance/cash типов | `annualOperatingIncome`/`quarterlyOperatingIncome` не загружаются |
| 2 | `YahooFundamentalsTimeseriesParser.KnownTypes` (`YahooFundamentalsTimeseries.cs:90–104`) | Только 6 полей: `TotalAssets`, `TotalLiabilities`, `TotalDebt`, `OperatingCashFlow`, `CapitalExpenditures`, `FreeCashFlow` | Даже если income-тип придёт в ответе, парсер его проигнорирует как unknown |
| 3 | `YahooBalanceSheetPeriod` и `PeriodAccumulator.BuildValues` (`YahooFundamentalsTimeseries.cs:9–18`, `727–853`) | Нет поля `OperatingIncome`; нет отдельной категории валюты для income | Нет носителя значения от парсера |
| 4 | `YahooFundamentalsService.MergeTimeseriesPeriods` (`YahooFundamentalsService.cs:764–892`) | Фильтр `providerPeriods` учитывает только balance/cash индикаторы; в новые/существующие `FinancialPeriod` переносятся только balance/cash поля | OI из Timeseries не попадает ни в новые, ни в существующие периоды |
| 5 | `YahooFundamentalsService.ParseFundamentals` (`YahooFundamentalsService.cs:477–491`) | Все четыре income TTM (`Revenue`, `NetIncome`, `Ebitda`, `OperatingIncome`) считаются только по `legacyPeriods` | Даже если OI появится в `periods`, OI TTM его не увидит |

### 1.3. Ключевое ограничение безопасности

При интеграции **нельзя** просто заменить `legacyPeriods` на `periods` в строке 483.
Это нарушит существующий инвариант, прямо закреплённый в коде и тестах:

> Timeseries-only Cash Flow или Balance Sheet периоды не должны менять или обнулять
> Revenue / Net Income / EBITDA / Operating Income TTM
> (`YahooFundamentalsService.cs:477–479`).

Пример: тест `GetFundamentalsAsync_NewerBalanceOnlyQuarter_DoesNotNullOrChangeTtmOrFcf`
(`YahooFundamentalsTimeseriesTests.cs:330–396`) добавляет более новый квартал только с
балансом (`2026-12-31`, без OI). Если передать все `periods` в TTM OI, `TtmCalculator`
выберет этот квартал среди последних четырёх, получит `OperatingIncome = null` и
`OperatingIncomeTtm` станет `null` вместо `14m`.

Поэтому для OI нужен **отдельный фильтрованный набор периодов**:
`legacyPeriods` (как раньше, со всеми legacy-периодами, включая «дырки») **плюс**
только те Timeseries-only периоды, которые реально содержат `OperatingIncome`.
Это минимальное и безопасное изменение.

### 1.4. Что ещё обязательно учесть

1. **Валютная категория в парсере.** Сейчас парсер делит поля на две категории:
   balance и cash flow (`IsCashFlowField`, `PeriodAccumulator.BalanceCurrency` /
   `CashFlowCurrency`). Income-поля нельзя просто отнести к balance-категории: конфликт
   валюты OI тогда будет отбрасывать весь период вместе с валидными `TotalAssets`/
   `TotalLiabilities`/`TotalDebt`. Нужна отдельная income-категория с правилом:
   при конфликте валюты income относительно balance/cash отбрасывается **только OI**,
   balance/cash периода сохраняются; при конфликте внутри income отбрасывается только OI.
2. **`trailingOperatingIncome` не запрашивать.** Парсер поддерживает только `12M`/`3M`
   и `PeriodType.Annual`/`Quarterly`. `TTM` не поддержан, а TTM по задаче должен
   вычисляться через `TtmCalculator` из annual/quarterly. Запрос trailing создаст
   неоднозначность (напрямую в Snapshot vs пересчёт из кварталов) и риск двойного счёта.
3. **Null-preserving уже работает на двух уровнях:** в `MergeTimeseriesPeriods` нужно
   применять OI только при `providerPeriod.OperatingIncome.HasValue`; в
   `FundamentalsService.MergePeriod` уже стоит `provider ?? existing`. Отсутствие OI в
   Timeseries (JPM, ошибка загрузки, meta-only) не должно затирать legacy OI.
4. **Смена `FinancialCurrency` и отклонённые данные** уже обрабатываются в
   `UpsertSnapshotAsync`; для OI достаточно корректно выставлять состояние метаданных
   (`Present` / `UnavailableInsufficientPeriods` / `RejectedCurrencyConflict`) через
   существующий `CalculateIncomeTtm`.
5. **Полнота (completeness) не должна неожиданно измениться.** Рекомендуется не
   подключать Timeseries OI к `YahooFundamentalsModuleReport.IsComplete` и
   `HasIncomeStatementData` в рамках минимальной интеграции; иначе ответы без legacy
   income statements могут начать считаться полными и менять freshness/staleness.
   При этом нужно зафиксировать существующий побочный эффект:
   `FundamentalsCompleteness.HasIncomeStatementData(snapshot)` уже смотрит на
   `period.OperatingIncome` (`FundamentalsCompleteness.cs:85–90`), поэтому сохранение OI в
   периодах может влиять на структурную проверку сохранённого снимка — это отдельный
   вопрос, не влияющий на `IsComplete` свежего ответа, пока `HasIncomeStatementData`
   в `AssessFundamentalsModules` остаётся legacy-only.

---

## 2. Фактическая архитектура `main`

### 2.1. Загрузка Yahoo Timeseries

Файл `FinanceApp.API/Services/YahooFundamentalsTimeseries.cs`.

- URL: `https://query2.finance.yahoo.com/ws/fundamentals-timeseries/v1/finance/timeseries/`
  (`YahooFundamentalsTimeseries.cs:68`).
- Запрос формируется в `YahooFundamentalsService.BuildTimeseriesUrl`
  (`YahooFundamentalsService.cs:312–324`):
  - `period1 = nowUtc.AddYears(-10)`, `period2 = nowUtc.AddDays(2)`,
  - `merge=false`,
  - `type={RequestedTypesCsv}`,
  - передаётся `crumb`, заголовок `Cookie`.
- `RequestedTypesCsv` (`YahooFundamentalsTimeseries.cs:70–71`):

```text
annualTotalAssets,quarterlyTotalAssets,
annualTotalLiabilitiesNetMinorityInterest,quarterlyTotalLiabilitiesNetMinorityInterest,
annualTotalDebt,quarterlyTotalDebt,
annualOperatingCashFlow,quarterlyOperatingCashFlow,
annualCapitalExpenditure,quarterlyCapitalExpenditure,
annualFreeCashFlow,quarterlyFreeCashFlow
```

- Загрузка выполняется **одним** запросом `FetchBalanceSheetTimeseriesAsync`
  (`YahooFundamentalsService.cs:225–310`), вызывается из `GetFundamentalsAsync`
  до `ParseFundamentals` (`YahooFundamentalsService.cs:167–168`).
- Ошибка/таймаут/rate limit Timeseries не приводят к падению всего запроса: возвращается
  `YahooBalanceSheetTimeseriesResult.Failure`, а `ParseFundamentals` продолжает работать с
  legacy-данными (`legacy fundamentals data preserved`). Это важно для сценария, когда
  Timeseries недоступен, а legacy OI есть.

### 2.2. Парсер Timeseries: правила обработки полей

`YahooFundamentalsTimeseriesParser.Parse` (`YahooFundamentalsTimeseries.cs:111–479`).

Поддерживаемые типы задаются `KnownTypes` (`:90–104`) и `TimeseriesField`
(`:76–84`). Для каждого типа проверяются:

| Проверка | Код | Поведение |
|---|---|---|
| Наличие `meta.type` (строка или массив) | `GetTypeNames`, `:512–557` | Нет `meta.type` — весь result item помечается malformed |
| Тип известен | `KnownTypes.TryGetValue`, `:210–217` | Неизвестный тип логируется и игнорируется |
| Значение типа есть и является массивом | `:229–243` | `null`/отсутствие — пропуск без malformed; не массив — malformed |
| `asOfDate` | `TryReadAsOfDate`, `:559–592` | Обязателен; сначала `yyyy-MM-dd`, затем общий parse; год 1900–2200 |
| `timestamp` | `HasTimestampMismatch`, `:594–622` | Если timestamp есть и его UTC-дата не совпадает с `asOfDate` — запись игнорируется и помечается malformed |
| `periodType` | `TryReadPeriodType`, `:624–641` | Должен совпадать с ожидаемым (`12M` для Annual, `3M` для Quarterly) |
| `reportedValue.raw` | `TryReadRawValue`/`TryParseDecimal`, `:643–695` | Число или строка; `null`/отсутствие — пропуск; нечисловое значение — malformed |
| `currencyCode` | `TryReadCurrency`, `:697–714` | Обязателен, нормализуется `CurrencyCodeNormalizer.Normalize`; отсутствие/пустое — запись игнорируется и помечается malformed |

Ключ периода: `PeriodKey(PeriodType, periodEndDate.Date)` (`:88`, `:318–323`), то есть
`Annual` и `Quarterly` на одну дату — разные периоды. Внутри периода значения
накапливаются в `PeriodAccumulator` (`:727–853`).

#### Текущая валютная модель парсера

- `BalanceCurrency` — валюта balance-полей (`TotalAssets`, `TotalLiabilities`,
  `TotalDebt`). Конфликт валюты в balance-полях выставляет
  `HasBalanceCurrencyConflict`, и весь период отбрасывается (`:344–357`, `:386–389`).
- `CashFlowCurrency` — валюта cash flow-полей (`OperatingCashFlow`,
  `CapitalExpenditures`, `FreeCashFlow`). Конфликт валюты в cash flow-полях
  отбрасывает только cash flow-значения (`:325–341`, `:844–847`).
- Если balance и cash flow в одном периоде имеют разные валюты, cash flow отбрасывается
  (`TryDiscardCashFlowForBalanceCurrencyMismatch`, `:359–366`, `:799–815`), balance
  сохраняется.
- `PeriodAccumulator.Currency` (`:739–741`):
  `BalanceCurrency ?? (HasCashFlowCurrencyConflict ? null : CashFlowCurrency)`.
- `FieldAccumulator.Add` (`:855–882`): одинаковое повторное значение допустимо, разные
  значения одного поля за период делают поле конфликтным (`Conflicted = true`,
  `Value = null`), но не отбрасывают остальные поля периода.
- Итоговый период попадает в `YahooBalanceSheetTimeseriesResult.Periods`, если есть хотя
  бы одно из шести текущих полей (`:392–400`); `Currency` берётся из аккумулятора.
- Статусы `Status`, `BalanceSheetStatus`, `CashFlowStatus` вычисляются в `:419–477`.
  `BalanceSheetStatus` и `CashFlowStatus` разделены; `YahooFundamentalsModuleReport`
  использует именно их (`YahooFundamentalsService.cs:1714–1715`, `1789–1807`).

### 2.3. Legacy quoteSummary: income statements

`BuildPeriods` (`YahooFundamentalsService.cs:1184–1200`) строит единый словарь периодов
по ключу `"{PeriodType}:{yyyyMMdd}"` из шести модулей:

1. `incomeStatementHistory` (Annual) → `MergeIncomeStatements`;
2. `incomeStatementHistoryQuarterly` (Quarterly) → `MergeIncomeStatements`;
3. `balanceSheetHistory` / `...Quarterly`;
4. `cashflowStatementHistory` / `...Quarterly`.

`MergeIncomeStatements` (`:1202–1227`) читает:

```csharp
period.Revenue = GetRawDecimal(statement, "totalRevenue") ?? period.Revenue;
period.OperatingIncome = GetRawDecimal(statement, "operatingIncome") ?? period.OperatingIncome;
period.NetIncome = GetRawDecimal(statement, "netIncome") ?? period.NetIncome;
period.Ebitda = GetRawDecimal(statement, "ebitda") ?? period.Ebitda;
```

Валюта statement: `TryReadStatementCurrency` (`:1291–1305`) берёт `currencyCode` и/или
`reportedCurrency`; если оба заданы и различаются — statement пропускается.
`GetOrCreatePeriod` (`:1307–1404`) правила:

- при совпадении ключа и известной валюте existing:
  - statement без валюты → пропуск (существующие значения не применяются);
  - другая валюта → пропуск с warning;
  - та же валюта → обновление;
- если existing имеет unknown currency и уже есть meaningful-данные:
  - новый statement с известной валютой не переразмечает период и пропускается;
- пустой existing может получить валюту нового statement;
- fiscal identity: `ResolveFiscalIdentity` (`:1406–1430`) читает только явные
  `fiscalYear`/`fiscalQuarter` из statement; комментарий прямо запрещает выводить
  fiscal identity из дат; при конфликте identity между модулями обнуляется
  (`ApplyFiscalIdentity`, `:1432–1456`).

Практически у legacy income statements Yahoo `operatingIncome` в quoteSummary часто
пустой/нулевой (см. предыдущее исследование), а `currencyCode`/`reportedCurrency` могут
отсутствовать; валюта тогда доступна через `financialData.financialCurrency`
(например, SAP: quote USD, financial EUR).

### 2.4. Определение валют Snapshot

В `ParseFundamentals` (`YahooFundamentalsService.cs:463–473`):

```csharp
var quoteCurrency = Normalize(GetOptionalString(summaryDetail, "currency"));
var financialDataCurrency = Normalize(GetOptionalString(financialData, "financialCurrency"));
var financialCurrency = financialDataCurrency
    ?? ResolveFinancialCurrencyFromPeriods(periods, safeSymbol);
var snapshotCurrency = quoteCurrency ?? financialCurrency;
```

- `QuoteCurrency` — только `summaryDetail.currency`; никогда не заимствуется из
  финансовых данных.
- `FinancialCurrency` — приоритетно `financialData.financialCurrency`; иначе
  `ResolveFinancialCurrencyFromPeriods` (`:1046–1082`).
- `ResolveFinancialCurrencyFromPeriods` берёт все `periods` с
  `HasMeaningfulPeriodData` (включает `OperatingIncome`, `:1145–1157`), требует у всех
  нормализованную известную валюту и ровно одно уникальное значение; любая unknown или
  конфликтующая валюта → `financialCurrency = null` + warning.
- `IsFinancialDataCurrencyCompatible` (`:687–705`): значения `financialData`
  принимаются, если `financialCurrency` известна и либо `financialDataCurrency` совпадает
  с ней, либо `financialDataCurrency` отсутствует (тогда доверяем выведенной из периодов
  `FinancialCurrency`). Это существующий прецедент для сценария «значение без явной
  валюты, но `FinancialCurrency` достоверно определена из периодов».

### 2.5. `MergeTimeseriesPeriods` — объединение legacy и Timeseries

`YahooFundamentalsService.cs:764–892`.

1. Берутся только `timeseriesPeriods`, у которых есть хотя бы одно balance/cash поле
   (`:770–778`). Если таких нет — возвращается копия `legacyPeriods`.
2. `legacyPeriods` индексируются по `CreatePeriodKey(PeriodType, PeriodEndDate.Date)`
   (`:784–788`). `BuildPeriods` уже гарантирует уникальность ключей.
3. Для каждого provider-периода:
   - `CurrencyCodeNormalizer.Normalize(providerPeriod.Currency)`; если `null` — период
     пропускается (`:792–801`);
   - если ключа нет в legacy — создаётся новый `FinancialPeriod` с
     `ReportedCurrency = providerCurrency`, balance/cash полями, `FreeCashFlow =
     ResolveFreeCashFlow(...)`, `Source = "Yahoo Finance"`, `AsOfDate = PeriodEndDate`,
     `FetchedAtUtc = fetchedAtUtc` (`:806–821`);
   - если ключ есть:
     - нормализуется `existing.ReportedCurrency` (`:824–828`);
     - `existingCurrency` известна и отличается от `providerCurrency` → **весь**
       provider-период пропускается, существующие значения сохраняются (`:830–843`);
     - `existingCurrency` unknown, а у existing уже есть meaningful-данные → provider
       игнорируется, existing не переразмечается (`:844–855`);
     - иначе (existing пустой/без meaningful-данных) `existing.ReportedCurrency =
       providerCurrency` (`:857`).
   - Далее применяются значения:
     - `ApplyBalanceSheetValue` для `TotalAssets`, `TotalLiabilities`, `TotalDebt`
       (`:860–883`, `:1098–1124`): provider-значение заменяет existing, если не null;
       при отличии пишется warning;
     - `ApplyCashFlowValues` (`:894–955`): если у provider есть хотя бы один cash flow
       индикатор, OCF/CapEx заменяются при наличии, а `FreeCashFlow` **всегда**
       пересчитывается `ResolveFreeCashFlow(provider)` (прямой FCF или OCF+CapEx, иначе
       `null`) — намеренное отличие от null-preserving, чтобы stale FCF не выживал;
     - OI здесь пока не применяется.
4. Возвращается `periodMap.Values` с сортировкой по `PeriodEndDate` desc, `PeriodType`
   desc (`:887–891`).

Важно: метод мутирует объекты legacy-периодов на месте (они остаются в списке
`legacyPeriods`), а новые периоды добавляются только в `periodMap.Values` и в список
`periods`, но **не** в список `legacyPeriods`.

### 2.6. TTM: `TtmCalculator` и `TtmCurrencyGuard`

`FinanceApp.API/Services/TtmCalculator.cs`.

- Квартальный TTM: `ResolveQuarterSequence` (`:150–198`):
  - фильтр `PeriodType.Quarterly && PeriodEndDate.HasValue`;
  - группировка по дате окончания (`:154–159`);
  - нужно минимум 4 группы (`:161–164`);
  - если `asOfUtc` передан и есть группа с `EndDate > referenceDate` — возвращается
    `null` (весь квартальный расчёт отменяется, `:166–173`);
  - берутся **последние 4** группы (`Take(RequiredQuarterCount)`, `:175–182`);
  - если у всех 4 есть валидный fiscal identity (`FiscalYear`, `FiscalQuarter` в
    диапазонах) — проверяется строгая последовательность ординалов (Q4→Q1 допустим,
    шаг 1; календарные интервалы не проверяются) (`ValidateFiscalSequence`, `:261–310`);
  - если fiscal identity нет ни у одной из 4 групп — проверяется календарная
    прогрессия с допуском `MaxQuarterEndCalendarDriftDays = 14` дней
    (`ValidateQuarterDateProgression`, `:312–332`);
  - **смешанное наличие identity** (часть периодов с identity, часть без) → `null`
    (`:184–197`);
  - невалидная identity (например, год вне диапазона или неполная пара
    year/quarter) или ambiguous duplicate группа → `null` (`:176–181`, `:200–239`).
- Дубликаты на одну дату:
  - если несколько записей на одну `PeriodEndDate`, они объединяются в одну
    `QuarterGroup`; группа допустима только если **все** записи имеют валидную и
    одинаковую fiscal identity (`:216–232`);
  - иначе `IsAmbiguousDuplicate = true` и вся последовательность отклоняется;
  - если группа допустима, значение квартала должно быть согласованным:
    `GetConsistentValue` (`:346–363`) берёт все не-null значения selector и требует
    ровно одно уникальное; иначе `null`.
- Сумма: `CalculateQuarterlyWithSelection` (`:81–113`) требует не-null значение в каждом
  из 4 выбранных кварталов; иначе возвращает `(null, selectedPeriods, Quarterly)`.
- Annual fallback: `CalculateAnnualFallbackWithSelection` (`:365–413`):
  - только `PeriodType.Annual` с `PeriodEndDate <= referenceDate`;
  - берётся самая свежая annual-группа;
  - проверка `TryResolveAnnualFiscalYear` (`:426–461`): все fiscal year в группе
    согласованы/валидны (или их нет);
  - `IsCurrentAnnualPeriod` (`:415–424`): annual end date не старше 12 месяцев
    (`MaxAnnualFallbackAgeMonths = 12`);
  - `IsAnnualFiscalYearConsistentWithPeriodEnd` (`:463–469`): год конца или год начала
    соответствует fiscalYear;
  - `IsAnnualCurrentAgainstQuarterlyData` (`:471–531`): если есть более свежий
    квартал (`latestQuarterlyDate > annualEnd + 14 days`) — annual fallback запрещён;
    также fiscal identity кварталов не должны быть из более позднего fiscal year, чем
    покрывает annual;
  - значение annual группы: `GetAnnualValue` (`:533–556`): если одна запись — selector;
    если несколько — все fiscalYear должны быть заданы, валидны и одинаковы, значения
    должны быть согласованными.

`FinanceApp.API/Services/TtmCurrencyGuard.cs`:

- вызывает `TtmCalculator.CalculateWithSelection(periods, selector, asOfUtc)`;
- если `selection.Value` == null — возвращает `RejectionReason.None` (нет расчёта —
  нет валютного отклонения) (`:43–52`);
- иначе нормализует `requiredCurrency`; если `null` →
  `RequiredCurrencyUnknown` (`:54–62`);
- если `SelectedPeriods` пуст → `SelectedPeriodsMissing`;
- каждый выбранный период (включая **все дубликаты** выбранных квартальных групп)
  должен иметь известную нормализованную валюту, строго равную `requiredCurrency`
  (`StringComparison.Ordinal`; `GBp`/`GBX`/`GBP` различны) (`:73–90`);
- любое неизвестное/несовпадающее значение → `Value = null`, `IsRejected = true`,
  причина `PeriodCurrencyMismatch` (если есть несовпадения) или `PeriodCurrencyUnknown`.
- Конвертация валют не выполняется никогда.

### 2.7. Как считается TTM в `ParseFundamentals`

`YahooFundamentalsService.cs:477–503`:

```csharp
var revenueTtmResult = CalculateIncomeTtm(legacyPeriods, x => x.Revenue, ...);
var netIncomeTtmResult = CalculateIncomeTtm(legacyPeriods, x => x.NetIncome, ...);
var ebitdaTtmResult = CalculateIncomeTtm(legacyPeriods, x => x.Ebitda, ...);
var operatingIncomeTtmResult = CalculateIncomeTtm(legacyPeriods, x => x.OperatingIncome, ...);
```

`CalculateIncomeTtm` (`:983–1008`):

- вызывает `TtmCurrencyGuard.Calculate(periods, selector, financialCurrency, fetchedAtUtc)`
  (`asOfUtc = fetchedAtUtc`, то есть будущие периоды отсекаются);
- если `!IsRejected`:
  - `Value.HasValue` → `(Value, Present)`;
  - иначе → `(null, UnavailableInsufficientPeriods)`;
- если `IsRejected` → warning и `(null, RejectedCurrencyConflict)`.

Состояния записываются в `fieldStates`:
- `NetIncomeTtm` — строка 490;
- `OperatingIncomeTtm` — строка 491;
- `RevenueTtm` / `EbitdaTtm` — позже через `CombineTtmFieldState` с fallback из
  `financialData` (`:578–589`). Для OI fallback из `financialData` нет.

FCF TTM (`CalculateFreeCashFlowTtm`, `:1010–1044`) уже считается по `periods`, но
предварительно фильтруется `Where(HasCashFlowIndicator)` (`:1016–1018`), чтобы
balance-only периоды не мешали. Это готовая архитектурная модель для OI: **считать TTM
по специально отфильтрованному набору периодов, а не по всем `periods`**.

### 2.8. Сохранение Snapshot: `FundamentalsService.UpsertSnapshotAsync`

`FinanceApp.API/Services/FundamentalsService.cs`.

#### Валюта Snapshot и контекст

- `existing` при отсутствии split-валют материализует legacy `Currency` в
  `QuoteCurrency` и `FinancialCurrency` (`:293–318`).
- `providerQuoteCurrency`/`providerFinancialCurrency` определяются с учётом split или
  legacy `Currency` (`:323–330`).
- `resolvedQuoteCurrency`/`resolvedFinancialCurrency` — provider, иначе старое значение
  (`:332–333`).
- `financialContextChanged` (`:365–375`):
  - если provider передал `FinancialCurrency`:
    - старое было `null`, а у existing есть хотя бы один финансовый показатель
      (`HasAnyFinancialMetric`, `:715–724`) → `true`;
    - старое известно и отличается → `true`;
  - иначе `false`.
- `quoteContextChanged` аналогично для `MarketCap`/`EnterpriseValue`.

#### `ResolveMergedValue` для полей Snapshot

`:376–408`:

```csharp
state = ResolveFieldUpdateState(updateMetadata, field, providerValue,
                                requiresFinancialCurrencyTrust && providerFinancialCurrency is null);
if (state == RejectedCurrencyConflict) return null;
if (state == Present && providerValue.HasValue &&
    (!requiresFinancialCurrencyTrust || providerFinancialCurrency is not null))
    return providerValue.Value;
var contextChanged = field switch
{
    MarketCap or EnterpriseValue => quoteContextChanged,
    PeRatio/ForwardPeRatio/PbRatio/DividendYield => false,
    _ => financialContextChanged
};
return contextChanged ? null : existingValue;
```

`ResolveFieldUpdateState` (`:689–713`):

- если есть `updateMetadata` — возвращает состояние оттуда;
- без metadata: `providerValue == null` → `Absent`; иначе если
  `suppressUnverifiedFinancialValue` → `UnavailableInsufficientPeriods`; иначе
  `Present`.

Для `OperatingIncomeTtm` (`:445–449`) используется
`requiresFinancialCurrencyTrust: true`.

Итоговые правила для OI TTM:

| Состояние metadata | provider value | providerFinancialCurrency | Результат для existing.OperatingIncomeTtm |
|---|---|---|---|
| `Present` | есть | известна | заменяется значением provider |
| `Present` | есть | `null` | не заменяется; далее `financialContextChanged ? null : existing` |
| `RejectedCurrencyConflict` | любой | любой | `null` (очистка) |
| `UnavailableInsufficientPeriods` | обычно `null` | любой | `financialContextChanged ? null : existing` |
| `Absent` | `null` | любой | `financialContextChanged ? null : existing` |

То есть:
- отсутствие/недостаток периодов — **сохраняет** старое значение (null-preserving);
- валютный конфликт — **очищает** поле;
- смена/появление `FinancialCurrency` при наличии старых финансовых метрик — очищает
  все финансовые метрики, если только provider не дал новое `Present`-значение.

#### Обновление периодов в БД

`MergePeriods` (`:529–584`) и `MergePeriod` (`:586–667`):

- ключ периода — `(PeriodType, PeriodEndDate.Date)` (`:536`, `:553`);
- при наличии дубликатов existing по ключу обновляются **все** строки, без удаления,
  с warning (`:556–569`);
- для новых периодов при `advanceFetchedAt == false` ставится
  `IncompleteMetadataTimestamp = UnixEpoch` (`:44–46`, `:574–579`);
- `MergePeriod`:
  - нормализация `existing.ReportedCurrency` (`:594–596`);
  - merge разрешён только если **обе** валюты (`existing` и `provider`) известны и равны
    (`:598–614`); иначе warning и ранний `return` — существующие значения сохраняются;
  - при разрешённом merge:
    - `OperatingIncome = provider.OperatingIncome ?? existing.OperatingIncome`
      (`:622`) — null-preserving уже есть;
    - `Revenue`, `NetIncome`, `Ebitda`, `EpsReported`, `EpsEstimate` — также
      null-preserving (`:621–626`);
    - balance-поля заменяются при наличии provider со сравнением и логом конфликтов
      (`:628–645`);
    - OCF/CapEx null-preserving; `FreeCashFlow` пересчитывается авторитетно, если у
      provider есть cash flow индикатор (`:647–655`);
    - `Source`, `AsOfDate`, `FetchedAtUtc` обновляются по правилам (`:657–666`).

Важно: `FundamentalsService` **не пересчитывает TTM из сохранённых в БД периодов**.
TTM приходит уже готовым из `YahooFundamentalsService` в `providerSnapshot`. Поэтому:
- при наличии валидного provider-TTM он сохраняется;
- если новый ответ не даёт TTM, старое значение в Snapshot сохраняется
  (`UnavailableInsufficientPeriods`) или очищается (`RejectedCurrencyConflict` /
  смена валюты);
- старые периоды из БД не «дособирают» четыре квартала для нового TTM.

### 2.9. Полнота Snapshot

`FinanceApp.API/Services/FundamentalsCompleteness.cs`:

- `YahooFundamentalsModuleReport.IsComplete` требует
  `HasValuationMetrics && HasFinancialData && HasIncomeStatementData && HasBalanceSheetData`
  (`:39–43`);
- `AssessFundamentalsModules` (`YahooFundamentalsService.cs:1704–1821`):
  - `HasIncomeStatementData` — только legacy `incomeStatementHistory` /
    `incomeStatementHistoryQuarterly` (`:1793–1795`);
  - `HasBalanceSheetData` — legacy ИЛИ `timeseriesResult.HasBalanceSheetData` (`:1796–1801`);
  - `HasCashFlowData` — legacy ИЛИ `timeseriesResult.HasCashFlowData` (`:1802–1807`);
  - income Timeseries в отчётности модулей сейчас отсутствует.
- `FundamentalsCompleteness.IsComplete` / `HasIncomeStatementData` (snapshot structural):
  - `HasIncomeStatementData` проверяет `Revenue`, `OperatingIncome`, `NetIncome`,
    `Ebitda` в `snapshot.Periods` (`:85–90`).

---

## 3. Целевой поток данных и минимальный план изменений

### 3.1. Целевой поток

```
quoteSummary legacy
  -> legacyPeriods (income + balance + cash, как сейчас)
Timeseries response
  -> YahooFundamentalsTimeseriesParser.Parse
     -> YahooBalanceSheetPeriod (+ OperatingIncome, единая ReportedCurrency периода)
  -> timeseriesPeriods (balance + cash + income)
        |
        v
MergeTimeseriesPeriods(legacyPeriods, timeseriesPeriods)
  - существующие поля balance/cash/FCF: без изменения поведения
  - новое: OperatingIncome переносится в:
       * существующий legacy-период с тем же ключом и той же известной валютой;
       * новый FinancialPeriod, если ключа не было (в т.ч. OI-only период)
  - при отсутствии OI у provider: existing legacy OI сохраняется (null-preserving)
        |
        v
mergedPeriods
  |
  +--> (как сейчас) Revenue/NetIncome/Ebitda TTM: только legacyPeriods
  +--> (как сейчас) FCF TTM: periods.Where(HasCashFlowIndicator)
  +--> (новое) OI TTM input:
          legacyPeriods (все, уже с подмешанным Timeseries OI на тех же ключах)
        + Timeseries-only периоды, у которых OperatingIncome.HasValue
        (Timeseries-only balance/cash-периоды без OI исключены)
          -> CalculateIncomeTtm(..., x => x.OperatingIncome, ...)
          -> TtmCalculator + TtmCurrencyGuard (без изменений)
        |
        v
providerSnapshot.OperatingIncomeTtm + fieldStates[OperatingIncomeTtm]
        |
        v
FundamentalsService.UpsertSnapshotAsync
  - ResolveMergedValue(OperatingIncomeTtm, requiresFinancialCurrencyTrust: true)
  - MergePeriods -> MergePeriod:
        OperatingIncome = provider ?? existing (уже есть)
        merge только при известной равной валюте (уже есть)
        все дубликаты обновляются (уже есть)
```

### 3.2. Изменение 1 — запрос и парсер Timeseries

**Файл:** `FinanceApp.API/Services/YahooFundamentalsTimeseries.cs`.

1. `RequestedTypesCsv`: добавить
   `annualOperatingIncome,quarterlyOperatingIncome`.
   `trailingOperatingIncome` **не добавлять** (см. раздел 1.4).
2. `TimeseriesField`: добавить `OperatingIncome`.
3. `KnownTypes`: добавить:
   - `"annualOperatingIncome"` → `(PeriodType.Annual, TimeseriesField.OperatingIncome, "12M")`;
   - `"quarterlyOperatingIncome"` → `(PeriodType.Quarterly, TimeseriesField.OperatingIncome, "3M")`.
4. В `YahooBalanceSheetPeriod` добавить `decimal? OperatingIncome` в конец
   позиционного record (или явным свойством). Переименование класса не требуется:
   это внутренняя модель, переименование создаст лишний diff и шум в тестах.
5. В `PeriodAccumulator` добавить отдельную income-категорию:
   - `IncomeCurrency`;
   - `HasIncomeCurrencyConflict`;
   - метод `TrySetIncomeCurrency` (аналогично balance/cash);
   - правило совместимости:
     - внутри income: другая валюта → `HasIncomeCurrencyConflict = true`, OI
       отбрасывается;
     - при наличии balance: если `IncomeCurrency != BalanceCurrency` → OI отбрасывается
       (баланс и период сохраняются), warning;
     - при наличии cash flow без balance: если `IncomeCurrency != CashFlowCurrency` →
       OI отбрасывается (cash flow по своим правилам сохраняется); был ли уже
       `HasCashFlowCurrencyConflict` — OI всё равно можно оценивать относительно
       `IncomeCurrency`, но для простоты и безопасности при cash-conflict без balance
       период всё равно не получит currency от cash; если income валиден, период
       может существовать с income-валютой и только OI (это лучше обсудить как
       пограничный случай; основной рекомендуемый вариант — использовать income
       только если нет конфликта с balance/cash);
     - `BuildValues` возвращает `OperatingIncome` только если нет income-конфликта и
       валюта income совместима с итоговой валютой периода;
     - если период содержит только income-поля, его `Currency` = `IncomeCurrency`;
     - если есть balance/cash — итоговая `Currency` остаётся как сейчас
       (`BalanceCurrency ?? (HasCashFlowCurrencyConflict ? null : CashFlowCurrency)`),
       income-валютой не подменяется.
   - **Почему отдельная категория обязательна:** иначе конфликт валюты OI с
     balance-полями приведёт к `HasBalanceCurrencyConflict` и отбросит весь период,
     включая `TotalAssets`/`TotalLiabilities`/`TotalDebt`. Это регрессия для уже
     работающих полей.
6. Условие включения периода в `Periods` (`:392–400`) расширить проверкой
   `OperatingIncome.HasValue`. При этом:
   - `HasBalanceSheetData` и `HasCashFlowData` **не менять** (они проверяют только свои
     поля) — иначе OI-only период ошибочно посчитается balance/cash data и изменит
     существующие тесты/полноту;
   - `BalanceSheetStatus`/`CashFlowStatus` не менять; при желании добавить
     диагностический `OperatingIncomeStatus` (или `IncomeStatus`) в результат и
     `YahooFundamentalsModuleReport.Modules` как `"incomeStatementTimeseries"`, но
     **не** использовать его в `IsComplete` в рамках минимального изменения.
7. `HasMeaningfulPeriodData` в `YahooFundamentalsService` уже учитывает
   `OperatingIncome` — менять не нужно.

### 3.3. Изменение 2 — `MergeTimeseriesPeriods`

**Файл:** `FinanceApp.API/Services/YahooFundamentalsService.cs`, метод
`MergeTimeseriesPeriods` (`:764–892`).

1. Фильтр `providerPeriods` (`:770–778`) дополнить `x.OperatingIncome.HasValue`.
   Это позволяет:
   - создавать OI-only периоды из Timeseries;
   - обрабатывать период, в котором есть только OI.
2. При создании нового `FinancialPeriod` (`:806–820`) добавить
   `OperatingIncome = providerPeriod.OperatingIncome`.
3. При совпадении ключа с существующим legacy-периодом (`:824–885`):
   - правила валюты оставить **без изменений**: если existingCurrency известна и не
     равна providerCurrency — пропускать весь provider-период; если existingCurrency
     unknown и есть meaningful-данные — не переразмечать и пропускать provider;
   - после balance/cash применить OI null-preservingly:
     ```csharp
     if (providerPeriod.OperatingIncome.HasValue)
     {
         if (existing.OperatingIncome.HasValue &&
             existing.OperatingIncome.Value != providerPeriod.OperatingIncome.Value)
         {
             // warning: provider value replaces legacy value
         }
         existing.OperatingIncome = providerPeriod.OperatingIncome.Value;
     }
     ```
   - если provider OI отсутствует — `existing.OperatingIncome` не трогать
     (сценарий 8).
4. Убедиться, что `ApplyCashFlowValues` и FCF-семантика не меняются: наличие OI в
   провайдере не должно делать `HasCashFlowIndicator == true` и не должно влиять на
   пересчёт `FreeCashFlow`.
5. `periodMap` ключи не меняются; дубликаты внутри Timeseries на одну дату уже
   сворачиваются парсером в один accumulator, поэтому конфликтов ключей нет.

**Альтернатива, которую не рекомендуется:** вливать OI в `MergeTimeseriesPeriods`
через отдельный проход/словарь. Это усложнит код без пользы: существующий `periodMap`
уже является местом объединения legacy и Timeseries по ключу периода.

### 3.4. Изменение 3 — изолированный расчёт OI TTM

**Файл:** `FinanceApp.API/Services/YahooFundamentalsService.cs`, метод
`ParseFundamentals` (`:477–491`), возможно новый приватный helper.

Сейчас:

```csharp
var operatingIncomeTtmResult = CalculateIncomeTtm(
    legacyPeriods, x => x.OperatingIncome, financialCurrency, fetchedAtUtc,
    safeSymbol, "OperatingIncomeTtm");
```

Минимальное изменение:

```csharp
var operatingIncomeTtmPeriods = BuildOperatingIncomeTtmPeriods(legacyPeriods, periods);
var operatingIncomeTtmResult = CalculateIncomeTtm(
    operatingIncomeTtmPeriods, x => x.OperatingIncome, financialCurrency, fetchedAtUtc,
    safeSymbol, "OperatingIncomeTtm");
```

Логика `BuildOperatingIncomeTtmPeriods`:

```csharp
// Все legacy-периоды сохраняют текущее поведение: legacy-квартал без OI
// по-прежнему блокирует TTM (консервативно).
// Из Timeseries-only периодов добавляются только те, где реально есть OI.
// Timeseries balance/cash-only периоды не должны влиять на OI TTM.
var legacyKeys = legacyPeriods
    .Where(p => p.PeriodEndDate.HasValue)
    .Select(p => CreatePeriodKey(p.PeriodType, p.PeriodEndDate!.Value.Date))
    .ToHashSet(StringComparer.Ordinal);

return periods
    .Where(p => p.PeriodEndDate.HasValue &&
                (legacyKeys.Contains(CreatePeriodKey(p.PeriodType, p.PeriodEndDate!.Value.Date)) ||
                 p.OperatingIncome.HasValue))
    .ToList();
```

Это сохраняет существующие инварианты:

- `legacyPeriods` уже мутированы `MergeTimeseriesPeriods`: OI из Timeseries на тех же
  ключах подмешан в legacy-объекты, поэтому попадает в набор через `legacyKeys`;
- legacy-период без OI остаётся в наборе и, как раньше, может заблокировать
  квартальную последовательность/выборку;
- новый Timeseries quarterly-период с OI включается и может участвовать в 4 кварталах;
- новый Timeseries quarterly-период без OI (только balance/cash) исключается и не
  ломает существующий TTM;
- Timeseries annual-период с OI включается и может быть использован annual fallback;
  Timeseries annual-период без OI не добавляет лишних annual-групп, но legacy annual
  без OI по-прежнему присутствует как раньше.

Далее `CalculateIncomeTtm` и `TtmCurrencyGuard` **не меняются**. `asOfUtc = fetchedAtUtc`
сохраняет отсечение будущих периодов. `fieldStates[OperatingIncomeTtm]` уже
выставляется из результата (`:491`).

`Revenue`, `NetIncome`, `Ebitda` TTM остаются на `legacyPeriods` без изменений.
`FreeCashFlowTtm` остаётся на `periods.Where(HasCashFlowIndicator)` без изменений.

### 3.5. Изменение 4 — Snapshot и persistence

**Код `FundamentalsService` менять не требуется**, если выполнены изменения 1–3:

- `providerSnapshot.OperatingIncomeTtm` уже заполняется из
  `operatingIncomeTtmResult.Value` (`ParseFundamentals:646`);
- `fieldStates[FundamentalsSnapshotField.OperatingIncomeTtm]` уже выставляется
  (`:491`);
- `UpsertSnapshotAsync` уже обрабатывает `OperatingIncomeTtm` с
  `requiresFinancialCurrencyTrust: true` (`:445–449`);
- `MergePeriod` уже содержит null-preserving строку `existing.OperatingIncome =
  provider.OperatingIncome ?? existing.OperatingIncome` (`:622`);
- `FundamentalsCompleteness`, DTO, контроллер, Blazor и Frontend-референс уже
  поддерживают поля.

Единственное, что стоит проверить при реализации (не меняя поведение без решения):
- добавлять ли warning в `MergePeriod` при конфликте `provider.OperatingIncome` и
  `existing.OperatingIncome` (сейчас логируются только balance-конфликты; для
  наблюдаемости можно добавить, но это не обязательно для функциональности);
- не менять `AssessFundamentalsModules` / `IsComplete` в рамках этой задачи.

### 3.6. Чего категорически нельзя делать в минимальной интеграции

1. Не заменять `legacyPeriods` на `periods` для Revenue/NetIncome/Ebitda/OI TTM.
2. Не передавать в OI TTM все `periods` без фильтра — balance/cash-only кварталы
   сломают существующий TTM.
3. Не добавлять `trailingOperatingIncome` в запрос без отдельного дизайна: парсер не
   поддерживает `TTM`, а смешивание готового trailing OI с расчётным TTM из кварталов
   создаст два конкурирующих источника.
4. Не относить `TimeseriesField.OperatingIncome` к balance-категории валюты.
5. Не ослаблять `TtmCurrencyGuard`, не конвертировать валюты, не подставлять
   `QuoteCurrency` вместо `FinancialCurrency`.
6. Не переразмечать период с unknown currency известной валютой Timeseries.
7. Не менять EF-модели, миграции, DTO, FCF-логику, порядок выбора 4 кварталов,
   fiscal identity и annual fallback.
8. Не менять существующие тестовые фикстуры так, чтобы они теряли регрессионный смысл;
   новые сценарии лучше добавлять отдельными synthetic payload/фикстурами.

---

## 4. Валютная безопасность: сценарии 1–8+

Ниже — ожидаемое поведение после минимальной интеграции. Во всех случаях
`FinancialCurrency` — валюта финансовой отчётности; `QuoteCurrency` в расчёте TTM
не участвует.

### Сценарий 1. Валюта OI известна и совпадает с `FinancialCurrency`

**Пример:** AAPL/MSFT/STX/KO: `financialData.financialCurrency = USD`, Timeseries
`currencyCode = USD`, legacy периоды `USD`.

**Поведение:**
- парсер принимает `annualOperatingIncome`/`quarterlyOperatingIncome`;
- `MergeTimeseriesPeriods` переносит OI в существующие legacy-периоды с тем же ключом
  (та же валюта) или создаёт новые периоды с `ReportedCurrency = USD`;
- `BuildOperatingIncomeTtmPeriods` включает legacy + Timeseries-only OI периоды;
- `TtmCurrencyGuard` проверяет все выбранные периоды: все `USD` = `FinancialCurrency`
  → TTM рассчитывается;
- metadata `OperatingIncomeTtm = Present`;
- Snapshot сохраняет значение; `FinancialCurrency = USD`, `QuoteCurrency = USD`;
- warning о конфликте валют не пишется.

**Тест:** 4 согласованных квартала OI только в Timeseries (при legacy без OI) либо
Timeseries заполняет legacy-периоды; ожидаемый `OperatingIncomeTtm` = сумма 4 кварталов,
`Present`.

### Сценарий 2. Значение без явной валюты, но `FinancialCurrency` достоверно определена из периодов

Здесь нужно различать два подслучая.

**2a. Legacy/financialData-значение без собственной валюты, `FinancialCurrency` выведена
из периодов.** Это уже реализовано:
- `ResolveFinancialCurrencyFromPeriods` (`YahooFundamentalsService.cs:1046–1082`)
  требует, чтобы все monetary-периоды имели известную одинаковую валюту;
- `IsFinancialDataCurrencyCompatible` (`:687–705`) разрешает `financialData`-значения
  без `financialData.financialCurrency`, если `FinancialCurrency` выведена однозначно;
- для OI это означает: если legacy OI есть в периодах с известной валютой, а
  `financialData.financialCurrency` отсутствует, но все периоды `EUR`, то
  `FinancialCurrency = EUR` и legacy OI TTM может посчитаться.

**2b. Timeseries-запись OI без `currencyCode`.** Текущий парсер **строго отклоняет**
такую запись (`TryReadCurrency`, `:697–714`): пишет warning и не создаёт/не добавляет
значение; даже если legacy-периоды позже однозначно дадут `FinancialCurrency = EUR`,
Timeseries OI не будет принят и период не будет переразмечен.

**Рекомендация:** сохранить строгое поведение 2b в первой итерации.
Причины:
- у Yahoo Timeseries все проверенные точки имели `currencyCode` (см. предыдущее
  исследование), так что это защита от аномалии;
- `MergePeriod`/`MergeTimeseriesPeriods` уже следуют принципу «unknown currency never
  proves compatibility» и «known value is never relabeled»;
- иначе пришлось бы либо подставлять валюту в период без валюты (нарушение
  инварианта), либо хранить OI без валюты и получать `PeriodCurrencyUnknown` в
  `TtmCurrencyGuard` (то есть всё равно не считать TTM, но с риском загрязнения
  периода).

Если продукт потребует принимать такие записи, это отдельное решение с явным
расширением контракта (например, `IncomeCurrency` с контекстной проверкой против
однозначно выведенной `FinancialCurrency`), но не минимальная интеграция.

**Ожидаемый итог 2b:** Timeseries OI проигнорирован; legacy OI (если есть) работает;
при отсутствии legacy OI metadata OI TTM будет `UnavailableInsufficientPeriods` (если
расчёт не дошёл до валютного guard) или `RejectedCurrencyConflict` (если выбранные
периоды имеют unknown currency/required currency unknown).

### Сценарий 3. Валюта OI отличается от валюты существующих периодов

**3a. Тот же ключ `(PeriodType, PeriodEndDate)`, что и legacy-период с другой валютой.**
- `MergeTimeseriesPeriods`: `existingCurrency != providerCurrency` → весь
  provider-период пропускается, warning `currency conflict`, существующий legacy-период
  и его поля (включая OI, если был) сохраняются.
- Timeseries OI не попадает в `FinancialPeriod`.
- Если legacy OI есть — TTM считается по legacy OI (при совпадении его валюты с
  `FinancialCurrency`); если нет — `UnavailableInsufficientPeriods` и Snapshot
  сохраняет старое значение.

**3b. Новый ключ (дата есть только в Timeseries) с валютой, отличной от существующих
периодов / `FinancialCurrency`.**
- `MergeTimeseriesPeriods` создаёт новый `FinancialPeriod` с
  `ReportedCurrency = providerCurrency` (например, `EUR` при `FinancialCurrency = USD`);
- период попадает в `periods` и в OI TTM input (так как OI есть);
- если этот период оказывается среди **выбранных** 4 кварталов (или выбранного annual
  fallback) → `TtmCurrencyGuard` возвращает `PeriodCurrencyMismatch` →
  `CalculateIncomeTtm` возвращает `(null, RejectedCurrencyConflict)`;
- при сохранении Snapshot `RejectedCurrencyConflict` **очищает** существующий
  `OperatingIncomeTtm` (см. таблицу раздела 2.8). Это согласовано с существующим
  поведением TTM при валютном конфликте (`FundamentalsServiceSnapshotCurrencyLifecycleTests`
  `Refresh_TtmCurrencyConflict_ClearsRejectedTtmFieldsOnly`);
- если конфликтующий период **не выбран** (например, старше последних 4 кварталов) —
  TTM считается по выбранным валюто-совместимым периодам, старый конфликтный период
  не блокирует (аналогично тесту
  `GetFundamentalsAsync_IncomeTtm_OlderUnselectedPeriodInOtherCurrency_DoesNotBlockTtm`);
- если `financialData.financialCurrency` отсутствует, то смешение валют в `periods`
  даст `ResolveFinancialCurrencyFromPeriods = null` → `TtmCurrencyGuard`
  `RequiredCurrencyUnknown` → `RejectedCurrencyConflict` при наличии TTM-значения;
- если `financialData.financialCurrency` явно задана (например, `USD`), смешение
  периодов не меняет `FinancialCurrency`, но выбранный конфликтующий период всё равно
  отклоняется guard-ом.

**3c. Конфликт валют внутри одного Timeseries-периода.**
- income-конфликт (две записи `quarterlyOperatingIncome` на одну дату с разными
  валютами) → OI отбрасывается, balance/cash периода по возможности сохраняются;
- если OI был единственным значением периода, периода с OI не будет;
- если OI-валюта не совпадает с balance-валютой того же периода → OI отбрасывается,
  balance/cash сохраняются (отдельная income-категория, см. 3.2).

### Сценарий 4. Валюта неизвестна

Возможные источники:
- Timeseries-запись OI без `currencyCode` → запись игнорируется парсером (см. 2b);
- legacy-период с `OperatingIncome`, но `ReportedCurrency = null` (например, income
  statement без `currencyCode`/`reportedCurrency` и без других statement на дату);
- `FinancialCurrency = null` (нет `financialData.financialCurrency` и невозможно
  однозначно вывести из периодов).

**Поведение:**
- legacy-период с unknown currency остаётся в legacy-списке (как раньше);
- если он попадает в выбранные 4 квартала/annual fallback и `FinancialCurrency`
  известна → `TtmCurrencyGuard` `PeriodCurrencyUnknown` → `RejectedCurrencyConflict`
  → Snapshot OI TTM очищается;
- если `FinancialCurrency` null и TTM-значение получилось → `RequiredCurrencyUnknown`
  → `RejectedCurrencyConflict` → очистка;
- если периодов недостаточно и расчёт не дал значения → `UnavailableInsufficientPeriods`
  → Snapshot OI TTM сохраняется (не очищается);
- существующий `MergePeriod` никогда не переразметит unknown existing currency
  известной валютой provider и не сольёт периоды с unknown-валютой.

### Сценарий 5. Валюта котировки отличается от валюты финансовой отчётности (SAP)

**Пример:** SAP: `summaryDetail.currency = USD`, `financialData.financialCurrency = EUR`,
Timeseries OI `currencyCode = EUR`, legacy income/balance `EUR`.

**Поведение:**
- `QuoteCurrency = USD`; `FinancialCurrency = EUR`; `Currency` (legacy display) = `USD`;
- Timeseries OI принимается как `EUR` (совпадает с `FinancialCurrency`);
- OI TTM считается только по периодам `EUR`; `TtmCurrencyGuard` сверяет с
  `FinancialCurrency = EUR`, а не с `QuoteCurrency`;
- `OperatingIncomeTtm` сохраняется в EUR, без конвертации;
- рыночные метрики (`MarketCap`, `EnterpriseValue`, PE/PB и т.д.) остаются в USD и
  не смешиваются с OI;
- если бы Timeseries OI пришёл в USD при `FinancialCurrency = EUR`, сработал бы
  сценарий 3 (конфликт/отклонение), конвертация не выполняется.

**Тест:** synthetic SAP-like payload с 4 кварталами Timeseries OI в EUR и
`summaryDetail.currency = USD`, `financialData.financialCurrency = EUR`; проверить
`OperatingIncomeTtm` и `Periods[].ReportedCurrency == "EUR"`, `QuoteCurrency == "USD"`,
`FinancialCurrency == "EUR"`, отсутствие смешения.

### Сценарий 6. `FinancialCurrency` изменилась между обновлениями

**Пример:** в БД Snapshot с `FinancialCurrency = USD`, `OperatingIncomeTtm = 100`.
Новый ответ: `financialData.financialCurrency = EUR` (или выведена `EUR` из периодов),
новые периоды в EUR, Timeseries OI в EUR.

**Поведение `UpsertSnapshotAsync`:**
- `financialContextChanged = true` (`providerFinancialCurrency != oldEffectiveFinancialCurrency`);
- если новый OI TTM получился (`Present`) и `providerFinancialCurrency = EUR` →
  `OperatingIncomeTtm` заменяется новым значением (EUR);
- если новый OI TTM не получился (`UnavailableInsufficientPeriods`/`Absent`) → старый
  USD `OperatingIncomeTtm` **очищается** (`financialContextChanged => null`);
- если новый OI TTM отклонён (`RejectedCurrencyConflict`) → очищается;
- `MergePeriods`:
  - существующие USD-периоды на тех же датах с provider EUR-периодами не сливаются
    (`MergePeriod` требует равной известной валюты) — старые USD-строки сохраняются,
    warning `currency-conflicting financial period merge`;
  - новые provider-периоды на других датах добавляются с EUR;
  - в БД могут остаться исторические USD-строки рядом с новыми EUR-строками —
    это существующее поведение merge, не удаляющее данные; каждая строка хранит свой
    `ReportedCurrency`, а TTM в Snapshot уже соответствует новой `FinancialCurrency`.
  - если дубликаты existing на ключ имеют разные валюты, каждый матчится независимо;
    обновляются только совпадающие по валюте.
- `FinancialCurrency` обновляется в Snapshot на EUR (`:340–343`).

**Тест:** добавить lifecycle-тест для OI TTM: смена `FinancialCurrency` с новым
Present-значением и без нового значения; проверить очистку старого OI TTM и сохранение
старых периодов с их валютами.

### Сценарий 7. Timeseries содержит OI, legacy не содержит

**Пример:** quoteSummary income statements не имеют `operatingIncome` (или вообще нет
income-модулей, но есть balance/financialData), Timeseries возвращает 4 quarterly OI
(и, возможно, annual OI).

**Поведение:**
- legacy-периоды на те же даты: при совпадении ключа и валюты
  `MergeTimeseriesPeriods` дописывает `OperatingIncome` в существующий
  `FinancialPeriod`;
- если legacy-периодов на эти даты нет — создаются новые периоды с
  `OperatingIncome`, `ReportedCurrency`, `Source`, `AsOfDate`, `FetchedAtUtc`
  (в том числе OI-only периоды);
- `BuildOperatingIncomeTtmPeriods` включает эти периоды;
- если 4 квартала последовательны (fiscal identity нет у Timeseries — значит
  действует календарная проверка ±14 дней; либо annual fallback при наличии annual OI)
  и все валюты совпадают с `FinancialCurrency` → TTM рассчитывается;
- metadata `Present`; Snapshot OI TTM сохраняется;
- `HasMeaningfulFundamentalsData` учитывает `periods.Any(HasMeaningfulPeriodData)` и
  `OperatingIncomeTtm` — пустым ответ не станет;
- `ResolveFinancialCurrencyFromPeriods` при отсутствии `financialData.financialCurrency`
  может вывести валюту из OI-only периодов (если все monetary-периоды имеют одну
  валюту) — это корректно и безопасно;
- полнота модулей: `HasIncomeStatementData` в `YahooFundamentalsModuleReport` остаётся
  legacy-only (см. 1.4/2.9) — если legacy income был, ответ как раньше; если нет,
  `IsComplete` не изменится от одного Timeseries OI (осознанное решение минимальной
  интеграции). `FundamentalsCompleteness.HasIncomeStatementData(snapshot)` при этом
  увидит OI в периодах.

**Тест:** минимальный end-to-end из `ParseFundamentals`/`YahooFundamentalsService` с
4 Timeseries quarterly OI и legacy без OI: проверить периоды и `OperatingIncomeTtm`.
Дополнительно — OI-only период в `periods` и `FundamentalsCompleteness` side effect.

### Сценарий 8. Legacy содержит OI, Timeseries не содержит

**Подслучаи:**
- Timeseries вернул только balance/cash (нет income-типов/пустые массивы);
- Timeseries вернул meta-only по `annualOperatingIncome`/`quarterlyOperatingIncome`
  (как JPM: HTTP 200, `meta`, без значений);
- Timeseries request завершился ошибкой/таймаутом/rate limit (результат `Failure`);
- Timeseries содержит баланс на ту же дату, но `OperatingIncome = null`.

**Поведение:**
- парсер не создаёт OI-значений; для meta-only/пустых массивов это не malformed
  (текущий код `:229–232` пропускает отсутствующий/`null` массив без `MarkMalformed`);
- `MergeTimeseriesPeriods`:
  - для существующего legacy-периода с OI и совпадающей валютой OI не передан →
    `existing.OperatingIncome` остаётся legacy-значением (null-preserving);
  - balance/cash поля при этом могут обновиться как раньше;
  - если Timeseries вообще пуст/ошибка — возвращается `legacyPeriods.ToList()` без
    изменений;
- OI TTM input включает `legacyPeriods` → legacy OI TTM считается как сейчас;
- при сохранении `MergePeriod`: `provider.OperatingIncome == null` → existing OI в БД
  сохраняется; если провайдер передал то же/новое значение — обновится;
- если Timeseries временно недоступен, `FetchedAtUtc`/`IsComplete` ведут себя как
  раньше (см. существующие тесты `FundamentalsServiceCashFlowMergeTests`,
  `YahooFundamentalsTimeseriesTests`).

**Тест:** legacy 4 квартала с OI (как в существующих тестах TTM), Timeseries с
balance/cash без OI (или пустой/ошибочный) → `OperatingIncomeTtm` не меняется,
`Periods[].OperatingIncome` legacy сохранён.

### Сценарий 8+. Legacy и Timeseries оба содержат OI

**8+.1. Значения совпадают:** TTM использует значение (результат тот же), warning не
пишется (сравнение в `MergeTimeseriesPeriods`), metadata `Present`.

**8+.2. Значения различаются, валюта известна и совпадает:** Timeseries-значение
заменяет legacy в `MergeTimeseriesPeriods` с warning (по аналогии с balance/cash
`provider value replaces the legacy value`); legacy-значение не сохраняется в
периоде; TTM считается по Timeseries-значению. В БД `MergePeriod` также заменит
existing OI значением provider (если валюты совпали); при конфликте валют существующий
период не обновится.

**8+.3. Значения различаются, валюта legacy неизвестна или отличается:**
`MergeTimeseriesPeriods` пропускает provider-период целиком; legacy OI сохраняется.

**8+.4. Timeseries содержит annual OI, legacy — quarterly OI (или наоборот):**
- ключи `Annual` и `Quarterly` независимы; annual Timeseries добавит annual-период,
  quarterly legacy останется;
- `TtmCalculator` сначала пробует 4 квартала; если их нет/не хватает — annual
  fallback по самой свежей annual-группе; annual/quarterly не суммируются;
- annual Timeseries с fiscal identity отсутствует (как и у balance Timeseries) —
  `TryResolveAnnualFiscalYear` вернёт `true` без fiscal year, а
  `IsAnnualCurrentAgainstQuarterlyData` при наличии кварталов с известными fiscal
  identity может отклонить annual fallback, если quarterly fiscal identity не
  согласуется/свежее. Это консервативное существующее поведение.

### Дополнительные сценарии (8+)

| Сценарий | Ожидаемое поведение |
|---|---|
| JPM / meta-only income-типы | Нет OI в Timeseries; периоды не создаются; ошибки нет (если нет malformed); OI TTM `null` + `UnavailableInsufficientPeriods` (если расчёта нет) или legacy OI; полнота как раньше |
| Timeseries OI-only период новее legacy balance-периодов | Период добавляется в `periods`; `HasBalanceSheetData`/`HasCashFlowData` не меняются (OI-период не считается balance/cash); OI TTM может использовать этот период, если он входит в 4 квартала; `SelectLatestBalancePeriod` игнорирует его (нет TotalAssets/TotalLiabilities) |
| Timeseries balance/cash-only период новее 4 legacy-кварталов с OI | Период попадает в `periods` (для хранения balance/cash), но **не** в OI TTM input; OI TTM остаётся прежним |
| Смешанные fiscal identity (часть legacy-кварталов имеет `FiscalYear`/`FiscalQuarter`, новый Timeseries-квартал — нет) | `TtmCalculator.ResolveQuarterSequence` вернёт `null` (mixed presence), OI TTM `UnavailableInsufficientPeriods`, старое значение Snapshot сохраняется. Timeseries не выдумывает fiscal identity |
| Дубликаты периодов в БД | Провайдер даёт уникальный период; `MergePeriods` обновляет все existing-дубликаты с тем же ключом и совпадающей валютой, без удаления; периоды с другой валютой пропускаются |
| Дубликаты Timeseries на одну дату | `PeriodAccumulator` сворачивает в один период; одинаковые значения ОК, разные значения одного поля → поле конфликтно (null), период остаётся при наличии других полей |
| Annual fallback Timeseries OI | Работает, если 4 квартала недоступны/неполны, annual end date ≤ `fetchedAtUtc` и не старше 12 месяцев, нет более свежего квартала (в пределах 14 дней), fiscal checks проходят |
| Значение Timeseries OI с `periodType = TTM` | Не поддерживается `KnownTypes` ожиданием `12M`/`3M` — запись отклоняется как malformed (warning), не попадает в период |
| Timeseries OI с timestamp mismatch | Запись игнорируется и помечается malformed для income-категории; balance/cash других типов не страдают |
| Некорректный `reportedValue.raw` у OI | malformed для income-категории; запись не добавляет OI; ошибка не роняет остальной ответ |
| Ошибка/Timeseries HTTP 500/таймаут | Возвращается `Failure` с пустыми периодами; legacy OI и TTM сохраняются; новые OI не появляются |
| Смена `FinancialCurrency` при отсутствии новых OI | Старый OI TTM очищается `financialContextChanged`; старые периоды в БД не удаляются (остаются со своей валютой) |
| Новый `FinancialCurrency` и новый Present OI TTM | OI TTM заменяется новым; старые периоды с другой валютой не перезаписываются |
| `QuoteCurrency != FinancialCurrency` | OI TTM в `FinancialCurrency`; котировочные метрики в `QuoteCurrency`; конвертации нет |
| `GBp`/`GBX`/`GBP` | Нормализация сохраняет регистр `GBp`; guard сравнивает `Ordinal`; разные коды не смешиваются (существующие тесты `CurrencyMergeCases`) |
| Нет `financialData.financialCurrency`, но все периоды одинаковые | `FinancialCurrency` выводится из `periods` (включая OI-периоды Timeseries); OI TTM считается при совпадении всех выбранных валют |
| Нет `financialData.financialCurrency`, периоды в разных валютах/есть unknown | `FinancialCurrency = null`; при наличии TTM-значения guard → `RequiredCurrencyUnknown` → `RejectedCurrencyConflict` и очистка OI TTM; при отсутствии значения → `UnavailableInsufficientPeriods` (сохранение) |

---

## 5. TTM: детальные выводы и ограничения для OI

1. **Выбор четырёх кварталов** — `TtmCalculator.ResolveQuarterSequence`: берутся
   последние 4 квартальные группы по `PeriodEndDate` среди переданных периодов.
   Поэтому фильтрация входного набора критична: нельзя включать Timeseries-only
   balance/cash кварталы без OI, иначе они вытеснят старые OI-кварталы из последних
   четырёх (и дадут `null`).
2. **Legacy-«дырки» сохраняются как блокирующие:** если legacy-квартал без OI входит в
   последние 4, квартальный TTM OI будет `null` (как сейчас). Timeseries может
   заполнить эту дырку, только если для того же ключа есть OI и валюта совпала.
3. **Fiscal identity:** Timeseries-периоды создаются без `FiscalYear`/`FiscalQuarter`
   (`ResolveFiscalIdentity` только из legacy statement). В обычном случае
   (у legacy identity нет) TtmCalculator использует календарную прогрессию с допуском
   14 дней — это работает для 13-недельных/4-4-5 календарей. Если у части legacy-
   кварталов identity есть, а Timeseries добавляет квартал без identity — mixed
   presence → TTM недоступен (`UnavailableInsufficientPeriods`). Не пытаться выводить
   fiscal identity из дат — это прямо запрещено в `ResolveFiscalIdentity`.
4. **Дубликаты:** в провайдерском наборе ключи уникальны (словарь `BuildPeriods` +
   `periodMap`), поэтому дубликаты на уровне `TtmCalculator` возможны только из
   синтетических/legacy-сценариев или БД, но TTM считается по provider snapshot, а не
   по БД. Тем не менее существующие правила `TtmCalculator` для дубликатов (одинаковая
   валидная fiscal identity и согласованное значение) не меняются.
5. **Annual fallback:** Timeseries annual OI участвует в annual fallback наравне с
   legacy annual. Условия: свежесть ≤ 12 месяцев, отсутствие более свежего квартала,
   согласованность fiscal year, отсутствие смешения annual+quarterly. Неполные
   кварталы (меньше 4 или null в одном) не суммируются с annual.
6. **`asOfUtc = fetchedAtUtc`:** будущие периоды (например, timestamp/период в будущем)
   отсекаются `TtmCalculator`; это сохраняется.
7. **TTM не пересчитывается из БД:** `FundamentalsService` не пересчитывает TTM из
   сохранённых периодов. Если новый ответ содержит меньше кварталов, чем уже есть в
   БД, новый provider-TTM будет `UnavailableInsufficientPeriods`, и Snapshot сохранит
   старое значение (null-preserving). Это осознанное существующее поведение; менять
   его в рамках 5.9.1 не рекомендуется.
8. **Выбор периода и `AsOfDate`:** новый OI-only Timeseries период может увеличить
   `CompanyFundamentalsSnapshot.AsOfDate` (через `ResolveAsOfDate(periods, ...)`), если
   его дата больше всех остальных. Это соответствует появлению более свежих данных;
   стоит зафиксировать тестом, если это нежелательно продуктово.

---

## 6. Persistence: матрица состояний и периодов

### 6.1. Snapshot `OperatingIncomeTtm`

| Ситуация | `fieldStates[OperatingIncomeTtm]` | provider OI TTM | `providerFinancialCurrency` | Результат в existing |
|---|---|---|---|---|
| 4 квартала/annual fallback в одной валюте = `FinancialCurrency` | `Present` | значение | не null | значение provider |
| валюты выбранных периодов не совпадают/unknown | `RejectedCurrencyConflict` | null | любой | **null** (очистка) |
| `FinancialCurrency` unknown при найденном значении | `RejectedCurrencyConflict` | null | null | **null** (очистка) |
| недостаточно периодов/OI null | `UnavailableInsufficientPeriods` | null | любой | existing сохраняется (если `financialContextChanged` — null) |
| Timeseries/legacy OI отсутствует, расчёт не дал значения | `UnavailableInsufficientPeriods` | null | любой | existing сохраняется |
| `FinancialCurrency` сменилась, новый TTM Present | `Present` | значение | новая | новое значение |
| `FinancialCurrency` сменилась, новый TTM null/отклонён | `Unavailable`/`Rejected` | null | новая | **null** (очистка по `financialContextChanged`/Rejected) |
| provider без metadata (stub/legacy) и значение есть при `providerFinancialCurrency = null` | `UnavailableInsufficientPeriods` по `ResolveFieldUpdateState` | значение | null | existing сохраняется/чистится по контексту |

### 6.2. Периоды в `MergePeriod`

| existing | provider | Результат |
|---|---|---|
| валюта известна, совпадает с provider | OI есть | `existing.OperatingIncome = provider.OperatingIncome` (замена при отличии) |
| валюта известна, совпадает | OI null | `existing.OperatingIncome` сохраняется (null-preserving) |
| валюта известна, отличается | любой | весь merge пропускается; existing OI и валюта сохраняются |
| валюта unknown | provider известная | merge пропускается; существующие значения и unknown валюта сохраняются |
| валюта unknown | provider unknown | merge пропускается (оба unknown не доказывают совместимость) |
| периода нет | OI есть | новый период добавляется с `ReportedCurrency = providerCurrency` и OI |
| периода нет | OI null, но есть balance/cash | новый период добавляется без OI |
| дубликаты existing по ключу | OI есть (валюта совпадает) | обновляются все строки-дубликаты, без удаления; warning о дубликатах |
| `advanceFetchedAt == false` | новый период | `FetchedAtUtc = IncompleteMetadataTimestamp`; значения OI сохраняются, но снимок остаётся Stale |

---

## 7. План тестирования

### 7.1. Существующие тесты, которые обязаны остаться зелёными

- `YahooFundamentalsTimeseriesTests`:
  - `Parser_RealFixture_ProducesAnnualAndQuarterlyBalanceSheetPeriods`
  - `Parser_AaplFixture_PreservesExponentValueAndExactAsOfDateWithoutFiscalIdentity`
  - `Parser_IsOrderIndependent_HandlesUnknownTypesExponentAndRejectsInvalidEntries`
  - `Parser_ConflictingCurrenciesInOnePeriod_RejectsPeriodAndLogs`
  - `Parser_ConflictingValuesForSameFieldAndPeriod_RejectsOnlyThatField`
  - `GetFundamentalsAsync_TimeseriesFixture_MergesByPeriodKeyAndDoesNotChangeTtm`
  - `GetFundamentalsAsync_NewerBalanceOnlyQuarter_DoesNotNullOrChangeTtmOrFcf`
  - `GetFundamentalsAsync_SapFixture_UsesReportedCurrencyAndKeepsSnapshotCurrencyAndDebtSemantics`
  - `GetFundamentalsAsync_JpmFixture_IsCompleteUnderExistingBalanceSheetCriterion`
  - `GetFundamentalsAsync_StoredCurrencyConflict_PreservesExistingPeriodAndCurrency`
  - `GetFundamentalsAsync_MissingQuoteCurrency_InfersFinancialCurrencyFromPeriods`
  - `GetFundamentalsAsync_TimeseriesFailure/...` — сохранение legacy.
- `YahooFundamentalsCurrencySplitTests`:
  - все тесты `IncomeTtm_*`, `UpdateMetadata_*` (в частности
    `GetFundamentalsAsync_UpdateMetadata_ReportsUnavailableForTooFewIncomePeriods`,
    `...ReportsPresentAbsentAndUnavailableFields`),
  - `GetFundamentalsAsync_NoFinancialDataCurrency_DerivedFinancialCurrency_AcceptsCompatibleMonetaryValues`,
  - тесты конфликтов legacy/Timeseries валют и SAP-валюты.
- `YahooFundamentalsCashFlowIntegrationTests.GetFundamentalsAsync_CashFlowOnlyPeriods_DoNotChangeIncomeTtm`.
- `FundamentalsServicePeriodCurrencyMergeTests` (все `CurrencyMergeCases`, нормализация
  новых периодов).
- `FundamentalsServiceSnapshotCurrencyLifecycleTests` (все lifecycle-сценарии, включая
  очистку при смене валюты и `RejectedCurrencyConflict`).
- `FundamentalsServiceCashFlowMergeTests` (null-preserving/FCF/повторный refresh).
- `TtmCalculatorTests` — без изменений логики TTM.

### 7.2. Новые тесты (рекомендуемый минимальный набор)

**Парсер / запрос:**
1. URL/`RequestedTypesCsv` содержит `annualOperatingIncome` и
   `quarterlyOperatingIncome` и не содержит `trailingOperatingIncome`.
2. Парсинг synthetic Timeseries: annual/quarterly OI с `asOfDate`, `periodType`,
   `reportedValue.raw`, `currencyCode` → правильные `PeriodType`, дата, значение,
   валюта; `timestamp` совпадает.
3. Отклонение OI при: отсутствии `currencyCode`, неверном `periodType` (`TTM` для
   annual/quarterly), timestamp mismatch, нечисловом `raw`; при этом баланс/cash в том
   же ответе не теряются.
4. Конфликт валют: OI-валюта отличается от balance-валюты → OI отбрасывается,
   balance сохраняется; income self-conflict → только OI null; balance conflict
   по-прежнему отбрасывает период.
5. Конфликт значений OI на одну дату → OI null, balance/cash периода сохраняются;
   одинаковые значения — без конфликта.
6. OI-only период создаётся и не влияет на `HasBalanceSheetData`/`HasCashFlowData`/
   `BalanceSheetStatus`/`CashFlowStatus` (если добавлен отдельный
   `OperatingIncomeStatus` — проверить его отдельно).

**Yahoo end-to-end (сценарии 1–8):**
7. Сценарий 1: Timeseries OI совпадает с `FinancialCurrency` → 4 квартала
   рассчитывают `OperatingIncomeTtm`; `fieldState = Present`.
8. Сценарий 2: legacy/financialData без `financialData.financialCurrency`, но
   однозначная `FinancialCurrency` из периодов; отдельный тест: Timeseries OI без
   `currencyCode` игнорируется, legacy OI не ломается.
9. Сценарий 3: same-date конфликт валютрованного OI (существующий период сохранён,
   OI не применён); new-date конфликт в выбранных 4 кварталах →
   `RejectedCurrencyConflict`; конфликт в старом невыбранном периоде не блокирует TTM.
10. Сценарий 4: unknown currency / unknown `FinancialCurrency` → `PeriodCurrencyUnknown`
    / `RequiredCurrencyUnknown`, состояния `RejectedCurrencyConflict` при найденном
    значении; недостаток периодов → `UnavailableInsufficientPeriods`.
11. Сценарий 5: SAP-like quote USD / financial EUR / Timeseries OI EUR → TTM в EUR,
    `QuoteCurrency = USD`, `FinancialCurrency = EUR`, без конвертации.
12. Сценарий 6: persistence lifecycle для OI TTM при смене `FinancialCurrency`
    (Present replacement, отсутствие нового значения → очистка).
13. Сценарий 7: legacy без OI + Timeseries 4 quarterly OI → OI TTM рассчитывается;
    проверить, что периоды созданы/заполнены, `OperatingIncome` записан, metadata
    `Present`.
14. Сценарий 8: legacy с OI + Timeseries без OI (включая meta-only JPM-подобный,
    ошибку загрузки, balance-only новый квартал) → legacy OI и TTM сохранены.
15. Сценарий 8+: оба источника с разными значениями одной валюты → Timeseries
    заменяет legacy с warning; разные валюты → merge пропущен, legacy сохранён.
16. Annual fallback из Timeseries annual OI; mixed fiscal identity → TTM недоступен;
    дубликаты/повторный refresh не создают дубликатов периодов.
17. JPM meta-only payload: нет ошибки, нет OI-периодов, legacy/полнота не меняются.
18. Persistence: `UpsertSnapshotAsync` с `OperatingIncomeTtm` и всеми состояниями
    metadata (Present/Rejected/Unavailable/Absent) + `financialContextChanged`;
    `MergePeriods` с дубликатами existing и разными валютами; null-preserving OI.

---

## 8. Риски и открытые вопросы

1. **Оборванное ТЗ:** возможны дополнительные требования к отчёту/сценариям,
   отсутствующие в сообщении; отчёт покрывает пункты 1–8 и разумные производные.
2. **Семантика OI:** Timeseries `operatingIncome` — стандартизированный Yahoo показатель
   (`grossProfit - operatingExpense`), не `totalOperatingIncomeAsReported` и не `EBIT`.
   В отчёте/логах это стоит явно документировать; переименование/подмена смысла
   недопустимы.
3. **`trailingOperatingIncome`:** сознательно не используется; если бизнесу нужен
   именно Yahoo trailing OI, это отдельная задача с решением, какой источник
   приоритетен и как избежать расхождения с `TtmCalculator`.
4. **`UnavailableInsufficientPeriods` сохраняет старое значение OI TTM.** Если
   провайдер начнёт стабильно не отдавать OI для тикера, ранее сохранённое значение
   может оставаться до смены валюты/отклонения. Это общее существующее поведение
   null-preserving; менять его без продуктового решения не рекомендуется.
5. **Смешанные fiscal identity:** Timeseries не поставляет identity, поэтому при
   наличии identity у части legacy-кварталов TTM OI может стать недоступен
   (`UnavailableInsufficientPeriods`, сохранение старого значения). Не выводить identity
   из дат.
6. **Смена `FinancialCurrency` оставляет старые периоды в БД** с прежней валютой
   (merge не удаляет и не переразмечает). Это существующее поведение; UI показывает
   `ReportedCurrency` у периода. Полная очистка/архивация старых периодов — отдельное
   решение.
7. **Расхождение structural completeness:** `FundamentalsCompleteness.HasIncomeStatementData`
   уже учитывает `OperatingIncome` в периодах, поэтому после сохранения Timeseries OI
   структурная полнота сохранённого снимка может измениться, даже если module report
   `IsComplete` остаётся legacy-only. Нужно решить отдельно, считать ли Timeseries OI
   полноценным income-модулем для `IsComplete`; в минимальной задаче — не менять.
8. **`AsOfDate`:** OI-only период может стать самым свежим периодом и сдвинуть
   `AsOfDate` снимка. Ожидаемо, но стоит покрыть тестом.
9. **Конфликт значений OI provider vs legacy** заменяет legacy значением Timeseries
   (аналогично balance/cash). Если политика должна быть «legacy приоритетнее», это
   нужно оговорить; по текущему коду Timeseries является авторитетным источником для
   поддерживаемых полей.
10. **Именование внутренних типов:** `YahooBalanceSheetPeriod`/`TimeseriesResult`
    станут содержать income-поле; переименование в `YahooFundamentalsTimeseriesPeriod`
    желательно в будущем, но в минимальном изменении не требуется и увеличит diff.

---

## 9. Итоговый чек-лист реализации (для следующего этапа)

- [ ] `RequestedTypesCsv`: `annualOperatingIncome,quarterlyOperatingIncome` (без trailing).
- [ ] `KnownTypes`: два типа с `12M`/`3M`.
- [ ] `TimeseriesField.OperatingIncome` + `YahooBalanceSheetPeriod.OperatingIncome`.
- [ ] Отдельная income-валютная категория в `PeriodAccumulator`; конфликты income не
      уничтожают balance/cash; income-конфликт сбрасывает только OI.
- [ ] OI-only периоды включаются в `Periods`; `HasBalanceSheetData`/`HasCashFlowData`
      не меняются.
- [ ] `MergeTimeseriesPeriods`: фильтр + создание периода + null-preserving применение
      OI к существующему периоду с теми же валютными правилами; FCF/balance/cash без
      изменений.
- [ ] `BuildOperatingIncomeTtmPeriods`: legacyPeriods + Timeseries-only периоды с OI;
      balance/cash-only кварталы исключены.
- [ ] `CalculateIncomeTtm` для OI вызывается на новом наборе; `fieldStates` и
      `OperatingIncomeTtm` уже пробрасываются.
- [ ] `FundamentalsService.UpsertSnapshotAsync/MergePeriod` не требуют кодовых
      изменений; проверить сценарии metadata/смены валюты/дубликатов.
- [ ] Тесты 1–8 и регрессии из раздела 7 зелёные.
- [ ] Никаких EF-миграций/изменений DTO/БД; код `TtmCalculator`/`TtmCurrencyGuard` не
      ослабляется.
