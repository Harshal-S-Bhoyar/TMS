import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { ReactivateUserModal } from "../../../features/teams/ReactivateUserModal";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";
import type { ManagedUserDto } from "../../../types/api";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

const orphanUser: ManagedUserDto = {
  id: "u1",
  email: "orphan@example.com",
  role: "Standard",
  adminId: "a-old",
  adminEmail: "old@example.com",
  adminIsActive: false,
  isActive: false,
  mustChangePassword: false,
  isTeamLead: false,
  createdAt: "2026-01-01T00:00:00Z"
};

const secondOrphanUser: ManagedUserDto = {
  ...orphanUser,
  id: "u2",
  email: "orphan2@example.com"
};

function renderModal(user: ManagedUserDto | null, onClose = vi.fn()) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const result = render(
    <QueryClientProvider client={queryClient}>
      <ReactivateUserModal user={user} onClose={onClose} />
    </QueryClientProvider>
  );
  return { onClose, queryClient, ...result };
}

describe("ReactivateUserModal", () => {
  it("filters to active Admins and surfaces 400/409/422 errors inline", async () => {
    let statusCode = 400;
    let errorTitle = "Target Admin ID invalid.";

    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a-active", email: "active@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a-inactive", email: "inactive@example.com", isActive: false, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.patch(`${API_URL}/api/users/u1/reactivate`, async ({ request }) => {
        const body = (await request.json()) as { targetAdminId: string };
        expect(body.targetAdminId).toBe("a-active");
        if (statusCode === 204) {
          return new HttpResponse(null, { status: 204 });
        }
        return HttpResponse.json({ status: statusCode, title: errorTitle }, { status: statusCode });
      })
    );

    const { onClose } = renderModal(orphanUser);

    await waitFor(() => expect(screen.getByRole("combobox", { name: "Target Admin" })).toBeInTheDocument());
    expect(screen.getByRole("button", { name: "Reactivate user" })).toBeDisabled();

    fireEvent.click(screen.getByRole("combobox", { name: "Target Admin" }));
    expect(await screen.findByRole("option", { name: "active@example.com" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "inactive@example.com" })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("option", { name: "active@example.com" }));

    fireEvent.submit(screen.getByRole("combobox", { name: "Target Admin" }).closest("form")!);
    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Target Admin ID invalid."));

    statusCode = 409;
    errorTitle = "Select an active target Admin to reactivate this user.";
    fireEvent.submit(screen.getByRole("combobox", { name: "Target Admin" }).closest("form")!);
    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent("Select an active target Admin to reactivate this user.")
    );

    statusCode = 422;
    errorTitle = "Target Admin must be an active Admin account.";
    fireEvent.submit(screen.getByRole("combobox", { name: "Target Admin" }).closest("form")!);
    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent("Target Admin must be an active Admin account.")
    );

    statusCode = 204;
    fireEvent.submit(screen.getByRole("combobox", { name: "Target Admin" }).closest("form")!);
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
  });

  it("disables submit and shows empty message when no active Admins exist", async () => {
    server.use(
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a-inactive", email: "inactive@example.com", isActive: false, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      )
    );

    renderModal(orphanUser);

    await waitFor(() => expect(screen.getByText("No active Admins available.")).toBeInTheDocument());
    expect(screen.getByRole("button", { name: "Reactivate user" })).toBeDisabled();
  });

  it("ignores stale async response when active user switches", async () => {
    let resolveFirst: (() => void) | null = null;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a-active", email: "active@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.patch(`${API_URL}/api/users/u1/reactivate`, async () => {
        await new Promise<void>((resolve) => {
          resolveFirst = resolve;
        });
        return new HttpResponse(null, { status: 204 });
      })
    );

    const { rerender, onClose, queryClient } = renderModal(orphanUser);
    await waitFor(() => expect(screen.getByRole("combobox", { name: "Target Admin" })).toBeInTheDocument());

    fireEvent.click(screen.getByRole("combobox", { name: "Target Admin" }));
    fireEvent.click(await screen.findByRole("option", { name: "active@example.com" }));
    fireEvent.submit(screen.getByRole("combobox", { name: "Target Admin" }).closest("form")!);

    await waitFor(() => expect(resolveFirst).not.toBeNull());

    rerender(
      <QueryClientProvider client={queryClient}>
        <ReactivateUserModal user={secondOrphanUser} onClose={onClose} />
      </QueryClientProvider>
    );

    await act(async () => {
      resolveFirst!();
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
    expect(onClose).not.toHaveBeenCalled();
  });
});
