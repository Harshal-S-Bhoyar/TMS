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

function submitCredentials(email: string, password: string) {
  fireEvent.change(screen.getByLabelText("Email"), { target: { value: email } });
  fireEvent.change(screen.getByLabelText("Password"), { target: { value: password } });
  fireEvent.click(screen.getByRole("button", { name: "Sign in" }));
}

describe("LoginPage", () => {
  it("shows reset-complete notice when resetSuccess state is true", () => {
    renderLogin({ resetSuccess: true });
    expect(screen.getByRole("status")).toHaveTextContent(
      "Password reset complete. Sign in with your new password."
    );
  });

  it("shows inline error on 401 and navigates to /forgot-password via link", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/login`, () =>
        HttpResponse.json({ status: 401, title: "Invalid email or password." }, { status: 401 })
      )
    );

    renderLogin();
    submitCredentials("u@example.com", "badpass");

    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent("Invalid email or password.")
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
    submitCredentials("u@example.com", "TempPass1!");

    await waitFor(() => expect(screen.getByText("CHANGE_PAGE")).toBeInTheDocument());
    expect(csrfCalls).toBe(2);
  });

  it("renders the login banner illustration and toggles password visibility", () => {
    renderLogin();

    const banner = screen.getByRole("img", { name: "Team managing tasks together" });
    expect(banner).toBeInTheDocument();
    expect(banner).toHaveAttribute("src");

    const passwordInput = screen.getByLabelText("Password");
    fireEvent.change(passwordInput, { target: { value: "Secret123!" } });
    expect(passwordInput).toHaveAttribute("type", "password");

    const showBtn = screen.getByRole("button", { name: "Show password" });
    expect(showBtn).toHaveAttribute("type", "button");

    fireEvent.click(showBtn);
    expect(passwordInput).toHaveAttribute("type", "text");
    expect(passwordInput).toHaveValue("Secret123!");

    fireEvent.click(screen.getByRole("button", { name: "Hide password" }));
    expect(passwordInput).toHaveAttribute("type", "password");
  });

  it("shows validation error when submitted with empty or whitespace email", () => {
    renderLogin();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));
    expect(screen.getByRole("alert")).toHaveTextContent("Please enter your email and password.");

    submitCredentials("   ", "Pass123!");
    expect(screen.getByRole("alert")).toHaveTextContent("Please enter your email and password.");
  });

  it("disables form controls while signing in and redirects to safeDefaultRoute on success", async () => {
    let releaseLogin!: () => void;
    const loginPending = new Promise<void>((resolve) => {
      releaseLogin = resolve;
    });

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/login`, async () => {
        await loginPending;
        return HttpResponse.json({
          id: "u1",
          email: "admin@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        });
      })
    );

    renderLogin();
    submitCredentials("admin@example.com", "Pass123!");

    try {
      await waitFor(() =>
        expect(screen.getByRole("button", { name: "Signing in..." })).toBeDisabled()
      );
      expect(screen.getByLabelText("Email")).toBeDisabled();
      expect(screen.getByLabelText("Password")).toBeDisabled();
      expect(screen.getByRole("button", { name: "Show password" })).toBeDisabled();
    } finally {
      releaseLogin();
    }

    await waitFor(() => expect(screen.getByText("SUPER_ADMIN_PAGE")).toBeInTheDocument());
  });

  it("shows generic error on 500 without blaming credentials and tolerates post-login CSRF refresh failure", async () => {
    let csrfCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => {
        csrfCalls += 1;
        if (csrfCalls === 1) {
          return HttpResponse.json({ token: "csrf-1" });
        }
        return HttpResponse.json({ status: 500 }, { status: 500 });
      }),
      http.post(`${API_URL}/api/auth/login`, () =>
        HttpResponse.json({ status: 500, title: "" }, { status: 500 })
      )
    );

    renderLogin();
    submitCredentials("admin@example.com", "Pass123!");

    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent(
        "Unable to sign in right now. Please try again."
      )
    );

    server.use(
      http.post(`${API_URL}/api/auth/login`, () =>
        HttpResponse.json({
          id: "u1",
          email: "admin@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: false,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      )
    );

    submitCredentials("admin@example.com", "Pass123!");
    await waitFor(() => expect(screen.getByText("SUPER_ADMIN_PAGE")).toBeInTheDocument());
    expect(csrfCalls).toBe(2);
  });

  it("shows 429 rate-limit message and rejects malformed user payload", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/login`, () =>
        HttpResponse.json({ status: 429, title: "" }, { status: 429 })
      )
    );

    renderLogin();
    submitCredentials("admin@example.com", "Pass123!");

    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent(
        "Too many sign-in attempts. Please wait and try again."
      )
    );

    server.use(
      http.post(`${API_URL}/api/auth/login`, () => HttpResponse.json({ invalid: true }))
    );

    submitCredentials("admin@example.com", "Pass123!");
    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent(
        "Unexpected response from server. Please try again."
      )
    );
  });
});
