import * as fs from 'fs';
import * as path from 'path';

/**
 * Shared state handed off between the numbered spec files (each spec's `beforeAll`/steps read what an
 * earlier spec wrote here) - persisted to a JSON file rather than an in-memory module singleton so it
 * survives running a single spec file on its own during debugging (`npx playwright test 04-copy-execution`)
 * and is trivially inspectable while a run is in progress.
 */
export interface E2EState {
  email?: string;
  password?: string;
  masterApiKeyId?: number;
  childApiKeyId?: number;
  groupId?: number;
  linkId?: number;
  symbol?: string;
}

const STATE_PATH = path.join(__dirname, '..', '.auth', 'state.json');

export function loadState(): E2EState {
  if (!fs.existsSync(STATE_PATH)) return {};
  return JSON.parse(fs.readFileSync(STATE_PATH, 'utf-8')) as E2EState;
}

export function saveState(patch: Partial<E2EState>): E2EState {
  const merged = { ...loadState(), ...patch };
  fs.mkdirSync(path.dirname(STATE_PATH), { recursive: true });
  fs.writeFileSync(STATE_PATH, JSON.stringify(merged, null, 2));
  return merged;
}

export function clearState(): void {
  if (fs.existsSync(STATE_PATH)) fs.unlinkSync(STATE_PATH);
}
