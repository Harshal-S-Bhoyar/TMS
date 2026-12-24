import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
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

  it("disables Deactivate on busy/inactive Admins with tooltips, surfaces 409 error, and deactivates clean Admin", async () => {
    let cleanActive = true;
    let failDeactivate = true;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "teamsonly@example.com", isActive: true, teamCount: 1, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a2", email: "usersonly@example.com", isActive: true, teamCount: 0, activeUserCount: 1, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a3", email: "clean@example.com", isActive: cleanActive, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a4", email: "inactive@example.com", isActive: false, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.patch(`${API_URL}/api/super-admin/admins/a3/deactivate`, () => {
        if (failDeactivate) {
          return HttpResponse.json(
            { status: 409, title: "Admin still has active users or teams." },
            { status: 409 }
          );
        }
        cleanActive = false;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderPage();
    await waitFor(() => expect(screen.getByText("teamsonly@example.com")).toBeInTheDocument());

    const deactivateButtons = screen.getAllByRole("button", { name: "Deactivate" });
    expect(deactivateButtons).toHaveLength(3);
    expect(deactivateButtons[0]).toBeDisabled();
    expect(deactivateButtons[0].parentElement).toHaveAttribute(
      "title",
      "Reassign all teams and deactivate all active users first."
    );
    expect(deactivateButtons[1]).toBeDisabled();
    expect(deactivateButtons[1].parentElement).toHaveAttribute(
      "title",
      "Reassign all teams and deactivate all active users first."
    );
    expect(deactivateButtons[2]).not.toBeDisabled();
    expect(screen.getByRole("button", { name: "Reactivate" })).not.toBeDisabled();

    fireEvent.click(deactivateButtons[2]);
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Deactivate" }));

    await waitFor(() =>
      expect(within(dialog).getByRole("alert")).toHaveTextContent(
        "Admin still has active users or teams."
      )
    );

    failDeactivate = false;
    fireEvent.click(within(dialog).getByRole("button", { name: "Deactivate" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getAllByRole("button", { name: "Reactivate" })).toHaveLength(2));
  });

  it("reactivates an inactive Admin via ConfirmDialog calling PATCH /api/users/{id}/reactivate", async () => {
    let isActive = false;
    let shouldFail = true;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a2", email: "inactive@example.com", isActive, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.patch(`${API_URL}/api/users/a2/reactivate`, () => {
        if (shouldFail) {
          return HttpResponse.json(
            { status: 409, title: "Concurrent update." },
            { status: 409 }
          );
        }
        isActive = true;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderPage();
    await waitFor(() => expect(screen.getByText("inactive@example.com")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Reactivate" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Reactivate" }));
    await waitFor(() =>
      expect(within(dialog).getByRole("alert")).toHaveTextContent("Concurrent update.")
    );

    shouldFail = false;
    fireEvent.click(within(dialog).getByRole("button", { name: "Reactivate" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole("button", { name: "Deactivate" })).toBeInTheDocument());
  });

  it("invalidates users query when useDeactivateAdmin succeeds or hits 404/409", async () => {
    let deactivateStatus = 204;
    let usersFetchCount = 0;

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a3", email: "clean@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/users`, () => {
        usersFetchCount += 1;
        return HttpResponse.json([]);
      }),
      http.patch(`${API_URL}/api/super-admin/admins/a3/deactivate`, () =>
        deactivateStatus === 204
          ? new HttpResponse(null, { status: 204 })
          : HttpResponse.json({ status: deactivateStatus, title: "Conflict." }, { status: deactivateStatus })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(["users", "all"], []);
    const invalidateSpy = { count: 0 };
    const origInvalidate = queryClient.invalidateQueries.bind(queryClient);
    queryClient.invalidateQueries = ((filters?: unknown, options?: unknown) => {
      if (
        filters &&
        typeof filters === "object" &&
        "queryKey" in filters &&
        Array.isArray((filters as { queryKey?: unknown[] }).queryKey) &&
        (filters as { queryKey: unknown[] }).queryKey[0] === "users"
      ) {
        invalidateSpy.count += 1;
      }
      return origInvalidate(filters as Parameters<typeof origInvalidate>[0], options as Parameters<typeof origInvalidate>[1]);
    }) as typeof queryClient.invalidateQueries;

    render(
      <QueryClientProvider client={queryClient}>
        <AdminManagementPage />
      </QueryClientProvider>
    );
    await waitFor(() => expect(screen.getByText("clean@example.com")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Deactivate" }));
    let dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Deactivate" }));
    await waitFor(() => expect(invalidateSpy.count).toBe(1));

    deactivateStatus = 409;
    fireEvent.click(screen.getByRole("button", { name: "Deactivate" }));
    dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Deactivate" }));
    await waitFor(() => expect(invalidateSpy.count).toBe(2));

    deactivateStatus = 404;
    fireEvent.click(within(dialog).getByRole("button", { name: "Deactivate" }));
    await waitFor(() => expect(invalidateSpy.count).toBe(3));
    expect(usersFetchCount).toBeGreaterThanOrEqual(0);
  });
});
