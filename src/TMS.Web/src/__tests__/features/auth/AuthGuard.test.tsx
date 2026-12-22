import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { AuthGuard } from "../../../features/auth/AuthGuard";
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

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/login" element={<AuthGuard><div>LOGIN_VIEW</div></AuthGuard>} />
          <Route path="/forgot-password" element={<AuthGuard><div>FORGOT_VIEW</div></AuthGuard>} />
          <Route path="/change-password" element={<AuthGuard><div>CHANGE_VIEW</div></AuthGuard>} />
          <Route path="/" element={<AuthGuard><div>HOME_VIEW</div></AuthGuard>} />
          <Route path="*" element={<AuthGuard><div>HOME_VIEW</div></AuthGuard>} />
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
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "Admin",
          adminId: null,
          mustChangePassword: true
        })
      )
    );
    renderAt("/");
    await waitFor(() => expect(screen.getByText("CHANGE_VIEW")).toBeInTheDocument());
  });

  it("allows mustChangePassword=true user to view /forgot-password", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "Admin",
          adminId: null,
          mustChangePassword: true
        })
      )
    );
    renderAt("/forgot-password");
    await waitFor(() => expect(screen.getByText("FORGOT_VIEW")).toBeInTheDocument());
  });

  it("redirects mustChangePassword=false user from /forgot-password to /", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "Admin",
          adminId: null,
          mustChangePassword: false
        })
      )
    );
    renderAt("/forgot-password");
    await waitFor(() => expect(screen.getByText("HOME_VIEW")).toBeInTheDocument());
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

  it("redirects unknown route to /login when unauthenticated, /change-password when forced, and / when active", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      )
    );
    renderAt("/unknown-path");
    await waitFor(() => expect(screen.getByText("LOGIN_VIEW")).toBeInTheDocument());

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "Admin",
          adminId: null,
          mustChangePassword: true
        })
      )
    );
    renderAt("/unknown-forced");
    await waitFor(() => expect(screen.getByText("CHANGE_VIEW")).toBeInTheDocument());

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "Admin",
          adminId: null,
          mustChangePassword: false
        })
      )
    );
    renderAt("/unknown-active");
    await waitFor(() => expect(screen.getByText("HOME_VIEW")).toBeInTheDocument());
  });

  it("keeps /forgot-password open when unauthenticated, loading, or on error", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({ status: 401, title: "Authentication required." }, { status: 401 })
      )
    );
    renderAt("/forgot-password");
    await waitFor(() => expect(screen.getByText("FORGOT_VIEW")).toBeInTheDocument());

    server.use(
      http.get(`${API_URL}/api/auth/me`, () => new Promise(() => {}))
    );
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
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "Admin",
          adminId: null,
          mustChangePassword: true
        })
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

  it("redirects mustChangePassword=false from /login and /change-password to / and shows loading on /", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () => new Promise(() => {}))
    );
    renderAt("/");
    expect(screen.getByText("Loading account...")).toBeInTheDocument();

    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "Admin",
          adminId: null,
          mustChangePassword: false
        })
      )
    );
    renderAt("/login");
    await waitFor(() => expect(screen.getByText("HOME_VIEW")).toBeInTheDocument());

    renderAt("/change-password");
    await waitFor(() => expect(screen.getAllByText("HOME_VIEW").length).toBeGreaterThanOrEqual(2));
  });
});
