/** Shared naming/config constants referenced across multiple spec files (kept here rather than exported from a spec file, since importing between test files is fragile). */

export const MASTER_KEY_NAME = 'E2E Test01 (Master)';
export const CHILD_KEY_NAME = 'E2E Test02 (Child)';
export const COPY_GROUP_NAME = 'E2E Copytrading Test';

// All three defaults are deliberately symbols listed under the *same* ticker string on every exchange this
// suite currently supports (Bybit and Bitget) - confirmed live against both exchanges' public instruments
// endpoints. This matters because CopyTradeExecutor.cs does no symbol-name translation between Master and
// Child exchanges (see doc/Feature Copytrading/IMPROVEMENTS.md's "No symbol-name translation..." entry) -
// it passes the Master's own symbol string straight through, so a Bybit-only name like `1000PEPEUSDT`
// (Bybit's 1000x-multiplier prefix for low-priced coins) would silently fail to mirror onto a Bitget Child,
// which lists the same coin as plain `PEPEUSDT`. Override per-scenario via the env vars below if a specific
// pairing needs different symbols, but the defaults must stay cross-exchange-safe.
export const SYMBOL = process.env.E2E_SYMBOL ?? 'DOGEUSDT';
// Used by 05/06 specs where more than one concurrent symbol is needed to prove a block/threshold is scoped
// correctly (per-symbol, not link-wide) - kept liquid/cheap like SYMBOL for small, predictable order sizes.
export const SYMBOL_2 = process.env.E2E_SYMBOL_2 ?? 'ADAUSDT';
export const SYMBOL_3 = process.env.E2E_SYMBOL_3 ?? 'XRPUSDT';
export const ORDER_SIZE_USDT = parseFloat(process.env.E2E_ORDER_SIZE_USDT ?? '15');
