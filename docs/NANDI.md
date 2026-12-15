# NANDI AI server status

PhoneBox can show the server status of a [NANDI AI](https://nandi.pabitraithub.com) installation: whether each server
it watches is up, its response time and certificate, and the problems NANDI found. It uses the **Pushed value** widget
with the key `nandi`; no new widget or phone app update is needed.

NANDI runs on a public server and cannot reach the computer, so the agent asks NANDI instead: a GET to NANDI's status
address with NANDI's status key, every two minutes by default, only while the widget (or a rule on the key) is in use.

## Set it up

1. **On NANDI**: make a key and put it in NANDI's `.env`, then clear NANDI's config cache:

   ```sh
   php -r 'echo bin2hex(random_bytes(32)), PHP_EOL;'   # copy the 64 characters it prints
   # in .env:  NANDI_STATUS_TOKEN=<those 64 characters>
   php artisan config:clear
   ```

   The status address is `https://<your NANDI address>/api/status/servers`. It stays off (404) until the key is set
   and at least 32 characters long.
2. **In PhoneBox**: open **Settings › General › NANDI AI**, turn it on, paste the status address and the key, and save.
   **Read every** sets how often NANDI is asked: 120 seconds by default, never less than 60 (NANDI keeps its own result
   for a minute anyway).
3. In the page editor add a **Pushed value** widget (Web & data) and set its **Key** to `nandi`. Leave **Style** on
   *auto*: it shows one line per server, coloured green, amber or red, then NANDI's critical problems and warnings.

The settings card says when NANDI was last read or what went wrong. On the phone the widget says **Key refused** when
NANDI does not accept the key, and **Unreachable** when NANDI cannot be reached twice in a row.

## WHM accounts

A second **Pushed value** widget with the key `nandi_whm` shows the hosting accounts of Pabitra ERP's WHM list, as
NANDI reads them from the ERP: one line per domain with the disk used against its quota and the renewal date. Renewal
passed or disk at 90 % show red; suspended accounts, renewals within 7 days or disk at 80 % show amber; those come
first. The heading counts active and suspended accounts and says when the ERP last synced from WHM.

There is nothing more to set up: the agent reads `https://<your NANDI address>/api/status/whm`, the address next to the
status address, with the same key, and only while a widget (or a rule) uses `nandi_whm`. It needs a NANDI that has that
address; an older one makes the widget say **Unreachable** with "NANDI answered with an error. Is NANDI up to date?".
The figures are as fresh as the last *Sync from server* in the ERP (*Hosting › WHM accounts*).

## What leaves the computer

- The key goes only to the status address it was saved with, and the WHM address beside it on the same NANDI, in an
  `Authorization: Bearer` header. Redirects are not
  followed, and a save that changes the address without a new key drops the saved key.
- The key is write-only: the settings page never gets it back, and it is never logged or sent to the phone.
- The phone gets only what the widget shows: a title, a value, a colour and up to 30 lines of label and value. NANDI's
  answer holds no server addresses; anything else in it is dropped.

## A rule on NANDI

The **a value is pushed** rule condition works with the keys `nandi` and `nandi_whm` too (for example, a notification when the status
changes). Such a rule also keeps that key being read when no widget shows it.

## Updates

This copy of PhoneBox has NANDI AI; the original project's releases don't. So its updates come only from its own
repository, `masterdevrishi/phonebox`, which has no release yet: the **Updates** card finds nothing to install, and
the agent never replaces itself with a release without NANDI AI. A saved `updates.repo` of `ersinkoc/phonebox` is
moved to this copy's repository. To take a newer PhoneBox, merge the original project's release into this copy and
run `scripts/install.ps1` again.
