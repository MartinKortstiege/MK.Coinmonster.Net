import * as crypto from 'crypto';

/**
 * Minimal Bybit V5 REST client for the Master side of the E2E suite only (Test01) - places real orders on
 * Bybit's Demo Trading environment (virtual funds, see https://bybit-exchange.github.io/docs/v5/demo).
 * Deliberately hand-rolled rather than an npm SDK: the V5 signing scheme and endpoint shapes are small,
 * stable, and already proven correct in this repo's own
 * CryptoManager.Net.Copytrading.MasterSimulator/MasterSimulatorRunner.cs (Bybit.Net-based) - this mirrors
 * the exact same parameters/rounding logic in TypeScript instead of spawning a .NET subprocess.
 *
 * Only ever targets Bybit Demo Trading (api-demo.bybit.com) and only the Master account - Child-side state
 * is deliberately never read here; the whole point of this E2E suite is verifying the *app's* mirroring via
 * its own UI/API, not re-implementing that check with a second Bybit call.
 */

const DEMO_TRADING_HOST = 'https://api-demo.bybit.com';
const RECV_WINDOW = '5000';
const CATEGORY = 'linear'; // USDT perpetuals - matches TradingMode.PerpetualLinear used by the Copy Group under test
const POSITION_IDX = 0; // One-Way mode (no Hedge) - see plan's scope decision

export interface BybitPosition {
  symbol: string;
  size: number;
  side: 'Buy' | 'Sell' | 'None';
  avgPrice: number;
  takeProfit: number | null;
  stopLoss: number | null;
  unrealisedPnl: number;
}

export interface SymbolRules {
  qtyStep: number;
  minOrderQty: number;
  priceScale: number;
}

export class BybitClient {
  constructor(private readonly apiKey: string, private readonly apiSecret: string) {
    if (!apiKey || !apiSecret) {
      throw new Error('BybitClient requires both an apiKey and apiSecret');
    }
  }

  private sign(payload: string): string {
    return crypto.createHmac('sha256', this.apiSecret).update(payload).digest('hex');
  }

  private async request<T>(method: 'GET' | 'POST', endpoint: string, params: Record<string, unknown>): Promise<T> {
    const timestamp = Date.now().toString();
    const cleanParams = Object.fromEntries(Object.entries(params).filter(([, v]) => v !== undefined)) as Record<string, unknown>;

    let url = `${DEMO_TRADING_HOST}${endpoint}`;
    let body: string | undefined;
    let signPayloadSuffix: string;

    if (method === 'GET') {
      const query = new URLSearchParams(cleanParams as Record<string, string>).toString();
      if (query) url += `?${query}`;
      signPayloadSuffix = query;
    } else {
      body = JSON.stringify(cleanParams);
      signPayloadSuffix = body;
    }

    const signPayload = timestamp + this.apiKey + RECV_WINDOW + signPayloadSuffix;
    const sign = this.sign(signPayload);

    const response = await fetch(url, {
      method,
      headers: {
        'X-BAPI-API-KEY': this.apiKey,
        'X-BAPI-SIGN': sign,
        'X-BAPI-SIGN-TYPE': '2',
        'X-BAPI-TIMESTAMP': timestamp,
        'X-BAPI-RECV-WINDOW': RECV_WINDOW,
        'Content-Type': 'application/json',
      },
      body,
    });

    const json = (await response.json()) as { retCode: number; retMsg: string; result: T };
    if (json.retCode !== 0) {
      throw new Error(`Bybit API error on ${method} ${endpoint}: [${json.retCode}] ${json.retMsg}`);
    }
    return json.result;
  }

  async getSymbolRules(symbol: string): Promise<SymbolRules> {
    const result = await this.request<{ list: Array<{ lotSizeFilter: { qtyStep: string; minOrderQty: string }; priceScale: string }> }>(
      'GET',
      '/v5/market/instruments-info',
      { category: CATEGORY, symbol },
    );
    const info = result.list[0];
    if (!info) throw new Error(`No instrument info for ${symbol}`);
    return {
      qtyStep: parseFloat(info.lotSizeFilter.qtyStep),
      minOrderQty: parseFloat(info.lotSizeFilter.minOrderQty),
      priceScale: parseInt(info.priceScale, 10),
    };
  }

  async getLastPrice(symbol: string): Promise<number> {
    const result = await this.request<{ list: Array<{ lastPrice: string }> }>('GET', '/v5/market/tickers', { category: CATEGORY, symbol });
    const ticker = result.list[0];
    if (!ticker) throw new Error(`No ticker for ${symbol}`);
    return parseFloat(ticker.lastPrice);
  }

  async getPosition(symbol: string): Promise<BybitPosition | null> {
    const result = await this.request<{
      list: Array<{ symbol: string; size: string; side: string; avgPrice: string; takeProfit: string; stopLoss: string; unrealisedPnl: string }>;
    }>('GET', '/v5/position/list', { category: CATEGORY, symbol });
    const pos = result.list.find((p) => parseFloat(p.size) !== 0);
    if (!pos) return null;
    return {
      symbol: pos.symbol,
      size: parseFloat(pos.size),
      side: pos.side as 'Buy' | 'Sell',
      avgPrice: parseFloat(pos.avgPrice),
      takeProfit: pos.takeProfit ? parseFloat(pos.takeProfit) : null,
      stopLoss: pos.stopLoss ? parseFloat(pos.stopLoss) : null,
      unrealisedPnl: parseFloat(pos.unrealisedPnl),
    };
  }

  /** Rounds down to the symbol's qty step, floored at minOrderQty - mirrors MasterSimulatorRunner.RoundToStep. */
  private roundToStep(value: number, rules: SymbolRules): number {
    const stepped = Math.floor(value / rules.qtyStep) * rules.qtyStep;
    return Math.max(stepped, rules.minOrderQty);
  }

  /** Opens (or enlarges) a Long position by placing a Market Buy for approximately `usdtSize` USDT notional. */
  async openLong(symbol: string, usdtSize: number): Promise<{ qty: number; price: number }> {
    const [rules, price] = await Promise.all([this.getSymbolRules(symbol), this.getLastPrice(symbol)]);
    const qty = this.roundToStep(usdtSize / price, rules);
    await this.request('POST', '/v5/order/create', {
      category: CATEGORY,
      symbol,
      side: 'Buy',
      orderType: 'Market',
      qty: qty.toString(),
      positionIdx: POSITION_IDX,
    });
    return { qty, price };
  }

  /** Reduces an open Long by `fraction` (0-1) of its current size via a reduce-only Market Sell. */
  async reduceLong(symbol: string, fraction: number): Promise<{ qty: number }> {
    const [position, rules] = await Promise.all([this.getPosition(symbol), this.getSymbolRules(symbol)]);
    if (!position || position.size <= 0) throw new Error(`No open Long position on ${symbol} to reduce`);
    const rawQty = position.size * fraction;
    const qty = Math.min(this.roundToStep(rawQty, rules), position.size);
    await this.request('POST', '/v5/order/create', {
      category: CATEGORY,
      symbol,
      side: 'Sell',
      orderType: 'Market',
      qty: qty.toString(),
      positionIdx: POSITION_IDX,
      reduceOnly: true,
    });
    return { qty };
  }

  /** Fully closes an open Long via a reduce-only Market Sell for the entire remaining size. */
  async closeLong(symbol: string): Promise<void> {
    const position = await this.getPosition(symbol);
    if (!position || position.size <= 0) return; // already flat - nothing to do
    await this.request('POST', '/v5/order/create', {
      category: CATEGORY,
      symbol,
      side: 'Sell',
      orderType: 'Market',
      qty: position.size.toString(),
      positionIdx: POSITION_IDX,
      reduceOnly: true,
    });
  }

  /**
   * Tops up (or reduces) this Demo Trading account's virtual balance - Bybit Demo Trading accounts don't
   * start pre-funded, so this is normally a one-time setup step before the suite can place any orders at
   * all (a fresh/under-funded demo account fails order placement with retCode 110007 "ab not enough for
   * new order"). See https://bybit-exchange.github.io/docs/v5/demo#request-demo-trading-funds.
   */
  async requestDemoFunds(asset: 'USDT' | 'BTC' | 'ETH' | 'USDC', amount: number): Promise<void> {
    await this.request('POST', '/v5/account/demo-apply-money', {
      utaDemoApplyMoney: [{ coin: asset, amountStr: amount.toString() }],
    });
  }

  /** Sets TP and/or SL as absolute prices on the currently open position for this symbol. */
  async setTradingStop(symbol: string, opts: { takeProfit?: number; stopLoss?: number }): Promise<void> {
    const rules = await this.getSymbolRules(symbol);
    const params: Record<string, string | number> = {
      category: CATEGORY,
      symbol,
      positionIdx: POSITION_IDX,
      tpslMode: 'Full',
    };
    if (opts.takeProfit !== undefined) params.takeProfit = opts.takeProfit.toFixed(rules.priceScale);
    if (opts.stopLoss !== undefined) params.stopLoss = opts.stopLoss.toFixed(rules.priceScale);
    await this.request('POST', '/v5/position/trading-stop', params);
  }
}

export function createTest01MasterClient(): BybitClient {
  const key = process.env.Bybit_API_KEY_TEST01_DEMO;
  const secret = process.env.Bybit_API_SECRET_TEST01_DEMO;
  if (!key || !secret) {
    throw new Error('Bybit_API_KEY_TEST01_DEMO / Bybit_API_SECRET_TEST01_DEMO must be set (Windows User env vars or e2e/.env)');
  }
  return new BybitClient(key, secret);
}
