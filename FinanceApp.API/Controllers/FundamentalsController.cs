using System.Security.Claims;
using FinanceApp.API.Models;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/Stocks/{stockId}/fundamentals")]
[Authorize]
public class FundamentalsController : ControllerBase
{
    private readonly IFundamentalsService _fundamentalsService;
    private readonly AppDbContext _context;

    public FundamentalsController(IFundamentalsService fundamentalsService, AppDbContext context)
    {
        _fundamentalsService = fundamentalsService;
        _context = context;
    }

    [HttpGet]
    public async Task<ActionResult<FundamentalsResponse>> Get(int stockId, CancellationToken ct)
    {
        try
        {
            var result = await _fundamentalsService.GetFundamentalsAsync(stockId, ct);
            return Ok(ToResponse(stockId, result));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost("refresh")]
    public async Task<ActionResult<FundamentalsResponse>> Refresh(int stockId, CancellationToken ct)
    {
        var stock = await _context.Stocks.FindAsync([stockId], ct);
        if (stock is null) return NotFound();

        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var allowed = await _context.UserTrackedStocks
                          .AnyAsync(x => x.UserId == userId && x.StockId == stockId, ct)
                      || await _context.PortfolioItems
                          .AnyAsync(x => x.StockId == stockId && x.Portfolio.UserId == userId, ct);
        if (!allowed)
        {
            return StatusCode(StatusCodes.Status409Conflict,
                "Обновление фундаментальных данных недоступно для каталожных акций. Добавьте акцию в отслеживаемые.");
        }

        try
        {
            var result = await _fundamentalsService.RefreshFundamentalsAsync(stockId, ct);
            return Ok(ToResponse(stockId, result));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    private static FundamentalsResponse ToResponse(int stockId, FundamentalsResult result)
    {
        var snapshot = result.Snapshot;
        return new FundamentalsResponse
        {
            StockId = stockId,
            State = result.State.ToString(),
            WarningMessage = result.WarningMessage,
            Snapshot = snapshot is null
                ? null
                : new FundamentalsSnapshotDto
                {
                    Id = snapshot.Id,
                    SourceSymbol = snapshot.SourceSymbol,
                    MarketCap = snapshot.MarketCap,
                    EnterpriseValue = snapshot.EnterpriseValue,
                    TotalDebt = snapshot.TotalDebt,
                    CashAndEquivalents = snapshot.CashAndEquivalents,
                    RevenueTtm = snapshot.RevenueTtm,
                    NetIncomeTtm = snapshot.NetIncomeTtm,
                    EbitdaTtm = snapshot.EbitdaTtm,
                    OperatingIncomeTtm = snapshot.OperatingIncomeTtm,
                    FreeCashFlowTtm = snapshot.FreeCashFlowTtm,
                    TotalAssets = snapshot.TotalAssets,
                    TotalLiabilities = snapshot.TotalLiabilities,
                    PeRatio = snapshot.PeRatio,
                    ForwardPeRatio = snapshot.ForwardPeRatio,
                    PbRatio = snapshot.PbRatio,
                    DividendYield = snapshot.DividendYield,
                    Currency = snapshot.Currency,
                    Source = snapshot.Source,
                    AsOfDate = snapshot.AsOfDate,
                    FetchedAtUtc = snapshot.FetchedAtUtc
                },
            Periods = snapshot is null
                ? Array.Empty<FinancialPeriodDto>()
                : snapshot.Periods
                    .OrderByDescending(x => x.PeriodEndDate)
                    .ThenByDescending(x => x.PeriodType)
                    .Select(x => new FinancialPeriodDto
                    {
                        Id = x.Id,
                        PeriodType = x.PeriodType.ToString(),
                        FiscalYear = x.FiscalYear,
                        FiscalQuarter = x.FiscalQuarter,
                        PeriodEndDate = x.PeriodEndDate,
                        ReportedCurrency = x.ReportedCurrency,
                        Revenue = x.Revenue,
                        OperatingIncome = x.OperatingIncome,
                        NetIncome = x.NetIncome,
                        EpsReported = x.EpsReported,
                        EpsEstimate = x.EpsEstimate,
                        Ebitda = x.Ebitda,
                        TotalDebt = x.TotalDebt,
                        TotalAssets = x.TotalAssets,
                        TotalLiabilities = x.TotalLiabilities,
                        OperatingCashFlow = x.OperatingCashFlow,
                        CapitalExpenditures = x.CapitalExpenditures,
                        FreeCashFlow = x.FreeCashFlow,
                        Source = x.Source,
                        AsOfDate = x.AsOfDate,
                        FetchedAtUtc = x.FetchedAtUtc
                    })
                    .ToList(),
            EarningsEvents = BuildEarningsEvents(snapshot),
        };
    }

    private static List<EarningsEventDto> BuildEarningsEvents(CompanyFundamentalsSnapshot? snapshot)
    {
        if (snapshot is null) return [];

        var events = snapshot.EarningsEvents.ToList();
        var result = events
            .OrderBy(x => x.ReportDate ?? x.FiscalPeriodEnd ?? DateTime.MaxValue)
            .ThenBy(x => x.FiscalPeriod)
            .Select(x => new EarningsEventDto
            {
                Id = x.Id,
                ReportDate = x.ReportDate,
                FiscalPeriodEnd = x.FiscalPeriodEnd,
                ReportDateEnd = x.ReportDateEnd,
                DateStatus = x.DateStatus.ToString(),
                EpsEstimate = x.EpsEstimate,
                EpsReported = x.EpsReported,
                RevenueEstimate = x.RevenueEstimate,
                RevenueReported = x.RevenueReported,
                FiscalPeriod = x.FiscalPeriod,
                Source = x.Source,
                FetchedAtUtc = x.FetchedAtUtc,
            })
            .ToList();

        // A calendar-only row can carry a release date without estimates/status.
        // Take the missing values from the latest fiscal-period row ending before that date.
        foreach (var item in result)
        {
            if (item.ReportDate is not DateTime reportDate
                || item.EpsEstimate is not null
                || item.EpsReported is not null
                || item.RevenueEstimate is not null
                || item.RevenueReported is not null)
            {
                continue;
            }

            var period = events
                .Where(x => x.ReportDate is null
                    && x.FiscalPeriodEnd is DateTime periodEnd
                    && periodEnd <= reportDate
                    && (x.EpsEstimate is not null || x.EpsReported is not null || x.RevenueEstimate is not null || x.RevenueReported is not null))
                .OrderByDescending(x => x.FiscalPeriodEnd)
                .FirstOrDefault();
            if (period is null) continue;

            item.FiscalPeriodEnd ??= period.FiscalPeriodEnd;
            item.FiscalPeriod ??= period.FiscalPeriod;
            if (item.DateStatus is "Unknown" or "") item.DateStatus = period.DateStatus.ToString();
            item.EpsEstimate ??= period.EpsEstimate;
            item.EpsReported ??= period.EpsReported;
            item.RevenueEstimate ??= period.RevenueEstimate;
            item.RevenueReported ??= period.RevenueReported;
        }

        // Fallback for older snapshots where a calendar date was stored without a status.
        foreach (var item in result)
        {
            if (item.DateStatus is not ("Unknown" or "")) continue;
            item.DateStatus = item.EpsReported is not null
                ? "Confirmed"
                : item.ReportDate is DateTime reportDate && reportDate > DateTime.UtcNow
                    ? "Estimated"
                    : "Unknown";
        }

        return result;
    }
}
