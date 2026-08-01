const crypto = require('crypto');
async function req(apiKey, apiSecret, method, endpoint, params) {
  const ts = Date.now().toString();
  const recvWindow = '5000';
  let signPayload, url;
  if (method === 'GET') {
    const qs = new URLSearchParams(params).toString();
    signPayload = ts + apiKey + recvWindow + qs;
    url = `https://api-demo.bybit.com${endpoint}?${qs}`;
  } else {
    signPayload = ts + apiKey + recvWindow + JSON.stringify(params);
    url = `https://api-demo.bybit.com${endpoint}`;
  }
  const sign = crypto.createHmac('sha256', apiSecret).update(signPayload).digest('hex');
  const headers = {
    'X-BAPI-API-KEY': apiKey, 'X-BAPI-SIGN': sign, 'X-BAPI-SIGN-TYPE': '2',
    'X-BAPI-TIMESTAMP': ts, 'X-BAPI-RECV-WINDOW': recvWindow, 'Content-Type': 'application/json',
  };
  const res = await fetch(url, { method, headers, body: method === 'POST' ? JSON.stringify(params) : undefined });
  return res.json();
}
(async () => {
  const ck = process.env.Bybit_API_KEY_TEST02_DEMO;
  const cs = process.env.Bybit_API_SECRET_TEST02_DEMO;
  const cp = await req(ck, cs, 'GET', '/v5/position/list', { category: 'linear', settleCoin: 'USDT' });
  const positions = cp.result?.list?.filter(p => parseFloat(p.size) > 0) ?? [];
  console.log('Open child positions:', positions.map(p => `${p.symbol} ${p.size} idx${p.positionIdx}`));
  for (const p of positions) {
    const side = p.side === 'Buy' ? 'Sell' : 'Buy';
    const res = await req(ck, cs, 'POST', '/v5/order/create', {
      category: 'linear', symbol: p.symbol, side, orderType: 'Market',
      qty: p.size, reduceOnly: true, positionIdx: parseInt(p.positionIdx, 10),
    });
    console.log(p.symbol, 'close ->', JSON.stringify(res.retMsg), res.retCode);
  }
})();
