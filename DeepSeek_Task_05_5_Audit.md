# Задание №5.5 — независимый аудит реализации №5.4 (валютное разделение Yahoo Fundamentals)

**Дата аудита:** 2026-12-29  
**Аудируемый HEAD:** `fb965502f510e9c34a3064fe671e7119dbf450f1` (`main`, совпадает с `origin/main`)  
**Baseline до №5.4:** `b68f65a74fd680d31e668f184fba5ae01c4e5899`  
**Коммиты №5.4:** `0debb1ce` (тесты), `dbb538b2` (production-код), `fb965502` (отчёт реализации)  
**Режим аудита:** только чтение кода/истории Git, запуск тестов и локальных сборок. Код, тесты, отчёты №5.2–5.4, миграции и БД не изменялись; commit/push/deploy не выполнялись.  
**Созданный артефакт аудита:** только настоящий отчёт `DeepSeek_Task_05_5_Audit.md`.

---

## 1. Executive Summary

Реализация №5.4 закрывает основную часть требований по валютному разделению Yahoo Fundamentals:

- `QuoteCurrency` берётся только из `summaryDetail.currency`, `FinancialCurrency` — из `financialData.financialCurrency` с fallback по периодам, `ReportedCurrency` — из `currencyCode`/`reportedCurrency` (конфликт блокирует запись). FX-конвертации нет.
- TTM строится только по 4 последовательным кварталам (2–3 квартала запрещены), с валидируемым annual fallback; `TtmCalculator` и `TtmCurrencyGuard` согласованы, guard проверяет только фактически выбранные периоды, включая дубликаты; для Income TTM и FCF TTM используются отдельные наборы периодов; `asOfUtc` единый.
- FCF использует приоритет прямого `FreeCashFlow`, иначе `OCF + CapEx` с сохранением знака CapEx; `Math.Abs()` в расчёте FCF отсутствует; периоды с OCF+CapEx без прямого FCF не исключаются; legacy и timeseries используют общий `ResolveFreeCashFlow`.
- `GBp`, `GBX`, `GBP` не объединяются; сравнения в новом коде Ordinal. P/E и P/B не отключаются при расхождении валют.
- Новые тесты №5.4: +63 теста, все passed. Полный прогон `FinanceApp.Core.Tests` на HEAD: **1450 passed / 118 failed / 0 skipped / 1568 total**; на baseline: **1387 / 118 / 0 / 1505**. Наборы падений полностью совпадают (0 новых, 0 исчезнувших).
- Локальные сборки API и Blazor: 0 ошибок, 0 предупреждений. GitHub Actions run `52464198800` для `fb965502` завершён успешно.

Однако аудит выявил **3 High-проблемы**, из-за которых №5.4 нельзя считать полностью завершённым:

1. **AUD-5.4-01 (High):** при отсутствии `financialData.financialCurrency`, но однозначно выведенной по периодам `FinancialCurrency`, все показатели `financialData` (`totalDebt`, `totalCash`, `totalRevenue`, `ebitda`, `freecashflow`) принудительно обнуляются. Это регрессия относительно baseline (там отсутствие валюты `financialData` считалось совместимым) и потеря корректных данных; новые тесты (Scenario 4 и `..._OmitsUncurrenciedValues`) кодифицируют именно это спорное поведение.
2. **AUD-5.4-02 (High):** downstream `FundamentalsService.MergePeriod` (не изменялся в №5.4) сравнивает `ReportedCurrency` через `OrdinalIgnoreCase`, из-за чего `GBp` и `GBP` считаются равными и значения смешиваются; кроме того, merge допускает provider-период с `null` валютой в existing с известной валютой, а existing с `null` валютой переразмечает старые значения валютой provider.
3. **AUD-5.4-03 (High):** `FundamentalsService.UpsertSnapshotAsync` при обновлении существующего snapshot не копирует `QuoteCurrency`/`FinancialCurrency` и сохраняет старые `RevenueTtm`/`NetIncomeTtm`/`EbitdaTtm`/`OperatingIncomeTtm`/`TotalDebt`/`CashAndEquivalents` через `??`, даже если новый ответ вернул `null` из-за валютного конфликта. Возникают устаревшие значения в старой валюте и snapshot без новых валютных полей.

Дополнительно зафиксированы Medium/Low-замечания: чрезмерно строгий fallback `FinancialCurrency`, отсутствие ISO-валидации и ограничения длины валютных кодов, потеря legacy-инструментов без валюты при существующей валюте периода, неопределённая валютная семантика `MarketCap`/`EnterpriseValue`, удаление legacy-fallback `defaultKeyStatistics.financialCurrency` для поля `Currency`, несоответствие module report/completeness фактически отфильтрованным значениям, выбор последнего balance-периода без учёта валюты.

**Итоговая рекомендация:** функциональность №5.4 в основном реализована корректно, но **№5.4 не считается завершённым** до устранения High-проблем (AUD-5.4-01…03) и, желательно, Medium-проблем; после исправлений требуется повторный прогон тестов и отдельная проверка применения миграции №5.3 на production-БД.

---

## 2. Проверенные компоненты

| Компонент | Файл / участок | Результат проверки |
|---|---|---|
| Нормализация валют | `FinanceApp.Core/Services/CurrencyCodeNormalizer.cs` | Trim, uppercase, blank → null, `GBp` сохраняет регистр, `GBX` остаётся `GBX`, `GBP` отдельно; ISO-валидации и ограничения длины нет (AUD-5.4-06) |
| Валюты snapshot | `FinanceApp.API/Services/YahooFundamentalsService.cs:460-470, 562-588` | `QuoteCurrency` только из `summaryDetail.currency`; `FinancialCurrency` из `financialData.financialCurrency` либо fallback по периодам; legacy `Currency = quoteCurrency ?? financialCurrency`; fallback `defaultKeyStatistics.financialCurrency` удалён (AUD-5.4-09) |
| `financialData` | `YahooFundamentalsService.cs:491-546, 609-623` | Гейт слишком строгий: при `financialDataCurrency == null` значения отбрасываются даже при известной `FinancialCurrency` (AUD-5.4-01); P/E, P/B, marketCap, EV читаются напрямую |
| `ReportedCurrency` legacy-периодов | `YahooFundamentalsService.cs:1164-1178, 1180-1277` | `currencyCode`/`reportedCurrency`, конфликт → период пропускается; пропуск statement без валюты при existing с валютой (AUD-5.4-07) |
| Timeseries-периоды | `YahooFundamentalsTimeseries.cs:343-412, 697-853` | Валюта нормализуется, конфликты Ordinal, конфликтный cashflow отбрасывается, пустая валюта → период не создаётся |
| Слияние legacy + timeseries | `YahooFundamentalsService.cs:641-832` | Provider без валюты пропускается; конфликт валют сохраняет existing; нормализация existing; FCF пересчитывается через `ResolveFreeCashFlow` |
| TTM выбор периодов | `TtmCalculator.cs:47-363` | 4 последовательных квартала, fiscal identity или дата-проверка с drift ≤ 14 дней; 2–3 квартала не дают TTM; дубликаты требуют одинаковой валидной fiscal identity; annual fallback отдельно валидируется |
| TTM валютный guard | `TtmCurrencyGuard.cs:37-107` | Вызывает `TtmCalculator.CalculateWithSelection`, проверяет каждую запись `SelectedPeriods` (включая дубликаты) Ordinal-сравнением; причины отказа: `RequiredCurrencyUnknown`, `PeriodCurrencyUnknown`, `PeriodCurrencyMismatch` |
| Income TTM | `YahooFundamentalsService.cs:472-478, 860-883` | Считается только по `legacyPeriods`, отдельно от FCF; единый `fetchedAtUtc` |
| FCF TTM | `YahooFundamentalsService.cs:482-489, 834-917` | Отдельный набор `periods.Where(HasCashFlowIndicator)`; прямой FCF приоритетен; `OCF + CapEx` без `Math.Abs`; проверяются только выбранные периоды |
| `financialData.financialCurrency` + fallback | `YahooFundamentalsService.cs:467-469, 919-955` | Fallback требует, чтобы **все** monetary-периоды имели одну известную валюту; один неизвестный/иной период блокирует fallback (AUD-5.4-05) |
| Сборка/полнота | `YahooFundamentalsService.cs:448, 590-598, 1577-1604` | Module report считается по сырому наличию полей до валютной фильтрации (AUD-5.4-10) |
| Persist/merge snapshot | `FinanceApp.API/Services/FundamentalsService.cs:246-334, 391-468, 657-681` | Не обновляются `QuoteCurrency`/`FinancialCurrency`, сохраняются устаревшие TTM при валютном отказе, merge периодов смешивает `GBp`/`GBP` и null-валюты, Earnings merge игнорирует `ReportedCurrency` (AUD-5.4-02…04) |
| Тесты | `YahooFundamentalsCurrencySplitTests.cs`, `TtmCurrencyGuardTests.cs`, `TtmCalculatorTests.cs`, `YahooFundamentalsServiceTests.cs`, `YahooFundamentalsTimeseriesTests.cs`, `YahooFundamentalsCashFlowIntegrationTests.cs` | 63 новых теста passed; часть ожиданий переписана под строгий гейт (см. AUD-5.4-01) |
| Сборки | `FinanceApp.API`, `FinanceApp.Blazor` | 0 ошибок / 0 предупреждений |
| CI/Deploy | `.github/workflows/deploy.yml`, GitHub Actions | Run `52464198800` для `fb965502`: success; фактический SHA на сервере независимо не подтверждён; миграция №5.3 деплоем не применяется |

---

## 3. Найденные проблемы

### AUD-5.4-01 — High: `financialData` полностью отбрасывается при отсутствии `financialData.financialCurrency`, даже если `FinancialCurrency` однозначно выведена по периодам

- **Файл/метод/участок:** `FinanceApp.API/Services/YahooFundamentalsService.cs`, `ParseFundamentals`, строки 467–469, 494–523; `IsFinancialDataCurrencyCompatible` / `ApplyFinancialDataCurrencyCompatibility`, строки 609–623. Тесты: `YahooFundamentalsCurrencySplitTests.cs:113-131` (Scenario 4), `YahooFundamentalsServiceTests.cs:1239-1262`.
- **Сценарий:** `summaryDetail.currency = "USD"`, `financialData` содержит `totalDebt`/`totalCash`/`totalRevenue`/`ebitda`/`freecashflow` без `financialCurrency`, а legacy/timeseries периоды однозначно в валюте `EUR`. `financialCurrency` корректно выводится как `"EUR"`.
- **Ожидаемое:** после однозначного вывода `FinancialCurrency` показатели `financialData` в той же валюте могут быть приняты (как минимум `totalDebt`/`totalCash`, а также fallback TTM-поля), либо явно документировано, что они не используются; поведение не должно быть регрессией относительно baseline.
- **Фактическое:** `canUseFinancialDataSnapshotValues = IsFinancialDataCurrencyCompatible(financialDataCurrency /* null */, financialCurrency /* EUR */)` → `false`; `totalDebt`/`totalCash` → `null`; `ApplyFinancialDataCurrencyCompatibility(null, "EUR", ...)` возвращает `(null, null, null)`. Все значения `financialData` теряются, пишется warning. В baseline `IsFinancialDataCurrencyCompatible` возвращал `true` при пустой `financialDataCurrency`, поэтому `TotalDebt=100`, `Cash=50` и fallback-показатели сохранялись (старый тест `GetFundamentalsAsync_FinancialDataWithoutCurrency_UsesExistingSnapshotCurrencyBehavior` это подтверждал).
- **Последствия:** потеря корректных данных и регрессия для эмитентов, у которых Yahoo не отдаёт `financialData.financialCurrency`; тесты закрепляют потерю данных как ожидаемое поведение.
- **Рекомендация:** после вычисления `financialCurrency` использовать его как effective-валюту для `financialData`, если он известен и (для явного `financialDataCurrency`) совпадает; отбрасывать значения только при неизвестной `financialCurrency` или явном конфликте `financialDataCurrency != financialCurrency`. Обновить Scenario 4 и `..._OmitsUncurrenciedValues` (последний должен проверять случай, когда валюта действительно неизвестна).

### AUD-5.4-02 — High: downstream `FundamentalsService.MergePeriod` смешивает валюты (`GBp`/`GBP`, `null`-валюта, переразметка existing)

- **Файл/метод/участок:** `FinanceApp.API/Services/FundamentalsService.cs`, `MergePeriod`, строки 399–420.
- **Сценарий:**
  1. В БД период с `ReportedCurrency = "GBp"` (пенсы), новый provider-период с `"GBP"` (фунты): сравнение `StringComparison.OrdinalIgnoreCase` считает валюты равными, merge разрешён, значения provider заменяют значения existing, а строка 419 перезаписывает `ReportedCurrency` на `"GBP"`.
  2. Existing `ReportedCurrency = "USD"`, provider `ReportedCurrency = null`: проверка конфликта пропускается (оба поля должны быть непустыми), provider-значения вливаются в период с валютой USD.
  3. Existing `ReportedCurrency = null` со старыми значениями, provider `ReportedCurrency = "EUR"`: строка 419 ставит `EUR`, а `provider.Value ?? existing.Value` сохраняет старые значения неизвестной валюты, переразмечая их как EUR.
- **Ожидаемое:** валюты сравниваются нормализованно и Ordinal; `GBp`/`GBX`/`GBP` никогда не смешиваются; при отсутствии валюты хотя бы с одной стороны merge значений не выполняется (или значения явно не переразмечаются).
- **Фактическое:** все три сценария проходят без блокировки; логируется только случай двух разных непустых валют (и то не для `GBp` vs `GBP`).
- **Последствия:** данные в пенсах и фунтах или в неизвестной валюте могут быть смешаны/переразмечены в БД; цель №5.4 на уровне сохранения snapshot не достигается.
- **Рекомендация:** использовать `CurrencyCodeNormalizer.Normalize` и `StringComparison.Ordinal`; блокировать merge при `null`-валюте с любой стороны, если existing содержит значимые данные; не переразмечать existing-значения валютой provider; добавить тесты на `GBp`/`GBP`, null-provider и null-existing.

### AUD-5.4-03 — High: обновление существующего snapshot не сохраняет `QuoteCurrency`/`FinancialCurrency` и оставляет устаревшие значения при валютном отказе

- **Файл/метод/участок:** `FinanceApp.API/Services/FundamentalsService.cs`, `UpsertSnapshotAsync`, строки 290–316.
- **Сценарий:** существующий snapshot ранее сохранён без `QuoteCurrency`/`FinancialCurrency` (или со старыми значениями). Новый ответ Yahoo после №5.4 возвращает `QuoteCurrency = "USD"`, `FinancialCurrency = "EUR"`, но, например, `RevenueTtm = null`/`TotalDebt = null` из-за валютного конфликта или отсутствия валюты. `existing.QuoteCurrency`/`existing.FinancialCurrency` не обновляются вовсе; `existing.RevenueTtm = provider.RevenueTtm ?? existing.RevenueTtm` сохраняет старый `RevenueTtm` (потенциально в USD), аналогично для `NetIncomeTtm`, `EbitdaTtm`, `OperatingIncomeTtm`, `TotalDebt`, `CashAndEquivalents`. Для `FreeCashFlowTtm` есть отдельная логика замены при наличии cashflow-периодов (строки 303–306), но для остальных полей её нет.
- **Ожидаемое:** валютные поля snapshot обновляются из нового ответа; при смене `FinancialCurrency`/валютном отказе устаревшие значения в прежней валюте не должны оставаться; значения, ставшие `null` вследствие авторитетного валютного решения, должны заменяться/очищаться согласованно.
- **Фактическое:** `existing.Currency` обновляется (строки 313–316), а `QuoteCurrency`/`FinancialCurrency` — нет; старые числовые значения сохраняются через `??`.
- **Последствия:** UI/API получает snapshot с новым `Currency`, пустыми валютными полями и TTM/долгом в старой валюте — скрытое смешение валют в отображаемых метриках.
- **Рекомендация:** копировать `QuoteCurrency`/`FinancialCurrency` при их наличии; при валютном конфликте или смене валюты перезаписывать зависимые метрики (включая null), а не сохранять старые через `??`; покрыть тестами обновление существующего snapshot.

### AUD-5.4-04 — Medium: downstream merge Earnings игнорирует `ReportedCurrency`

- **Файл/метод/участок:** `FinanceApp.API/Services/FundamentalsService.cs`, `MergeEarningsEvent`, строки 657–681.
- **Сценарий:** existing `EarningsEvent` с `ReportedCurrency = "EUR"`, provider-событие с `ReportedCurrency = "USD"` (или наоборот, либо одна сторона `null`). `MergeEarningsEvent` не проверяет валюту и не обновляет `ReportedCurrency`, но заменяет `EpsEstimate`/`EpsReported`/`RevenueEstimate`/`RevenueReported` через `??`.
- **Ожидаемое:** валютный конфликт блокирует merge или значения не смешиваются; валюта existing обновляется только при отсутствии конфликта.
- **Фактическое:** значения смешиваются, `ReportedCurrency` остаётся прежней.
- **Последствия:** поскольку №5.4 начал заполнять `EarningsEvent.ReportedCurrency` из `currency`/`currencyCode`/`reportedCurrency`, persisted earnings могут содержать числа одной валюты с меткой другой.
- **Рекомендация:** добавить в `MergeEarningsEvent` нормализацию и Ordinal-проверку валюты по аналогии с периодами (с учётом отсутствия валюты) и тесты.

### AUD-5.4-05 — Medium: fallback `FinancialCurrency` чрезмерно строгий — один период без валюты или с другой валютой блокирует вывод по всем периодам

- **Файл/метод/участок:** `FinanceApp.API/Services/YahooFundamentalsService.cs`, `ResolveFinancialCurrencyFromPeriods`, строки 919–955. Тесты Scenario 5a/5b (`YahooFundamentalsCurrencySplitTests.cs:133-177`).
- **Сценарий:** у эмитента есть 4–8 актуальных периодов в EUR, но один старый monetary-период в USD либо без `reportedCurrency`/`currencyCode`. Fallback возвращает `null`.
- **Ожидаемое:** по возможности однозначно вывести валюту по релевантным (последним/выбранным для TTM) периодам с логированием неоднозначности, либо явно ограничить правило; поведение должно быть согласовано с обработкой timeseries (там период без валюты просто пропускается и не блокирует вывод по остальным).
- **Фактическое:** проверяются все monetary-периоды за всю историю; любой `null` или отличающаяся валюта → `FinancialCurrency = null`, после чего TTM/FCF/`financialData`/balance-агрегаты отключаются.
- **Последствия:** избыточная потеря данных для компаний со старой историей в другой валюте или частично неразмеченными legacy-периодами; несогласованность legacy и timeseries путей.
- **Рекомендация:** ограничить fallback актуальным окном (например, последние 4 квартала + последний annual) или явно документировать строгое правило и синхронизировать его с timeseries; добавить тест на старый период в другой валюте.

### AUD-5.4-06 — Medium: отсутствует валидация ISO-кода и ограничение длины валюты

- **Файл/метод/участок:** `FinanceApp.Core/Services/CurrencyCodeNormalizer.cs:19-38`; EF-конфигурация `FinanceApp.Data/Data/AppDbContext.cs:602-604, 877-878, 913, 945` (`HasMaxLength(8)`).
- **Сценарий:** Yahoo/источник отдаёт произвольную непустую строку валюты (например, `"United States Dollar"`, `"US$"`, `"XXXX"`). Normalizer принимает её (trim + uppercase), ограничения длины/ISO нет.
- **Ожидаемое:** принимаются только валидные коды (ISO 4217 либо хотя бы разумный формат/длина ≤ 8), некорректные значения → `null`/предупреждение.
- **Фактическое:** любое непустое значение сохраняется; строка длиннее 8 символов может вызвать ошибку сохранения в MySQL (strict mode) или обрезание, а неизвестный код — попасть в snapshot и сравниваться как валидная валюта.
- **Последствия:** риск падения обновления snapshot на БД и сохранения недостоверных валютных меток.
- **Рекомендация:** ограничить формат (например, `^[A-Z]{3}$` с отдельными `GBp`/`GBX`, либо ≤8 символов) и покрыть тестами граничные значения; при необходимости миграция/ограничения только для новых данных не требуется.

### AUD-5.4-07 — Medium: legacy statement без валюты отбрасывается целиком, даже если валюта периода уже известна из другого statement

- **Файл/метод/участок:** `YahooFundamentalsService.cs`, `GetOrCreatePeriod`, строки 1216–1241.
- **Сценарий:** `incomeStatementHistoryQuarterly` для даты `2026-09-30` содержит `currencyCode: "USD"` (создан период USD), а `cashflowStatementHistoryQuarterly`/`balanceSheetHistoryQuarterly` для той же даты не содержат `currencyCode`/`reportedCurrency` (типичный частичный legacy-ответ). Для cashflow/balance `statementCurrency = null`, existing currency = USD → возвращается `null`, весь statement пропускается.
- **Ожидаемое:** при уже известной валюте периода из того же provider-ответа данные statement той же даты могут быть приняты (валюта периода не меняется), либо как минимум явно документировано, что такие данные теряются; не должно быть регрессии относительно baseline без обоснования.
- **Фактическое:** statement пропускается с warning; в baseline `period.ReportedCurrency ??= ...` сохранял валюту периода и применял значения.
- **Последствия:** потеря cashflow/balance полей и потенциальное отсутствие FCF TTM/балансовых агрегатов для legacy-ответов с частично отсутствующей валютой.
- **Рекомендация:** различать конфликт валют (блокировать) и отсутствие валюты в statement при уже известной валюте периода; принимать значения без переразметки, если валюта existing известна; добавить тесты.

### AUD-5.4-08 — Medium: валютная семантика `MarketCap` и `EnterpriseValue` не зафиксирована и не проверяется

- **Файл/метод/участок:** `YahooFundamentalsService.cs:565-566` (`MarketCap = summaryDetail.marketCap`, `EnterpriseValue = defaultKeyStatistics.enterpriseValue ?? summaryDetail.enterpriseValue`).
- **Сценарий:** `QuoteCurrency = "USD"`, `FinancialCurrency = "EUR"`; `marketCap`/`enterpriseValue` сохраняются как raw-числа, отдельных полей валюты для них нет, проверка соответствия какой-либо валюте отсутствует.
- **Ожидаемое:** фактический источник и валютная семантика `MarketCap`/`EnterpriseValue` задокументированы и, если валюта известна, согласованы с выбранной валютой (обычно quote-валюта); при неоднозначности — не смешивать.
- **Фактическое:** значения читаются без валютной атрибуции; P/E и P/B также raw, что соответствует требованию не отключать их при расхождении валют.
- **Последствия:** невозможно гарантировать, что `MarketCap`/`EnterpriseValue` выражены в той же валюте, что `QuoteCurrency`/`Currency`; риск некорректного отображения/сравнения при расхождении валют.
- **Рекомендация:** явно зафиксировать семантику в коде/документации (например, quote-валюта) и при необходимости добавить проверку/поля валюты; покрыть тестом на split-валюты.

### AUD-5.4-09 — Low: удалён legacy-fallback `Currency` из `defaultKeyStatistics.financialCurrency`

- **Файл/метод/участок:** `YahooFundamentalsService.cs:470` (`snapshotCurrency = quoteCurrency ?? financialCurrency`).
- **Сценарий:** `summaryDetail.currency` отсутствует, `financialData.financialCurrency` отсутствует, но `defaultKeyStatistics.financialCurrency` присутствует. В baseline `Currency` заполнялся из `defaultKeyStatistics.financialCurrency`; теперь `Currency = null`.
- **Ожидаемое:** сохранение обратной совместимости legacy-поля `Currency` или явное задокументированное изменение контракта.
- **Фактическое:** fallback удалён без упоминания в отчёте реализации.
- **Последствия:** регрессия для старых клиентов/UI, читающих `Currency`, в редком сценарии.
- **Рекомендация:** решить, нужен ли fallback для legacy `Currency` (не для `QuoteCurrency`/`FinancialCurrency`), и при необходимости вернуть; добавить тест.

### AUD-5.4-10 — Low: module report/completeness не учитывает валютную фильтрацию `financialData`

- **Файл/метод/участок:** `YahooFundamentalsService.cs:448`, `AssessFundamentalsModules` строки 1590–1604, `IsComplete` строки 590–598.
- **Сценарий:** `financialData` содержит `totalDebt`/`totalCash`, но валюта неизвестна/несовместима; значения обнуляются (AUD-5.4-01), при этом статус модуля `financialData` остаётся `Available`/`Complete` по сырому наличию полей, и `result.IsComplete` может быть `true` при пустых `TotalDebt`/`CashAndEquivalents`.
- **Ожидаемое:** отчёт о полноте отражает фактические пригодные данные либо явно различает «сырой ответ полон» и «данные приняты после валютной проверки».
- **Фактическое:** completeness считается до валютной фильтрации.
- **Последствия:** вводящая в заблуждение диагностика/статус refresh.
- **Рекомендация:** учитывать факт валютного отбрасывания в module status/метаданных или документировать семантику.

### AUD-5.4-11 — Low: `SelectLatestBalancePeriod` выбирает период без учёта валюты и может скрыть более старый совместимый период

- **Файл/метод/участок:** `YahooFundamentalsService.cs:480, 547-560, 634-639`.
- **Сценарий:** последний balance-период в USD, более ранний — в EUR, `FinancialCurrency = "EUR"`. Выбирается последний USD-период, проверка валюты не проходит → `TotalAssets`/`TotalLiabilities` остаются `null`, хотя есть более ранний EUR-период.
- **Ожидаемое:** либо агрегаты берутся из последнего периода, совместимого с `FinancialCurrency` (с логированием пропуска), либо правило явно документировано.
- **Фактическое:** возвращается только последний период по дате, несовместимый период обнуляет агрегаты.
- **Последствия:** потеря доступных балансовых агрегатов в смешанной истории.
- **Рекомендация:** выбирать последний период, совместимый с `FinancialCurrency`, при наличии; добавить тест.

---

## 4. TTM Audit

**Реализация:** `TtmCalculator.cs`, `TtmCurrencyGuard.cs`, `YahooFundamentalsService.cs:472-489, 860-917`.

- **4 последовательных квартала:** `RequiredQuarterCount = 4`. `ResolveQuarterSequence` группирует квартальные периоды по дате, требует минимум 4 группы, отбрасывает будущие относительно `asOfUtc` даты, проверяет валидность/неоднозначность идентичности. Для 2–3 кварталов возвращается пустой результат — TTM не рассчитывается.
- **Fiscal identity:** при наличии идентичности у всех 4 кварталов проверяется непрерывность ordinal (`FiscalYear*4 + FiscalQuarter-1`, шаг 1) и строгий порядок дат; смешанное присутствие идентичностей (часть с identity, часть без) запрещено. Без идентичностей — календарная проверка с допуском 14 дней (`Math.Abs` используется только для drift дат, не для FCF).
- **Annual fallback:** отдельный путь `CalculateAnnualFallbackWithSelection`; берётся только последний annual-период, не старше 12 месяцев, не будущий, с проверкой fiscal year по окончанию периода и согласованности с более свежими quarterly-периодами. Annual и quarterly значения не суммируются.
- **Только выбранные периоды:** `TtmCurrencyGuard.Calculate` вызывает единый `TtmCalculator.CalculateWithSelection` и проверяет `selection.SelectedPeriods` (все записи выбранных групп, включая подтверждённые дубликаты на одной дате). Старые периоды в другой валюте не участвуют (тест Scenario 8). `asOfUtc` передаётся один — `fetchedAtUtc` — и в `CalculateIncomeTtm`, и в `CalculateFreeCashFlowTtm`.
- **Согласованность `TtmCalculator` и `TtmCurrencyGuard`:** guard не имеет собственного алгоритма выбора периодов и не пересчитывает значение; при отсутствии значения (`selection.Value == null`) возвращает `RejectionReason.None`, при наличии — требует известную `requiredCurrency` и известную валюту каждого выбранного периода, сравнение `StringComparison.Ordinal`. `GBp`/`GBX`/`GBP` различаются.
- **Дубликаты:** дубликаты с одинаковой валидной fiscal identity включаются в `SelectedPeriods` и проверяются на валюту; при расходящихся значениях `GetConsistentValue` возвращает `null`; при неоднозначной/неполной идентичности последовательность отклоняется.
- **Отдельные наборы Income TTM и FCF TTM:** Income TTM считается только по `legacyPeriods` (timeseries balance/cashflow не влияют); FCF TTM — по `periods.Where(HasCashFlowIndicator)`. Это соответствует требованию.
- **Замечания:** (1) при future-квартале `ResolveQuarterSequence` возвращает `null`, после чего `CalculateWithSelection` может перейти к annual fallback — потенциально менее свежее annual-значение при наличии future-quarter данных; влияние низкое, часовой пояс/часы провайдера. (2) `TtmCurrencyGuard` не проверяет валюту выбранных quarterly-периодов, если значение quarterly отсутствует из-за missing indicator, но затем срабатывает annual fallback — проверяется только annual selection, что логично. (3) Основное поведение TTM соответствует заданию: 4 квартала, запрет 2–3, annual fallback, только выбранные периоды, дубликаты, единый `asOfUtc`.

**Вердикт по TTM:** требования выполнены; критических дефектов в TTM-логике не выявлено.

---

## 5. FCF Audit

**Реализация:** `YahooFundamentalsService.cs:482-489, 834-917`; `YahooFundamentalsTimeseries.cs`; `FundamentalsService.cs:353-356, 475-488`.

- **Приоритет прямого `FreeCashFlow`:** `ResolveFreeCashFlow(OCF, CapEx, reportedFCF)` возвращает `reportedFreeCashFlow`, если оно есть; иначе `OCF + CapEx` только при наличии обоих; иначе `null`. Единая функция используется для legacy (`MergeCashflows`), timeseries (`MergeTimeseriesPeriods`), обновления FCF (`ApplyCashFlowValues`) и `FundamentalsService` (`ResolveProviderFreeCashFlow`).
- **Сохранение знака CapEx:** используется сложение `operatingCashFlow.Value + capitalExpenditures.Value` без `Math.Abs` и без смены знака. Отрицательный CapEx уменьшает FCF; положительный — увеличивает (как пришёл от провайдера). `Math.Abs` в проекте для FCF не используется (только в `TtmCalculator.ValidateQuarterDateProgression` для drift дат).
- **Периоды с OCF+CapEx без прямого FCF:** `HasCashFlowIndicator` возвращает `true` при наличии любого из `OperatingCashFlow`/`CapitalExpenditures`/`FreeCashFlow`; `ResolveFreeCashFlow` вычисляет FCF из OCF+CapEx; такие периоды не исключаются из набора FCF TTM и участвуют в выборе 4 кварталов.
- **Проверка валют только выбранных периодов:** FCF TTM вызывает `TtmCurrencyGuard.Calculate(cashFlowPeriods, x => x.FreeCashFlow, financialCurrency, fetchedAtUtc)`; guard проверяет только `SelectedPeriods`. Старые или balance-only периоды не блокируют расчёт.
- **Legacy vs timeseries:** оба пути вычисляют FCF через общий `ResolveFreeCashFlow`; при наличии новых provider cashflow-данных для существующего периода `ApplyCashFlowValues` перезаписывает FCF результатом provider (включая `null`, чтобы устаревший legacy FCF не сохранялся); в `FundamentalsService.MergePeriod` при `HasCashFlowIndicator(provider)` FCF также перезаписывается.
- **Недостатки:** (1) `ApplyCashFlowValues` сбрасывает legacy FCF в `null`, если provider прислал только один компонент (например, только OCF) без прямого FCF — консервативно и соответствует комментарию, но означает потерю ранее известного FCF; (2) downstream `FundamentalsService` при валютном отказе может сохранить старый `FreeCashFlowTtm`, если в новом ответе нет cashflow-периодов (строки 303–306), что описано в AUD-5.4-03; (3) период только с CapEx или только с OCF участвует в выборе дат и может привести к `null` FCF TTM, что корректно отражает неполноту данных.

**Вердикт по FCF:** требования по приоритету, знаку, `Math.Abs`, OCF+CapEx, выбранным периодам и единству legacy/timeseries выполнены.

---

## 6. Currency Audit

- **`QuoteCurrency`:** только `summaryDetail.currency` (строка 462), нормализуется; при отсутствии/blank — `null`, из `financialData` не заимствуется. Соответствует требованию.
- **`FinancialCurrency`:** приоритет `financialData.financialCurrency` (строка 467); fallback `ResolveFinancialCurrencyFromPeriods` (919–955) требует, чтобы все monetary-периоды имели одну и ту же непустую нормализованную валюту. Плюсы: нет угадывания и смешивания при конфликте. Минусы: чрезмерная строгость (AUD-5.4-05) и блокирующий гейт `financialData` (AUD-5.4-01).
- **`ReportedCurrency`:** legacy statement читает `currencyCode` и `reportedCurrency` (1164–1178), conflict → `false` → statement пропускается; пустая валюта → `null`; при существующей валюте периода и statement без валюты statement пропускается (AUD-5.4-07); conflicting currencies разных statements на одну дату — второй пропускается. Timeseries читает `currencyCode`, нормализует, конфликт balance/cashflow валюты отбрасывает соответствующие значения. Earnings читает `currency`/`currencyCode`/`reportedCurrency` с конфликтом → событие пропускается.
- **`GBp` / `GBX` / `GBP`:** `CurrencyCodeNormalizer` сохраняет `GBp` в точном регистре, `GBX` и `GBP` — раздельные коды; сравнения в новом коде (`TtmCurrencyGuard`, `IsCurrencyMatch`, `MergeTimeseriesPeriods`, `TryReadStatementCurrency`, `YahooFundamentalsTimeseries.PeriodAccumulator`, fallback) — `StringComparison.Ordinal`. Смешивания в новом коде нет. **Но** downstream `FundamentalsService.MergePeriod` использует `OrdinalIgnoreCase` (AUD-5.4-02), что сводит защиту на нет при сохранении snapshot.
- **Отсутствие FX:** конвертации нет нигде; несовместимые значения отбрасываются/не смешиваются, логируются предупреждения. Соответствует требованию.
- **Валидация ISO/длины:** отсутствует (AUD-5.4-06).
- **Legacy `Currency`:** `quoteCurrency ?? financialCurrency` (строка 470), без `defaultKeyStatistics.financialCurrency` (AUD-5.4-09).
- **P/E, P/B:** `PeRatio`/`ForwardPeRatio` из `summaryDetail`, `PbRatio` из `summaryDetail`/`defaultKeyStatistics`, не отключаются при расхождении валют; тесты SAP-сценария подтверждают. Соответствует требованию.
- **`MarketCap`/`EnterpriseValue`:** см. AUD-5.4-08 — фактические источники `summaryDetail.marketCap`, `defaultKeyStatistics.enterpriseValue ?? summaryDetail.enterpriseValue`, валютная семантика не зафиксирована.
- **`financialData`:** `totalRevenue`, `ebitda`, `freeCashflow` идут как fallback TTM только при совместимости `financialDataCurrency` и `financialCurrency`; `totalDebt`, `totalCash` — только при совместимости. При отсутствии `financialData.financialCurrency` и выведенной `FinancialCurrency` всё отбрасывается — AUD-5.4-01. При явном совпадении валют (например, USD/EUR) значения принимаются корректно.

---

## 7. Regression Audit (diff `b68f65a7` → `fb965502`)

**Общий diff:** 11 файлов, +2273 / −264; production-код изменён в `TtmCalculator.cs`, `YahooFundamentalsService.cs`, `YahooFundamentalsTimeseries.cs`, добавлен `TtmCurrencyGuard.cs`; тесты — 6 файлов; отчёт реализации. `FundamentalsService.cs` и EF-модели/миграции в №5.4 не изменялись.

- **Earnings:** изменено поведение `BuildEarningsEvents` (новые `safeSymbol`, чтение валюты из `currency`/`currencyCode`/`reportedCurrency`, пропуск конфликтных записей, защита existing event с unknown currency, `ReportedCurrency` в events). Это выходит за рамки только валютного разделения fundamentals, но обосновано защитой от смешивания. Downstream `FundamentalsService.MergeEarningsEvent` валюту не обрабатывает (AUD-5.4-04). В регрессионном прогоне тесты Earnings проходят.
- **Balance Sheet:** `SelectLatestBalancePeriod` и проверка `useBalanceSheetForSnapshot` теперь Ordinal-сравнивают валюту с `FinancialCurrency`; при совпадении агрегаты заполняются, при расхождении — null с warning. Прежняя привязка к `snapshotCurrency` (quote) заменена на `FinancialCurrency`, что соответствует разделению; побочный эффект — AUD-5.4-11 и AUD-5.4-05.
- **Legacy merge:** `GetOrCreatePeriod` теперь нормализует existing валюту, блокирует conflicting statement и statement без валюты при existing с валютой (AUD-5.4-07). `MergeCashflows` использует `ResolveFreeCashFlow` (приоритет direct FCF, OCF+CapEx). Тесты fixture обновлены: в legacy-statements добавлен `currencyCode: "USD"`, иначе TTM/FCF не рассчитывались бы.
- **Null-preserving merge:** `FundamentalsService` по-прежнему сохраняет существующие значения через `??` при null от provider; для обычных частичных ответов это ожидаемо, но в сочетании с валютным отказом №5.4 приводит к сохранению stale-значений (AUD-5.4-03). Логика `FreeCashFlowTtm` (замена при наличии cashflow-периодов) сохранена и расширена не была.
- **Freshness/completeness:** `FetchedAtUtc`/`IncompleteMetadataTimestamp` и `advanceFetchedAt` не изменялись; `AssessFundamentalsModules` не учитывает валютную фильтрацию (AUD-5.4-10). `IsComplete` и `ModuleReport` могут сообщать о полноте при отброшенных `financialData` значениях.
- **Snapshot update:** `FundamentalsService.UpsertSnapshotAsync` не обновляет `QuoteCurrency`/`FinancialCurrency` и сохраняет stale TTM/долг (AUD-5.4-03).
- **Legacy `Currency`:** `snapshotCurrency = quoteCurrency ?? financialCurrency` — удалён fallback на `defaultKeyStatistics.financialCurrency` (AUD-5.4-09). Для `summaryDetail.currency` присутствующего — без изменений; при split-валютах legacy `Currency` теперь равен quote-валюте (как и раньше, если summaryDetail.currency был), что сохраняет совместимость.
- **P/E и P/B:** не отключаются при расхождении `QuoteCurrency`/`FinancialCurrency`; в старой версии часть валютных тестов ожидала null для TTM при EUR financialData vs USD quote, теперь TTM принимается, если `FinancialCurrency = EUR` и периоды совместимы. Это ожидаемое изменение семантики №5.4, тесты обновлены.
- **Тестовые изменения:** 63 новых теста; изменены ожидания `YahooFundamentalsCashFlowIntegrationTests` (EUR-кварталы теперь дают EUR FCF TTM, а не null), `YahooFundamentalsTimeseriesTests` (SAP-сценарий принимает EUR financialData/TTM, missing quote currency выводит FinancialCurrency и balance-агрегаты), `YahooFundamentalsServiceTests` (добавлены `currencyCode` в legacy fixture; гейт `financialData` без валюты теперь ожидает null — AUD-5.4-01). Регрессий прохождения существующих тестов вне изменённых ожиданий не выявлено.

---

## 8. Test Comparison

### Команды и артефакты

- HEAD (`fb965502`): `dotnet test FinanceApp.Core.Tests/FinanceApp.Core.Tests.csproj --nologo --logger "trx;LogFileName=head.trx"` → **1450 passed / 118 failed / 0 skipped / 1568 total**.
- Baseline (`b68f65a7`, отдельный detached worktree `C:\Users\GR\AppData\Local\Temp\opencode\financeapp-baseline`, затем удалён): аналогичная команда → **1387 passed / 118 failed / 0 skipped / 1505 total**.
- TRX-файлы и CSV падений: `C:\Users\GR\AppData\Local\Temp\opencode\testresults\{head,baseline}.trx`, `head-fails.csv`, `base-fails.csv`.
- Сравнение TRX: **118 = 118**, множества полных имён упавших тестов и первые строки сообщений полностью совпадают; **0 новых, 0 исчезнувших падений**. Разница общего числа тестов +63 — все новые тесты passed.

### Падения по классам (одинаково для HEAD и baseline)

| Класс | Кол-во | Причина (первая строка) |
|---|---:|---|
| `MarketIndicesControllerTests` | 64 | SQLite `near "(": syntax error` (миграции/EnsureCreated SQLite) |
| `TechnicalAnalysisSourceResolverTests` | 16 | SQLite syntax error |
| `SectorsControllerTests` | 10 | SQLite syntax error |
| `YahooQuoteServiceTests` | 7 | `Assert.True() Failure` (date-sensitive, известные 7) |
| `StocksControllerTests` | 4 | 3 SQLite syntax error + 1 `Assert.IsType() Failure` (`Create_UnsupportedExchange_IsRejected`) |
| `StockTrackingStatusTests` | 4 | SQLite syntax error |
| `CatalogStockRefreshRunSchemaConstraintTests` | 3 | SQLite syntax error |
| `StockHistoryLookbackTests` | 3 | SQLite syntax error |
| `StockHistoryRefreshTests` | 2 | SQLite syntax error |
| `StockTechnicalAnalysisScoringTests` | 2 | SQLite syntax error |
| `StockQuoteSnapshotPersistenceServiceTests` | 1 | SQLite syntax error |
| `FinanzenNetQuoteServiceTests` | 1 | `Assert.Equal() Failure: Values differ` (date-sensitive, известный 1) |
| `OrderEventOutboxDispatcherTests` | 1 | DI: `No service for type 'FinanceApp.API.Services.INotificationService'` |

Итого причин: 108 SQLite syntax error, 7 `Assert.True() Failure`, 1 DI (`INotificationService`), 1 `Assert.IsType()` (StocksControllerTests), 1 `Assert.Equal()` (FinanzenNetQuoteServiceTests); 108+7+1+1+1 = 118. Заявление о 118 предсуществующих падениях **подтверждено фактическим прогоном на HEAD и baseline**.

### Полный список упавших тестов (118; одинаков для HEAD и baseline)

- **CatalogStockRefreshRunSchemaConstraintTests (3):** `IncidentPath_CorrectOccurrenceCoexistsWithLegacyRow_AndIsIdempotent`, `Sqlite_AllowsSameBusinessDateAndTimeZone_ForDistinctOccurrenceRunKeys`, `Sqlite_RejectsDuplicateRunKey`.
- **FinanzenNetQuoteServiceTests (1):** `Controller_FinanzenNetPreMarketQuote_ReplacesCurrentPrice`.
- **MarketIndicesControllerTests (64):** `Create_CanExplicitlySetShowInNavigationFalse`, `Create_DefaultsShowInNavigationToTrue_WhenOmitted`, `Create_DuplicateCode_ReturnsConflict`, `Create_WithProviderSymbol_SavesAndReturnsIt`, `Crud_Archive_And_Restore_Work`, `Delete_UsedMarketIndex_ReturnsConflict`, `GetAll_DtoExposesShowInNavigation`, `GetAll_ExcludeArchivedByDefault`, `GetConstituentHistory_ArchivedIndex_AllowsReadForCurrentMember`, `GetConstituentHistory_CurrentCatalogOnlyMember_ReturnsHistoryWithoutTrackingMutation`, `GetConstituentHistory_CurrentTrackedMember_ReturnsHistory`, `GetConstituentHistory_InvalidRangeOrInvalidStockData_ReturnsBadRequest`, `GetConstituentHistory_MissingIndexMissingOrFormerMember_ReturnsNotFound`, `GetConstituentHistoryRefreshJobStatus_MustMatchIndexStockJobAndUnknownReturns404`, `GetConstituentPerformance_24h_WithoutHistoryAndSnapshot_ReturnsInsufficientData`, `GetConstituentPerformance_24h_WithSparseIntradayHistory_ReturnsInsufficientData`, `GetConstituentPerformance_ArchivedIndex_ReturnsData`, `GetConstituentPerformance_EmptyIndex_ReturnsEmptyItems`, `GetConstituentPerformance_FewerThanTwoPoints_ReturnsInsufficientData`, `GetConstituentPerformance_FormerMembersExcluded`, `GetConstituentPerformance_InvalidRange_Returns400`, `GetConstituentPerformance_MissingIndex_Returns404`, `GetConstituentPerformance_NegativeChange_ComputedCorrectly`, `GetConstituentPerformance_NoHistoryPoints_ReturnsInsufficientData`, `GetConstituentPerformance_NormalizesRange`, `GetConstituentPerformance_OneStockMissingData_DoesNotFailOthers`, `GetConstituentPerformance_PositiveChange_ComputedCorrectly`, `GetConstituentPerformance_QuoteUnitMultiplierApplied`, `GetConstituentPerformance_ResponseIncludesCorrectMarketIndexIdAndRange`, `GetConstituentPerformance_StartPriceZero_ReturnsInsufficientData`, `GetConstituentPerformance_UsesChronologicalFirstAndLastPoints`, `GetConstituentPerformance_ZeroChange_ComputedCorrectly`, `GetConstituents_ExposesPersistedDelayedQuoteMetadata`, `GetConstituents_ProjectsSectorAndIndustryFields`, `GetConstituents_UsesStockSectorIdFallbackWhenIndustryMissing`, `GetHistory_InvalidRange_Returns400`, `GetHistory_NoProviderSymbol_Returns422`, `GetHistory_UnknownIndex_Returns404`, `RefreshConstituentHistory_ArchivedIndexOrInvalidStockData_ReturnsError`, `RefreshConstituentHistory_CurrentCatalogOnlyMember_ReturnsAcceptedJobWithoutTrackingMutation`, `RefreshConstituentHistory_DuplicateStarts_ReusesActiveJob`, `RefreshConstituentHistory_MissingOrFormerMember_ReturnsNotFound`, `RefreshConstituentHistory_TrackedMember_ReturnsAccepted`, `RefreshConstituents_BlankIdentifiers_DoNotOverwriteExistingValues`, `RefreshConstituents_InvalidOrMissingIsin_DoesNotPropagateByTickerOnly`, `RefreshConstituents_MapsSectorAndWkn_WithoutInventingIndustry`, `RefreshConstituents_MatchingListing_BackfillsIsinWithoutCreatingDuplicate`, `RefreshConstituents_PartialInput_DoesNotCloseCurrentMemberships`, `RefreshConstituents_PropagatesSectorByValidIsin_ToExistingDistinctListings`, `RefreshConstituents_RepeatedRun_IsIdempotentForStocksMembershipsAndSectors`, `RefreshConstituents_SameIsinDifferentListings_CreatesDistinctStocks`, `RefreshConstituents_SectorPropagation_ConflictingSectorsAreSkippedAndCounted`, `RefreshConstituents_SectorPropagation_IsIdempotentAcrossRuns`, `RefreshConstituents_WithIndustryClassification_DoesNotClearOrOverwriteIndustry`, `RefreshConstituentsHistory_BatchIsSequential_ContinuesAfterFailures_AndStopsOnRateLimit`, `RefreshConstituentsHistory_RejectsDuplicateConcurrentBatch`, `Seed_ContainsAll27RequiredIndices`, `Seed_ProviderSymbols_AreCorrectForKnownIndices`, `Seed_ProviderSymbols_AreUnique_WhereNotNull`, `Update_ChangingProviderSymbol_ClearsOldHistory`, `Update_SameProviderSymbol_PreservesHistory`, `Update_ShowInNavigation_DoesNotAffectArchiveStatus`, `Update_TogglesShowInNavigation_FalseToTrue`, `Update_TogglesShowInNavigation_TrueToFalse`.
- **OrderEventOutboxDispatcherTests (1):** `Cycle_PublishesPendingEvent_AndMarksItProcessed`.
- **SectorsControllerTests (10):** `DeleteSector_WithDirectlyReferencedStocks_ReturnsConflict`, `GetAll_ArchivedFiltering_KeepsDirectSectorCountsAndAvoidsDuplicates`, `GetAll_ConflictingDirectSectorAndIndustrySector_CountsOnlyUnderIndustrySector`, `GetAll_ConsistentIndustryAndDirectSector_IsCountedOnceForSector`, `GetAll_CountsTrackedAndCatalogOnlyStocks`, `GetAll_IndustryClassifiedStocks_CountIndustryAndParentSector`, `GetAll_SectorWithDirectStocksAndNoIndustries_HasNonZeroStockCount`, `GetAll_SerializesStockCountToJsonContract`, `UpdateIndustry_ResponseKeepsIndustryCountSemantics`, `UpdateSector_ResponseUsesSameEffectiveSectorCountSemanticsAsGetAll`.
- **StockHistoryLookbackTests (3):** `RefreshHistoryAsync_AutomaticFullBackfill_UsesAtLeastFiveYearDailyLookbackByDefault`, `RefreshHistoryAsync_DailyInterval_Uses2YearRange`, `RefreshHistoryAsync_FrankfurtDailyInterval_Uses5YearRange`.
- **StockHistoryRefreshTests (2):** `RefreshHistoryAsync_ProviderFailurePreservesExistingHistory`, `RefreshHistoryAsync_RelationalProvider_ReplacesAtomicallyAndDoesNotRepeatProviderCalls`.
- **StockQuoteSnapshotPersistenceServiceTests (1):** `ApplyAsync_ConcurrentOlderAndNewerUpdates_LeaveNewestSnapshotPersisted`.
- **StocksControllerTests (4):** `Create_UnsupportedExchange_IsRejected`, `DeletePermanent_UnexpectedForeignKeyConflict_ReturnsStructuredConflict`, `UpdateEdit_MetadataOnlyEdit_PersistsPriceUnderRelationalTransactionPath`, `UpdatePurchaseCandidatePriority_ValidTrackedUpdate_PersistsAndIsVisibleAfterFreshRequest`.
- **StockTechnicalAnalysisScoringTests (2):** `Service_UsesReadOnlyQueries_WithoutDatabaseWrites`, `ServiceAndEndpoint_NotFound_AndAuthorizationConventions`.
- **StockTrackingStatusTests (4):** `RefreshConstituents_ConflictFreeSnapshot_UsesSingleSaveChangesAndClosesMissing`, `RefreshConstituents_DuplicateKeyDuringSave_Returns409WithoutPartialChanges`, `SqliteRelational_ConstituentInsert_PersistsCatalogOnlyNotTracked`, `SqliteRelational_StandardCreate_PersistsTracked`.
- **TechnicalAnalysisSourceResolverTests (16):** `ResolveAsync_BothRequestedAndSelectedIds_AreCorrect`, `ResolveAsync_CandidateWithMoreHistory_WinsOverLess`, `ResolveAsync_DifferentIsin_DoesNotMatch`, `ResolveAsync_FreshnessTieBreaker`, `ResolveAsync_InsufficientOwnHistory_FallsBackToSameIsin`, `ResolveAsync_InvalidIsin_DoesNotEnableFallback`, `ResolveAsync_IsinNormalization_CaseInsensitive`, `ResolveAsync_MissingIsin_NoFallback`, `ResolveAsync_NoCandidatesWithUsableHistory_ReturnsNoSuitable`, `ResolveAsync_NoUsableHistory_ReturnsNoSuitableHistory`, `ResolveAsync_RealSchema_AllowsSameNormalizedIsinAcrossListings`, `ResolveAsync_SameTicker_DifferentIsin_DoesNotMatch`, `ResolveAsync_StableIdTieBreaker`, `ResolveAsync_StockNotFound_ReturnsNotFound`, `ResolveAsync_SufficientOwnHistory_ReturnsOwnHistory`, `ResolveAsync_UsesBoundedQueryCount_ForSameIsinRanking`.
- **YahooQuoteServiceTests (7):** `GetQuoteAsync_CandleCloseIsNull_FallsBackToMeta`, `GetQuoteAsync_CandleNewerThanMeta_UsesCandlePriceAndTimestamp`, `GetQuoteAsync_CandleTimestampInFuture_IsRejected_MetaUsed`, `GetQuoteAsync_CandleWithZeroClose_IsSkipped`, `GetQuoteAsync_MetaNewerThanCandle_UsesMetaPriceAndTimestamp`, `GetQuoteAsync_MismatchedArrayLengths_UsesAlignedPrefix`, `GetQuoteAsync_NoCandleData_FallsBackToMeta`.

Все падения предсуществующие, не связаны с №5.4; 8 date-sensitive тестов (`YahooQuoteServiceTests` 7 + `FinanzenNetQuoteServiceTests` 1) описаны в `AGENTS.md`.

### Сборки и окружение

- `dotnet build FinanceApp.API/FinanceApp.API.csproj --nologo -v q`: успешно, 0 warning / 0 error.
- `dotnet build C:\Projekts\FinanceApp\FinanceApp.Blazor\FinanceApp.Blazor.csproj --nologo -v q`: успешно, 0 warning / 0 error.
- После проверок процессы `FinanceApp.API`/`FinanceApp.Blazor` не запущены; порты 5000/5057/7005 свободны; tracked-изменений нет; временный baseline worktree удалён.

---

## 9. Deploy Status

- **Workflow:** `.github/workflows/deploy.yml`, триггер push в `main`, job `Deploy to production` на `ubuntu-latest`, шаги: Configure SSH → Clean stale deploy artifacts → Deploy (`/usr/local/sbin/financeapp-deploy.sh` по SSH) → Complete job.
- **Run для `fb965502`:** `https://github.com/GeorgiyR/FinanceApp/actions/runs/52464198800` — `completed / success`, `head_sha = fb965502f510e9c34a3064fe671e7119dbf450f1`, создан 2026-12-29T06:25:19Z, завершён 06:37:52Z; job `162300086226`: все 5 шагов `success`, шаг Deploy 06:25:30Z → 06:37:50Z.
- **Соседние run:** `52463842987` для `dbb538b2` — success (06:22:45Z → 06:25:05Z); `52383005880` для baseline `b68f65a7` — success (2026-12-28). Push в `origin/main` указывает на `fb965502`.
- **Ограничения проверки:** логи run без авторизации недоступны (GitHub API вернул HTTP 403), GitHub Deployments API для SHA пуст (count=0), combined status `pending` (0 статусов); серверный URL `vmd2053s8.ontaboserver.net` не резолвится из окружения аудита. Поэтому **успешный CI-run подтверждает завершение workflow, но фактический SHA, собранный/развёрнутый на сервере, независимо не подтверждён**; для доказательства нужен доступ к логам run или проверка на сервере.
- **Миграция №5.3:** `FinanceApp.Data/Migrations/20261228164305_AddCurrencySplitToFundamentals.cs`. В `financeapp-deploy.sh` миграции EF не применяются (по `AGENTS.md` и workflow). Успешный Deploy №5.4 **не доказывает**, что миграция №5.3 применена к production-БД. Необходима отдельная проверка/применение миграции на сервере; при ручном SQL обязательно добавить запись в `__EFMigrationsHistory`. Аудит миграцию не применял и Deploy повторно не запускал.
- **Порты/процессы:** после проверок порты 5000/5057/7005 свободны, процессы не оставлены.

---

## 10. Заключение

**Соответствие требованиям №5.4:**

| Блок требований | Статус |
|---|---|
| `QuoteCurrency` из `summaryDetail.currency`, без заимствования | Выполнено |
| `FinancialCurrency` из `financialData.financialCurrency` + fallback по периодам | Выполнено с замечаниями (AUD-5.4-01, 05) |
| `ReportedCurrency` (`currencyCode`/`reportedCurrency`, конфликты, отсутствие) | Выполнено в новом коде; downstream merge не согласован (AUD-5.4-02, 04, 07) |
| `GBp`/`GBX`/`GBP` раздельны, FX отсутствует | Выполнено в новом коде; downstream `OrdinalIgnoreCase` (AUD-5.4-02) |
| TTM: 4 квартала, запрет 2–3, annual fallback, выбранные периоды, дубликаты, `asOfUtc`, guard | Выполнено |
| FCF: приоритет direct FCF, OCF+CapEx, знак, без `Math.Abs`, фильтр периодов, legacy/timeseries | Выполнено |
| `financialData`: `totalRevenue`, `ebitda`, `totalDebt`, `freecashflow`, P/E, P/B | Основное выполнено; гейт при отсутствии `financialData.financialCurrency` — дефект/регрессия (AUD-5.4-01); P/E, P/B сохранены |
| `MarketCap`/`EnterpriseValue` | Фактические источники проверены; валютная семантика не зафиксирована (AUD-5.4-08) |
| Регрессии (Earnings, Balance, legacy merge, null-preserving, freshness, snapshot, legacy Currency) | Выявлены проблемы в downstream сохранении и совместимости (AUD-5.4-02…04, 07, 09–11) |
| Тесты | 63 новых passed; полный прогон 1450/118/0/1568 vs baseline 1387/118/0/1505; 0 новых падений, 118 предсуществующих подтверждены |
| Сборки | API и Blazor: 0 ошибок / 0 предупреждений |
| Deploy/миграция | Run `52464198800` success для `fb965502`; фактический SHA на сервере не подтверждён без логов; миграция №5.3 деплоем не применяется — нужна отдельная проверка на сервере |

**Итог:** реализация №5.4 в части TTM/FCF/валютного разделения в `YahooFundamentalsService`/`TtmCalculator`/`TtmCurrencyGuard` в основном корректна и хорошо покрыта тестами, однако из-за трёх High-проблем (потеря `financialData` при выведенной `FinancialCurrency`; смешивание валют в downstream `FundamentalsService.MergePeriod`; неустранённые устаревшие/неразмеченные значения и валюты при обновлении существующего snapshot) **№5.4 нельзя считать полностью завершённым**. Требуется исправление High-проблем и повторная проверка; Medium/Low-замечания желательно закрыть в том же цикле.

---

## 11. Рекомендуемые следующие действия

1. **Исправить AUD-5.4-01:** принимать `financialData` показатели при известной `FinancialCurrency`, выведенной по периодам, если нет явного конфликта `financialDataCurrency`; переписать Scenario 4 и `GetFundamentalsAsync_FinancialDataWithoutCurrency_OmitsUncurrenciedValues` (проверять реально неизвестную валюту), добавить тест на отсутствие `financialData.financialCurrency` + выведенную EUR.
2. **Исправить AUD-5.4-02:** в `FundamentalsService.MergePeriod` нормализовать валюты `CurrencyCodeNormalizer`, сравнивать `Ordinal`, блокировать merge при null-валюте с любой стороны (кроме случая, когда existing пуст и валюта provider задаёт период), не переразмечать existing-значения; добавить тесты на `GBp`/`GBP`, null-provider, null-existing.
3. **Исправить AUD-5.4-03:** в `UpsertSnapshotAsync` обновлять `QuoteCurrency`/`FinancialCurrency` при наличии; при смене валюты или валютном отказе не сохранять старые TTM/`TotalDebt`/`CashAndEquivalents` через `??`, а перезаписывать/очищать согласованно; покрыть тестами обновления existing snapshot.
4. **Исправить AUD-5.4-04:** добавить в `MergeEarningsEvent` нормализацию и проверку `ReportedCurrency` (Ordinal, null-safe) с блокировкой конфликтующего merge; тесты на конфликт валют Earnings.
5. **Смягчить/уточнить AUD-5.4-05:** ограничить fallback `FinancialCurrency` релевантным окном периодов (последние 4 квартала + последний annual) либо синхронизировать правило с timeseries; добавить тест на старый период в другой валюте.
6. **Закрыть AUD-5.4-06:** валидировать формат валюты (ISO/длина ≤ 8 с учётом `GBp`/`GBX`), отклонять некорректные значения с warning; тесты на длинные/невалидные строки.
7. **Пересмотреть AUD-5.4-07:** принимать legacy statement без валюты при уже известной валюте периода (без переразметки), сохраняя блокировку при реальном конфликте; тест на income+cashflow с валютой только в income.
8. **Зафиксировать AUD-5.4-08:** явно определить и задокументировать валютную семантику `MarketCap`/`EnterpriseValue` (и при необходимости добавить поля/проверки); тест на split-валюты.
9. **Решить AUD-5.4-09…11:** вернуть/явно задокументировать legacy-fallback `defaultKeyStatistics.financialCurrency` для `Currency`; согласовать module report/completeness с валютной фильтрацией; выбирать последний balance-период, совместимый с `FinancialCurrency`.
10. **После исправлений:** остановить процессы, пересобрать API и Blazor, прогнать полный `FinanceApp.Core.Tests`, сравнить с baseline (118 предсуществующих падений должны сохраниться, новых быть не должно), проверить в браузере/Playwright desktop и tablet viewport при необходимости.
11. **Deploy/БД:** проверить, что миграция `20261228164305_AddCurrencySplitToFundamentals` фактически применена к production-БД (deploy-скрипт её не применяет); при ручном применении SQL добавить запись в `__EFMigrationsHistory`. Повторный Deploy запускать только после исправлений; для подтверждения SHA на сервере проверить логи run или сервер.
