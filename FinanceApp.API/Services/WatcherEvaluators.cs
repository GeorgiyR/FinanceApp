using System.Text.Json;
using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

public sealed record WatcherParameterDescriptor(
    string Name,
    string Label,
    string ValueType,
    bool Required,
    string? DefaultValue,
    string? Description);

public sealed record WatcherTypeDescriptor(
    string Type,
    string Name,
    string Description,
    bool RequiresPosition,
    IReadOnlyList<WatcherParameterDescriptor> Parameters);

public sealed record WatcherValidationResult(bool IsValid, string? Error)
{
    public static WatcherValidationResult Success { get; } = new(true, null);
    public static WatcherValidationResult Fail(string error) => new(false, error);
}

public sealed record WatcherEvaluationContext(
    PriceWatcher Watcher,
    Stock Stock,
    PortfolioItem? Position,
    DateTime Now);

public sealed record WatcherEvaluationResult(
    bool Triggered,
    bool ShouldPause,
    string? Message,
    decimal? ReferenceValue,
    decimal? TriggeredValue,
    bool UpdateReference)
{
    public static WatcherEvaluationResult NotTriggered(decimal? referenceValue = null) =>
        new(false, false, null, referenceValue, null, false);

    public static WatcherEvaluationResult Pause(string reason) =>
        new(false, true, reason, null, null, false);
}

/// <summary>
/// Strategy for one watcher type. Adding a new type means adding an evaluator,
/// registering it in DI and (optionally) exposing its descriptor through the catalog.
/// </summary>
public interface IWatcherEvaluator
{
    WatcherTypeDescriptor Descriptor { get; }
    WatcherValidationResult Validate(PriceWatcher watcher, PortfolioItem? position);
    WatcherEvaluationResult Evaluate(WatcherEvaluationContext context);
}

internal static class WatcherParameters
{
    public static bool TryParse(string? json, out JsonElement root, out string? error)
    {
        root = default;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Параметры наблюдения не заданы.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Параметры наблюдения должны быть JSON-объектом.";
                return false;
            }

            root = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            error = "Параметры наблюдения содержат некорректный JSON.";
            return false;
        }
    }

    public static string? GetString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    public static decimal? GetDecimal(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out number))
        {
            return number;
        }

        return null;
    }

    public static string Normalize(string? value) => (value ?? string.Empty).Trim();
}

public sealed class PriceTargetWatcherEvaluator : IWatcherEvaluator
{
    public const string TypeName = "PriceTarget";
    public const string DirectionAbove = "Above";
    public const string DirectionBelow = "Below";

    public WatcherTypeDescriptor Descriptor { get; } = new(
        TypeName,
        "Целевая цена",
        "Уведомить при достижении целевой цены. Направление задаётся отдельно и по умолчанию зависит от стороны.",
        RequiresPosition: false,
        new[]
        {
            new WatcherParameterDescriptor("side", "Сторона", "select:Buy,Sell", true, "Buy",
                "Сторона наблюдения: покупка или продажа."),
            new WatcherParameterDescriptor("targetPrice", "Целевая цена", "number", true, null,
                "Цена, при достижении которой нужно уведомить."),
            new WatcherParameterDescriptor("direction", "Направление срабатывания", "select:Above,Below", false, null,
                "Above — цена не ниже целевой; Below — цена не выше целевой. По умолчанию покупка срабатывает не выше, продажа — не ниже."),
        });

    public WatcherValidationResult Validate(PriceWatcher watcher, PortfolioItem? position)
    {
        if (!WatcherParameters.TryParse(watcher.ParametersJson, out var root, out var error))
        {
            return WatcherValidationResult.Fail(error!);
        }

        var side = WatcherParameters.Normalize(WatcherParameters.GetString(root, "side"));
        if (!string.Equals(side, nameof(OrderSide.Buy), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(side, nameof(OrderSide.Sell), StringComparison.OrdinalIgnoreCase))
        {
            return WatcherValidationResult.Fail("Сторона должна быть Buy или Sell.");
        }

        var targetPrice = WatcherParameters.GetDecimal(root, "targetPrice");
        if (targetPrice is not > 0m)
        {
            return WatcherValidationResult.Fail("Целевая цена должна быть больше нуля.");
        }

        var direction = WatcherParameters.Normalize(WatcherParameters.GetString(root, "direction"));
        if (!string.IsNullOrEmpty(direction)
            && !string.Equals(direction, DirectionAbove, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(direction, DirectionBelow, StringComparison.OrdinalIgnoreCase))
        {
            return WatcherValidationResult.Fail("Направление срабатывания должно быть Above или Below.");
        }

        if (string.Equals(side, nameof(OrderSide.Sell), StringComparison.OrdinalIgnoreCase)
            && (position is null || position.Quantity <= 0m))
        {
            return WatcherValidationResult.Fail(
                "Для наблюдения за продажей акция должна находиться в позиции портфеля.");
        }

        return WatcherValidationResult.Success;
    }

    public WatcherEvaluationResult Evaluate(WatcherEvaluationContext context)
    {
        if (!WatcherParameters.TryParse(context.Watcher.ParametersJson, out var root, out _))
        {
            return WatcherEvaluationResult.NotTriggered();
        }

        var side = WatcherParameters.Normalize(WatcherParameters.GetString(root, "side"));
        var targetPrice = WatcherParameters.GetDecimal(root, "targetPrice");
        var currentPrice = context.Stock.CurrentPrice;

        if (targetPrice is not > 0m || currentPrice <= 0m)
        {
            return WatcherEvaluationResult.NotTriggered(targetPrice);
        }

        if (string.Equals(side, nameof(OrderSide.Sell), StringComparison.OrdinalIgnoreCase)
            && (context.Position is null || context.Position.Quantity <= 0m))
        {
            return WatcherEvaluationResult.Pause(
                "Акция больше не находится в позиции портфеля, наблюдение за продажей приостановлено.");
        }

        var isAbove = ResolveIsAbove(side, WatcherParameters.GetString(root, "direction"));
        var triggered = isAbove
            ? currentPrice >= targetPrice.Value
            : currentPrice <= targetPrice.Value;

        if (!triggered)
        {
            return WatcherEvaluationResult.NotTriggered(targetPrice);
        }

        var ticker = context.Stock.Ticker;
        var comparison = isAbove ? "≥" : "≤";
        var message = $"Цена {ticker} {currentPrice:F2} {comparison} целевой {targetPrice.Value:F2}.";

        return new WatcherEvaluationResult(
            Triggered: true,
            ShouldPause: false,
            Message: message,
            ReferenceValue: targetPrice,
            TriggeredValue: currentPrice,
            UpdateReference: false);
    }

    public static bool ResolveIsAbove(string? side, string? direction)
    {
        var normalizedDirection = WatcherParameters.Normalize(direction);
        if (string.Equals(normalizedDirection, DirectionAbove, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(normalizedDirection, DirectionBelow, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(side, nameof(OrderSide.Sell), StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class DrawdownPercentWatcherEvaluator : IWatcherEvaluator
{
    public const string TypeName = "DrawdownPercent";
    public const string AverageBuyPriceReference = "AverageBuyPrice";
    public const string FixedPriceReference = "FixedPrice";
    public const string MaxSinceCreatedReference = "MaxSinceCreated";

    public WatcherTypeDescriptor Descriptor { get; } = new(
        TypeName,
        "Просадка от цены покупки",
        "Уведомить, когда цена упадёт на заданный процент от опорной цены.",
        RequiresPosition: false,
        new[]
        {
            new WatcherParameterDescriptor("thresholdPercent", "Порог просадки, %", "number", true, "10",
                "На сколько процентов цена должна упасть ниже опорной."),
            new WatcherParameterDescriptor("referenceType", "Опорная цена", "select:AverageBuyPrice,FixedPrice,MaxSinceCreated",
                false, AverageBuyPriceReference,
                "AverageBuyPrice — средняя цена позиции; FixedPrice — заданная цена; MaxSinceCreated — максимум с момента создания."),
            new WatcherParameterDescriptor("referencePrice", "Фиксированная опорная цена", "number", false, null,
                "Используется только при referenceType = FixedPrice."),
        });

    public WatcherValidationResult Validate(PriceWatcher watcher, PortfolioItem? position)
    {
        if (!WatcherParameters.TryParse(watcher.ParametersJson, out var root, out var error))
        {
            return WatcherValidationResult.Fail(error!);
        }

        var threshold = WatcherParameters.GetDecimal(root, "thresholdPercent");
        if (threshold is not > 0m || threshold > 100m)
        {
            return WatcherValidationResult.Fail("Порог просадки должен быть больше 0 и не более 100%.");
        }

        var referenceType = WatcherParameters.Normalize(
            WatcherParameters.GetString(root, "referenceType"));
        if (string.IsNullOrWhiteSpace(referenceType))
        {
            referenceType = AverageBuyPriceReference;
        }

        switch (referenceType)
        {
            case AverageBuyPriceReference:
                if (position is null || position.Quantity <= 0m)
                {
                    return WatcherValidationResult.Fail(
                        "Для просадки от средней цены покупки акция должна находиться в позиции портфеля.");
                }
                if (position.BuyPrice <= 0m)
                {
                    return WatcherValidationResult.Fail(
                        "У позиции не задана средняя цена покупки.");
                }
                break;

            case FixedPriceReference:
                if (WatcherParameters.GetDecimal(root, "referencePrice") is not > 0m)
                {
                    return WatcherValidationResult.Fail(
                        "Для фиксированной опорной цены укажите referencePrice больше нуля.");
                }
                break;

            case MaxSinceCreatedReference:
                break;

            default:
                return WatcherValidationResult.Fail(
                    "referenceType должен быть AverageBuyPrice, FixedPrice или MaxSinceCreated.");
        }

        return WatcherValidationResult.Success;
    }

    public WatcherEvaluationResult Evaluate(WatcherEvaluationContext context)
    {
        if (!WatcherParameters.TryParse(context.Watcher.ParametersJson, out var root, out _))
        {
            return WatcherEvaluationResult.NotTriggered();
        }

        var threshold = WatcherParameters.GetDecimal(root, "thresholdPercent") ?? 10m;
        var referenceType = WatcherParameters.Normalize(
            WatcherParameters.GetString(root, "referenceType"));
        if (string.IsNullOrWhiteSpace(referenceType))
        {
            referenceType = AverageBuyPriceReference;
        }

        var currentPrice = context.Stock.CurrentPrice;
        if (currentPrice <= 0m)
        {
            return WatcherEvaluationResult.NotTriggered();
        }

        decimal referencePrice;
        var updateReference = false;

        switch (referenceType)
        {
            case AverageBuyPriceReference:
                if (context.Position is null || context.Position.Quantity <= 0m)
                {
                    return WatcherEvaluationResult.Pause(
                        "Акция больше не находится в позиции портфеля, наблюдение приостановлено.");
                }

                referencePrice = context.Position.BuyPrice;
                break;

            case FixedPriceReference:
                referencePrice = WatcherParameters.GetDecimal(root, "referencePrice") ?? 0m;
                break;

            case MaxSinceCreatedReference:
                var previousMax = context.Watcher.ReferenceValue;
                referencePrice = previousMax is > 0m
                    ? Math.Max(previousMax.Value, currentPrice)
                    : currentPrice;
                updateReference = referencePrice != previousMax;
                break;

            default:
                return WatcherEvaluationResult.NotTriggered();
        }

        if (referencePrice <= 0m)
        {
            return WatcherEvaluationResult.NotTriggered();
        }

        var drawdownPercent = (referencePrice - currentPrice) / referencePrice * 100m;
        if (drawdownPercent < threshold)
        {
            return new WatcherEvaluationResult(
                Triggered: false,
                ShouldPause: false,
                Message: null,
                ReferenceValue: referencePrice,
                TriggeredValue: drawdownPercent,
                UpdateReference: updateReference);
        }

        var message =
            $"Цена {context.Stock.Ticker} {currentPrice:F2} ниже опорной {referencePrice:F2} " +
            $"на {drawdownPercent:F2}% (порог {threshold:F2}%).";

        return new WatcherEvaluationResult(
            Triggered: true,
            ShouldPause: false,
            Message: message,
            ReferenceValue: referencePrice,
            TriggeredValue: drawdownPercent,
            UpdateReference: updateReference);
    }
}

public sealed class DailyChangePercentWatcherEvaluator : IWatcherEvaluator
{
    public const string TypeName = "DailyChangePercent";

    public WatcherTypeDescriptor Descriptor { get; } = new(
        TypeName,
        "Дневное изменение",
        "Уведомить, когда дневное изменение цены превысит заданный процент.",
        RequiresPosition: false,
        new[]
        {
            new WatcherParameterDescriptor("thresholdPercent", "Порог изменения, %", "number", true, "5",
                "Абсолютное значение дневного изменения."),
            new WatcherParameterDescriptor("direction", "Направление", "select:Drop,Rise", true, "Drop",
                "Drop — падение; Rise — рост."),
        });

    public WatcherValidationResult Validate(PriceWatcher watcher, PortfolioItem? position)
    {
        if (!WatcherParameters.TryParse(watcher.ParametersJson, out var root, out var error))
        {
            return WatcherValidationResult.Fail(error!);
        }

        var threshold = WatcherParameters.GetDecimal(root, "thresholdPercent");
        if (threshold is not > 0m || threshold > 100m)
        {
            return WatcherValidationResult.Fail("Порог дневного изменения должен быть больше 0 и не более 100%.");
        }

        var direction = WatcherParameters.Normalize(WatcherParameters.GetString(root, "direction"));
        if (!string.Equals(direction, "Drop", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(direction, "Rise", StringComparison.OrdinalIgnoreCase))
        {
            return WatcherValidationResult.Fail("Направление должно быть Drop или Rise.");
        }

        return WatcherValidationResult.Success;
    }

    public WatcherEvaluationResult Evaluate(WatcherEvaluationContext context)
    {
        if (!WatcherParameters.TryParse(context.Watcher.ParametersJson, out var root, out _))
        {
            return WatcherEvaluationResult.NotTriggered();
        }

        var threshold = WatcherParameters.GetDecimal(root, "thresholdPercent") ?? 5m;
        var direction = WatcherParameters.Normalize(WatcherParameters.GetString(root, "direction"));
        var changePercent = context.Stock.CurrentPriceChangePercent;

        if (changePercent is null || context.Stock.CurrentPrice <= 0m)
        {
            return WatcherEvaluationResult.NotTriggered();
        }

        var isDrop = string.Equals(direction, "Drop", StringComparison.OrdinalIgnoreCase);
        var triggered = isDrop
            ? changePercent.Value <= -threshold
            : changePercent.Value >= threshold;

        var previousClose = context.Stock.CurrentPrice - (context.Stock.CurrentPriceChange ?? 0m);
        if (!triggered)
        {
            return new WatcherEvaluationResult(
                Triggered: false,
                ShouldPause: false,
                Message: null,
                ReferenceValue: previousClose > 0m ? previousClose : null,
                TriggeredValue: changePercent,
                UpdateReference: false);
        }

        var verb = isDrop ? "упала" : "выросла";
        var message =
            $"Цена {context.Stock.Ticker} {verb} за день на {Math.Abs(changePercent.Value):F2}% " +
            $"(порог {threshold:F2}%).";

        return new WatcherEvaluationResult(
            Triggered: true,
            ShouldPause: false,
            Message: message,
            ReferenceValue: previousClose > 0m ? previousClose : null,
            TriggeredValue: changePercent,
            UpdateReference: false);
    }
}
