import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { AdminManagementPage } from "../../../features/super-admin/AdminManagementPage";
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

function renderPage() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <AdminManagementPage />
    </QueryClientProvider>
  );
}

describe("AdminManagementPage", () => {
  it("shows active and inactive Admins and disables Reset password for inactive rows", async () => {
    server.use(
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "active@example.com", isActive: true, teamCount: 1, activeUserCount: 2, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a2", email: "inactive@example.com", isActive: false, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      )
    );

    renderPage();
    await waitFor(() => expect(screen.getByText("active@example.com")).toBeInTheDocument());
    expect(screen.getByText("inactive@example.com")).toBeInTheDocument();

    const resetButtons = screen.getAllByRole("button", { name: "Reset password" });
    expect(resetButtons[0]).not.toBeDisabled();
    expect(resetButtons[1]).toBeDisabled();
  });

  it("creates an Admin with generated password, shows CredentialsCard, and clears it on close", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () => HttpResponse.json([])),
      http.post(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json(
          { id: "a9", email: "newadmin@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { status: 201 }
        )
      )
    );

    renderPage();
    await waitFor(() => expect(screen.getByText("No Admin accounts exist yet.")).toBeInTheDocument());
    fireEvent.click(screen.getAllByRole("button", { name: "Create Admin" })[0]);

    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "newadmin@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Generate" }));
    const passwordInput = screen.getByLabelText("Temporary password") as HTMLInputElement;
    expect(passwordInput.value).toHaveLength(16);
    const generated = passwordInput.value;

    fireEvent.submit(passwordInput.closest("form")!);

    await waitFor(() => expect(screen.getByText("Copy credentials")).toBeInTheDocument());
    expect(screen.getByText(generated)).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(screen.queryByText(generated)).not.toBeInTheDocument());
  });

  it("shows 409 error inline inside ReassignTeamModal when reassign fails", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "a1@example.com", isActive: true, teamCount: 1, activeUserCount: 1, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a2", email: "a2@example.com", isActive: true, teamCount: 1, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          { id: "t1", name: "Core", adminId: "a1", adminEmail: "a1@example.com", leadUserId: null, leadEmail: null, memberCount: 1, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.post(`${API_URL}/api/super-admin/teams/t1/reassign`, () =>
        HttpResponse.json(
          { status: 409, title: "Target Admin already has a team with this name." },
          { status: 409 }
        )
      )
    );

    renderPage();
    await waitFor(() => expect(screen.getByText("a1@example.com")).toBeInTheDocument());
    fireEvent.click(screen.getAllByRole("button", { name: "Reassign team" })[0]);

    await waitFor(() => expect(screen.getByRole("combobox", { name: "Team" })).toBeInTheDocument());
    fireEvent.click(screen.getByRole("combobox", { name: "Team" }));
    fireEvent.click(await screen.findByRole("option", { name: "Core" }));

    fireEvent.click(screen.getByRole("combobox", { name: "Target Admin" }));
    fireEvent.click(await screen.findByRole("option", { name: "a2@example.com" }));

    fireEvent.submit(screen.getByRole("combobox", { name: "Team" }).closest("form")!);

    await waitFor(() =>
      expect(screen.getByText("Target Admin already has a team with this name.")).toBeInTheDocument()
    );
  });

  it("shows 400 and 422 errors inline inside ReassignTeamModal", async () => {
    let statusToReturn = 400;
    let titleToReturn = "Team already belongs to this Admin.";

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "a1@example.com", isActive: true, teamCount: 1, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a2", email: "a2@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          { id: "t1", name: "Core", adminId: "a1", adminEmail: "a1@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.post(`${API_URL}/api/super-admin/teams/t1/reassign`, () =>
        HttpResponse.json(
          { status: statusToReturn, title: titleToReturn },
          { status: statusToReturn }
        )
      )
    );

    renderPage();
    await waitFor(() => expect(screen.getByText("a1@example.com")).toBeInTheDocument());
    fireEvent.click(screen.getAllByRole("button", { name: "Reassign team" })[0]);

    await waitFor(() => expect(screen.getByRole("combobox", { name: "Team" })).toBeInTheDocument());
    fireEvent.click(screen.getByRole("combobox", { name: "Team" }));
    fireEvent.click(await screen.findByRole("option", { name: "Core" }));
    fireEvent.click(screen.getByRole("combobox", { name: "Target Admin" }));
    fireEvent.click(await screen.findByRole("option", { name: "a2@example.com" }));

    fireEvent.submit(screen.getByRole("combobox", { name: "Team" }).closest("form")!);
    await waitFor(() => expect(screen.getByText("Team already belongs to this Admin.")).toBeInTheDocument());

    statusToReturn = 422;
    titleToReturn = "Target Admin must be an active Admin account.";
    fireEvent.submit(screen.getByRole("combobox", { name: "Team" }).closest("form")!);
    await waitFor(() =>
      expect(screen.getByText("Target Admin must be an active Admin account.")).toBeInTheDocument()
    );
  });

  it("opens ResetPasswordModal for active Admin, shows CredentialsCard on 204, clears on close, and shows 400 error", async () => {
    let resetPayload: { newPassword?: string } | null = null;
    let shouldFail = true;

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "active@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.post(`${API_URL}/api/users/a1/reset-password`, async ({ request }) => {
        resetPayload = (await request.json()) as { newPassword?: string };
        if (shouldFail) {
          return HttpResponse.json(
            { status: 400, title: "Password does not meet complexity rules." },
            { status: 400 }
          );
        }
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderPage();
    await waitFor(() => expect(screen.getByText("active@example.com")).toBeInTheDocument());
    fireEvent.click(screen.getByRole("button", { name: "Reset password" }));

    const passwordInput = (await screen.findByLabelText("New temporary password")) as HTMLInputElement;
    fireEvent.change(passwordInput, { target: { value: "weak" } });
    fireEvent.submit(passwordInput.closest("form")!);

    await waitFor(() =>
      expect(screen.getByText("Password does not meet complexity rules.")).toBeInTheDocument()
    );

    shouldFail = false;
    fireEvent.click(screen.getByRole("button", { name: "Generate" }));
    expect(passwordInput.value).toHaveLength(16);
    const generated = passwordInput.value;
    fireEvent.submit(passwordInput.closest("form")!);

    await waitFor(() => expect(screen.getByText("Copy credentials")).toBeInTheDocument());
    expect(resetPayload).toEqual({ newPassword: generated });
    expect(screen.getByText(generated)).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(screen.queryByText(generated)).not.toBeInTheDocument());
  });
});
