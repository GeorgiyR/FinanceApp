# Задание №5.3 — Реализация: разделение валют в моделях Fundamentals

**Дата:** 2026-12-28  
**Ветка:** `main`  
**Базовый коммит:** `21eddf27e22ed011f017bd685e05430f3c304379`  
**Основание:** исследования №5.1 и №5.2

## 1. Что сделано

- Добавлены nullable-поля валют:
  - `CompanyFundamentalsSnapshot.QuoteCurrency` — валюта рыночных/котировочных метрик (`MarketCap`, `EnterpriseValue`);
  - `CompanyFundamentalsSnapshot.FinancialCurrency` — валюта фундаментальных финансовых метрик;
  - `EarningsEvent.ReportedCurrency` — валюта денежных полей earnings-события (`RevenueEstimate`, `RevenueReported`).
- `CompanyFundamentalsSnapshot.Currency` сохранён без изменений для обратной совместимости, помечен в XML-документации как deprecated (без атрибута `[Obsolete]`, чтобы не создавать предупреждения в существующих проектах).
- Автоматическое заполнение новых полей из старого `Currency` не выполняется; существующие финансовые значения не менялись.
- `FinancialPeriod.ReportedCurrency` не менялся (схема и правила заполнения/слияния прежние).
- Создан общий детерминированный helper `FinanceApp.Core.Services.CurrencyCodeNormalizer.Normalize(string?)`:
  - `null`/пустая строка/пробелы → `null`;
  - обрезка пробелов по краям;
  - обычные коды приводятся к верхнему регистру (`" usd "` → `"USD"`);
  - `GBp` сохраняется в каноническом написании и не превращается в `GBP`; `GBX` остаётся `GBX`;
  - значения по умолчанию не подставляются, FX/пересчёт единиц не выполняются.
- EF Core-конфигурация (`AppDbContext`): новые поля — `HasMaxLength(8)` (MySQL `varchar(8)`), nullable, без default/backfill.
- Подготовлена EF Core migration `20261228164305_AddCurrencySplitToFundamentals`:
  - `Up`: три `AddColumn<string>` (`FundamentalsSnapshots.FinancialCurrency`, `FundamentalsSnapshots.QuoteCurrency`, `EarningsEvents.ReportedCurrency`), nullable, `varchar(8)`;
  - `Down`: удаление только этих трёх колонок;
  - нет `UPDATE`/backfill/`DEFAULT`, таблица `FinancialPeriods` не затрагивается.
- Миграция **не применялась** к production и локальной БД в рамках задания; данные не изменялись.

## 2. Изменённые/созданные файлы

| Файл | Изменение |
|---|---|
| `FinanceApp.Core/Models/CompanyFundamentalsSnapshot.cs` | `QuoteCurrency`, `FinancialCurrency`, XML-пометка deprecated для `Currency` |
| `FinanceApp.Core/Models/EarningsEvent.cs` | `ReportedCurrency` |
| `FinanceApp.Core/Services/CurrencyCodeNormalizer.cs` | новый helper нормализации валют |
| `FinanceApp.Data/Data/AppDbContext.cs` | `HasMaxLength(8)` для трёх новых полей |
| `FinanceApp.Data/Migrations/20261228164305_AddCurrencySplitToFundamentals.cs` | новая миграция (`Up`/`Down`) |
| `FinanceApp.Data/Migrations/20261228164305_AddCurrencySplitToFundamentals.Designer.cs` | сгенерированный design-time снимок |
| `FinanceApp.Data/Migrations/AppDbContextModelSnapshot.cs` | обновлённый model snapshot |
| `FinanceApp.Core.Tests/CurrencyCodeNormalizerTests.cs` | unit-тесты нормализации |
| `FinanceApp.Core.Tests/FundamentalsCurrencySchemaTests.cs` | тесты модели, миграции (Up/Down) и EF round-trip |

## 3. Проверка

- `dotnet test FinanceApp.Core.Tests --filter "FullyQualifiedName~CurrencyCodeNormalizerTests|FullyQualifiedName~FundamentalsCurrencySchemaTests"` — 26/26 успешно.
- `dotnet test FinanceApp.Core.Tests --filter "FullyQualifiedName~FinancialPeriodCashFlowPersistenceTests|FullyQualifiedName~MigrationDiscoveryTests"` — успешно.
- `dotnet build FinanceApp.Blazor/FinanceApp.Blazor.csproj --nologo -v q` — успешно, 0 предупреждений/ошибок.
- Полный прогон `dotnet test FinanceApp.Core.Tests --nologo`: 1387 успешно, 118 падений — все падения относятся к существующим несвязанным проблемам окружения/базы (в основном SQLite `EnsureCreated` с MySQL-дефолтами `CURRENT_TIMESTAMP(6)`/`UTC_TIMESTAMP(6)`, 8 известных date-sensitive тестов `YahooQuoteServiceTests`/`FinanzenNetQuoteServiceTests`, DI-регистрация в `OrderEventOutboxDispatcherTests`). Новые тесты и тесты Fundamentals не затронуты.

## 4. Что не делалось (следующие этапы)

- Логика получения/слияния Yahoo (`YahooFundamentalsService`, `YahooFundamentalsTimeseries`), `TtmCalculator`, `FundamentalsService`, `MergeEarningsEvent`, `BuildEarningsEvents`, API/DTO, React/Blazor — не изменялись.
- Миграция не применялась к серверу/БД; при последующем применении на сервере — вручную с записью в `__EFMigrationsHistory` (миграции деплоем не применяются).
