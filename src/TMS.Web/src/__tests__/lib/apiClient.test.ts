import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import {
  apiRequest,
  clearCsrfTokenCache,
  refreshCsrfToken,
  resetApiHandlers,
  setRedirectHandler,
  setUnauthorizedHandler,
  type ApiError
} from "../../lib/apiClient";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => {
  server.listen({ onUnhandledRequest: "error" });
});

afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
  window.history.replaceState(null, "", "/");
});

afterAll(() => {
  server.close();
});

describe("apiClient", () => {
  it("deduplicates concurrent CSRF fetches and attaches X-CSRF-TOKEN with credentials", async () => {
    let csrfCalls = 0;
    const seenTokens: Array<string | null> = [];
    const seenCredentials: Array<RequestCredentials | undefined> = [];

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, async () => {
        csrfCalls += 1;
        await new Promise((resolve) => setTimeout(resolve, 20));
        return HttpResponse.json({ token: "csrf-1" });
      }),
      http.post(`${API_URL}/api/items`, ({ request }) => {
        seenTokens.push(request.headers.get("X-CSRF-TOKEN"));
        seenCredentials.push(request.credentials);
        return HttpResponse.json({ ok: true });
      })
    );

    const [first, second] = await Promise.all([
      apiRequest<{ ok: boolean }>("/api/items", { method: "POST", body: { name: "a" } }),
      apiRequest<{ ok: boolean }>("/api/items", { method: "POST", body: { name: "b" } })
    ]);

    expect(first.ok).toBe(true);
    expect(second.ok).toBe(true);
    expect(csrfCalls).toBe(1);
    expect(seenTokens).toEqual(["csrf-1", "csrf-1"]);
    expect(seenCredentials).toEqual(["include", "include"]);
  });

  it("refreshCsrfToken clears cached token and fetches a fresh token", async () => {
    let counter = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => {
        counter += 1;
        return HttpResponse.json({ token: `csrf-${counter}` });
      })
    );

    const first = await refreshCsrfToken();
    const second = await refreshCsrfToken();

    expect(first).toBe("csrf-1");
    expect(second).toBe("csrf-2");
    expect(counter).toBe(2);
  });

  it("parses ProblemDetails errors and calls unauthorizedHandler + redirects on 401 and 403 PASSWORD_CHANGE_REQUIRED", async () => {
    const redirectSpy = vi.fn();
    const unauthorizedSpy = vi.fn();
    setRedirectHandler(redirectSpy);
    setUnauthorizedHandler(unauthorizedSpy);

    server.use(
      http.get(`${API_URL}/api/unauth`, () =>
        HttpResponse.json(
          { status: 401, title: "Unauthorized", detail: "Sign in required" },
          { status: 401 }
        )
      ),
      http.get(`${API_URL}/api/password-check`, () =>
        HttpResponse.json(
          { status: 403, title: "Forbidden", code: "PASSWORD_CHANGE_REQUIRED" },
          { status: 403 }
        )
      )
    );

    let unauthError: ApiError | null = null;
    try {
      await apiRequest("/api/unauth");
    } catch (error) {
      unauthError = error as ApiError;
    }

    let passwordError: ApiError | null = null;
    try {
      await apiRequest("/api/password-check");
    } catch (error) {
      passwordError = error as ApiError;
    }

    expect(unauthError?.status).toBe(401);
    expect(unauthError?.detail).toBe("Sign in required");
    expect(unauthorizedSpy).toHaveBeenCalledTimes(1);
    expect(passwordError?.status).toBe(403);
    expect(passwordError?.code).toBe("PASSWORD_CHANGE_REQUIRED");
    expect(redirectSpy).toHaveBeenNthCalledWith(1, "/login");
    expect(redirectSpy).toHaveBeenNthCalledWith(2, "/change-password");
  });

  it("skipAuthRedirect suppresses redirect, unauthorizedHandler, and CSRF clear", async () => {
    const redirectSpy = vi.fn();
    const unauthorizedSpy = vi.fn();
    setRedirectHandler(redirectSpy);
    setUnauthorizedHandler(unauthorizedSpy);

    let csrfCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => {
        csrfCalls += 1;
        return HttpResponse.json({ token: `csrf-${csrfCalls}` });
      }),
      http.post(`${API_URL}/api/auth/login`, () =>
        HttpResponse.json({ status: 401, title: "Invalid email or password." }, { status: 401 })
      ),
      http.post(`${API_URL}/api/items`, () => HttpResponse.json({ ok: true }))
    );

    await expect(
      apiRequest("/api/auth/login", { method: "POST", body: {}, skipAuthRedirect: true })
    ).rejects.toMatchObject({ status: 401, title: "Invalid email or password." });

    await apiRequest("/api/items", { method: "POST", body: {} });
    expect(redirectSpy).not.toHaveBeenCalled();
    expect(unauthorizedSpy).not.toHaveBeenCalled();
    expect(csrfCalls).toBe(1);
  });

  it("does not self-redirect on 403 PASSWORD_CHANGE_REQUIRED when already on /change-password", async () => {
    const redirectSpy = vi.fn();
    setRedirectHandler(redirectSpy);
    window.history.replaceState(null, "", "/change-password");

    server.use(
      http.get(`${API_URL}/api/password-check`, () =>
        HttpResponse.json(
          { status: 403, title: "Password change required.", code: "PASSWORD_CHANGE_REQUIRED" },
          { status: 403 }
        )
      )
    );

    await expect(apiRequest("/api/password-check")).rejects.toMatchObject({
      status: 403,
      code: "PASSWORD_CHANGE_REQUIRED"
    });
    expect(redirectSpy).not.toHaveBeenCalled();
  });

  it("surfaces 429 ProblemDetails.title", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/forgot-password`, () =>
        HttpResponse.json(
          { status: 429, title: "Too many requests. Try again later." },
          { status: 429 }
        )
      )
    );

    await expect(
      apiRequest("/api/auth/forgot-password", {
        method: "POST",
        body: { email: "a@example.com" },
        skipAuthRedirect: true
      })
    ).rejects.toMatchObject({ status: 429, title: "Too many requests. Try again later." });
  });

  it("does not leak skipAuthRedirect into fetch init and resetApiHandlers clears custom handlers", async () => {
    const fetchSpy = vi.spyOn(globalThis, "fetch");
    const unauthorizedSpy = vi.fn();
    const redirectSpy = vi.fn();
    setUnauthorizedHandler(unauthorizedSpy);
    setRedirectHandler(redirectSpy);
    resetApiHandlers();

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      ),
      http.get(`${API_URL}/api/protected`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      )
    );

    await expect(apiRequest("/api/auth/me", { skipAuthRedirect: true })).rejects.toMatchObject({ status: 401 });
    const passedInit = fetchSpy.mock.calls[0]?.[1] as Record<string, unknown> | undefined;
    expect(passedInit && "skipAuthRedirect" in passedInit).toBe(false);

    // Override defaultRedirect so jsdom does not try window.location.assign
    const freshRedirect = vi.fn();
    setRedirectHandler(freshRedirect);
    await expect(apiRequest("/api/protected")).rejects.toMatchObject({ status: 401 });
    expect(unauthorizedSpy).not.toHaveBeenCalled();
    expect(redirectSpy).not.toHaveBeenCalled();
    expect(freshRedirect).toHaveBeenCalledWith("/login");
    fetchSpy.mockRestore();
  });

  it("extracts first ValidationProblemDetails error message", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/verify-reset-otp`, () =>
        HttpResponse.json(
          {
            status: 400,
            title: "One or more validation errors occurred.",
            errors: { Otp: ["The Otp field must match 6 digits."] }
          },
          { status: 400 }
        )
      )
    );

    await expect(
      apiRequest("/api/auth/verify-reset-otp", {
        method: "POST",
        body: { email: "a@example.com", otp: "abc" },
        skipAuthRedirect: true
      })
    ).rejects.toMatchObject({ status: 400, title: "The Otp field must match 6 digits." });
  });

  it("throws 500 ApiError on empty CSRF token and status 0 on network error", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "   " })),
      http.get(`${API_URL}/api/network-fail`, () => HttpResponse.error())
    );

    await expect(
      apiRequest("/api/items", { method: "POST", body: {}, skipAuthRedirect: true })
    ).rejects.toMatchObject({ status: 500, title: "Received empty CSRF token from server" });

    await expect(
      apiRequest("/api/network-fail", { skipAuthRedirect: true })
    ).rejects.toMatchObject({
      status: 0,
      title: "Network error. Please check your connection and try again."
    });
  });
});
