import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderHook, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { createElement, type ReactNode } from "react";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import {
  ADMINS_QUERY_KEY,
  useAdmins,
  useCreateAdmin,
  useDeactivateAdmin,
  useReassignTeam
} from "../../../features/super-admin/useAdmins";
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

describe("useAdmins hooks", () => {
  it("fetches admins under canonical query key", async () => {
    server.use(
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "a@example.com", isActive: true, teamCount: 1, activeUserCount: 2, createdAt: "2026-01-01T00:00:00Z" }
        ])
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { result } = renderHook(() => useAdmins(), { wrapper: createWrapper(queryClient) });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(queryClient.getQueryData(ADMINS_QUERY_KEY)).toHaveLength(1);
  });

  it("invalidates canonical keys on createAdmin and reassignTeam", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json({ id: "a2", email: "b@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }, { status: 201 })
      ),
      http.post(`${API_URL}/api/super-admin/teams/t1/reassign`, () =>
        HttpResponse.json({ teamId: "t1", newAdminId: "a2", tasksReassigned: 3 })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const spy = vi.spyOn(queryClient, "invalidateQueries");
    const wrapper = createWrapper(queryClient);

    const { result: createResult } = renderHook(() => useCreateAdmin(), { wrapper });
    await createResult.current.mutateAsync({ email: "b@example.com", password: "ValidPass1!" });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["admins"] });

    spy.mockClear();
    const { result: reassignResult } = renderHook(() => useReassignTeam(), { wrapper });
    await reassignResult.current.mutateAsync({ teamId: "t1", payload: { targetAdminId: "a2" } });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["teams"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["admins"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["team-members", "t1"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["team-tasks", "t1"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["team-assignees", "t1"] });
  });

  it("useDeactivateAdmin invalidates admins and users on 204/404/409 only", async () => {
    let statusToReturn = 204;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/super-admin/admins/a3/deactivate`, () =>
        statusToReturn === 204
          ? new HttpResponse(null, { status: 204 })
          : HttpResponse.json({ status: statusToReturn, title: "Error" }, { status: statusToReturn })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const spy = vi.spyOn(queryClient, "invalidateQueries");
    const wrapper = createWrapper(queryClient);
    const { result } = renderHook(() => useDeactivateAdmin(), { wrapper });

    await result.current.mutateAsync("a3");
    expect(spy).toHaveBeenCalledWith({ queryKey: ADMINS_QUERY_KEY });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });

    for (const errStatus of [404, 409]) {
      spy.mockClear();
      statusToReturn = errStatus;
      await expect(result.current.mutateAsync("a3")).rejects.toMatchObject({ status: errStatus });
      expect(spy).toHaveBeenCalledWith({ queryKey: ADMINS_QUERY_KEY });
      expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });
    }

    spy.mockClear();
    statusToReturn = 500;
    await expect(result.current.mutateAsync("a3")).rejects.toMatchObject({ status: 500 });
    expect(spy).not.toHaveBeenCalled();
  });
});
