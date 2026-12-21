export const CANONICAL_SECTORS = [
  'Communication Services',
  'Consumer Discretionary',
  'Consumer Staples',
  'Energy',
  'Financials',
  'Health Care',
  'Industrials',
  'Information Technology',
  'Materials',
  'Real Estate',
  'Utilities',
] as const;

export type CanonicalSector = (typeof CANONICAL_SECTORS)[number];

export const CANONICAL_INDUSTRIES_BY_SECTOR: Readonly<Record<CanonicalSector, readonly string[]>> = {
  'Communication Services': ['Media', 'Telecommunications'],
  'Consumer Discretionary': [
    'Automobiles and Parts',
    'Consumer Services',
    'Household Goods and Home Construction',
    'Leisure Goods',
    'Personal Goods',
    'Retail',
    'Travel and Leisure',
  ],
  'Consumer Staples': [
    'Beverages',
    'Food Producers',
    'Personal Care, Drug and Grocery Stores',
    'Tobacco',
  ],
  Energy: ['Oil & Gas'],
  Financials: [
    'Banks',
    'Closed End Investments',
    'Financial Services',
    'Insurance',
    'Investment Banking and Brokerage Services',
  ],
  'Health Care': ['Medical Equipment and Services', 'Pharmaceuticals'],
  Industrials: [
    'Aerospace and Defense',
    'Construction and Materials',
    'Electronic and Electrical Equipment',
    'General Industrials',
    'Industrial Engineering',
    'Industrial Support Services',
  ],
  'Information Technology': [
    'Semiconductors',
    'Software and Computer Services',
    'Technology Hardware and Equipment',
  ],
  Materials: ['Chemicals', 'Mining and Metals'],
  'Real Estate': ['Real Estate', 'Real Estate Investment Trusts'],
  Utilities: ['Electricity', 'Gas, Water and Multi-utilities'],
};

export const normalizeClassificationKey = (value: string | null | undefined): string => {
  if (value == null) {
    return '';
  }

  return value
    .trim()
    .replace(/&/g, ' and ')
    .toLowerCase()
    .replace(/[^\p{L}\p{N}]+/gu, ' ')
    .trim();
};

const canonicalSectorByKey = new Map<string, CanonicalSector>(
  CANONICAL_SECTORS.map((sector) => [normalizeClassificationKey(sector), sector]),
);

const canonicalIndustriesBySectorKey = new Map<string, Map<string, string>>(
  CANONICAL_SECTORS.map((sector) => [
    normalizeClassificationKey(sector),
    new Map(
      CANONICAL_INDUSTRIES_BY_SECTOR[sector].map((industry) => [
        normalizeClassificationKey(industry),
        industry,
      ]),
    ),
  ]),
);

export const resolveCanonicalSectorName = (value: string | null | undefined): CanonicalSector | null =>
  canonicalSectorByKey.get(normalizeClassificationKey(value)) ?? null;

export const resolveCanonicalIndustryName = (
  sectorName: string | null | undefined,
  industryName: string | null | undefined,
): string | null => {
  const sectorKey = normalizeClassificationKey(sectorName);
  const industries = canonicalIndustriesBySectorKey.get(sectorKey);
  if (!industries) {
    return null;
  }

  return industries.get(normalizeClassificationKey(industryName)) ?? null;
};
