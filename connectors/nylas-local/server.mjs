import http from "node:http";
import fs from "node:fs";
import { URL } from "node:url";

loadDotEnv();

const port = Number.parseInt(process.env.PORT ?? "8788", 10);
const nylasApiKey = process.env.NYLAS_API_KEY ?? "";
const calendarGrantId = process.env.NYLAS_CALENDAR_GRANT_ID ?? "";
const emailGrantId = process.env.NYLAS_EMAIL_GRANT_ID ?? "";
const wrapperApiKey = process.env.WRAPPER_API_KEY ?? "";

const server = http.createServer(async (request, response) => {
  try {
    applyCors(response);

    if (request.method === "OPTIONS") {
      response.writeHead(204);
      response.end();
      return;
    }

    if (request.url === "/health") {
      writeJson(response, 200, {
        ok: true,
        calendarConfigured: Boolean(nylasApiKey && calendarGrantId && wrapperApiKey),
        emailConfigured: Boolean(nylasApiKey && emailGrantId && wrapperApiKey)
      });
      return;
    }

    if (!isAuthorized(request, wrapperApiKey)) {
      writeJson(response, 401, {
        wasSuccessful: false,
        isConnectorConfigured: true,
        spokenResponse: "The connector request was not authorized.",
        summary: "connector authentication failed"
      });
      return;
    }

    const body = await readJsonBody(request);
    const transcript = normalizeText(body?.transcript);

    if (request.method === "POST" && request.url === "/calendar/read") {
      const result = await handleCalendarRead(transcript);
      writeJson(response, result.statusCode, result.payload);
      return;
    }

    if (request.method === "POST" && request.url === "/calendar/debug") {
      const result = await handleCalendarDebug(transcript);
      writeJson(response, result.statusCode, result.payload);
      return;
    }

    if (request.method === "POST" && request.url === "/email/read") {
      const result = await handleEmailRead(transcript);
      writeJson(response, result.statusCode, result.payload);
      return;
    }

    if (request.method === "POST" && request.url === "/email/debug") {
      const result = await handleEmailDebug(transcript);
      writeJson(response, result.statusCode, result.payload);
      return;
    }

    writeJson(response, 404, {
      wasSuccessful: false,
      isConnectorConfigured: true,
      spokenResponse: "That connector route does not exist.",
      summary: "route not found"
    });
  } catch (error) {
    writeJson(response, 500, {
      wasSuccessful: false,
      isConnectorConfigured: true,
      spokenResponse: "The Nylas connector ran into an internal error.",
      summary: getErrorMessage(error)
    });
  }
});

server.listen(port, "127.0.0.1", () => {
  console.log(`Clicky Nylas connector listening on http://127.0.0.1:${port}`);
});

async function handleCalendarRead(transcript) {
  if (!nylasApiKey || !calendarGrantId || !wrapperApiKey) {
    return {
      statusCode: 200,
      payload: {
        wasSuccessful: false,
        isConnectorConfigured: false,
        spokenResponse: "The calendar connector is not configured yet.",
        summary: "calendar connector missing configuration"
      }
    };
  }

  const timeRange = resolveCalendarTimeRange(transcript);
  const eventsResult = await fetchCalendarEvents(calendarGrantId, timeRange);
  if (!eventsResult.ok) {
    return connectorFailure("calendar", eventsResult.errorMessage);
  }

  const events = eventsResult.events;
  let filteredEvents = filterEventsForTranscript(events, transcript, timeRange);
  if (filteredEvents.length === 0 && events.length > 0) {
    filteredEvents = [...events];
  }
  const spokenResponse = formatCalendarSpokenResponse(filteredEvents, transcript, timeRange.label);

  return {
    statusCode: 200,
    payload: {
      wasSuccessful: filteredEvents.length > 0,
      isConnectorConfigured: true,
      spokenResponse,
      summary: filteredEvents.length > 0 ? "calendar read completed" : "no matching calendar events found",
      items: filteredEvents.map(toCalendarItem)
    }
  };
}

async function handleCalendarDebug(transcript) {
  if (!nylasApiKey || !calendarGrantId || !wrapperApiKey) {
    return {
      statusCode: 200,
      payload: {
        wasSuccessful: false,
        isConnectorConfigured: false,
        summary: "calendar connector missing configuration"
      }
    };
  }

  const timeRange = resolveCalendarTimeRange(transcript);
  const calendarsResult = await fetchNylasJson(`/grants/${calendarGrantId}/calendars`);
  if (!calendarsResult.ok) {
    return {
      statusCode: 200,
      payload: {
        wasSuccessful: false,
        isConnectorConfigured: true,
        summary: calendarsResult.errorMessage
      }
    };
  }

  const calendars = Array.isArray(calendarsResult.data?.data) ? calendarsResult.data.data : [];
  const calendarSummaries = [];
  const eventSummaries = [];

  for (const calendar of calendars) {
    const calendarId = calendar?.id;
    if (!calendarId) {
      continue;
    }

    calendarSummaries.push({
      id: calendar.id ?? null,
      name: calendar.name ?? null,
      description: calendar.description ?? null,
      readOnly: calendar.read_only ?? null,
      isPrimary: calendar.is_primary ?? null
    });

    const eventsResult = await fetchNylasJson(
      `/grants/${calendarGrantId}/events?calendar_id=${encodeURIComponent(calendarId)}&limit=25&start=${timeRange.startEpochSeconds}&end=${timeRange.endEpochSeconds}`
    );

    if (!eventsResult.ok) {
      eventSummaries.push({
        calendarId,
        error: eventsResult.errorMessage
      });
      continue;
    }

    const events = Array.isArray(eventsResult.data?.data) ? eventsResult.data.data : [];
    eventSummaries.push({
      calendarId,
      calendarName: calendar.name ?? null,
      eventCount: events.length,
      events: events.map((event) => ({
        id: event?.id ?? null,
        title: event?.title ?? null,
        start: event?.when?.start_time ?? event?.when?.start_date ?? null,
        end: event?.when?.end_time ?? event?.when?.end_date ?? null,
        status: event?.status ?? null
      }))
    });
  }

  return {
    statusCode: 200,
    payload: {
      wasSuccessful: true,
      isConnectorConfigured: true,
      requestedRange: {
        label: timeRange.label,
        startEpochSeconds: timeRange.startEpochSeconds,
        endEpochSeconds: timeRange.endEpochSeconds,
        startsAfter: timeRange.startsAfter,
        startsBefore: timeRange.startsBefore
      },
      calendars: calendarSummaries,
      eventLookups: eventSummaries
    }
  };
}

async function fetchCalendarEvents(grantId, timeRange) {
  const calendarsResult = await fetchNylasJson(`/grants/${grantId}/calendars`);
  if (!calendarsResult.ok) {
    return { ok: false, errorMessage: calendarsResult.errorMessage };
  }

  const calendars = Array.isArray(calendarsResult.data?.data) ? calendarsResult.data.data : [];
  const candidateCalendarIds = calendars
    .map((calendar) => calendar?.id)
    .filter((calendarId) => typeof calendarId === "string" && calendarId.length > 0);

  if (candidateCalendarIds.length === 0) {
    candidateCalendarIds.push("primary");
  }

  const uniqueEvents = new Map();

  for (const calendarId of candidateCalendarIds) {
    const eventsResult = await fetchNylasJson(
      `/grants/${grantId}/events?calendar_id=${encodeURIComponent(calendarId)}&limit=25&start=${timeRange.startEpochSeconds}&end=${timeRange.endEpochSeconds}`
    );

    if (!eventsResult.ok) {
      continue;
    }

    const events = Array.isArray(eventsResult.data?.data) ? eventsResult.data.data : [];
    for (const event of events) {
      const eventId = event?.id ?? `${calendarId}:${event?.title ?? "unknown"}:${event?.when?.start_time ?? event?.when?.start_date ?? ""}`;
      if (!uniqueEvents.has(eventId)) {
        uniqueEvents.set(eventId, event);
      }
    }
  }

  return {
    ok: true,
    events: Array.from(uniqueEvents.values()).sort((left, right) => {
      const leftTime = new Date(left?.when?.start_time ?? left?.when?.start_date ?? 0).getTime();
      const rightTime = new Date(right?.when?.start_time ?? right?.when?.start_date ?? 0).getTime();
      return leftTime - rightTime;
    })
  };
}

async function handleEmailRead(transcript) {
  if (!nylasApiKey || !emailGrantId || !wrapperApiKey) {
    return {
      statusCode: 200,
      payload: {
        wasSuccessful: false,
        isConnectorConfigured: false,
        spokenResponse: "The email connector is not configured yet.",
        summary: "email connector missing configuration"
      }
    };
  }

  const query = resolveEmailQuery(transcript);
  const messagesResult = await fetchEmailMessages(emailGrantId, query);
  if (!messagesResult.ok) {
    return connectorFailure("email", messagesResult.errorMessage);
  }

  const messages = messagesResult.messages;
  const filteredMessages = filterMessagesForTranscript(messages, query);
  const spokenResponse = formatEmailSpokenResponse(filteredMessages, query);

  return {
    statusCode: 200,
    payload: {
      wasSuccessful: filteredMessages.length > 0,
      isConnectorConfigured: true,
      spokenResponse,
      summary: filteredMessages.length > 0 ? "email read completed" : "no matching emails found",
      items: filteredMessages.map(toEmailItem)
    }
  };
}

async function handleEmailDebug(transcript) {
  if (!nylasApiKey || !emailGrantId || !wrapperApiKey) {
    return {
      statusCode: 200,
      payload: {
        wasSuccessful: false,
        isConnectorConfigured: false,
        summary: "email connector missing configuration"
      }
    };
  }

  const query = resolveEmailQuery(transcript);
  const foldersResult = await fetchNylasJson(`/grants/${emailGrantId}/folders`);
  if (!foldersResult.ok) {
    return {
      statusCode: 200,
      payload: {
        wasSuccessful: false,
        isConnectorConfigured: true,
        summary: foldersResult.errorMessage
      }
    };
  }

  const folders = Array.isArray(foldersResult.data?.data) ? foldersResult.data.data : [];
  const folderSummaries = folders.map((folder) => ({
    id: folder?.id ?? null,
    name: folder?.name ?? null,
    displayName: folder?.display_name ?? null,
    systemFolder: folder?.system_folder ?? null
  }));

  const messagesResult = await fetchEmailMessages(emailGrantId, query);
  return {
    statusCode: 200,
    payload: {
      wasSuccessful: messagesResult.ok,
      isConnectorConfigured: true,
      query,
      folders: folderSummaries,
      messageResult: messagesResult.ok
        ? {
            messageCount: messagesResult.messages.length,
            messages: messagesResult.messages.map((message) => ({
              id: message?.id ?? null,
              subject: message?.subject ?? null,
              date: message?.date ?? null,
              unread: message?.unread ?? null,
              snippet: message?.snippet ?? null,
              from: Array.isArray(message?.from) ? message.from : []
            }))
          }
        : {
            error: messagesResult.errorMessage
          }
    }
  };
}

async function fetchEmailMessages(grantId, query) {
  const foldersResult = await fetchNylasJson(`/grants/${grantId}/folders`);
  if (!foldersResult.ok) {
    return { ok: false, errorMessage: foldersResult.errorMessage };
  }

  const folders = Array.isArray(foldersResult.data?.data) ? foldersResult.data.data : [];
  const inboxFolderIds = folders
    .filter((folder) => isInboxFolder(folder))
    .map((folder) => folder?.id)
    .filter((folderId) => typeof folderId === "string" && folderId.length > 0);

  const folderIdsToQuery = inboxFolderIds.length > 0 ? inboxFolderIds : [null];
  const uniqueMessages = new Map();
  let lastError = "";

  for (const folderId of folderIdsToQuery) {
    const queryParams = new URLSearchParams({
      limit: "10"
    });

    if (folderId) {
      queryParams.set("in", folderId);
    }

    if (query.unreadOnly) {
      queryParams.set("unread", "true");
    }

    if (query.senderQuery && query.senderQuery.includes("@")) {
      queryParams.set("from", query.senderQuery);
    }

    if (query.afterEpochSeconds) {
      queryParams.set("received_after", String(query.afterEpochSeconds));
    }

    if (query.beforeEpochSeconds) {
      queryParams.set("received_before", String(query.beforeEpochSeconds));
    }

    const messagesResult = await fetchNylasJson(`/grants/${grantId}/messages?${queryParams.toString()}`);
    if (!messagesResult.ok) {
      lastError = messagesResult.errorMessage;
      continue;
    }

    const messages = Array.isArray(messagesResult.data?.data) ? messagesResult.data.data : [];
    for (const message of messages) {
      const messageId = message?.id;
      if (messageId && !uniqueMessages.has(messageId)) {
        uniqueMessages.set(messageId, message);
      }
    }
  }

  if (uniqueMessages.size === 0 && lastError) {
    return { ok: false, errorMessage: lastError };
  }

  return {
    ok: true,
    messages: Array.from(uniqueMessages.values())
  };
}

async function fetchNylasJson(path) {
  const url = `https://api.us.nylas.com/v3${path}`;
  try {
    const response = await fetch(url, {
      headers: {
        Authorization: `Bearer ${nylasApiKey}`,
        Accept: "application/json"
      }
    });

    const text = await response.text();
    const data = text ? safeParseJson(text) : null;

    if (!response.ok) {
      return {
        ok: false,
        errorMessage: data?.error?.message ?? data?.message ?? `${response.status} ${response.statusText}`
      };
    }

    return { ok: true, data };
  } catch (error) {
    return { ok: false, errorMessage: getErrorMessage(error) };
  }
}

function connectorFailure(kind, errorMessage) {
  return {
    statusCode: 200,
    payload: {
      wasSuccessful: false,
      isConnectorConfigured: true,
      spokenResponse: `I couldn't read your ${kind} through Nylas right now.`,
      summary: errorMessage
    }
  };
}

function resolveCalendarTimeRange(transcript) {
  const now = new Date();
  const todayStart = startOfDay(now);
  const tomorrowStart = addDays(todayStart, 1);
  const dayAfterTomorrowStart = addDays(todayStart, 2);

  if (containsAny(transcript, ["tomorrow"])) {
    return {
      label: "tomorrow",
      startsAfter: tomorrowStart.toISOString(),
      startsBefore: dayAfterTomorrowStart.toISOString(),
      startEpochSeconds: Math.floor(tomorrowStart.getTime() / 1000),
      endEpochSeconds: Math.floor(dayAfterTomorrowStart.getTime() / 1000),
      from: tomorrowStart,
      to: dayAfterTomorrowStart
    };
  }

  return {
    label: "today",
    startsAfter: todayStart.toISOString(),
    startsBefore: dayAfterTomorrowStart.toISOString(),
    startEpochSeconds: Math.floor(todayStart.getTime() / 1000),
    endEpochSeconds: Math.floor(dayAfterTomorrowStart.getTime() / 1000),
    from: todayStart,
    to: dayAfterTomorrowStart
  };
}

function filterEventsForTranscript(events, transcript, timeRange) {
  let filtered = events.filter((event) => {
    const start = new Date(event.when?.start_time ?? event.when?.start_date ?? 0);
    return start >= timeRange.from && start < timeRange.to;
  });

  if (containsAny(transcript, ["after 3", "after three", "this afternoon", "afternoon"])) {
    filtered = filtered.filter((event) => {
      const start = new Date(event.when?.start_time ?? event.when?.start_date ?? 0);
      return start.getHours() >= 15;
    });
  }

  if (containsAny(transcript, ["next meeting", "next event"])) {
    filtered = filtered.slice(0, 1);
  }

  return filtered;
}

function formatCalendarSpokenResponse(events, transcript, label) {
  if (events.length === 0) {
    if (containsAny(transcript, ["after 3", "after three", "this afternoon", "afternoon"])) {
      return `You do not have anything in your calendar ${label} after 3 PM.`;
    }

    return `You do not have anything in your calendar for ${label}.`;
  }

  if (containsAny(transcript, ["next meeting", "next event"])) {
    const event = events[0];
    return `Your next meeting is ${event.title ?? "an event"} at ${formatEventTime(event)}.`;
  }

  const summaries = events.slice(0, 3).map((event) => `${event.title ?? "Untitled event"} at ${formatEventTime(event)}`);
  const prefix = label === "tomorrow" ? "Tomorrow you have" : "Today you have";
  return `${prefix} ${joinNaturalLanguage(summaries)}.`;
}

function toCalendarItem(event) {
  return {
    title: event.title ?? "Untitled event",
    start: event.when?.start_time ?? event.when?.start_date ?? null,
    end: event.when?.end_time ?? event.when?.end_date ?? null
  };
}

function resolveEmailQuery(transcript) {
  const todayStart = startOfDay(new Date());
  const tomorrowStart = addDays(todayStart, 1);
  const senderMatch = transcript.match(/\bfrom\s+([a-z0-9._%+-]+(?:\s+[a-z0-9._%+-]+){0,2})/i);

  return {
    unreadOnly: containsAny(transcript, ["unread", "new emails", "new email"]),
    senderQuery: senderMatch?.[1]?.trim() ?? "",
    wantsDetail: containsAny(transcript, [
      "latest email",
      "latest unread email",
      "read my email",
      "read me the email",
      "details",
      "what did",
      "what does",
      "what says",
      "open email"
    ]),
    afterEpochSeconds: containsAny(transcript, ["today", "today's", "arrived today"])
      ? Math.floor(todayStart.getTime() / 1000)
      : undefined,
    beforeEpochSeconds: containsAny(transcript, ["today", "today's", "arrived today"])
      ? Math.floor(tomorrowStart.getTime() / 1000)
      : undefined
  };
}

function filterMessagesForTranscript(messages, query) {
  let filtered = messages;

  if (query.senderQuery) {
    const senderQuery = query.senderQuery.toLowerCase();
    filtered = filtered.filter((message) => {
      const from = Array.isArray(message.from) ? message.from : [];
      return from.some((entry) => {
        const name = normalizeText(entry.name);
        const email = normalizeText(entry.email);
        return name.includes(senderQuery) || email.includes(senderQuery);
      });
    });
  }

  return filtered.slice(0, 5);
}

function isInboxFolder(folder) {
  const systemFolder = normalizeText(folder?.system_folder);
  const name = normalizeText(folder?.name);
  const displayName = normalizeText(folder?.display_name);

  return systemFolder === "inbox"
    || name === "inbox"
    || displayName === "inbox";
}

function formatEmailSpokenResponse(messages, query) {
  if (messages.length === 0) {
    if (query.senderQuery) {
      return `I couldn't find any matching emails from ${query.senderQuery}.`;
    }

    return query.unreadOnly
      ? "You do not have any matching unread emails."
      : "I couldn't find any matching emails.";
  }

  if (query.wantsDetail) {
    const message = messages[0];
    const from = Array.isArray(message.from) && message.from.length > 0
      ? message.from[0].name || message.from[0].email || "someone"
      : "someone";
    const snippet = normalizeSnippet(message.snippet);
    const receivedAt = formatEmailTime(message.date);
    return `The latest matching email is ${message.subject || "No subject"} from ${from}${receivedAt ? ` at ${receivedAt}` : ""}.${snippet ? ` It says: ${snippet}` : ""}`;
  }

  const lead = query.unreadOnly ? `You have ${messages.length} matching unread emails.` : `I found ${messages.length} matching emails.`;
  const previews = messages.slice(0, 3).map((message) => {
    const from = Array.isArray(message.from) && message.from.length > 0
      ? message.from[0].name || message.from[0].email || "someone"
      : "someone";
    const snippet = normalizeSnippet(message.snippet);
    return snippet
      ? `${message.subject || "No subject"} from ${from}: ${snippet}`
      : `${message.subject || "No subject"} from ${from}`;
  });

  return `${lead} ${joinNaturalLanguage(previews)}.`;
}

function toEmailItem(message) {
  const from = Array.isArray(message.from) && message.from.length > 0
    ? message.from[0]
    : null;

  return {
    subject: message.subject ?? "No subject",
    fromName: from?.name ?? null,
    fromEmail: from?.email ?? null,
    receivedAt: message.date ?? null,
    unread: Boolean(message.unread),
    snippet: message?.snippet ?? null,
    threadId: message?.thread_id ?? null
  };
}

function formatEventTime(event) {
  const rawStartTime = event.when?.start_time;
  const rawStartDate = event.when?.start_date;
  const date = typeof rawStartTime === "number"
    ? new Date(rawStartTime * 1000)
    : new Date(rawStartDate ?? rawStartTime ?? 0);

  if (Number.isNaN(date.getTime())) {
    return "an unknown time";
  }

  return new Intl.DateTimeFormat("en-GB", {
    hour: "numeric",
    minute: "2-digit"
  }).format(date);
}

function normalizeSnippet(value) {
  const snippet = (value ?? "").toString().replace(/\s+/g, " ").trim();
  if (!snippet) {
    return "";
  }

  return snippet.length > 180
    ? `${snippet.slice(0, 177).trimEnd()}...`
    : snippet;
}

function formatEmailTime(value) {
  if (!value) {
    return "";
  }

  const numericValue = typeof value === "number"
    ? value
    : Number.parseInt(value, 10);
  const date = Number.isFinite(numericValue)
    ? new Date(numericValue * 1000)
    : new Date(value);

  if (Number.isNaN(date.getTime())) {
    return "";
  }

  return new Intl.DateTimeFormat("en-GB", {
    hour: "numeric",
    minute: "2-digit"
  }).format(date);
}

function readJsonBody(request) {
  return new Promise((resolve, reject) => {
    const chunks = [];

    request.on("data", (chunk) => chunks.push(chunk));
    request.on("end", () => {
      if (chunks.length === 0) {
        resolve({});
        return;
      }

      try {
        const text = Buffer.concat(chunks).toString("utf8");
        resolve(text ? JSON.parse(text) : {});
      } catch (error) {
        reject(error);
      }
    });
    request.on("error", reject);
  });
}

function writeJson(response, statusCode, body) {
  response.writeHead(statusCode, { "Content-Type": "application/json; charset=utf-8" });
  response.end(JSON.stringify(body));
}

function isAuthorized(request, expectedApiKey) {
  if (!expectedApiKey) {
    return false;
  }

  const authHeader = request.headers.authorization ?? "";
  return authHeader === `Bearer ${expectedApiKey}`;
}

function applyCors(response) {
  response.setHeader("Access-Control-Allow-Origin", "*");
  response.setHeader("Access-Control-Allow-Headers", "Content-Type, Authorization");
  response.setHeader("Access-Control-Allow-Methods", "POST, OPTIONS, GET");
}

function loadDotEnv() {
  const path = new URL("./.env", import.meta.url);
  if (!fs.existsSync(path)) {
    return;
  }

  const content = fs.readFileSync(path, "utf8");
  for (const line of content.split(/\r?\n/)) {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith("#")) {
      continue;
    }

    const separatorIndex = trimmed.indexOf("=");
    if (separatorIndex <= 0) {
      continue;
    }

    const key = trimmed.slice(0, separatorIndex).trim();
    const value = trimmed.slice(separatorIndex + 1).trim();
    if (!process.env[key]) {
      process.env[key] = value;
    }
  }
}

function normalizeText(value) {
  return (value ?? "").toString().trim().toLowerCase();
}

function containsAny(text, terms) {
  return terms.some((term) => text.includes(term));
}

function joinNaturalLanguage(parts) {
  if (parts.length <= 1) {
    return parts[0] ?? "";
  }

  if (parts.length === 2) {
    return `${parts[0]} and ${parts[1]}`;
  }

  return `${parts.slice(0, -1).join(", ")}, and ${parts.at(-1)}`;
}

function safeParseJson(value) {
  try {
    return JSON.parse(value);
  } catch {
    return null;
  }
}

function getErrorMessage(error) {
  return error instanceof Error ? error.message : String(error);
}

function startOfDay(date) {
  return new Date(date.getFullYear(), date.getMonth(), date.getDate(), 0, 0, 0, 0);
}

function addDays(date, dayCount) {
  return new Date(date.getTime() + (dayCount * 24 * 60 * 60 * 1000));
}
