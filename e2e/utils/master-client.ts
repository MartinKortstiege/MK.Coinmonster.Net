import { BybitClient, BybitPosition } from './bybit-client';
import { Scenario } from './scenario';

/**
 * Exchange-agnostic seam for driving the Master side of a scenario - only ever needs to cover whichever
 * exchange(s) actually play Master across the suite's scenarios. The Child side never needs an
 * implementation of this at all: Child state is deliberately only ever read through the app's own UI/DB
 * (see bybit-client.ts's own doc comment), never via a second direct exchange call - the whole point of
 * this suite is verifying the *app's* mirroring, not re-implementing the check.
 */
export type MasterPosition = BybitPosition;

export interface IMasterTradingClient {
  openLong(symbol: string, usdtSize: number): Promise<{ qty: number; price: number }>;
  reduceLong(symbol: string, fraction: number): Promise<{ qty: number }>;
  closeLong(symbol: string): Promise<void>;
  setTradingStop(symbol: string, opts: { takeProfit?: number; stopLoss?: number }): Promise<void>;
  getPosition(symbol: string): Promise<MasterPosition | null>;
}

/** Builds the Master-side driver for whichever exchange `scenario.masterExchange` names - both of today's
 * scenarios (Bybit->Bybit, Bybit->Bitget) keep Bybit as Master, so only that branch is implemented; the
 * seam exists so a future Bitget-as-Master scenario only needs a new client here, not spec-file changes. */
export function createMasterClient(scenario: Scenario): IMasterTradingClient {
  switch (scenario.masterExchange) {
    case 'Bybit':
      return new BybitClient(scenario.master.apiKey, scenario.master.apiSecret);
    default:
      throw new Error(
        `No IMasterTradingClient implementation exists yet for "${scenario.masterExchange}" as Master - only Bybit is implemented.`,
      );
  }
}
