import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderHook, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import type { ReactNode } from "react";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { useCurrentUser } from "../../../features/auth/useCurrentUser";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

function createWrapper() {
  // Set retry: 2 on the client so this test proves useCurrentUser itself enforces retry: false
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: 2 } }
  });
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

describe("useCurrentUser", () => {
  it("returns null on 401 without throwing", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      )
    );

    const { result } = renderHook(() => useCurrentUser(), { wrapper: createWrapper() });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
  });

  it("throws on 500 error without retrying", async () => {
    let calls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/me`, () => {
        calls += 1;
        return HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 });
      })
    );

    const { result } = renderHook(() => useCurrentUser(), { wrapper: createWrapper() });
    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(calls).toBe(1);
  });
});
