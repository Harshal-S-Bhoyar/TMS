import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderHook, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { createElement, type ReactNode } from "react";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { useCreateUser, useReactivateUser, useUsers } from "../../../features/teams/useUsers";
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

  it("useReactivateUser omits body for empty targets, encodes userId, and invalidates on 204/400/404/409/422 only", async () => {
    const requests: Array<{ url: string; bodyText: string }> = [];
    let statusToReturn = 204;

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/users/:userId/reactivate`, async ({ request }) => {
        requests.push({ url: request.url, bodyText: await request.text() });
        if (statusToReturn === 204) {
          return new HttpResponse(null, { status: 204 });
        }
        return HttpResponse.json({ status: statusToReturn, title: "Error" }, { status: statusToReturn });
      })
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const spy = vi.spyOn(queryClient, "invalidateQueries");
    const wrapper = createWrapper(queryClient);
    const { result } = renderHook(() => useReactivateUser(), { wrapper });

    await result.current.mutateAsync({ userId: "u/1" });
    expect(requests[0].url).toContain("/api/users/u%2F1/reactivate");
    expect(requests[0].bodyText).toBe("");
    expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["admins"] });

    spy.mockClear();
    await result.current.mutateAsync({ userId: "u1", payload: { targetAdminId: null } });
    await result.current.mutateAsync({ userId: "u1", payload: { targetAdminId: "" } });
    expect(requests[1].bodyText).toBe("");
    expect(requests[2].bodyText).toBe("");

    await result.current.mutateAsync({ userId: "u1", payload: { targetAdminId: "a2" } });
    expect(JSON.parse(requests[3].bodyText)).toEqual({ targetAdminId: "a2" });

    for (const errStatus of [400, 404, 409, 422]) {
      spy.mockClear();
      statusToReturn = errStatus;
      await expect(result.current.mutateAsync({ userId: "u1" })).rejects.toMatchObject({ status: errStatus });
      expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });
      expect(spy).toHaveBeenCalledWith({ queryKey: ["admins"] });
    }

    spy.mockClear();
    statusToReturn = 500;
    await expect(result.current.mutateAsync({ userId: "u1" })).rejects.toMatchObject({ status: 500 });
    expect(spy).not.toHaveBeenCalled();
  });
});
