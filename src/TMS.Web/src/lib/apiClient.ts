import type { AntiforgeryTokenDto, ProblemDetails } from "../types/api";

export interface ApiError {
  status: number;
  title: string;
  detail?: string;
  code?: string;
}

export interface ApiRequestOptions extends Omit<RequestInit, "body"> {
  body?: unknown;
  skipAuthRedirect?: boolean;
}

const MUTATING_METHODS = new Set(["POST", "PUT", "PATCH", "DELETE"]);
const REQUEST_TIMEOUT_MS = 15000;

let cachedCsrfToken: string | null = null;
let csrfPromise: Promise<string> | null = null;
let csrfGeneration = 0;
let redirectHandler: (path: string) => void = defaultRedirect;
let unauthorizedHandler: (() => void) | null = null;

function defaultRedirect(path: string): void {
  if (window.location.pathname !== path) {
    window.location.assign(path);
  }
}

export function setRedirectHandler(handler: ((path: string) => void) | null): void {
  redirectHandler = handler ?? defaultRedirect;
}

export function setUnauthorizedHandler(handler: (() => void) | null): void {
  unauthorizedHandler = handler;
}

export function resetApiHandlers(): void {
  redirectHandler = defaultRedirect;
  unauthorizedHandler = null;
}

export function getApiBaseUrl(): string {
  const configured: string | undefined = import.meta.env.VITE_API_URL;
  if (configured && configured.trim().length > 0) {
    return configured.trim().replace(/\/+$/, "");
  }

  if (import.meta.env.MODE === "test") {
    return "https://localhost:7001";
  }

  throw new Error("VITE_API_URL must be configured in .env.local.");
}

async function fetchCsrfToken(generation: number): Promise<string> {
  const response = await fetch(`${getApiBaseUrl()}/api/auth/antiforgery`, {
    method: "GET",
    credentials: "include"
  });

  if (!response.ok) {
    const error = await parseApiError(response);
    console.error("Failed to fetch CSRF token", { status: error.status });
    throw error;
  }

  const data = (await response.json()) as Partial<AntiforgeryTokenDto>;
  if (typeof data.token !== "string" || data.token.trim().length === 0) {
    console.error("Received empty CSRF token from /api/auth/antiforgery");
    throw {
      status: 500,
      title: "Received empty CSRF token from server"
    } satisfies ApiError;
  }

  // Re-fetch active token if refreshCsrfToken() ran while this request was in flight
  if (generation !== csrfGeneration) {
    return getCsrfToken();
  }

  cachedCsrfToken = data.token;
  return data.token;
}

function startCsrfFetch(): Promise<string> {
  const generation = csrfGeneration;
  const pending = fetchCsrfToken(generation).finally(() => {
    if (csrfPromise === pending) {
      csrfPromise = null;
    }
  });
  csrfPromise = pending;
  return pending;
}

export async function getCsrfToken(): Promise<string> {
  if (cachedCsrfToken) {
    return cachedCsrfToken;
  }

  // Dedupe concurrent mutating calls so they share one antiforgery request
  if (!csrfPromise) {
    return startCsrfFetch();
  }

  return csrfPromise;
}

// Call after Login and Logout because ASP.NET Core binds CSRF tokens to user identity
export async function refreshCsrfToken(): Promise<string> {
  csrfGeneration += 1;
  cachedCsrfToken = null;
  return startCsrfFetch();
}

export function clearCsrfTokenCache(): void {
  csrfGeneration += 1;
  cachedCsrfToken = null;
  csrfPromise = null;
}

function extractFirstValidationMessage(errors: Record<string, string[]> | undefined): string | null {
  if (!errors) {
    return null;
  }

  const keys = Object.keys(errors);
  for (const key of keys) {
    const messages = errors[key];
    if (Array.isArray(messages) && messages.length > 0 && messages[0].trim().length > 0) {
      return messages[0];
    }
  }

  return null;
}

async function parseApiError(response: Response): Promise<ApiError> {
  let payload: ProblemDetails | null = null;
  const contentType = response.headers.get("content-type") ?? "";
  try {
    const parsed: unknown = await response.json();
    if (parsed !== null && typeof parsed === "object") {
      payload = parsed as ProblemDetails;
    }
  } catch (error) {
    if (contentType.includes("json")) {
      console.error("Failed to parse JSON error response", { status: response.status, error });
    }
    payload = null;
  }

  const validationMessage = extractFirstValidationMessage(payload?.errors);
  const title = validationMessage ?? payload?.title ?? (response.statusText || "Request failed");

  return {
    status: response.status,
    title,
    detail: payload?.detail,
    code: payload?.code
  };
}

export async function apiRequest<T>(path: string, options: ApiRequestOptions = {}): Promise<T> {
  const { skipAuthRedirect = false, body: rawBody, headers: rawHeaders, ...fetchOptions } = options;
  const method = (fetchOptions.method ?? "GET").toUpperCase();
  const headers = new Headers(rawHeaders);

  if (MUTATING_METHODS.has(method)) {
    const token = await getCsrfToken();
    headers.set("X-CSRF-TOKEN", token);
  }

  let body: BodyInit | undefined;
  if (rawBody instanceof FormData) {
    body = rawBody;
  } else if (rawBody !== undefined) {
    if (!headers.has("Content-Type")) {
      headers.set("Content-Type", "application/json");
    }
    body = JSON.stringify(rawBody);
  }

  // Skip synthetic AbortController under jsdom tests (undici rejects jsdom's AbortSignal class)
  const useTimeout = !fetchOptions.signal && import.meta.env.MODE !== "test";
  const timeoutController = useTimeout ? new AbortController() : null;
  const timeoutId = timeoutController
    ? window.setTimeout(() => timeoutController.abort(), REQUEST_TIMEOUT_MS)
    : undefined;
  let response: Response;
  try {
    response = await fetch(`${getApiBaseUrl()}${path}`, {
      ...fetchOptions,
      ...(fetchOptions.signal || timeoutController
        ? { signal: fetchOptions.signal ?? timeoutController?.signal }
        : {}),
      method,
      headers,
      body,
      credentials: "include"
    });
  } catch (error) {
    console.error("API network error", { method, path, error });
    throw {
      status: 0,
      title: "Network error. Please check your connection and try again."
    } satisfies ApiError;
  } finally {
    if (timeoutId !== undefined) {
      window.clearTimeout(timeoutId);
    }
  }

  if (!response.ok) {
    const error = await parseApiError(response);
    if (error.status >= 500) {
      console.error("API server error", { method, path, status: error.status });
    }

    if (!skipAuthRedirect) {
      if (error.status === 401) {
        clearCsrfTokenCache();
        unauthorizedHandler?.();
        redirectHandler("/login");
      } else if (error.status === 403 && error.code === "PASSWORD_CHANGE_REQUIRED") {
        if (window.location.pathname !== "/change-password") {
          redirectHandler("/change-password");
        }
      }
    }

    throw error;
  }

  if (response.status === 204) {
    return undefined as T;
  }

  try {
    return (await response.json()) as T;
  } catch (error) {
    console.error("Failed to parse JSON response", { method, path, status: response.status, error });
    throw {
      status: response.status,
      title: "Unexpected response from server."
    } satisfies ApiError;
  }
}
