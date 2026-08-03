"""
MT5 PoC Harness - official MetaTrader5 Python API (Prompt M1, Phase 0).

Runs the identical scripted sequence as ../dotnet/Mt5PocMtApi's MtApi5 harness (Connect, Login-Verifikation,
AccountInfo, SymbolInfo dump, Positionen, Deals-History, Market order with TP/SL at MinLot, Modify TP/SL,
Close), timing every action and writing to the same CSV format ("aktion;t_ms;retcode;details") so the two
runs are directly diffable for Gate 1's ADR.

Attaches to an ALREADY-RUNNING, already-logged-in terminal (started headless via start.ini, see
../setup/Install-Mt5Terminal.ps1) rather than logging in itself - this script never touches the account
password at all, by design (the installer is the only place a password is entered, matching Prompt M1's
"PasswortEingabe zur Laufzeit - nie als Skript-Parameter persistieren").

Windows-only (the MetaTrader5 PyPI package has no Linux/macOS wheels).
"""

import argparse
import csv
import os
import sys
import time
from datetime import datetime, timedelta, timezone

import MetaTrader5 as mt5


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="MT5 PoC harness - official Python API")
    parser.add_argument("--terminal-path", required=True, help=r'Path to terminal64.exe, e.g. "C:\MT5\PocDemo01\terminal64.exe"')
    parser.add_argument("--symbol", required=True, help="Symbol exactly as shown in the terminal, e.g. BTCUSD")
    parser.add_argument("--deals-days", type=int, default=7, help="Deals-history lookback window in days (default: 7)")
    parser.add_argument("--csv", default=f"python-run-{datetime.now():%Y%m%d-%H%M%S}.csv", help="CSV output path")
    parser.add_argument("--confirm-live", action="store_true", help="Override the Demo-account guard - do NOT use for this PoC")
    return parser.parse_args()


class CsvLogger:
    """Same shape/delimiter/quoting convention as the .NET harness's CsvLogger.cs - semicolon-delimited,
    RFC 4180 quoting via csv.writer(delimiter=";"), header written once on first creation."""

    def __init__(self, path: str):
        directory = os.path.dirname(os.path.abspath(path))
        if directory:
            os.makedirs(directory, exist_ok=True)
        is_new_file = not os.path.exists(path)
        self._file = open(path, "a", newline="", encoding="utf-8")
        self._writer = csv.writer(self._file, delimiter=";")
        if is_new_file:
            self._writer.writerow(["aktion", "t_ms", "retcode", "details"])

    def write(self, aktion: str, t_ms: int, retcode: str, details: str) -> None:
        self._writer.writerow([aktion, t_ms, retcode, details])
        self._file.flush()

    def close(self) -> None:
        self._file.close()


def timed(csv_logger: CsvLogger, aktion: str, action):
    """Same "never abort the whole run on one failed step" reasoning as the .NET harness's Timed<T> - a
    failed step's own timing/error is itself a measurement Gate 1 needs."""
    start = time.monotonic()
    try:
        result = action()
        t_ms = int((time.monotonic() - start) * 1000)
        details = summarize(result)
        csv_logger.write(aktion, t_ms, "OK", details)
        print(f"[OK]   {aktion} ({t_ms} ms)")
        return result
    except Exception as ex:  # noqa: BLE001 - deliberately broad, this is a measurement harness
        t_ms = int((time.monotonic() - start) * 1000)
        csv_logger.write(aktion, t_ms, "ERROR", str(ex))
        print(f"[FAIL] {aktion} ({t_ms} ms): {ex}")
        return None


def summarize(result) -> str:
    if result is None:
        return ""
    if isinstance(result, (list, tuple)) and not isinstance(result, str):
        return " | ".join(str(x) for x in result)
    return str(result)


def main() -> int:
    args = parse_args()

    print("=== MT5 PoC Harness - official Python API ===")
    print(f"Terminal path:  {args.terminal_path}")
    print(f"Symbol:         {args.symbol}")
    print(f"Deals lookback: {args.deals_days} days")
    print(f"CSV output:     {os.path.abspath(args.csv)}")
    print()

    csv_logger = CsvLogger(args.csv)

    def connect():
        if not mt5.initialize(path=args.terminal_path):
            code, desc = mt5.last_error()
            raise RuntimeError(f"initialize() failed: [{code}] {desc}")
        return f"terminal_path={args.terminal_path}"

    connected = timed(csv_logger, "Connect", connect)
    if connected is None:
        print("Could not connect - aborting (see CSV for the error).")
        return 1

    # --- Login-Verifikation + Demo-account guard -----------------------------------------------------
    # MUST run before any action beyond AccountInfo, per Prompt M1's explicit "WICHTIG" - MT5 reports the
    # account's real trade mode itself (account_info().trade_mode), so this can't be fooled by a wrong
    # account label.

    account = timed(csv_logger, "Login-Verifikation", lambda: mt5.account_info())
    if account is None:
        print("No account_info() - is the terminal actually logged in? Aborting.")
        mt5.shutdown()
        return 1

    if account.trade_mode != mt5.ACCOUNT_TRADE_MODE_DEMO and not args.confirm_live:
        print()
        print(f"REFUSING TO RUN: account {account.login} reports trade_mode={account.trade_mode}, not Demo.")
        print("This harness places real orders (Market + TP/SL, Modify, Close) as part of its measurement run.")
        print("If this is really intended, re-run with --confirm-live. For this PoC, it should never be intended.")
        csv_logger.write("DemoGuard", 0, "REFUSED", f"login={account.login} tradeMode={account.trade_mode}")
        mt5.shutdown()
        return 1

    # --- AccountInfo ----------------------------------------------------------------------------------

    timed(
        csv_logger,
        "AccountInfo",
        lambda: (
            f"login={account.login} balance={account.balance} equity={account.equity} "
            f"margin={account.margin} marginFree={account.margin_free} currency={account.currency} "
            f"leverage={account.leverage} tradeMode={account.trade_mode}"
        ),
    )

    # --- SymbolInfo dump --------------------------------------------------------------------------------

    def symbol_info():
        info = mt5.symbol_info(args.symbol)
        if info is None:
            code, desc = mt5.last_error()
            raise RuntimeError(f"symbol_info({args.symbol}) returned None: [{code}] {desc} - is the symbol in Market Watch?")
        return info

    info = timed(csv_logger, "SymbolInfo", lambda: symbol_info())
    if info is not None:
        timed(csv_logger, "SymbolInfo.ContractSize", lambda: info.trade_contract_size)
        timed(csv_logger, "SymbolInfo.VolumeStep", lambda: info.volume_step)
        timed(csv_logger, "SymbolInfo.VolumeMin", lambda: info.volume_min)
        timed(csv_logger, "SymbolInfo.VolumeMax", lambda: info.volume_max)
        timed(csv_logger, "SymbolInfo.StopsLevel", lambda: info.trade_stops_level)
        timed(csv_logger, "SymbolInfo.FreezeLevel", lambda: info.trade_freeze_level)
        timed(csv_logger, "SymbolInfo.FillingMode", lambda: info.filling_mode)
        timed(csv_logger, "SymbolInfo.MarginMode", lambda: info.trade_calc_mode)
        timed(csv_logger, "SymbolInfo.Digits", lambda: info.digits)

    # --- Positionen -------------------------------------------------------------------------------------

    def positions():
        positions = mt5.positions_get(symbol=args.symbol) or mt5.positions_get()
        return [f"#{p.ticket} {p.symbol} vol={p.volume} profit={p.profit}" for p in (positions or [])]

    timed(csv_logger, "Positionen", positions)

    # --- Deals-History (letzte N Tage) -------------------------------------------------------------------

    def deals_history():
        date_from = datetime.now(timezone.utc) - timedelta(days=args.deals_days)
        date_to = datetime.now(timezone.utc)
        deals = mt5.history_deals_get(date_from, date_to)
        if deals is None:
            code, desc = mt5.last_error()
            raise RuntimeError(f"history_deals_get returned None: [{code}] {desc}")
        return [f"#{d.ticket} {d.symbol} vol={d.volume} profit={d.profit}" for d in deals]

    timed(csv_logger, f"Deals-History({args.deals_days}d)", deals_history)

    # --- Market-Order mit TP/SL auf MinLot ---------------------------------------------------------------

    def get_tick():
        tick = mt5.symbol_info_tick(args.symbol)
        if tick is None:
            code, desc = mt5.last_error()
            raise RuntimeError(f"symbol_info_tick returned None: [{code}] {desc}")
        return tick

    tick = timed(csv_logger, "SymbolInfoTick", get_tick)

    if tick is None or info is None:
        print("No tick/symbol data - skipping order placement/modify/close steps.")
    else:
        # Same rough, PoC-only 1%-away SL/TP as the .NET harness - see its Program.cs comment for why this
        # is deliberately not StopsLevel-aware (this PoC measures bridge behavior, not trading quality).
        digits = info.digits
        ask = tick.ask
        sl = round(ask * 0.99, digits)
        tp = round(ask * 1.01, digits)

        def place_order():
            request = {
                "action": mt5.TRADE_ACTION_DEAL,
                "symbol": args.symbol,
                "volume": info.volume_min,
                "type": mt5.ORDER_TYPE_BUY,
                "price": ask,
                "sl": sl,
                "tp": tp,
                "deviation": 20,
                "magic": 20260803,
                "comment": "Mt5Poc",
                "type_filling": mt5.ORDER_FILLING_IOC,
            }
            result = mt5.order_send(request)
            if result is None or result.retcode != mt5.TRADE_RETCODE_DONE:
                code = result.retcode if result is not None else "None"
                comment = result.comment if result is not None else mt5.last_error()
                raise RuntimeError(f"order_send failed: retcode={code} comment={comment}")
            return result

        order_result = timed(csv_logger, "Market-Order (Buy, TP/SL, MinLot)", place_order)

        if order_result is not None:
            # Netting-account assumption: exactly one position per symbol after this order - see the .NET
            # harness's Program.cs comment for the same caveat (Hedging accounts need ticket-based
            # disambiguation instead; out of scope for this PoC).
            def resolve_position_ticket():
                positions = mt5.positions_get(symbol=args.symbol)
                if not positions:
                    raise RuntimeError("positions_get returned nothing right after a successful order_send - unexpected.")
                return positions[0].ticket

            position_ticket = timed(csv_logger, "Resolve position ticket", resolve_position_ticket)

            if position_ticket is not None:
                new_sl = round(ask * 0.985, digits)
                new_tp = round(ask * 1.015, digits)

                def modify_tp_sl():
                    request = {
                        "action": mt5.TRADE_ACTION_SLTP,
                        "symbol": args.symbol,
                        "position": position_ticket,
                        "sl": new_sl,
                        "tp": new_tp,
                    }
                    result = mt5.order_send(request)
                    if result is None or result.retcode != mt5.TRADE_RETCODE_DONE:
                        code = result.retcode if result is not None else "None"
                        raise RuntimeError(f"Modify TP/SL failed: retcode={code}")
                    return f"ticket={position_ticket} sl={new_sl} tp={new_tp}"

                timed(csv_logger, "Modify TP/SL", modify_tp_sl)

                def close_position():
                    pos = mt5.positions_get(ticket=position_ticket)
                    if not pos:
                        raise RuntimeError(f"positions_get(ticket={position_ticket}) returned nothing - already closed?")
                    p = pos[0]
                    close_type = mt5.ORDER_TYPE_SELL if p.type == mt5.ORDER_TYPE_BUY else mt5.ORDER_TYPE_BUY
                    close_price = mt5.symbol_info_tick(args.symbol).bid if close_type == mt5.ORDER_TYPE_SELL else mt5.symbol_info_tick(args.symbol).ask
                    request = {
                        "action": mt5.TRADE_ACTION_DEAL,
                        "symbol": args.symbol,
                        "volume": p.volume,
                        "type": close_type,
                        "position": position_ticket,
                        "price": close_price,
                        "deviation": 20,
                        "magic": 20260803,
                        "comment": "Mt5Poc-close",
                        "type_filling": mt5.ORDER_FILLING_IOC,
                    }
                    result = mt5.order_send(request)
                    if result is None or result.retcode != mt5.TRADE_RETCODE_DONE:
                        code = result.retcode if result is not None else "None"
                        raise RuntimeError(f"Close failed: retcode={code}")
                    return f"ticket={position_ticket} retcode={result.retcode}"

                timed(csv_logger, "Close", close_position)

    mt5.shutdown()
    csv_logger.close()
    print()
    print(f"Done. Results written to {os.path.abspath(args.csv)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
