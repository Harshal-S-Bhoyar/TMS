import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderHook, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { createElement, type ReactNode } from "react";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { useCreateUser, useUsers } from "../../../features/teams/useUsers";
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

function createWrapper(queryClient: QueryClient) {
  return ({ children }: { children: ReactNode }) =>
    createElement(QueryClientProvider, { client: queryClient }, children);
}

describe("useUsers hooks", () => {
  it("fetches users with optional adminId and invalidates users/admins on createUser", async () => {
    let seenUrl = "";
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/users`, ({ request }) => {
        seenUrl = request.url;
        return HttpResponse.json([]);
      }),
      http.post(`${API_URL}/api/users`, () =>
        HttpResponse.json(
          {
            id: "u1",
            email: "u@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "a@example.com",
            isActive: true,
            mustChangePassword: true,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          },
          { status: 201 }
        )
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const spy = vi.spyOn(queryClient, "invalidateQueries");
    const wrapper = createWrapper(queryClient);

    const { result } = renderHook(() => useUsers("a1"), { wrapper });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(seenUrl).toContain("adminId=a1");
    expect(queryClient.getQueryData(["users", "a1"])).toEqual([]);

    const { result: createRes } = renderHook(() => useCreateUser(), { wrapper });
    await createRes.current.mutateAsync({ email: "u@example.com", password: "ValidPass1!" });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["admins"] });
  });
});
