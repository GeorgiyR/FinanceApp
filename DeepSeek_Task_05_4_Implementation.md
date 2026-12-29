# Задание №5.4 — реализация разделения валют Fundamentals

**Дата:** 2026-12-29  
**Ветка:** `main`  
**Базовый/текущий HEAD:** `b68f65a74fd680d31e668f184fba5ae01c4e5899`  
**Режим:** изменения только в рабочей копии. Commit, push, deploy и операции с БД не выполнялись.  
**Связанные документы:** `DeepSeek_Task_05_2_Technical_Review.md`, `DeepSeek_Task_05_3_Implementation.md`.

---

## 1. Краткий итог

- Реализовано независимое определение `QuoteCurrency` и `FinancialCurrency` в `YahooFundamentalsService`.
- `FinancialPeriod.ReportedCurrency` читается из валюты финансового периода, нормализуется через `CurrencyCodeNormalizer` и при конфликтах не выбирается произвольно и не смешивается.
- TTM и FCF TTM проверяют только фактически выбранные `TtmCalculator` периоды; для расчёта требуется одна известная валюта, равная `FinancialCurrency`.
- `GBp` / `GBX` / `GBP` не объединяются и не конвертируются друг в друга.
- P/E и P/B не отключаются при различии `QuoteCurrency` и `FinancialCurrency`.
- Добавлены тесты на все обязательные сценарии задания.
- Новых миграций, изменений EF-моделей, API DTO, React/Blazor, `FundamentalsCompleteness`, merge снимка/earnings, `Stock.MarketCap` и FX-конвертации нет.

---

## 2. Изменённые файлы

### Production

| Файл | Изменение |
|---|---|
| `FinanceApp.API/Services/YahooFundamentalsService.cs` | `QuoteCurrency`/`FinancialCurrency`/`Currency`, fallback `FinancialCurrency`, валютная проверка income TTM и FCF TTM, conflict-safe legacy merge, currency-safe earnings, гейты `financialData` и balance aggregates. |
| `FinanceApp.API/Services/TtmCalculator.cs` | Добавлены `TtmSelectionKind`, `TtmSelectionResult`, `CalculateQuarterlyWithSelection`, `CalculateWithSelection`, annual fallback с выбранными периодами. Старые `CalculateQuarterly`/`Calculate` сохранены как обёртки; `GetLatestConsecutiveQuarters` не изменялся. |
| `FinanceApp.API/Services/TtmCurrencyGuard.cs` | Новый guard: вызывает selection API `TtmCalculator` и проверяет валюты фактически выбранных периодов. |
| `FinanceApp.API/Services/YahooFundamentalsTimeseries.cs` | `TryReadCurrency` нормализует через `CurrencyCodeNormalizer`; сравнения валют в `PeriodAccumulator` — `StringComparison.Ordinal`. |

### Тесты

| Файл | Изменение |
|---|---|
| `FinanceApp.Core.Tests/TtmCalculatorTests.cs` | Добавлены тесты selection API (`CalculateQuarterlyWithSelection`, `CalculateWithSelection`, Kind, SelectedPeriods, дубликаты, annual fallback, пустой выбор). |
| `FinanceApp.Core.Tests/TtmCurrencyGuardTests.cs` | Новый файл: проверки guard (4 квартала, `null` в выбранном периоде, mismatch, неизвестная требуемая валюта, `Value=null`, старый невыбранный период, annual fallback, `GBp`/`GBX`/`GBP`, дубликаты, 2–3 квартала, нормализация). |
| `FinanceApp.Core.Tests/YahooFundamentalsCurrencySplitTests.cs` | Новый файл: сервисные сценарии SAP USD/EUR, AAPL USD/USD, отсутствие `FinancialCurrency`, fallback по периодам, конфликт и `null` в периодах, income TTM/FCF TTM, annual fallback, FCF direct и OCF+CapEx, конфликты валют OCF/CapEx, P/E и P/B, pence-коды, legacy/timeseries merge-конфликты, валюты earnings. |
| `FinanceApp.Core.Tests/YahooFundamentalsServiceTests.cs` | Существующие фикстуры дополнены `currencyCode`/`financialCurrency`; ожидания обновлены под строгую валютную семантику; добавлены/переписаны currency-тесты. |
| `FinanceApp.Core.Tests/YahooFundamentalsTimeseriesTests.cs` | Обновлены SAP-тест, fallback `FinancialCurrency` по периодам, реальные фикстуры, balance aggregates; cashflow-фикстуры получили валюту. |
| `FinanceApp.Core.Tests/YahooFundamentalsCashFlowIntegrationTests.cs` | Обновлены EUR-квартальный FCF TTM тест и cashflow-фикстуры; сохранены регрессии по валютам. |

`CurrencyCodeNormalizer` и его тесты уже были созданы в №5.3; дополнительных изменений в них не требовалось.

---

## 3. Источники валют и правила fallback

### 3.1 `QuoteCurrency`

- Источник: только `summaryDetail.currency`.
- Значение нормализуется через `CurrencyCodeNormalizer.Normalize`.
- Отсутствующее или пустое значение → `null`; подмена валютой финансовых данных или валютой по умолчанию запрещена.
- `MarketCap` и `EnterpriseValue` не меняют своего источника и не переписываются; `Stock.MarketCap` не затрагивался.
- `QuoteCurrency` не влияет на валютную совместимость фундаментальных полей.

### 3.2 `FinancialCurrency`

- Основной источник: `financialData.financialCurrency` (нормализуется).
- Fallback: `ResolveFinancialCurrencyFromPeriods`:
  - рассматриваются только периоды с денежными данными (`HasMeaningfulPeriodData`);
  - fallback возможен только если все такие периоды имеют одну и ту же непустую нормализованную валюту;
  - если денежных периодов нет → `null`;
  - если хотя бы у одного периода валюта `null` → `null` и предупреждение в лог;
  - если валюты различаются → `null` и предупреждение в лог;
  - `defaultKeyStatistics.financialCurrency` не используется.
- Применяется к финансовым полям снимка: `TotalDebt`, `CashAndEquivalents`, `RevenueTtm`, `EbitdaTtm`, `FreeCashFlowTtm`, balance aggregates (`TotalAssets`, `TotalLiabilities`) и валютной проверке периодов.
- Устаревшее `Snapshot.Currency` сохранено для обратной совместимости и вычисляется как `QuoteCurrency ?? FinancialCurrency`.

### 3.3 Гейты `financialData` и balance aggregates

- Поля `financialData` (`totalDebt`, `totalCash`, `totalRevenue`, `ebitda`, `freeCashflow`) принимаются только если нормализованная `financialData.financialCurrency` известна и совпадает с `FinancialCurrency` через `Ordinal`.
- Иначе значения не попадают в снимок и логируется `financialData indicators omitted`.
- `TotalAssets`/`TotalLiabilities` снимка берутся из последнего balance-периода только если `FinancialCurrency` известна и совпадает с валютой этого периода через `Ordinal`; иначе `null` и предупреждение.
- Ключ свободного денежного потока в `financialData` — `freeCashflow` (как в исходном коде/фикстурах; `TryGetProperty` чувствителен к регистру).

---

## 4. `FinancialPeriod.ReportedCurrency` и конфликты

### 4.1 Legacy-модули `quoteSummary`

- `currencyCode` и `reportedCurrency` читаются и нормализуются через `CurrencyCodeNormalizer.Normalize`.
- Если оба поля присутствуют и различаются после нормализации → statement пропускается с предупреждением; значения не смешиваются.
- Если валюта отсутствует → `ReportedCurrency = null` (без подстановки USD/EUR/иной валюты).
- При слиянии нескольких statements в один и тот же период:
  - известная существующая валюта + statement без валюты → statement пропускается;
  - известная существующая валюта + statement с другой валютой → statement пропускается, существующие значения сохраняются;
  - существующая валюта `null` с денежными значениями + известная валюта нового statement → существующие значения не переподписываются, statement пропускается;
  - существующая валюта `null` без денежных значений + известная валюта → валюта устанавливается;
  - одинаковые валюты или оба `null` объединяются как раньше.
- `GBp` сохраняет точный регистр; `GBX` остаётся `GBX`; `GBP` — `GBP`; сравнение только `StringComparison.Ordinal`.

### 4.2 Timeseries

- `TryReadCurrency` нормализует обязательный `currencyCode`; запись без валюты отбрасывается как malformed.
- `PeriodAccumulator` сравнивает валюты через `Ordinal`; конфликт валют balance → период отбрасывается; конфликт валют cash flow внутри периода → cashflow-значения отбрасываются; несовпадение balance/cashflow валют → cashflow отбрасывается.
- `MergeTimeseriesPeriods`:
  - provider-период без валюты пропускается;
  - известная существующая валюта + provider с другой валютой → provider пропускается, существующие значения сохраняются;
  - существующая валюта `null` с денежными значениями + provider с известной валютой → provider пропускается, значения не переподписываются;
  - пустой существующий период получает валюту provider.

### 4.3 Earnings

- `EarningsEvent.ReportedCurrency` читается из `currency`/`currencyCode`/`reportedCurrency` и нормализуется.
- Конфликт валютных ключей внутри одной записи → запись пропускается с предупреждением.
- `earningsTrend` не переподписывает существующее событие с неизвестной валютой и денежными значениями; при конфликте известной валюты trend-оценки пропускаются.
- Валюта earnings не выводится из `QuoteCurrency`/`FinancialCurrency`.

---

## 5. Валютная проверка TTM и FCF

### 5.1 `TtmCalculator`

- Добавлены публичные типы:
  - `TtmSelectionKind` (`None`, `Quarterly`, `Annual`);
  - `TtmSelectionResult(Value, SelectedPeriods, Kind)`.
- `CalculateQuarterlyWithSelection` возвращает фактические периоды выбранных 4 квартальных групп, включая подтверждённые дубликаты на одну дату.
- `CalculateWithSelection` сначала пробует квартальный TTM, затем annual fallback; возвращает выбранные периоды и вид выбора.
- `CalculateQuarterly` и `Calculate` оставлены как обёртки, возвращающие `Value`, чтобы не ломать существующих вызывающих.
- 2–3 квартала не суммируются; правило 4 последовательных кварталов и annual fallback сохранены.
- `asOfUtc` единый для выбора периодов; сервис передаёт `fetchedAtUtc`.

### 5.2 `TtmCurrencyGuard`

- `TtmCurrencyGuard.Calculate(periods, selector, requiredCurrency, asOfUtc)`:
  - если `Value` не рассчитан → возвращает `null` без `RejectionReason`;
  - если `requiredCurrency` пуст/неизвестен → `RequiredCurrencyUnknown`, `Value = null`;
  - если выбранных периодов нет → `SelectedPeriodsMissing`;
  - проверяются все периоды из `SelectedPeriods` (включая дубликаты), только они;
  - валюта периода `null` не равна известной валюте;
  - несовпадение `Ordinal` → `PeriodCurrencyMismatch`, `Value = null`;
  - `null` при отсутствии известных несовпадений → `PeriodCurrencyUnknown`, `Value = null`;
  - старый невыбранный период другой валюты расчёт не блокирует;
  - annual fallback проверяет только выбранный annual-период.

### 5.3 Income TTM

- `CalculateIncomeTtm` вызывает `TtmCurrencyGuard.Calculate` на `legacyPeriods` с `FinancialCurrency` и `fetchedAtUtc`.
- При отказе TTM = `null` и логируется предупреждение `Yahoo fundamentals income TTM omitted ...` с metric/reason/selected/rejected.
- Валютная проверка не подменяет расчёт валютой котировки.

### 5.4 FCF TTM

- `CalculateFreeCashFlowTtm` рассматривает только периоды с cashflow-индикаторами (`HasCashFlowIndicator`), чтобы balance-only периоды не влияли на выбор.
- Один вызов `TtmCurrencyGuard.Calculate` на этих периодах с `FinancialCurrency` и `fetchedAtUtc`.
- При отказе TTM = `null`, лог `FCF TTM omitted ...`; fallback на `financialData.freeCashflow` возможен только после этого при валютно-совместимом `financialData`.
- `ResolveFreeCashFlow`: прямой `FreeCashFlow` приоритетен; иначе `OperatingCashFlow + CapitalExpenditures` только при наличии обоих; знак CapEx сохраняется без `Math.Abs()` и без изменения знака.

### 5.5 Коэффициенты

- P/E (`trailingPE`, `forwardPE`) и P/B (`priceToBook` из `summaryDetail`/`defaultKeyStatistics`) не отключаются при различии `QuoteCurrency` и `FinancialCurrency`.
- Правила самостоятельного пересчёта коэффициентов не менялись.

---

## 6. Результаты проверки

### 6.1 Новые и затронутые тесты

- `TtmCurrencyGuardTests`: **24/24 passed**.
- `YahooFundamentalsCurrencySplitTests`: **32/32 passed**.
- `TtmCalculatorTests`: **50/50 passed**.
- Целевой прогон:
  ```
  dotnet test FinanceApp.Core.Tests/FinanceApp.Core.Tests.csproj --nologo --filter "FullyQualifiedName~YahooFundamentals|FullyQualifiedName~TtmCalculator|FullyQualifiedName~TtmCurrencyGuard|FullyQualifiedName~CurrencyCodeNormalizer" --no-restore
  ```
  Результат: **330/330 passed**.

### 6.2 Полный прогон

```
dotnet test FinanceApp.Core.Tests/FinanceApp.Core.Tests.csproj --nologo --no-restore
```

Результат: **1450 passed, 118 failed, 0 skipped, всего 1568**.

Падения относятся к известным предсуществующим проблемам вне затронутых файлов (SQLite/MySQL/DI/outbox, date-sensitive Quote/FinanzenNet тесты, `MarketIndicesControllerTests`, `TechnicalAnalysisSourceResolverTests`, `SectorsControllerTests`, `StocksControllerTests`, `StockHistory*`, `StockTrackingStatusTests` и др.). В классах `YahooFundamentals*`, `TtmCalculatorTests`, `TtmCurrencyGuardTests`, `CurrencyCodeNormalizerTests` падений нет.

### 6.3 Сборка

- `dotnet build FinanceApp.API/FinanceApp.API.csproj --nologo -v q` → **0 ошибок, 0 предупреждений**.
- `dotnet build 'C:\Projekts\FinanceApp\FinanceApp.Blazor\FinanceApp.Blazor.csproj' --nologo -v q` → **0 ошибок, 0 предупреждений**.
- Процессы `FinanceApp.API`/`FinanceApp.Blazor` перед сборкой были остановлены; локальные серверы не запускались, порты 5000/5057/7005 свободны.

### 6.4 БД

- Новых EF-моделей, конфигураций и миграций задача №5.4 не добавляет.
- Для работы разделённых валют на сервере должна быть применена миграция из №5.3 `20261228164305_AddCurrencySplitToFundamentals`, если она ещё не применялась на проде (миграции вручную, с записью в `__EFMigrationsHistory`).

---

## 7. Ограничения и вопросы следующего этапа

1. **FX-конвертация отсутствует:** значения разных валют не пересчитываются; при несовместимости они отбрасываются/не принимаются.
2. **`FinancialCurrency` fallback консервативен:** при отсутствии `financialData.financialCurrency` и наличии хотя бы одного денежного периода без валюты или с другой валютой `FinancialCurrency` остаётся `null`, даже если большинство периодов в одной валюте.
3. **`financialData` без валюты:** поля не принимаются, даже если fallback определил `FinancialCurrency` по периодам; для их принятия нужна явная совпадающая `financialData.financialCurrency`.
4. **Snapshot merge и UI:** механизм объединения снимков в `FundamentalsService`, `FundamentalsCompleteness`, API DTO, React/Blazor и `Stock.MarketCap` в рамках №5.4 не менялись; отображение раздельных валют и миграция на сервере — задача следующего этапа.
5. **Ключ `freeCashflow`:** сохранено фактическое написание JSON-ключа Yahoo (`freeCashflow`); переименование/поддержка альтернативных регистров не добавлялись.
6. **Логи и WarningMessage:** валютные пропуски логируются через `ILogger`, но в `WarningMessage` API не выводятся, поскольку контракт DTO/DTO-предупреждений не менялся.
7. **Открытый вопрос следующего этапа:** нужно ли в UI/API показывать пользователю раздельные `QuoteCurrency`/`FinancialCurrency` и причину пропуска показателей при валютном конфликте.
