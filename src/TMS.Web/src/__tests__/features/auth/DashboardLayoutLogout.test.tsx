import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { App } from "../../../App";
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
    fireEvent.click(screen.getByRole("button", { name: "Sign Out" }));

    await waitFor(() => expect(screen.getByRole("heading", { name: "Sign in to TMS" })).toBeInTheDocument());
    expect(logoutCalled).toBe(true);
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
    expect(screen.getByRole("heading", { name: "Admin accounts" })).toBeInTheDocument();
  });
});
