import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { LoginPage } from "../../../features/auth/LoginPage";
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

function renderLogin(state?: { resetSuccess?: boolean }) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[{ pathname: "/login", state }]}>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/forgot-password" element={<div>FORGOT_PAGE</div>} />
          <Route path="/change-password" element={<div>CHANGE_PAGE</div>} />
          <Route path="/super-admin" element={<div>SUPER_ADMIN_PAGE</div>} />
          <Route path="/" element={<div>HOME_PAGE</div>} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  );
}

describe("LoginPage", () => {
  it("shows reset-complete notice when resetSuccess state is true", () => {
    renderLogin({ resetSuccess: true });
    expect(
      screen.getByText("Password reset complete. Sign in with your new password.")
    ).toBeInTheDocument();
  });

  it("shows inline error on 401 and navigates to /forgot-password via link", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/login`, () =>
        HttpResponse.json({ status: 401, title: "Invalid email or password." }, { status: 401 })
      )
    );

    renderLogin();
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "u@example.com" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "badpass" } });
    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() =>
      expect(screen.getByText("Invalid email or password.")).toBeInTheDocument()
    );

    fireEvent.click(screen.getByRole("link", { name: "Forgot password?" }));
    expect(screen.getByText("FORGOT_PAGE")).toBeInTheDocument();
  });

  it("refreshes CSRF token and navigates to /change-password when mustChangePassword is true", async () => {
    let csrfCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => {
        csrfCalls += 1;
        return HttpResponse.json({ token: `csrf-${csrfCalls}` });
      }),
      http.post(`${API_URL}/api/auth/login`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: true,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      )
    );

    renderLogin();
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "u@example.com" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "TempPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() => expect(screen.getByText("CHANGE_PAGE")).toBeInTheDocument());
    expect(csrfCalls).toBe(2);
  });
});
