/**
 * Clicky Proxy Worker
 *
 * Proxies requests to Anthropic, ElevenLabs, and AssemblyAI so the app never
 * ships with raw API keys.
 *
 * Routes:
 *   POST /chat            -> Anthropic Messages API (general chat / fallback)
 *   POST /plan            -> Anthropic Messages API with planner model selection
 *   POST /tts             -> ElevenLabs TTS API
 *   POST /transcribe-token -> AssemblyAI temp websocket token
 *   POST /calendar/read   -> Connector-backed calendar read proxy
 *   POST /email/read      -> Connector-backed email read proxy
 */

interface Env {
  ANTHROPIC_API_KEY: string;
  ELEVENLABS_API_KEY: string;
  ELEVENLABS_VOICE_ID: string;
  ASSEMBLYAI_API_KEY: string;
  ANTHROPIC_FAST_PLANNER_MODEL?: string;
  ANTHROPIC_DEEP_REASONER_MODEL?: string;
  CONNECTOR_BASE_URL?: string;
  CONNECTOR_API_KEY?: string;
  CONNECTOR_CALENDAR_PATH?: string;
  CONNECTOR_EMAIL_PATH?: string;
}

export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const url = new URL(request.url);

    if (request.method !== "POST") {
      return new Response("Method not allowed", { status: 405 });
    }

    try {
      if (url.pathname === "/chat") {
        return await handleAnthropicProxy(request, env, { routeName: "/chat" });
      }

      if (url.pathname === "/plan") {
        return await handlePlan(request, env);
      }

      if (url.pathname === "/tts") {
        return await handleTTS(request, env);
      }

      if (url.pathname === "/transcribe-token") {
        return await handleTranscribeToken(env);
      }

      if (url.pathname === "/calendar/read") {
        return await handleConnectorRead(request, env, {
          routeName: "/calendar/read",
          connectorPath: env.CONNECTOR_CALENDAR_PATH ?? "/calendar/read",
          unavailableSpokenResponse: "i can't read your calendar directly yet because no calendar connector is configured.",
          unavailableSummary: "calendar connector unavailable"
        });
      }

      if (url.pathname === "/email/read") {
        return await handleConnectorRead(request, env, {
          routeName: "/email/read",
          connectorPath: env.CONNECTOR_EMAIL_PATH ?? "/email/read",
          unavailableSpokenResponse: "i can't read your email directly yet because no email connector is configured.",
          unavailableSummary: "email connector unavailable"
        });
      }
    } catch (error) {
      console.error(`[${url.pathname}] Unhandled error:`, error);
      return new Response(JSON.stringify({ error: String(error) }), {
        status: 500,
        headers: { "content-type": "application/json" },
      });
    }

    return new Response("Not found", { status: 404 });
  },
};

async function handlePlan(request: Request, env: Env): Promise<Response> {
  const body = await request.json<AnthropicPlanRequest>();
  const chosenModel = choosePlannerModel(body, env);

  const forwardedBody = {
    ...body,
    model: chosenModel,
  };

  delete (forwardedBody as Record<string, unknown>).plannerMode;

  return handleAnthropicProxy(
    new Request(request.url, {
      method: request.method,
      headers: request.headers,
      body: JSON.stringify(forwardedBody),
    }),
    env,
    { routeName: "/plan" }
  );
}

async function handleAnthropicProxy(
  request: Request,
  env: Env,
  options: { routeName: string }
): Promise<Response> {
  const body = await request.text();

  const response = await fetch("https://api.anthropic.com/v1/messages", {
    method: "POST",
    headers: {
      "x-api-key": env.ANTHROPIC_API_KEY,
      "anthropic-version": "2023-06-01",
      "content-type": "application/json",
    },
    body,
  });

  if (!response.ok) {
    const errorBody = await response.text();
    console.error(`[${options.routeName}] Anthropic API error ${response.status}: ${errorBody}`);
    return new Response(errorBody, {
      status: response.status,
      headers: { "content-type": "application/json" },
    });
  }

  return new Response(response.body, {
    status: response.status,
    headers: {
      "content-type": response.headers.get("content-type") || "text/event-stream",
      "cache-control": "no-cache",
    },
  });
}

function choosePlannerModel(body: AnthropicPlanRequest, env: Env): string {
  const requestedModel = typeof body.model === "string" && body.model.length > 0
    ? body.model
    : "claude-sonnet-4-6";

  if (body.plannerMode === "deep_reasoner") {
    return env.ANTHROPIC_DEEP_REASONER_MODEL || requestedModel;
  }

  return env.ANTHROPIC_FAST_PLANNER_MODEL || requestedModel;
}

async function handleTranscribeToken(env: Env): Promise<Response> {
  const response = await fetch(
    "https://streaming.assemblyai.com/v3/token?expires_in_seconds=480",
    {
      method: "GET",
      headers: {
        authorization: env.ASSEMBLYAI_API_KEY,
      },
    }
  );

  if (!response.ok) {
    const errorBody = await response.text();
    console.error(`[/transcribe-token] AssemblyAI token error ${response.status}: ${errorBody}`);
    return new Response(errorBody, {
      status: response.status,
      headers: { "content-type": "application/json" },
    });
  }

  const data = await response.text();
  return new Response(data, {
    status: 200,
    headers: { "content-type": "application/json" },
  });
}

async function handleTTS(request: Request, env: Env): Promise<Response> {
  const body = await request.text();
  const voiceId = env.ELEVENLABS_VOICE_ID;

  const response = await fetch(
    `https://api.elevenlabs.io/v1/text-to-speech/${voiceId}`,
    {
      method: "POST",
      headers: {
        "xi-api-key": env.ELEVENLABS_API_KEY,
        "content-type": "application/json",
        accept: "audio/mpeg",
      },
      body,
    }
  );

  if (!response.ok) {
    const errorBody = await response.text();
    console.error(`[/tts] ElevenLabs API error ${response.status}: ${errorBody}`);
    return new Response(errorBody, {
      status: response.status,
      headers: { "content-type": "application/json" },
    });
  }

  return new Response(response.body, {
    status: response.status,
    headers: {
      "content-type": response.headers.get("content-type") || "audio/mpeg",
    },
  });
}

async function handleConnectorRead(
  request: Request,
  env: Env,
  options: {
    routeName: string;
    connectorPath: string;
    unavailableSpokenResponse: string;
    unavailableSummary: string;
  }
): Promise<Response> {
  if (!env.CONNECTOR_BASE_URL) {
    return Response.json(
      {
        wasSuccessful: false,
        isConnectorConfigured: false,
        spokenResponse: options.unavailableSpokenResponse,
        summary: options.unavailableSummary
      },
      { status: 200 }
    );
  }

  const baseUrl = env.CONNECTOR_BASE_URL.replace(/\/+$/, "");
  const connectorPath = options.connectorPath.startsWith("/")
    ? options.connectorPath
    : `/${options.connectorPath}`;
  const upstreamUrl = `${baseUrl}${connectorPath}`;
  const body = await request.text();

  const headers = new Headers({
    "content-type": "application/json",
  });

  if (env.CONNECTOR_API_KEY) {
    headers.set("authorization", `Bearer ${env.CONNECTOR_API_KEY}`);
  }

  const response = await fetch(upstreamUrl, {
    method: "POST",
    headers,
    body,
  });

  if (!response.ok) {
    const errorBody = await response.text();
    console.error(`[${options.routeName}] Connector API error ${response.status}: ${errorBody}`);
    return Response.json(
      {
        wasSuccessful: false,
        isConnectorConfigured: true,
        spokenResponse: `i reached the connector for ${options.routeName}, but it returned an error.`,
        summary: `connector read failed with status ${response.status}`
      },
      { status: response.status }
    );
  }

  return new Response(response.body, {
    status: response.status,
    headers: {
      "content-type": response.headers.get("content-type") || "application/json",
      "cache-control": "no-cache",
    },
  });
}

interface AnthropicPlanRequest {
  model?: string;
  plannerMode?: "fast_planner" | "deep_reasoner" | string;
}
