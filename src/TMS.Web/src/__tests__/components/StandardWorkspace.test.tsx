import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { App } from "../../App";
import { clearCsrfTokenCache, resetApiHandlers } from "../../lib/apiClient";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

function renderAppAt(route: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[route]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>
  );
}

describe("StandardWorkspace", () => {
  it("renders Team Lead badge and team cards including Unassigned lead fallback", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "lead@example.com",
          role: "Standard",
          adminId: "a1",
          mustChangePassword: false,
          isTeamLead: true,
          defaultRoute: "/team-lead"
        })
      ),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Platform",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "u1",
            leadEmail: "lead@example.com",
            memberCount: 4,
            createdAt: "2026-01-01T00:00:00Z"
          },
          {
            id: "t2",
            name: "Operations",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: null,
            leadEmail: null,
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      )
    );

    renderAppAt("/team-lead");
    await waitFor(() => expect(screen.getByText("Core Platform")).toBeInTheDocument());
    const main = screen.getByRole("main");
    expect(within(main).getByText("My teams")).toBeInTheDocument();
    expect(within(main).getAllByText("Team Lead").length).toBeGreaterThanOrEqual(1);
    expect(within(main).getByText("lead@example.com")).toBeInTheDocument();
    expect(within(main).getByText("4")).toBeInTheDocument();
    expect(within(main).getByText("Operations")).toBeInTheDocument();
    expect(within(main).getByText("Unassigned")).toBeInTheDocument();
    expect(within(main).getByText("2")).toBeInTheDocument();
  });

  it("renders Member badge and empty state when not assigned to any team", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u2",
          email: "member@example.com",
          role: "Standard",
          adminId: "a1",
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/member"
        })
      ),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([]))
    );

    renderAppAt("/member");
    await waitFor(() =>
      expect(screen.getByText("You are not assigned to any team yet.")).toBeInTheDocument()
    );
    expect(within(screen.getByRole("main")).getByText("Member")).toBeInTheDocument();
  });

  it("shows error alert with Retry and recovers when /api/teams succeeds", async () => {
    let attempts = 0;
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u2",
          email: "member@example.com",
          role: "Standard",
          adminId: "a1",
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/member"
        })
      ),
      http.get(`${API_URL}/api/teams`, () => {
        attempts += 1;
        if (attempts === 1) {
          return HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 });
        }
        return HttpResponse.json([
          {
            id: "t3",
            name: "Recovered Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: null,
            leadEmail: null,
            memberCount: 1,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ]);
      })
    );

    renderAppAt("/member");
    await waitFor(() => expect(screen.getByText("Could not load your teams.")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(screen.getByText("Recovered Team")).toBeInTheDocument());
  });
});
