# Clicky Nylas Local Connector

This is a tiny local wrapper that lets the Clicky Worker read calendar and email data through Nylas.

It exists because Clicky's Worker expects a simple connector API:

- `POST /calendar/read`
- `POST /email/read`

This wrapper accepts those requests, calls Nylas with your grant IDs, and returns a normalized response back to Clicky.

## 1. Create the local env file

Copy `.env.example` to `.env`.

Example:

```env
NYLAS_API_KEY=nyl_xxxxxxxxxxxxxxxxxxxx
NYLAS_CALENDAR_GRANT_ID=grant_xxxxxxxxxxxxxxxxxxxx
NYLAS_EMAIL_GRANT_ID=grant_xxxxxxxxxxxxxxxxxxxx
WRAPPER_API_KEY=choose_a_long_random_value
PORT=8788
```

Recommended setup:

- `NYLAS_CALENDAR_GRANT_ID`: your Microsoft grant if you want Outlook calendar
- `NYLAS_EMAIL_GRANT_ID`: your Microsoft or Gmail grant, depending on which inbox Clicky should read by default

## 2. Start the connector

```powershell
cd connectors/nylas-local
node server.mjs
```

You should see:

```text
Clicky Nylas connector listening on http://127.0.0.1:8788
```

## 3. Point the Worker at the connector

In `worker/.dev.vars`, add:

```env
CONNECTOR_BASE_URL=http://127.0.0.1:8788
CONNECTOR_API_KEY=choose_a_long_random_value
CONNECTOR_CALENDAR_PATH=/calendar/read
CONNECTOR_EMAIL_PATH=/email/read
```

`CONNECTOR_API_KEY` must exactly match `WRAPPER_API_KEY`.

## 4. Start the Worker

```powershell
cd worker
npx wrangler dev
```

## 5. Supported queries

Calendar:

- `what's in my calendar today`
- `what's in my calendar tomorrow`
- `what's my next meeting`
- `do I have anything after 3pm`

Email:

- `any unread emails`
- `any new emails`
- `any unread emails from John`
- `what important emails arrived today`

## 6. Quick health check

Open:

```text
http://127.0.0.1:8788/health
```

If configured, it will return JSON showing whether calendar and email are ready.

## Notes

- This wrapper currently calls the US Nylas API base URL: `https://api.us.nylas.com/v3`
- It is intentionally small and conservative so it is easy to inspect and adapt
- It is designed for local development first
