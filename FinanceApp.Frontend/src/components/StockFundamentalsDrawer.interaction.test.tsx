// @vitest-environment jsdom
import React from 'react';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import StockFundamentalsDrawer from './StockFundamentalsDrawer';
import type { FundamentalsResponse } from '../types';

const getStockFundamentalsMock = vi.fn();
const refreshStockFundamentalsMock = vi.fn();

vi.mock('../services/api', () => ({
  getStockFundamentals: (...args: unknown[]) => getStockFundamentalsMock(...args),
  refreshStockFundamentals: (...args: unknown[]) => refreshStockFundamentalsMock(...args),
}));

const response: FundamentalsResponse = {
  stockId: 7,
  state: 'Fresh',
  warningMessage: null,
  snapshot: {
    id: 1,
    sourceSymbol: 'AAPL',
    marketCap: 2_500_000_000_000,
    enterpriseValue: 2_600_000_000_000,
    totalDebt: 100_000_000_000,
    cashAndEquivalents: 50_000_000_000,
    revenueTtm: 400_000_000_000,
    netIncomeTtm: 100_000_000_000,
    ebitdaTtm: 150_000_000_000,
    operatingIncomeTtm: 120_000_000_000,
    freeCashFlowTtm: 100_000_000_000,
    totalAssets: 500_000_000_000,
    totalLiabilities: 200_000_000_000,
    peRatio: 25,
    forwardPeRatio: 24,
    pbRatio: 5,
    dividendYield: 0.01,
    currency: 'USD',
    source: 'Yahoo Finance',
    asOfDate: '2026-09-30T00:00:00Z',
    fetchedAtUtc: '2026-12-28T00:00:00Z',
  },
  periods: [
    {
      id: 101,
      periodType: 'Annual',
      fiscalYear: 2026,
      fiscalQuarter: null,
      periodEndDate: '2026-09-30T12:00:00Z',
      reportedCurrency: 'USD',
      revenue: 400_000_000_000,
      operatingIncome: 120_000_000_000,
      netIncome: 100_000_000_000,
      epsReported: 6.5,
      epsEstimate: 6.4,
      ebitda: 150_000_000_000,
      totalDebt: 100_000_000_000,
      totalAssets: 500_000_000_000,
      totalLiabilities: 200_000_000_000,
      operatingCashFlow: 145_097_000_000,
      capitalExpenditures: -9_041_000_000,
      freeCashFlow: 100_000_000_000,
      source: 'Yahoo Finance',
      asOfDate: '2026-09-30T00:00:00Z',
      fetchedAtUtc: '2026-12-28T00:00:00Z',
    },
    {
      id: 102,
      periodType: 'Quarterly',
      fiscalYear: 2026,
      fiscalQuarter: 2,
      periodEndDate: '2026-06-30T12:00:00Z',
      reportedCurrency: 'EUR',
      revenue: null,
      operatingIncome: null,
      netIncome: null,
      epsReported: null,
      epsEstimate: null,
      ebitda: null,
      totalDebt: null,
      totalAssets: null,
      totalLiabilities: null,
      operatingCashFlow: 0,
      capitalExpenditures: null,
      freeCashFlow: 0,
      source: 'Yahoo Finance',
      asOfDate: '2026-06-30T00:00:00Z',
      fetchedAtUtc: '2026-12-28T00:00:00Z',
    },
  ],
  earningsEvents: [],
};

describe('StockFundamentalsDrawer cash flow table', () => {
  beforeEach(() => {
    getStockFundamentalsMock.mockReset();
    refreshStockFundamentalsMock.mockReset();
    getStockFundamentalsMock.mockResolvedValue({ data: response });
  });

  afterEach(() => {
    cleanup();
  });

  it('shows OCF, CapEx and FCF columns without recalculating FCF', async () => {
    render(
      <MemoryRouter>
        <StockFundamentalsDrawer stock={{ id: 7, ticker: 'AAPL', name: 'Apple Inc.' }} open onClose={() => {}} />
      </MemoryRouter>,
    );

    await screen.findByText('TTM FCF');
    fireEvent.click(screen.getByRole('tab', { name: 'Годовые' }));

    const table = await screen.findByRole('table');
    const headers = within(table).getAllByRole('columnheader').map((cell) => cell.textContent);
    expect(headers).toContain('Опер. денежный поток');
    expect(headers).toContain('CapEx');
    expect(headers).toContain('FCF');

    const rows = within(table).getAllByRole('row');
    const cells = within(rows[1]).getAllByRole('cell').map((cell) => cell.textContent);
    expect(cells).toEqual([
      expect.any(String),
      '400.0B USD',
      '120.0B USD',
      '100.0B USD',
      '150.0B USD',
      '145.1B USD',
      '-9.0B USD',
      '100.0B USD',
    ]);
  }, 20000);

  it('sends quarterly periods with zero and null values unchanged', async () => {
    render(
      <MemoryRouter>
        <StockFundamentalsDrawer stock={{ id: 7, ticker: 'AAPL', name: 'Apple Inc.' }} open onClose={() => {}} />
      </MemoryRouter>,
    );

    await screen.findByText('TTM FCF');
    fireEvent.click(screen.getByRole('tab', { name: 'Квартальные' }));

    const table = await screen.findByRole('table');
    const rows = within(table).getAllByRole('row');
    const cells = within(rows[1]).getAllByRole('cell').map((cell) => cell.textContent);
    expect(cells).toEqual([
      expect.any(String),
      '—',
      '—',
      '—',
      '—',
      '0 EUR',
      '—',
      '0 EUR',
    ]);
  }, 20000);
});
