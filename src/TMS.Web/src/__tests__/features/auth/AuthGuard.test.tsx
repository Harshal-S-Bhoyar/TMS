import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { AuthGuard, safeDefaultRoute } from "../../../features/auth/AuthGuard";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";
import type { UserDto } from "../../../types/api";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

function makeUser(overrides: Partial<UserDto> = {}): UserDto {
  return {
    id: "u1",
    email: "u@example.com",
    role: "Admin",
    adminId: null,
    mustChangePassword: false,
    isTeamLead: false,
    defaultRoute: "/admin",
    ...overrides
  };
}

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/login" element={<AuthGuard><div>LOGIN_VIEW</div></AuthGuard>} />
          <Route path="/forgot-password" element={<AuthGuard><div>FORGOT_VIEW</div></AuthGuard>} />
          <Route path="/change-password" element={<AuthGuard><div>CHANGE_VIEW</div></AuthGuard>} />
          <Route path="/super-admin" element={<AuthGuard><div>SUPER_ADMIN_VIEW</div></AuthGuard>} />
          <Route path="/admin" element={<AuthGuard><div>ADMIN_VIEW</div></AuthGuard>} />
          <Route path="/teams" element={<AuthGuard><div>TEAMS_VIEW</div></AuthGuard>} />
          <Route path="/teams/:teamId/tasks" element={<AuthGuard><div>TEAM_TASKS_VIEW</div></AuthGuard>} />
          <Route path="/team-lead" element={<AuthGuard><div>TEAM_LEAD_VIEW</div></AuthGuard>} />
          <Route path="/member" element={<AuthGuard><div>MEMBER_VIEW</div></AuthGuard>} />
          <Route path="/" element={<AuthGuard><div>ROOT_VIEW</div></AuthGuard>} />
          <Route path="*" element={<AuthGuard><div>WILDCARD_VIEW</div></AuthGuard>} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  );
}

describe("AuthGuard", () => {
  it("redirects unauthenticated user from / to /login", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      )
    );
    renderAt("/");
    await waitFor(() => expect(screen.getByText("LOGIN_VIEW")).toBeInTheDocument());
  });

  it("redirects mustChangePassword=true user from / to /change-password", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json(makeUser({ mustChangePassword: true }))
      )
    );
    renderAt("/");
    await waitFor(() => expect(screen.getByText("CHANGE_VIEW")).toBeInTheDocument());
  });

  it("allows mustChangePassword=true user to view /forgot-password", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json(makeUser({ mustChangePassword: true }))
      )
    );
    renderAt("/forgot-password");
    await waitFor(() => expect(screen.getByText("FORGOT_VIEW")).toBeInTheDocument());
  });

  it("redirects mustChangePassword=false user from /forgot-password to defaultRoute", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () => HttpResponse.json(makeUser()))
    );
    renderAt("/forgot-password");
    await waitFor(() => expect(screen.getByText("ADMIN_VIEW")).toBeInTheDocument());
  });

  it("shows Retry button on /me 500 error", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 })
      )
    );
    renderAt("/");
    await waitFor(() => expect(screen.getByRole("button", { name: "Retry" })).toBeInTheDocument());
  });

  it("allows /teams for Admin and SuperAdmin and redirects Standard users to safeDefaultRoute", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json(makeUser({ role: "Admin", defaultRoute: "/admin" }))
      )
    );
    renderAt("/teams");
    await waitFor(() => expect(screen.getByText("TEAMS_VIEW")).toBeInTheDocument());

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json(makeUser({ role: "SuperAdmin", defaultRoute: "/super-admin" }))
      )
    );
    renderAt("/teams");
    await waitFor(() => expect(screen.getAllByText("TEAMS_VIEW").length).toBeGreaterThanOrEqual(2));

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json(
          makeUser({ role: "Standard", adminId: "a1", isTeamLead: true, defaultRoute: "/team-lead" })
        )
      )
    );
    renderAt("/teams");
    await waitFor(() => expect(screen.getByText("TEAM_LEAD_VIEW")).toBeInTheDocument());
  });

  it("allows /teams/:teamId/tasks for authenticated roles", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json(
          makeUser({ role: "Standard", adminId: "a1", isTeamLead: false, defaultRoute: "/member" })
        )
      )
    );
    renderAt("/teams/00000000-0000-4000-8000-000000000099/tasks");
    await waitFor(() => expect(screen.getByText("TEAM_TASKS_VIEW")).toBeInTheDocument());
  });

  it("falls back safely when defaultRoute is malformed without looping to /login", async () => {
    const malformedLead = makeUser({
      role: "Standard",
      adminId: "a1",
      isTeamLead: true,
      defaultRoute: "/login"
    });
    expect(safeDefaultRoute(malformedLead)).toBe("/team-lead");

    server.use(
      http.get(`${API_URL}/api/auth/me`, () => HttpResponse.json(malformedLead))
    );
    renderAt("/super-admin");
    await waitFor(() => expect(screen.getByText("TEAM_LEAD_VIEW")).toBeInTheDocument());
  });

  it("keeps /forgot-password open when unauthenticated, loading, or on error", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      )
    );
    renderAt("/forgot-password");
    await waitFor(() => expect(screen.getByText("FORGOT_VIEW")).toBeInTheDocument());

    server.use(http.get(`${API_URL}/api/auth/me`, () => new Promise(() => {})));
    renderAt("/forgot-password");
    expect(screen.getAllByText("FORGOT_VIEW").length).toBeGreaterThanOrEqual(2);

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 })
      )
    );
    renderAt("/forgot-password");
    await waitFor(() => expect(screen.getAllByText("FORGOT_VIEW").length).toBeGreaterThanOrEqual(3));
  });

  it("redirects mustChangePassword=true from /login to /change-password and unauth from /change-password to /login", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json(makeUser({ mustChangePassword: true }))
      )
    );
    renderAt("/login");
    await waitFor(() => expect(screen.getByText("CHANGE_VIEW")).toBeInTheDocument());

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      )
    );
    renderAt("/change-password");
    await waitFor(() => expect(screen.getByText("LOGIN_VIEW")).toBeInTheDocument());
  });
});
