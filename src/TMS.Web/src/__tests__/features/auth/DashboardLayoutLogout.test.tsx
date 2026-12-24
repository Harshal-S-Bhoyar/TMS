import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { App } from "../../../App";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";

const stopSpy = vi.fn().mockResolvedValue(undefined);

vi.mock("../../../lib/signalr", () => ({
  createTaskHubConnection: () => ({
    state: "Connected",
    start: vi.fn().mockResolvedValue(undefined),
    stop: stopSpy
  })
}));

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
  stopSpy.mockClear();
});
afterAll(() => server.close());

describe("DashboardLayout Sign Out", () => {
  it("calls logout, refreshes CSRF, clears cached user, and routes to /login", async () => {
    let csrfCalls = 0;
    let logoutCalled = false;

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => {
        csrfCalls += 1;
        return HttpResponse.json({ token: `csrf-${csrfCalls}` });
      }),
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "owner@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      ),
      http.get(`${API_URL}/api/super-admin/admins`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "00000000-0000-4000-8000-000000000010",
            name: "Platform",
            adminId: "00000000-0000-4000-8000-000000000001",
            adminEmail: "a1@example.com",
            leadUserId: null,
            leadEmail: null,
            memberCount: 0,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.post(`${API_URL}/api/auth/logout`, () => {
        logoutCalled = true;
        return new HttpResponse(null, { status: 204 });
      })
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={["/"]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>
    );

    await waitFor(() => expect(screen.getByText("owner@example.com")).toBeInTheDocument());
    expect(screen.getByRole("heading", { name: "TEAMS" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "MANAGE" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "SYSTEM" })).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: /Platform/ })).toBeInTheDocument();
    expect(await screen.findByText("● Live Sync")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Trash/i })).toHaveAttribute("href", "/trash");
    fireEvent.click(screen.getByRole("button", { name: "Sign Out" }));

    await waitFor(() => expect(screen.getByRole("heading", { name: "Sign in" })).toBeInTheDocument());
    expect(logoutCalled).toBe(true);
    expect(stopSpy).toHaveBeenCalled();
    expect(csrfCalls).toBe(2);
    expect(queryClient.getQueryData(["currentUser"])).toBeNull();
  });

  it("stays on /super-admin and shows inline alert when logout fails", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "owner@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      ),
      http.get(`${API_URL}/api/super-admin/admins`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([])),
      http.post(`${API_URL}/api/auth/logout`, () =>
        HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={["/"]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>
    );

    await waitFor(() => expect(screen.getByText("owner@example.com")).toBeInTheDocument());
    fireEvent.click(screen.getByRole("button", { name: "Sign Out" }));

    await waitFor(() =>
      expect(screen.getByText("Could not sign out. Please try again.")).toBeInTheDocument()
    );
    expect(stopSpy).not.toHaveBeenCalled();
    expect(screen.getByRole("heading", { name: "Admin accounts" })).toBeInTheDocument();
  });

  it("redirects SuperAdmin off /teams/:teamId/tasks to /teams?adminId=... when changing top-bar Admin filter", async () => {
    const adminAId = "00000000-0000-4000-8000-000000000001";
    const teamAId = "00000000-0000-4000-8000-000000000010";
    const teamsRequests: string[] = [];

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "sa-1",
          email: "owner@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      ),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          {
            id: adminAId,
            email: "admin-a@example.com",
            isActive: true,
            teamCount: 1,
            activeUserCount: 0,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams`, ({ request }) => {
        teamsRequests.push(request.url);
        return HttpResponse.json([
          {
            id: teamAId,
            name: "Platform",
            adminId: adminAId,
            adminEmail: "admin-a@example.com",
            leadUserId: null,
            leadEmail: null,
            memberCount: 0,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ]);
      }),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/${teamAId}/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/${teamAId}/assignees`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/${teamAId}/tasks`, () =>
        HttpResponse.json({
          items: [],
          totalCount: 0,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 0, inProgress: 0, done: 0 }
        })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={[`/teams/${teamAId}/tasks`]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>
    );

    await waitFor(() => expect(screen.getByRole("combobox", { name: "Filter by Admin" })).toBeInTheDocument());
    fireEvent.click(screen.getByRole("combobox", { name: "Filter by Admin" }));
    fireEvent.click(await screen.findByRole("option", { name: "admin-a@example.com" }));

    await waitFor(() =>
      expect(screen.getByRole("tablist", { name: "Management views" })).toBeInTheDocument()
    );
    expect(teamsRequests.some((url) => url.includes(`adminId=${adminAId}`))).toBe(true);
  });

  it("hides MANAGE and SYSTEM sections and Admin filter for Standard users", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "mem-1",
          email: "member@example.com",
          role: "Standard",
          adminId: "00000000-0000-4000-8000-000000000001",
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/member"
        })
      ),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([]))
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={["/member"]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>
    );

    await waitFor(() => expect(screen.getByText("member@example.com")).toBeInTheDocument());
    expect(screen.getByRole("heading", { name: "TEAMS" })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "MANAGE" })).not.toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "SYSTEM" })).not.toBeInTheDocument();
    expect(screen.queryByRole("combobox", { name: "Filter by Admin" })).not.toBeInTheDocument();
  });

  it("shows Retry alert and keeps unmatched ?adminId= visible when admins fail to load", async () => {
    const missingAdminId = "00000000-0000-4000-8000-000000000099";
    let adminsCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "sa-1",
          email: "sa@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      ),
      http.get(`${API_URL}/api/super-admin/admins`, () => {
        adminsCalls += 1;
        if (adminsCalls === 1) {
          return HttpResponse.json({ status: 500, title: "Down" }, { status: 500 });
        }
        return HttpResponse.json([
          {
            id: missingAdminId,
            email: "admin-z@example.com",
            isActive: true,
            teamCount: 0,
            activeUserCount: 0,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ]);
      }),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([]))
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={[`/teams?adminId=${missingAdminId}`]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>
    );

    const alertText = await screen.findByText("Could not load admins.");
    const alert = alertText.closest('[role="alert"]');
    expect(alert).not.toBeNull();
    expect(screen.getByRole("combobox", { name: "Filter by Admin" })).toHaveTextContent(
      "Selected Admin (unavailable)"
    );

    fireEvent.click(within(alert as HTMLElement).getByRole("button", { name: "Retry" }));
    await waitFor(() =>
      expect(screen.getByRole("combobox", { name: "Filter by Admin" })).toHaveTextContent(
        "admin-z@example.com"
      )
    );
  });
});
