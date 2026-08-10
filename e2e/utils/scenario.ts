/**
 * Resolves which exchange plays Master and which plays Child for this test run, and the demo-trading
 * credentials for each - the single place that turns "which exchange pair am I testing" into concrete
 * env vars, so 02-apikeys/04-07 specs never hardcode a specific exchange or account again.
 *
 * Scenario selection: E2E_MASTER_EXCHANGE / E2E_CHILD_EXCHANGE (both default to "Bybit", matching the
 * suite's original single-exchange behavior). Run a specific pairing by setting them before `npx playwright
 * test`, e.g. (PowerShell): `$env:E2E_CHILD_EXCHANGE='Bitget'; npx playwright test`.
 */

export type ExchangeName = 'Bybit' | 'Bitget';

interface ExchangeCredentialEnvNames {
  key: string;
  secret: string;
  passphrase?: string;
}

// Deliberately an explicit table, not a derived string (`${exchange}_API_KEY_...`) - each exchange's env
// vars were provisioned independently by the user and don't share a casing/naming convention (Bybit:
// "Bybit_API_KEY_TEST0{n}_DEMO", mixed-case; Bitget: "BITGET_API_KEY_TEST01_DEMO", all-caps, plus a
// Passphrase Bitget's auth requires that Bybit doesn't). A wrong guess here should fail loudly at
// `readCredentials` time, not silently read `undefined` from a formulaic name that happens not to exist.
const CREDENTIAL_ENV: Record<ExchangeName, { master: ExchangeCredentialEnvNames; child: ExchangeCredentialEnvNames }> = {
  Bybit: {
    master: { key: 'Bybit_API_KEY_TEST01_DEMO', secret: 'Bybit_API_SECRET_TEST01_DEMO' },
    child: { key: 'Bybit_API_KEY_TEST02_DEMO', secret: 'Bybit_API_SECRET_TEST02_DEMO' },
  },
  Bitget: {
    // Bitget has so far only ever been used as a Child in this suite (both of today's scenarios keep
    // Bybit as Master) - there is no separate "Master" Bitget credential provisioned, so the one Bitget
    // demo account is reused for whichever role a scenario asks for. The TEST01 suffix here just means
    // "the one Bitget demo account", not "Master" the way it does for Bybit's TEST01/TEST02 pair.
    master: {
      key: 'BITGET_API_KEY_TEST01_DEMO',
      secret: 'BITGET_API_SECRET_TEST01_DEMO',
      passphrase: 'BITGET_API_PASSPHRASE_TEST01_DEMO',
    },
    child: {
      key: 'BITGET_API_KEY_TEST01_DEMO',
      secret: 'BITGET_API_SECRET_TEST01_DEMO',
      passphrase: 'BITGET_API_PASSPHRASE_TEST01_DEMO',
    },
  },
};

export interface ExchangeCredentials {
  exchange: ExchangeName;
  apiKey: string;
  apiSecret: string;
  passphrase?: string;
}

function readCredentials(exchange: ExchangeName, role: 'master' | 'child'): ExchangeCredentials {
  const table = CREDENTIAL_ENV[exchange];
  if (!table) throw new Error(`Unknown exchange "${exchange}" - no credential env vars registered for it in scenario.ts`);
  const envNames = table[role];

  const apiKey = process.env[envNames.key];
  const apiSecret = process.env[envNames.secret];
  if (!apiKey || !apiSecret) {
    throw new Error(`${envNames.key} / ${envNames.secret} must be set (Windows User env vars or e2e/.env)`);
  }

  let passphrase: string | undefined;
  if (envNames.passphrase) {
    passphrase = process.env[envNames.passphrase];
    if (!passphrase) throw new Error(`${envNames.passphrase} must be set (Windows User env var or e2e/.env)`);
  }

  return { exchange, apiKey, apiSecret, passphrase };
}

export interface Scenario {
  masterExchange: ExchangeName;
  childExchange: ExchangeName;
  master: ExchangeCredentials;
  child: ExchangeCredentials;
}

export function loadScenario(): Scenario {
  const masterExchange = (process.env.E2E_MASTER_EXCHANGE ?? 'Bybit') as ExchangeName;
  const childExchange = (process.env.E2E_CHILD_EXCHANGE ?? 'Bybit') as ExchangeName;

  if (!CREDENTIAL_ENV[masterExchange]) throw new Error(`E2E_MASTER_EXCHANGE="${masterExchange}" is not a supported exchange`);
  if (!CREDENTIAL_ENV[childExchange]) throw new Error(`E2E_CHILD_EXCHANGE="${childExchange}" is not a supported exchange`);

  return {
    masterExchange,
    childExchange,
    master: readCredentials(masterExchange, 'master'),
    child: readCredentials(childExchange, 'child'),
  };
}
