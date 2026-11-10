import { execFileSync } from 'child_process';

/**
 * Talks directly to the Runtime instance's SQL Server database via `sqlcmd` - used only for the one thing
 * the app's own API deliberately doesn't expose: reading a password-reset token back out (it's normally
 * only ever delivered by email). No npm SQL driver dependency needed; `sqlcmd` is already the tool used for
 * manual verification against this same Runtime database throughout this project's development.
 */
const DB_SERVER = process.env.E2E_DB_SERVER ?? '.';
const DB_NAME = process.env.E2E_DB_NAME ?? 'CryptoManager-Runtime';
// Docker run: SQL login (password via SQLCMDPASSWORD, which sqlcmd reads itself); otherwise Windows auth.
const DB_USER = process.env.E2E_DB_USER;

/** UserTokenType enum ordinal - see CryptoManager.Net.Database/Models/UserToken.cs (EmailConfirmation=0, PasswordReset=1). Stored as int in SQL. */
const USER_TOKEN_TYPE_PASSWORD_RESET = 1;

function runSqlScalar(query: string): string {
  // -h -1 suppresses the column header/row-count footer, -W trims trailing padding - together they leave
  // just the raw scalar value (plus a trailing newline) on stdout.
  const auth = DB_USER ? ['-U', DB_USER] : ['-E'];
  const args = ['-S', DB_SERVER, '-d', DB_NAME, ...auth, '-C', '-h', '-1', '-W', '-Q', query];
  const output = execFileSync('sqlcmd', args, { encoding: 'utf-8' });
  return output.trim();
}

function escapeSqlLiteral(value: string): string {
  return value.replace(/'/g, "''");
}

/**
 * Reads the most recently issued (still-usable, i.e. not yet consumed) password-reset token for a user,
 * right after the app's own `POST /users/forgot-password` created it - this is the local-Runtime-only
 * substitute for "click the link in the email" (SendGrid is live on this instance and would otherwise
 * deliver the link to a real inbox this test suite has no access to).
 */
/** CopyJournalEventType enum ordinal - see CopyJournalEntry.cs. Empirically confirmed live during this
 * project's own Equityguard development against this same database (EventType 36 observed for a real
 * trigger), not just read off the enum declaration. */
const EVENT_TYPE_EQUITY_GUARD_TRIGGERED = 36;

/** True once EquityGuardService has logged an EquityGuardTriggered entry for this Copy Group - there is no
 * dedicated journal-viewer page in the UI (only a per-position History dialog, which link-wide events like
 * this one don't appear in), so this is checked directly against the database instead. */
export function hasEquityGuardTriggeredEntry(groupId: number): boolean {
  const query = `SET NOCOUNT ON; SELECT COUNT(*) FROM CopyJournalEntries WHERE CopyGroupId = ${groupId} AND EventType = ${EVENT_TYPE_EQUITY_GUARD_TRIGGERED}`;
  return parseInt(runSqlScalar(query), 10) > 0;
}

/** True while PositionReconciliationService still considers this group's (single) Copy Link out of sync -
 * CopyTradeExecutor routes every new/enlarging entry through OutOfSyncRecoveryMode handling while this is
 * set (with Automatic mode, that means waiting for a favorable price rather than mirroring immediately - see
 * CopyTradeExecutor.cs's own doc comment on RequiresManualSync), so a test that wants an entry to mirror
 * as an ordinary first entry must wait for this to clear (reconciliation runs on
 * Copytrading:ReconciliationIntervalSeconds, default 15s) after flattening the Master back in line with the
 * Child, not just assume flattening alone is synchronous. */
export function isLinkRequiresManualSync(groupId: number): boolean {
  const query = `SET NOCOUNT ON; SELECT CAST(MAX(CAST(RequiresManualSync AS INT)) AS INT) FROM CopyLinks WHERE CopyGroupId = ${groupId}`;
  return runSqlScalar(query) === '1';
}

/** True once the per-position "stop copying this coin" block (CopyController.StopCopyingPositionAsync -> a
 * CopyLinkSymbolBlocks row) is actually committed for this group's (single) link + symbol, for either
 * position side. The dashboard's pause-icon click resolves before this test can safely assume the block is
 * live server-side - ToggleSymbolStoppedAsync's own onSuccess reloading the positions table only proves the
 * click's own request round-tripped, not that a Master fill racing right behind it will see the row. Polling
 * this directly (instead of a fixed sleep after the click) is what makes that ordering deterministic. */
export function isSymbolCopyingStopped(groupId: number, symbol: string): boolean {
  const query = `SET NOCOUNT ON; SELECT COUNT(*) FROM CopyLinkSymbolBlocks b JOIN CopyLinks l ON l.Id = b.CopyLinkId WHERE l.CopyGroupId = ${groupId} AND b.Symbol = '${escapeSqlLiteral(symbol)}'`;
  return parseInt(runSqlScalar(query), 10) > 0;
}

export function getLatestPasswordResetToken(email: string): string {
  const query = `SET NOCOUNT ON; SELECT TOP 1 t.Token FROM UserTokens t JOIN Users u ON u.Id = t.UserId WHERE u.Email = '${escapeSqlLiteral(email)}' AND t.Type = ${USER_TOKEN_TYPE_PASSWORD_RESET} AND t.UsedTime IS NULL ORDER BY t.Id DESC`;
  const token = runSqlScalar(query);
  if (!token) {
    throw new Error(`No unused PasswordReset token found in UserTokens for ${email} - did /users/forgot-password run first?`);
  }
  return token;
}
