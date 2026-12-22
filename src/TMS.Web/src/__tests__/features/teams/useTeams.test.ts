import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { renderHook, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { createElement, type ReactNode } from "react";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import {
  useCreateTeam,
  useRemoveTeamMember,
  useTeamMembers,
  useTeams,
  useUpsertTeamMember
} from "../../../features/teams/useTeams";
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

describe("useTeams hooks", () => {
  it("supports optional adminId query param and canonical cache keys", async () => {
    let seenUrl = "";
    server.use(
      http.get(`${API_URL}/api/teams`, ({ request }) => {
        seenUrl = request.url;
        return HttpResponse.json([]);
      }),
      http.get(`${API_URL}/api/teams/t1/members`, () => HttpResponse.json([]))
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = createWrapper(queryClient);

    const { result } = renderHook(() => useTeams("a1"), { wrapper });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(seenUrl).toContain("adminId=a1");
    expect(queryClient.getQueryData(["teams", "a1"])).toEqual([]);

    const { result: members } = renderHook(() => useTeamMembers("t1"), { wrapper });
    await waitFor(() => expect(members.current.isSuccess).toBe(true));
    expect(queryClient.getQueryData(["team-members", "t1"])).toEqual([]);
  });

  it("invalidates expected keys on createTeam, upsertTeamMember, and removeTeamMember", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/teams`, () =>
        HttpResponse.json({ id: "t1", name: "Core", adminId: "a1", adminEmail: "a@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }, { status: 201 })
      ),
      http.put(`${API_URL}/api/teams/t1/members/u1`, () =>
        HttpResponse.json({ userId: "u1", email: "u@example.com", isActive: true, role: "Member", joinedAt: "2026-01-01T00:00:00Z" })
      ),
      http.delete(`${API_URL}/api/teams/t1/members/u1`, () => new HttpResponse(null, { status: 204 }))
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const spy = vi.spyOn(queryClient, "invalidateQueries");
    const wrapper = createWrapper(queryClient);

    const { result: createRes } = renderHook(() => useCreateTeam(), { wrapper });
    await createRes.current.mutateAsync({ name: "Core" });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["teams"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["admins"] });

    spy.mockClear();
    const { result: upsertRes } = renderHook(() => useUpsertTeamMember("t1"), { wrapper });
    await upsertRes.current.mutateAsync({ userId: "u1", payload: { role: "Member" } });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["team-members", "t1"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["teams"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });

    spy.mockClear();
    const { result: removeRes } = renderHook(() => useRemoveTeamMember("t1"), { wrapper });
    await removeRes.current.mutateAsync("u1");
    expect(spy).toHaveBeenCalledWith({ queryKey: ["team-members", "t1"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["teams"] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ["users"] });
  });
});
