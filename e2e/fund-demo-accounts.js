// One-time setup script: tops up both Test01 (Master) and Test02 (Child) Bybit Demo Trading accounts with
// virtual USDT. Bybit Demo Trading accounts aren't pre-funded - a fresh/under-funded one fails every order
// placement with retCode 110007 "ab not enough for new order". Run this once before the suite's first real
// run against a given pair of demo accounts (safe to re-run any time - it only ever adds funds).
//
// Usage: node fund-demo-accounts.js
const crypto = require('crypto');

const DEMO_TRADING_HOST = 'https://api-demo.bybit.com';
const RECV_WINDOW = '5000';
const TOP_UP_USDT = 100000;

async function requestDemoFunds(apiKey, apiSecret, asset, amount) {
  const timestamp = Date.now().toString();
  const body = JSON.stringify({ utaDemoApplyMoney: [{ coin: asset, amountStr: amount.toString() }] });
  const signPayload = timestamp + apiKey + RECV_WINDOW + body;
  const sign = crypto.createHmac('sha256', apiSecret).update(signPayload).digest('hex');

  const response = await fetch(`${DEMO_TRADING_HOST}/v5/account/demo-apply-money`, {
    method: 'POST',
    headers: {
      'X-BAPI-API-KEY': apiKey,
      'X-BAPI-SIGN': sign,
      'X-BAPI-SIGN-TYPE': '2',
      'X-BAPI-TIMESTAMP': timestamp,
      'X-BAPI-RECV-WINDOW': RECV_WINDOW,
      'Content-Type': 'application/json',
    },
    body,
  });
  const json = await response.json();
  console.log(`[${asset}]`, JSON.stringify(json));
  return json;
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

(async () => {
  const key1 = process.env.Bybit_API_KEY_TEST01_DEMO;
  const secret1 = process.env.Bybit_API_SECRET_TEST01_DEMO;
  const key2 = process.env.Bybit_API_KEY_TEST02_DEMO;
  const secret2 = process.env.Bybit_API_SECRET_TEST02_DEMO;
  if (!key1 || !secret1 || !key2 || !secret2) throw new Error('All four Bybit_API_*_TEST0{1,2}_DEMO vars must be set');

  console.log('Funding Test01 (Master)...');
  await requestDemoFunds(key1, secret1, 'USDT', TOP_UP_USDT);
  await sleep(2000); // avoid Bybit's rate limit (retCode 10006) if the two accounts share an IP-based bucket
  console.log('Funding Test02 (Child)...');
  await requestDemoFunds(key2, secret2, 'USDT', TOP_UP_USDT);
})().catch((e) => { console.error('FATAL', e); process.exit(1); });
