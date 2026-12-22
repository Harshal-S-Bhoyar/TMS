import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { AuthGuard } from "../../../features/auth/AuthGuard";
import { ChangePasswordPage } from "../../../features/auth/ChangePasswordPage";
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

function renderChangePassword() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={["/change-password"]}>
        <Routes>
          <Route
            path="/change-password"
            element={
              <AuthGuard>
                <ChangePasswordPage />
              </AuthGuard>
            }
          />
          <Route path="/super-admin" element={<div>SUPER_ADMIN_PAGE</div>} />
          <Route path="/login" element={<div>LOGIN_PAGE</div>} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  );
}

describe("ChangePasswordPage", () => {
  it("validates password confirmation mismatch locally", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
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

    renderChangePassword();
    await waitFor(() => expect(screen.getByLabelText("Current password")).toBeInTheDocument());
    fireEvent.change(screen.getByLabelText("Current password"), { target: { value: "OldPass1!" } });
    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "NewPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "Other1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Update password" }));
    expect(screen.getByText("Passwords do not match.")).toBeInTheDocument();
  });

  it("refreshes CSRF, awaits currentUser refetch, and navigates straight to defaultRoute", async () => {
    let csrfCalls = 0;
    let meCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => {
        csrfCalls += 1;
        return HttpResponse.json({ token: `csrf-${csrfCalls}` });
      }),
      http.post(`${API_URL}/api/auth/change-password`, () => new HttpResponse(null, { status: 204 })),
      http.get(`${API_URL}/api/auth/me`, () => {
        meCalls += 1;
        return HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: meCalls === 1,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        });
      })
    );

    renderChangePassword();
    await waitFor(() => expect(screen.getByLabelText("Current password")).toBeInTheDocument());
    fireEvent.change(screen.getByLabelText("Current password"), { target: { value: "OldPass1!" } });
    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "NewPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "NewPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Update password" }));

    await waitFor(() => expect(screen.getByText("SUPER_ADMIN_PAGE")).toBeInTheDocument());
    expect(csrfCalls).toBe(2);
    expect(meCalls).toBeGreaterThanOrEqual(2);
  });

  it("shows retry banner and Sign in link when /me refetch fails after 204", async () => {
    let meCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/change-password`, () => new HttpResponse(null, { status: 204 })),
      http.get(`${API_URL}/api/auth/me`, () => {
        meCalls += 1;
        if (meCalls === 1) {
          return HttpResponse.json({
            id: "u1",
            email: "u@example.com",
            role: "SuperAdmin",
            adminId: null,
            mustChangePassword: true,
            isTeamLead: false,
            defaultRoute: "/super-admin"
          });
        }
        return HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 });
      })
    );

    renderChangePassword();
    await waitFor(() => expect(screen.getByLabelText("Current password")).toBeInTheDocument());
    fireEvent.change(screen.getByLabelText("Current password"), { target: { value: "OldPass1!" } });
    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "NewPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "NewPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Update password" }));

    await waitFor(() => expect(screen.getByRole("button", { name: "Retry" })).toBeInTheDocument());
    expect(screen.getByLabelText("Current password")).toBeDisabled();
    expect(screen.getByRole("button", { name: "Update password" })).toBeDisabled();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));
    await waitFor(() => expect(screen.getByText("LOGIN_PAGE")).toBeInTheDocument());
  });

  it("shows inline error on 422 unchanged password", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: true,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      ),
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/change-password`, () =>
        HttpResponse.json(
          { status: 422, title: "New password must differ from current password." },
          { status: 422 }
        )
      )
    );

    renderChangePassword();
    await waitFor(() => expect(screen.getByLabelText("Current password")).toBeInTheDocument());
    fireEvent.change(screen.getByLabelText("Current password"), { target: { value: "OldPass1!" } });
    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "OldPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "OldPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Update password" }));

    await waitFor(() =>
      expect(screen.getByText("New password must differ from current password.")).toBeInTheDocument()
    );
  });

  it("disables submit while pending and shows inline error on 400", async () => {
    let resolveChange!: (value: Response) => void;
    server.use(
      http.get(`${API_URL}/api/auth/me`, () =>
        HttpResponse.json({
          id: "u1",
          email: "u@example.com",
          role: "SuperAdmin",
          adminId: null,
          mustChangePassword: true,
          isTeamLead: false,
          defaultRoute: "/super-admin"
        })
      ),
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(
        `${API_URL}/api/auth/change-password`,
        () =>
          new Promise<Response>((resolve) => {
            resolveChange = resolve;
          })
      )
    );

    renderChangePassword();
    await waitFor(() => expect(screen.getByLabelText("Current password")).toBeInTheDocument());
    fireEvent.change(screen.getByLabelText("Current password"), { target: { value: "Wrong1!" } });
    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "NewPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "NewPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Update password" }));

    await waitFor(() => expect(screen.getByRole("button", { name: "Updating..." })).toBeDisabled());

    resolveChange(
      HttpResponse.json({ status: 400, title: "Current password is incorrect." }, { status: 400 })
    );
    await waitFor(() => expect(screen.getByText("Current password is incorrect.")).toBeInTheDocument());
    expect(screen.getByRole("button", { name: "Update password" })).not.toBeDisabled();
  });
});
