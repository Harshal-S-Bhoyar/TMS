import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { ReassignUserModal } from "../../../features/teams/ReassignUserModal";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";
import type { AdminDto, ManagedUserDto } from "../../../types/api";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

const sampleUser: ManagedUserDto = {
  id: "u1",
  email: "worker@example.com",
  role: "Standard",
  adminId: "a1",
  adminEmail: "admin1@example.com",
  adminIsActive: true,
  isActive: true,
  mustChangePassword: false,
  isTeamLead: true,
  createdAt: "2026-01-01T00:00:00Z"
};

const sampleAdmins: AdminDto[] = [
  { id: "a1", email: "admin1@example.com", isActive: true, teamCount: 1, activeUserCount: 1, createdAt: "2026-01-01T00:00:00Z" },
  { id: "a2", email: "admin2@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
  { id: "a3", email: "inactive@example.com", isActive: false, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
];

function renderModal(admins: AdminDto[] | undefined, onClose = vi.fn(), onSuccess = vi.fn()) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <ReassignUserModal user={sampleUser} admins={admins} onClose={onClose} onSuccess={onSuccess} />
    </QueryClientProvider>
  );
  return { onClose, onSuccess };
}

describe("ReassignUserModal", () => {
  it("excludes current and inactive Admins, submits reassignment, and reports unassigned tasks", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/super-admin/users/u1/reassign`, async ({ request }) => {
        const body = (await request.json()) as { targetAdminId: string };
        expect(body.targetAdminId).toBe("a2");
        return HttpResponse.json({
          userId: "u1",
          oldAdminId: "a1",
          newAdminId: "a2",
          tasksUnassigned: 3
        });
      })
    );

    const { onClose, onSuccess } = renderModal(sampleAdmins);

    fireEvent.click(screen.getByRole("combobox", { name: "Target Admin" }));
    expect(await screen.findByRole("option", { name: "admin2@example.com" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "admin1@example.com" })).not.toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "inactive@example.com" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("option", { name: "admin2@example.com" }));
    fireEvent.click(screen.getByRole("button", { name: "Reassign user" }));

    await waitFor(() =>
      expect(onSuccess).toHaveBeenCalledWith("User reassigned (3 open task(s) unassigned).")
    );
    expect(onClose).toHaveBeenCalled();
  });

  it("shows empty message when no other active Admins exist", () => {
    renderModal([sampleAdmins[0], sampleAdmins[2]]);
    expect(screen.getByText("No other active Admins available.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Reassign user" })).toBeDisabled();
  });

  it("surfaces server 409 error inline", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/super-admin/users/u1/reassign`, () =>
        HttpResponse.json({ status: 409, title: "Inactive users cannot be reassigned." }, { status: 409 })
      )
    );

    const { onClose } = renderModal(sampleAdmins);
    fireEvent.click(screen.getByRole("combobox", { name: "Target Admin" }));
    fireEvent.click(await screen.findByRole("option", { name: "admin2@example.com" }));
    fireEvent.click(screen.getByRole("button", { name: "Reassign user" }));

    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent("Inactive users cannot be reassigned.")
    );
    expect(onClose).not.toHaveBeenCalled();
  });

  it("self-fetches Admins when admins prop is omitted and recovers from 500 via Retry", async () => {
    let failAdmins = true;
    server.use(
      http.get(`${API_URL}/api/super-admin/admins`, () => {
        if (failAdmins) {
          return HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 });
        }
        return HttpResponse.json(sampleAdmins);
      })
    );

    renderModal(undefined);

    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent("Could not load active Admins.")
    );

    failAdmins = false;
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));

    fireEvent.click(await screen.findByRole("combobox", { name: "Target Admin" }));
    expect(await screen.findByRole("option", { name: "admin2@example.com" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "admin1@example.com" })).not.toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "inactive@example.com" })).not.toBeInTheDocument();
  });
});
