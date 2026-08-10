# Quickstart

A walkthrough for a new user: from registration to your first working Copytrading setup, plus a tour of the
safety features (Equityguard, default TP/SL, stop-copying) added after the initial release.

## 1. Register

Go to `/register` and create an account with an email and password.

![Register form](Quickstart-images/01-register.png)

After submitting, you're logged in automatically. If email confirmation is enabled on your instance, check
your inbox for a confirmation link before continuing - if it's disabled (e.g. a local Runtime/dev instance,
or while a transactional-email provider is still under review), you can use the app immediately.

## 2. Add an API key

Every Copytrading setup needs at least two exchange API keys: one for the **Master** account (whose trades
get copied) and one for each **Child** account (that copies them). Go to **Configuration** in the sidebar -
you'll start with an empty list.

![Empty API keys page](Quickstart-images/02-config-empty.png)

Click the **+** button to add a key.

![Add API key dialog](Quickstart-images/03-add-apikey-dialog.png)

- **Name**: anything memorable - you'll pick accounts by this name later, not by the raw key.
- **Exchange** / **Environment**: pick your exchange and whether this is a live or demo/testnet account.
- **API Key** / **API Secret** / **Passphrase**: from your exchange's API management page. For Copytrading,
  the key needs trading permissions (not just read-only) on whichever side (Master or Child) it represents.
- Use **VALIDATE** to check the key against the exchange before saving.

Repeat this for every account you want to use - at minimum, one Master and one Child.

## 3. Create your first Copy Group

A **Copy Group** pairs one Master account with a trading mode (Spot or Futures); **Copy Links** inside it
then connect that Master to one or more Child accounts. Go to **Copytrading** in the sidebar.

![Empty copy groups page](Quickstart-images/04-copytrading-empty.png)

Click **+** to create a group.

![Add copy group dialog](Quickstart-images/05-add-group-dialog.png)

- **Name**: any label for this Master/mode pairing.
- **Master account**: the API key whose trades will be copied (only accounts added in step 2 appear here).
- **Trading mode**: Spot or Futures (Perpetual) - **cannot be changed after the group is created**, since the
  two mirror completely different mechanics (position TP/SL, leverage, Hedge/One-Way mode only apply to
  Futures).

Once the group exists, add a **Copy Link** to connect a Child account to it - factor (volume multiplier),
optional copy rules, and (see below) the safety features all live on the link.

## 4. The dashboard

Once a group has real trading activity, its detail page shows every configured Child link:

![Group detail with a child link](Quickstart-images/06-group-detail.png)

Click **POSITIONS** to see the live, per-position comparison between what the Master holds and what's
mirrored on the Child - quantity, value, TP/SL, and PnL side by side, with Close/Copy actions for anything
out of sync:

![Positions dashboard](Quickstart-images/07-positions-dashboard.png)

The status icon in the leftmost column reflects the link's out-of-sync recovery mode (a plain dot = manual
recovery required, a checkmark = automatic recovery once the price is favorable again - configurable per
link in its Edit dialog).

## 5. Safety features (Copy Link settings)

Click **EDIT** on a Child link to see every available safeguard in one place:

![Copy link dialog - stop-copying, Equityguard, default TP/SL](Quickstart-images/08-link-dialog-features.png)

- **Copying stopped**: a manual, whole-link kill switch. While on, no new positions open for this Child, but
  anything already open still winds down naturally as the Master closes it - nothing is force-closed. Flip it
  off again any time to resume. The same effect is available per-position from the **Positions** page (the
  pause/play icon next to each row) if you only want to stop copying a single coin, not the whole Child.
- **Equityguard**: an automatic circuit breaker. Set a maximum loss as a percentage of the Child's total
  account equity, an absolute amount, or both - whichever is breached first triggers. On breach, Equityguard
  force-closes every open position on that Child and permanently sets **Copying stopped** (no auto-resume -
  you have to explicitly turn it back off once you've reviewed what happened). You'll also get an Email/
  Telegram warning at 10% and 5% before the threshold, so there's a chance to react first - configure which
  channels you want in your Profile page (see below).

  **Before enabling Equityguard on a real account, check its current unrealized PnL first** - a threshold
  set below the account's actual current loss triggers on the very next check, closing everything
  immediately. This isn't hypothetical: it happened during this feature's own testing.
- **Default TP/SL**: an optional safety net, not a trading strategy - percentages (from the Child's own entry
  price) applied the moment a new Child position opens, in case the Master doesn't set its own TP/SL. If the
  Master does set one later, it always overrides the default.

## 6. Notifications and profile

Telegram alerts, email alerts, username, and avatar are all configured on your **Profile** page (top-right
account menu):

![Profile page](Quickstart-images/09-profile-page.png)

- **Telegram chat id**: message the `@userinfobot` bot on Telegram (or a similar "get my chat id" bot) to find
  your own numeric chat id, then paste it here. This isn't something the app can screenshot for you - it
  requires your own Telegram account.
- **Notifications**: two independent toggles per channel - **Info** (routine events, e.g. a sync completing)
  and **Alerts** (things that need your attention, e.g. Equityguard). Email and Telegram can each be toggled
  on or off separately for each category.

## Where to go from here

- `doc/Feature Copytrading/` - the full Copytrading architecture and feature history.
- `doc/Feature Equityguard/`, `doc/Feature TP-SL Fallback/`, `doc/Feature Stop-Copying/`, `doc/Feature Profile/`
  - IMPROVEMENTS.md for each of the safety features covered above, with the exact mechanics and test coverage.
