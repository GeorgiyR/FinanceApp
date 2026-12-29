# Задание №5.6 — реализация исправлений AUD-5.4-01, AUD-5.4-02, AUD-5.4-03

## 1. Executive Summary

Выполнены три High-исправления по результатам аудита №5.5 в локальной рабочей копии без коммита, push, деплоя, миграций, изменения EF-модели/схемы БД, DTO, UI или production-конфигурации.

- **AUD-5.4-01**: `YahooFundamentalsService` больше не принимает `financialData`-показатели при известном конфликте валют; при отсутствии `financialData.financialCurrency` значения принимаются только тогда, когда `FinancialCurrency` надёжно выведена из монетарных периодов. `QuoteCurrency` никогда не используется как `FinancialCurrency`, FX-конвертация не выполняется.
- **AUD-5.4-02**: слияние финансового периода в `FundamentalsService` разрешено только при совпадении нормализованных валют обеих сторон; неизвестная валюта не считается доказанным совпадением, `GBP`/`GBp`/`GBX` различаются, известная валюта не перезаписывается неизвестной или конфликтующей.
- **AUD-5.4-03**: жизненный цикл `QuoteCurrency`/`FinancialCurrency` в `UpsertSnapshotAsync` обновляет валюту при новом надёжном значении, сохраняет известную старую валюту при отсутствии новой, очищает только действительно несовместимые старые числовые значения при смене валютного контекста и различает отсутствие поля, валидное значение, отклонение из-за конфликта валют и невозможность расчёта из-за недостатка периодов.

Добавлены/обновлены автоматические тесты. Полный прогон `FinanceApp.Core.Tests`: **1492 passed / 118 failed / 1610 total**; набор из 118 падений полностью совпадает с зафиксированным в HEAD набором `head-fails.csv` (108 SQLite syntax errors, 7 `YahooQuoteServiceTests`, 1 `FinanzenNetQuoteServiceTests`, 1 `OrderEventOutboxDispatcherTests`, 1 `StocksControllerTests`). Сборки `FinanceApp.API` и `FinanceApp.Blazor` завершились успешно (0 ошибок, 0 предупреждений). Процессы остановлены, порты `5000`, `5057`, `7005` свободны.

## 2. Проверенные исходные коммиты

- Рабочий HEAD: `102bdef386936300add59b0891f2730814949ed9` — коммит `5.5` (`DeepSeek_Task_05_5_Audit.md`).
- Предшествующий базовый коммит этапа №5.4: `fb965502f510e9c34a3064fe671e7119dbf450f1` — `5.4`.
- Ветка: `main`.
- Изменения оставлены незакоммиченными; существовавшие до начала работы untracked-артефакты не удалялись.

## 3. AUD-5.4-01 — реализация и тесты

### Реализация

Файл: `FinanceApp.API/Services/YahooFundamentalsService.cs`.

1. Метод `IsFinancialDataCurrencyCompatible(string? financialDataCurrency, string? financialCurrency)`:
   - нормализует обе валюты через `CurrencyCodeNormalizer.Normalize`;
   - если нормализованная `FinancialCurrency` отсутствует — совместимость не доказана (`false`), включая случай, когда обе валюты отсутствуют;
   - если `financialData.financialCurrency` явно присутствует — требуется точное `StringComparison.Ordinal` совпадение с `FinancialCurrency` (известное расхождение отклоняется);
   - если `financialData.financialCurrency` отсутствует/пуст, значения принимаются только потому, что `FinancialCurrency` была получена `ResolveFinancialCurrencyFromPeriods` из монетарных периодов, то есть однозначно подтверждена ими; `QuoteCurrency` для этого не используется;
   - `GBp`, `GBP` и `GBX` остаются разными кодами (нормализатор не преобразует pence-коды в фунты), FX не применяется.

2. `ParseFundamentals` применяет проверку к `totalDebt`, `totalCash` и fallback-значениям `financialData` для TTM (`totalRevenue`, `ebitda`, `freecashflow`). При несовместимости эти значения не попадают в снимок и метрики не смешиваются с другой валютой.

3. В результат парсера добавлена внутренняя метада состояния полей `FundamentalsSnapshotUpdateMetadata`:
   - `Present` — значение получено и допустимо;
   - `Absent` — поле отсутствовало в ответе;
   - `RejectedCurrencyConflict` — значение отвергнуто из-за конфликта валют;
   - `UnavailableInsufficientPeriods` — расчёт невозможен из-за недостатка периодов/валютного контекста.

   Для TTM-метрик состояние объединяется через `CombineTtmFieldState`; для остальных полей используется `ToPresenceState`/явное состояние. Это позволяет слою сохранения отличить обычный partial-ответ от авторитетного отклонения.

### Почему безопаснее

Устранён неявный путь, при котором `financialData` с другой валютой мог попасть в снимок под валютой отчётов или котировки. Явное известное расхождение всегда отклоняется; отсутствие валюты модуля не трактуется как доказательство совместимости само по себе — требуется независимо выведенная `FinancialCurrency`. `QuoteCurrency` не подменяет валюту финансовых данных.

### Тесты

- `FinanceApp.Core.Tests/YahooFundamentalsCurrencySplitTests.cs`:
  - `GetFundamentalsAsync_NoFinancialDataCurrency_DerivedFinancialCurrency_AcceptsCompatibleMonetaryValues`
  - `GetFundamentalsAsync_UpdateMetadata_ReportsPresentAbsentAndUnavailableFields`
  - `GetFundamentalsAsync_UpdateMetadata_ReportsCurrencyConflictRejections`
  - `GetFundamentalsAsync_UpdateMetadata_ReportsUnavailableForUncurrenciedFinancialDataAndAbsentForMissingModules`
  - `GetFundamentalsAsync_UpdateMetadata_ReportsUnavailableForTooFewIncomePeriods`
  - обновлены ожидания Scenario 4: при однозначно выведенной валюте периодов совместимые `TotalDebt`/`CashAndEquivalents` принимаются.
- `FinanceApp.Core.Tests/YahooFundamentalsServiceTests.cs` — расширена теория `FinancialDataIndicators_AreAppliedOnlyForCompatibleCurrencies`: отсутствие/пустая строка валюты модуля при известной `FinancialCurrency` допустимы, конфликт известных валют и пары `GBp`/`GBP`/`GBX` отклоняются, обе отсутствующие валюты несовместимы.

## 4. AUD-5.4-02 — реализация и тесты

### Реализация

Файл: `FinanceApp.API/Services/FundamentalsService.cs`.

1. `MergePeriods` перед поиском существующего периода нормализует `ReportedCurrency` провайдерского периода через `CurrencyCodeNormalizer.Normalize` и передаёт период в `MergePeriod`.

2. `MergePeriod`:
   - нормализует валюты существующей и провайдерской сторон;
   - выполняет слияние только если обе валюты известны (не `null`) и совпадают по `StringComparison.Ordinal`;
   - при любом другом случае (конфликт, одна или обе валюты неизвестны, `GBP`/`GBp`/`GBX` и т.п.) пропускает слияние целиком, сохраняет существующие значения и пишет предупреждение с маркером `currency-conflicting`;
   - не позволяет заменить известную валюту неизвестной;
   - сохраняет известную валюту существующего периода без переименования под чужую валюту.

3. Новые периоды провайдера сохраняются с нормализованной `ReportedCurrency`.

### Почему безопаснее

Семантика согласована с `CurrencyCodeNormalizer`/`TtmCurrencyGuard`: неизвестная валюта не считается совместимой, разные единицы (включая pence-коды) не смешиваются, числовые значения одного периода не переносятся под метку другой валюты. Пропуск всего слияния исключает частичное смешивание полей периода.

### Тесты

- Новый файл `FinanceApp.Core.Tests/FundamentalsServicePeriodCurrencyMergeTests.cs`:
  - теория `MergePeriod_RequiresBothKnownEqualNormalizedCurrencies` — 16 пар: `EUR/EUR`, `USD/USD`, нормализация пробелов/регистра, `EUR/USD`, `USD/EUR`, `GBP/GBp`, `GBP/GBX`, `GBp/GBX`, `GBX/GBP`, `GBp/GBp`, `GBX/GBX`, `USD/null`, `null/USD`, `null/null`, `""/USD`, `USD/"  "`. Проверяются фактические значения merged `FinancialPeriod` (Revenue, Ebitda, OperatingIncome, NetIncome, TotalDebt, TotalAssets, TotalLiabilities, FreeCashFlow), сохранённая валюта и наличие/отсутствие warning `currency-conflicting`;
  - теория `MergePeriods_NewProviderPeriod_NormalizesReportedCurrency` — 4 случая нормализации валюты нового периода (`" eur "`, `GBp`, `GBX`, пробелы → `null`).
- В `FundamentalsServiceTests.cs` существующим провайдерским периодам в затронутых сценариях явно задана `ReportedCurrency = "USD"`, так как отсутствие валюты больше не считается доказанным совпадением. Это намеренное ужесточение семантики, а не ослабление тестов.

## 5. AUD-5.4-03 — реализация и тесты

### Анализ legacy-потребителей `Currency`

Перед изменением проверены использования старого поля `CompanyFundamentalsSnapshot.Currency`:

- `FinanceApp.API/Controllers/FundamentalsController.cs` — единственное место маппинга `snapshot.Currency` в `FundamentalsSnapshotDto.Currency`;
- `FinanceApp.Blazor` (`StockFundamentalsPanel.razor`) и `FinanceApp.Frontend` (`StockFundamentalsDrawer.tsx`) — отображают поле как подпись валюты;
- API DTO, UI и контракты не менялись.

### Реализация

Новый файл: `FinanceApp.API/Services/FundamentalsSnapshotUpdateMetadata.cs` — внутренние (не DTO) типы `FundamentalsFieldUpdateState`, `FundamentalsSnapshotField`, `FundamentalsSnapshotUpdateMetadata`.

Файл `FinanceApp.API/Services/FundamentalsService.cs`, метод `UpsertSnapshotAsync` и вспомогательные методы:

1. **Валютный контекст снимка**:
   - нормализуются существующие `QuoteCurrency`, `FinancialCurrency` и legacy `Currency`;
   - для legacy-снимка, где заполнен только `Currency`, выполняется backfill обеих split-колонок из legacy-значения, чтобы последующее частичное обновление не потеряло атрибуцию;
   - явные split-валюты провайдера имеют приоритет; legacy-значение провайдера используется как валюта только если split-поля отсутствуют;
   - новая надёжная валюта обновляет соответствующую колонку; при отсутствии новой валюты известное старое значение сохраняется;
   - legacy `Currency` поддерживается как display fallback (приоритет у resolved `QuoteCurrency`, иначе resolved `FinancialCurrency`/legacy), известное значение не затирается пустым ответом.

2. **Очистка устаревших значений при смене валютного контекста**:
   - определяется `financialContextChanged` (сменилась/появилась `FinancialCurrency` при наличии финансовых метрик) и `quoteContextChanged` (сменилась/появилась `QuoteCurrency` при наличии quote-метрик);
   - при смене финансовой валюты очищаются только финансовые метрики, которые не были получены в новом ответе; quote-метрики сохраняются;
   - при смене котировочной валюты очищаются только `MarketCap`/`EnterpriseValue`, не полученные в новом ответе; финансовые метрики сохраняются;
   - коэффициенты (`PeRatio`, `ForwardPeRatio`, `PbRatio`, `DividendYield`) не привязаны к денежной валюте и сохраняются;
   - обычный partial-ответ без смены валют не очищает отсутствующие поля.

3. **Различение состояний полей**:
   - `ResolveFieldUpdateState` использует `UpdateMetadata` парсера;
   - `RejectedCurrencyConflict` очищает соответствующее поле, чтобы старые числа не выглядели актуальными после конфликта валют;
   - `UnavailableInsufficientPeriods`/`Absent` сохраняют старое значение (если валютный контекст не изменился);
   - `Present` записывает значение, но финансовые поля дополнительно требуют наличия `providerFinancialCurrency` — иначе значение не помещается под чужую/неизвестную валюту;
   - для metadata-less провайдеров (legacy-стабы) отсутствие значения трактуется как `Absent`, наличие финансового значения без доказанной `FinancialCurrency` — как `UnavailableInsufficientPeriods`; quote-метрики при этом обновляются.

4. **FCF TTM**:
   - при `RejectedCurrencyConflict` старое значение очищается;
   - при наличии Cash Flow периодов и известной `providerFinancialCurrency` результат провайдера (включая `null`) является авторитетным и заменяет старое значение;
   - partial-ответ без Cash Flow данных сохраняет старое значение, если валютный контекст не изменился; при смене финансовой валюты старое значение очищается.

5. **Неизменённые компоненты**: `TtmCalculator`, `TtmCurrencyGuard`, `YahooFundamentalsTimeseries`, правило выбора 4 кварталов, annual fallback, формула FCF/знак CapEx и `CurrencyCodeNormalizer` не изменялись.

### Почему безопаснее

Известная валюта больше не затирается отсутствием поля, но и не используется для маскировки чисел из другого валютного контекста. Старые значения сохраняются только когда они действительно совместимы с новым контекстом; при авторитетном конфликте или смене валюты устаревшие метрики очищаются. Метаданные позволяют не путать partial-ответ с отказом из-за валюты или недостатка периодов. `QuoteCurrency` и `FinancialCurrency` не смешиваются между группами метрик.

### Тесты

Новый файл `FinanceApp.Core.Tests/FundamentalsServiceSnapshotCurrencyLifecycleTests.cs` — 11 тестов, покрывающих 10 требуемых сценариев и backfill legacy-снимка:

1. `Refresh_OldUsdUsd_NewUsdUsd_UpdatesCurrenciesAndMetrics` — обновление всех валют и метрик.
2. `Refresh_OldUsdEur_NewUsdEur_UpdatesWithoutMixingCurrencies` — снимок `USD`/`EUR` корректно обновляется.
3. `Refresh_OldUsdEur_NewUsdGbp_ClearsStaleEurFinancialMetrics` — смена финансовой валюты очищает только старые EUR-метрики, обновляет новые и сохраняет quote/ratio-метрики.
4. `Refresh_NewQuoteCurrencyOnly_UpdatesQuoteCurrencyAndClearsStaleQuoteMetricsOnly` — смена только `QuoteCurrency`.
5. `Refresh_NewFinancialCurrencyOnly_UpdatesFinancialCurrencyAndClearsStaleFinancialMetrics` — смена только `FinancialCurrency`.
6. `Refresh_NeitherCurrencyProvided_PreservesOldCurrenciesAndSuppressesUnverifiedFinancialValues` — отсутствие валют не очищает известные валюты; непроверенные финансовые значения не принимаются, quote-значение обновляется.
7. `Refresh_TtmCurrencyConflict_ClearsRejectedTtmFieldsOnly` — очищаются только отвергнутые TTM-поля.
8. `Refresh_OrdinaryPartialResponse_PreservesAllUnmentionedDataAndCurrencies` — partial-ответ сохраняет все незатронутые данные и валюты.
9. `Refresh_ValidCurrenciesWithSomeMetricsMissing_UpdatesPresentAndPreservesMissing` — при валидных валютах обновляются только присутствующие метрики.
10. `Refresh_RepeatedSameResponse_PreservesValidDataOnEveryUpdate` — повторное обновление не деградирует данные.
11. `Refresh_LegacyCurrencyOnlySnapshot_BackfillsSplitAttributionWithoutDataLoss` — legacy-снимок с одним `Currency` получает split-атрибуцию без потери значений.

## 6. Список изменённых файлов

Изменённые существующие файлы:

- `FinanceApp.API/Services/YahooFundamentalsService.cs`
- `FinanceApp.API/Services/FundamentalsService.cs`
- `FinanceApp.Core.Tests/YahooFundamentalsServiceTests.cs`
- `FinanceApp.Core.Tests/YahooFundamentalsCurrencySplitTests.cs`
- `FinanceApp.Core.Tests/FundamentalsServiceTests.cs`

Новые файлы реализации/тестов:

- `FinanceApp.API/Services/FundamentalsSnapshotUpdateMetadata.cs`
- `FinanceApp.Core.Tests/FundamentalsServicePeriodCurrencyMergeTests.cs`
- `FinanceApp.Core.Tests/FundamentalsServiceSnapshotCurrencyLifecycleTests.cs`

Новый отчёт:

- `DeepSeek_Task_05_6_Implementation.md`

## 7. Результаты новых тестов

Целевой прогон затронутых классов:

- `YahooFundamentalsCurrencySplitTests`: **37 passed / 0 failed**
- `YahooFundamentalsServiceTests`: **92 passed / 0 failed**
- `FundamentalsServicePeriodCurrencyMergeTests`: **20 passed / 0 failed**
- `FundamentalsServiceSnapshotCurrencyLifecycleTests`: **11 passed / 0 failed**

Итого по фокусному TRX (`task056-newtests.trx`): **160 passed / 0 failed / 160 total**.

Дополнительный расширенный прогон связанных классов (`YahooFundamentalsCurrencySplitTests`, `YahooFundamentalsServiceTests`, `FundamentalsServiceTests`, `FundamentalsServiceCashFlowMergeTests`, `FundamentalsCurrencySchemaTests`, новые классы): **199 passed / 0 failed**.

## 8. Результаты полного набора тестов

Команда:

```powershell
dotnet test FinanceApp.Core.Tests --nologo --logger "trx;LogFileName=task056.trx" --results-directory C:\Users\GR\AppData\Local\Temp\opencode\testresults
```

Результат (`task056.trx`):

- **Passed: 1492**
- **Failed: 118**
- **Total: 1610**

Сравнение с `head-fails.csv` (набор падений HEAD): **118 = 118, состав полностью идентичен** (`Compare-Object` не выявил различий).

Структура 118 pre-existing падений:

- 108 — `Microsoft.Data.Sqlite.SqliteException: SQLite Error 1: 'near "(": syntax error'` (известная проблема SQLite-тестов);
- 7 — date-sensitive `YahooQuoteServiceTests`;
- 1 — date-sensitive `FinanzenNetQuoteServiceTests.Controller_FinanzenNetPreMarketQuote_ReplacesCurrentPrice`;
- 1 — `OrderEventOutboxDispatcherTests` (`INotificationService` не зарегистрирован);
- 1 — `StocksControllerTests.Create_UnsupportedExchange_IsRejected`.

Ранее зафиксированные ориентиры: до этапа №5.4 — 1387 passed / 118 failed; после HEAD №5.4 — 1450 passed / 118 failed; текущий прогон — 1492 passed / 118 failed при неизменном составе падений.

## 9. Результаты сборок

Перед сборками процессы `FinanceApp.API` и `FinanceApp.Blazor` остановлены.

- `dotnet build FinanceApp.API/FinanceApp.API.csproj --nologo -v q` — **успешно, 0 warning, 0 errors**.
- `dotnet build "C:\Projekts\FinanceApp\FinanceApp.Blazor\FinanceApp.Blazor.csproj" --nologo -v q` — **успешно, 0 warning, 0 errors**.

После проверки процессы не запущены; порты `5000`, `5057`, `7005` не прослушиваются.

## 10. Оставшиеся ограничения и нерешённые вопросы

1. **Отсутствие `financialData.financialCurrency`**: по требованиям AUD-5.4-01 значения `financialData` допускаются, только если `FinancialCurrency` однозначно выведена из монетарных периодов. Это остаётся допущением о том, что модуль `financialData` отчитывается в той же валюте, что и подтверждённые периоды; при появлении независимого признака валюты модуля проверку следует расширить, не используя `QuoteCurrency` как замену.
2. **FX-конвертация**: намеренно отсутствует; разные валюты не пересчитываются и не смешиваются.
3. **Legacy `Currency`**: сохранено как display fallback для существующего API/UI; новые split-поля являются источником истины. Если в будущем понадобится убрать legacy-колонку или изменить DTO/UI, это отдельная задача с изменением контракта.
4. **Metadata-less провайдеры**: для старых тестовых/внешних реализаций без `UpdateMetadata` финансовые значения без известной валюты консервативно не принимаются; quote-метрики обновляются. Это сознательный компромисс в пользу отсутствия ложной атрибуции валюты.
5. **Известные 118 падений** относятся к существующим проблемам (SQLite, date-sensitive тесты, DI outbox, StocksController) и не связаны с изменениями №5.6; их исправление выходит за рамки задания.
6. **Миграции и продовое развёртывание** не выполнялись; изменения не закоммичены и не развёрнуты.

## 11. Подтверждение отсутствия изменений БД и миграций

- Новые миграции EF не создавались, существующие файлы `FinanceApp.Data/Migrations/*` не изменялись (последняя существующая миграция — `20261228164305_AddCurrencySplitToFundamentals.cs`).
- EF-модель, `DbContext`, схема БД, строки подключения и production-конфигурация не изменялись.
- DTO, контроллеры, React- и Blazor-UI не изменялись.
- `TtmCalculator`, `TtmCurrencyGuard`, `YahooFundamentalsTimeseries`, `CurrencyCodeNormalizer`, правило выбора 4 кварталов, annual fallback и формула FCF/CapEx не изменялись.
- Коммит, push, deploy и применение миграций не выполнялись.
