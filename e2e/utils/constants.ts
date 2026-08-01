/** Shared naming/config constants referenced across multiple spec files (kept here rather than exported from a spec file, since importing between test files is fragile). */

export const MASTER_KEY_NAME = 'E2E Test01 (Master)';
export const CHILD_KEY_NAME = 'E2E Test02 (Child)';
export const COPY_GROUP_NAME = 'E2E Copytrading Test';

export const SYMBOL = process.env.E2E_SYMBOL ?? 'DOGEUSDT';
// Used by 05/06 specs where more than one concurrent symbol is needed to prove a block/threshold is scoped
// correctly (per-symbol, not link-wide) - kept liquid/cheap like SYMBOL for small, predictable order sizes.
export const SYMBOL_2 = process.env.E2E_SYMBOL_2 ?? '1000PEPEUSDT';
export const SYMBOL_3 = process.env.E2E_SYMBOL_3 ?? 'SHIB1000USDT';
export const ORDER_SIZE_USDT = parseFloat(process.env.E2E_ORDER_SIZE_USDT ?? '15');
