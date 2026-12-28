import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter, useNavigate } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { CURRENT_USER_QUERY_KEY } from "../../../features/auth/useCurrentUser";
import { TeamManagementPage } from "../../../features/teams/TeamManagementPage";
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

function renderAsRole(role: "Admin" | "SuperAdmin", initialEntry = "/teams") {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  queryClient.setQueryData(CURRENT_USER_QUERY_KEY, {
    id: role === "SuperAdmin" ? "sa1" : "a1",
    email: role === "SuperAdmin" ? "super@example.com" : "admin@example.com",
    role,
    adminId: role === "SuperAdmin" ? null : "a1",
    mustChangePassword: false,
    isTeamLead: false,
    defaultRoute: role === "SuperAdmin" ? "/super-admin" : "/admin"
  });

  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[initialEntry]}>
        <TeamManagementPage />
      </MemoryRouter>
    </QueryClientProvider>
  );
}

function renderAsAdmin() {
  renderAsRole("Admin");
}

describe("TeamManagementPage", () => {
  it("keeps TeamLead option enabled and surfaces server 409 conflict on 2nd TeamLead", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "u1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/members`, () =>
        HttpResponse.json([
          { userId: "u1", email: "lead@example.com", isActive: true, role: "TeamLead", joinedAt: "2026-01-01T00:00:00Z" },
          { userId: "u2", email: "member@example.com", isActive: true, role: "Member", joinedAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([])),
      http.put(`${API_URL}/api/teams/t1/members/u2`, () =>
        HttpResponse.json(
          { status: 409, title: "Team already has a Team Lead. Demote the current Lead first." },
          { status: 409 }
        )
      )
    );

    renderAsAdmin();
    await waitFor(() => expect(screen.getByText("member@example.com")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("combobox", { name: "Role for member@example.com" }));
    const leadOption = await screen.findByRole("option", { name: "Team Lead" });
    expect(leadOption).not.toHaveAttribute("data-disabled");
    fireEvent.click(leadOption);

    await waitFor(() =>
      expect(screen.getByText("Team already has a Team Lead. Demote the current Lead first.")).toBeInTheDocument()
    );
  });

  it("shows confirmation dialog before removing a team member", async () => {
    let deleted = false;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: null,
            leadEmail: null,
            memberCount: 1,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/members`, () =>
        HttpResponse.json(
          deleted
            ? []
            : [{ userId: "u2", email: "member@example.com", isActive: true, role: "Member", joinedAt: "2026-01-01T00:00:00Z" }]
        )
      ),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([])),
      http.delete(`${API_URL}/api/teams/t1/members/u2`, () => {
        deleted = true;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderAsAdmin();
    await waitFor(() => expect(screen.getByText("member@example.com")).toBeInTheDocument());
    fireEvent.click(screen.getByRole("button", { name: "Remove" }));
    expect(screen.getByRole("button", { name: "Confirm remove" })).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Confirm remove" }));
    await waitFor(() => expect(deleted).toBe(true));
  });

  it("shows active and inactive users in Users tab and disables Reset password on inactive rows", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          {
            id: "u1",
            email: "active-u@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "admin@example.com",
            adminIsActive: true,
            isActive: true,
            mustChangePassword: false,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          },
          {
            id: "u2",
            email: "inactive-u@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "admin@example.com",
            adminIsActive: true,
            isActive: false,
            mustChangePassword: false,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      )
    );

    renderAsAdmin();
    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("active-u@example.com")).toBeInTheDocument());
    expect(screen.getByText("inactive-u@example.com")).toBeInTheDocument();

    const resetButtons = screen.getAllByRole("button", { name: "Reset password" });
    expect(resetButtons[0]).not.toBeDisabled();
    expect(resetButtons[1]).toBeDisabled();
  });

  it("opens ResetPasswordModal for active Standard user, shows 422 error, then CredentialsCard cleared on close", async () => {
    let shouldFail = true;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          {
            id: "u1",
            email: "member@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "admin@example.com",
            isActive: true,
            mustChangePassword: false,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.post(`${API_URL}/api/users/u1/reset-password`, () => {
        if (shouldFail) {
          return HttpResponse.json(
            { status: 422, title: "Cannot reset password for an inactive user." },
            { status: 422 }
          );
        }
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderAsAdmin();
    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("member@example.com")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Reset password" }));
    const passwordInput = (await screen.findByLabelText("New temporary password")) as HTMLInputElement;
    fireEvent.click(screen.getByRole("button", { name: "Generate" }));
    const generated = passwordInput.value;
    fireEvent.submit(passwordInput.closest("form")!);

    await waitFor(() =>
      expect(screen.getByText("Cannot reset password for an inactive user.")).toBeInTheDocument()
    );

    shouldFail = false;
    fireEvent.submit(passwordInput.closest("form")!);
    await waitFor(() => expect(screen.getByText("Copy credentials")).toBeInTheDocument());
    expect(screen.getByText(generated)).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(screen.queryByText(generated)).not.toBeInTheDocument());
  });

  it("validates CreateTeamModal whitespace and auto-selects newly created team", async () => {
    let created = false;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json(
          created
            ? [
                { id: "t1", name: "Existing", adminId: "a1", adminEmail: "admin@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" },
                { id: "t2", name: "Platform", adminId: "a1", adminEmail: "admin@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }
              ]
            : [{ id: "t1", name: "Existing", adminId: "a1", adminEmail: "admin@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }]
        )
      ),
      http.get(`${API_URL}/api/teams/t1/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t2/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([])),
      http.post(`${API_URL}/api/teams`, () => {
        created = true;
        return HttpResponse.json(
          { id: "t2", name: "Platform", adminId: "a1", adminEmail: "admin@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { status: 201 }
        );
      })
    );

    renderAsAdmin();
    await waitFor(() => expect(screen.getByText("Existing members")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Create team" }));
    const nameInput = await screen.findByLabelText("Team name");
    fireEvent.change(nameInput, { target: { value: "   " } });
    fireEvent.submit(nameInput.closest("form")!);
    await waitFor(() => expect(screen.getByText("Team name is required.")).toBeInTheDocument());

    fireEvent.change(nameInput, { target: { value: "Platform" } });
    fireEvent.submit(nameInput.closest("form")!);
    await waitFor(() => expect(screen.getByText("Platform members")).toBeInTheDocument());
  });

  it("creates user via CreateUserModal with generated password and clears CredentialsCard on close", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([])),
      http.post(`${API_URL}/api/users`, () =>
        HttpResponse.json(
          {
            id: "u9",
            email: "newuser@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "admin@example.com",
            isActive: true,
            mustChangePassword: true,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          },
          { status: 201 }
        )
      )
    );

    renderAsAdmin();
    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("No Standard users found.")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Create user" }));
    fireEvent.change(await screen.findByLabelText("Email"), { target: { value: "newuser@example.com" } });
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

  it("filters AddMemberModal candidates to eligible active Standard users in the team's Admin scope", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          { id: "t1", name: "Core", adminId: "a1", adminEmail: "admin@example.com", leadUserId: null, leadEmail: null, memberCount: 1, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/members`, () =>
        HttpResponse.json([
          { userId: "existing", email: "already@example.com", isActive: true, role: "Member", joinedAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          { id: "existing", email: "already@example.com", role: "Standard", adminId: "a1", adminEmail: "admin@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" },
          { id: "inactive", email: "inactive@example.com", role: "Standard", adminId: "a1", adminEmail: "admin@example.com", isActive: false, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" },
          { id: "other-silo", email: "other@example.com", role: "Standard", adminId: "a2", adminEmail: "a2@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" },
          { id: "admin-role", email: "notstd@example.com", role: "Admin", adminId: "a1", adminEmail: "admin@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" },
          { id: "eligible", email: "eligible@example.com", role: "Standard", adminId: "a1", adminEmail: "admin@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" }
        ])
      )
    );

    renderAsAdmin();
    await waitFor(() => expect(screen.getByText("already@example.com")).toBeInTheDocument());
    fireEvent.click(screen.getByRole("button", { name: "Add member" }));

    fireEvent.click(await screen.findByRole("combobox", { name: "User" }));
    expect(await screen.findByRole("option", { name: "eligible@example.com" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "already@example.com" })).not.toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "inactive@example.com" })).not.toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "other@example.com" })).not.toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "notstd@example.com" })).not.toBeInTheDocument();
  });

  it("supports SuperAdmin URL ?adminId filtering, Admin column, and Owning Admin selector in create modals", async () => {
    const admin1Id = "00000000-0000-4000-8000-0000000000a1";
    const admin2Id = "00000000-0000-4000-8000-0000000000a2";
    const requestedTeamUrls: string[] = [];
    const requestedUserUrls: string[] = [];

    server.use(
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: admin1Id, email: "admin1@example.com", isActive: true, teamCount: 1, activeUserCount: 1, createdAt: "2026-01-01T00:00:00Z" },
          { id: admin2Id, email: "admin2@example.com", isActive: true, teamCount: 1, activeUserCount: 1, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams`, ({ request }) => {
        requestedTeamUrls.push(request.url);
        const adminId = new URL(request.url).searchParams.get("adminId");
        if (adminId === admin2Id) {
          return HttpResponse.json([
            { id: "t2", name: "Beta Team", adminId: admin2Id, adminEmail: "admin2@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }
          ]);
        }
        return HttpResponse.json([
          { id: "t1", name: "Alpha Team", adminId: admin1Id, adminEmail: "admin1@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: "t2", name: "Beta Team", adminId: admin2Id, adminEmail: "admin2@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ]);
      }),
      http.get(`${API_URL}/api/teams/t1/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t2/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, ({ request }) => {
        requestedUserUrls.push(request.url);
        const adminId = new URL(request.url).searchParams.get("adminId");
        if (adminId === admin2Id) {
          return HttpResponse.json([
            { id: "u2", email: "u2@example.com", role: "Standard", adminId: admin2Id, adminEmail: "admin2@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" }
          ]);
        }
        return HttpResponse.json([
          { id: "u1", email: "u1@example.com", role: "Standard", adminId: admin1Id, adminEmail: "admin1@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" },
          { id: "u2", email: "u2@example.com", role: "Standard", adminId: admin2Id, adminEmail: "admin2@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" }
        ]);
      })
    );

    renderAsRole("SuperAdmin", `/teams?adminId=${admin2Id}`);
    await waitFor(() => expect(screen.getByText("Beta Team members")).toBeInTheDocument());
    expect(screen.queryByRole("combobox", { name: "Filter by Admin" })).not.toBeInTheDocument();
    expect(requestedTeamUrls.some((url) => url.includes(`adminId=${admin2Id}`))).toBe(true);
    expect(requestedUserUrls.some((url) => url.includes(`adminId=${admin2Id}`))).toBe(true);
    expect(screen.getByRole("link", { name: /View tasks/i })).toHaveAttribute(
      "href",
      `/teams/t2/tasks?adminId=${admin2Id}`
    );

    fireEvent.click(screen.getByRole("button", { name: "Create team" }));
    expect(await screen.findByRole("combobox", { name: "Owning Admin" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));

    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByRole("columnheader", { name: "Admin" })).toBeInTheDocument());
    const usersTable = screen.getByRole("table");
    expect(within(usersTable).getByText("u2@example.com")).toBeInTheDocument();
    expect(within(usersTable).getByText("admin2@example.com")).toBeInTheDocument();
  });

  it("deactivates an active user via ConfirmDialog and surfaces errors inline", async () => {
    let shouldFail = true;
    let isActive = true;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          {
            id: "u1",
            email: "member@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "admin@example.com",
            adminIsActive: true,
            isActive,
            mustChangePassword: false,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.patch(`${API_URL}/api/users/u1/deactivate`, () => {
        if (shouldFail) {
          return HttpResponse.json(
            { status: 409, title: "Cannot deactivate user right now." },
            { status: 409 }
          );
        }
        isActive = false;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderAsAdmin();
    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("member@example.com")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Deactivate" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Deactivate" }));
    await waitFor(() =>
      expect(within(dialog).getByRole("alert")).toHaveTextContent("Cannot deactivate user right now.")
    );

    shouldFail = false;
    fireEvent.click(within(dialog).getByRole("button", { name: "Deactivate" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole("button", { name: "Reactivate" })).toBeInTheDocument());
  });

  it("shows Delete team for SuperAdmin, hides for Admin, disables when memberCount > 0, and surfaces 409 inline", async () => {
    let shouldFail = true;
    let deleted = false;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "admin1@example.com", isActive: true, teamCount: 2, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json(
          deleted
            ? [{ id: "t-busy", name: "Busy Team", adminId: "a1", adminEmail: "admin1@example.com", leadUserId: null, leadEmail: null, memberCount: 1, createdAt: "2026-01-01T00:00:00Z" }]
            : [
                { id: "t-busy", name: "Busy Team", adminId: "a1", adminEmail: "admin1@example.com", leadUserId: null, leadEmail: null, memberCount: 1, createdAt: "2026-01-01T00:00:00Z" },
                { id: "t-empty", name: "Empty Team", adminId: "a1", adminEmail: "admin1@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }
              ]
        )
      ),
      http.get(`${API_URL}/api/teams/t-busy/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t-empty/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () => HttpResponse.json([])),
      http.delete(`${API_URL}/api/teams/t-empty`, () => {
        if (shouldFail) {
          return HttpResponse.json(
            { status: 409, title: "Close or delete all open tasks before deleting this team." },
            { status: 409 }
          );
        }
        deleted = true;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderAsRole("SuperAdmin");
    await waitFor(() => expect(screen.getByText("Empty Team")).toBeInTheDocument());

    const deleteButtons = screen.getAllByRole("button", { name: "Delete" });
    expect(deleteButtons[0]).toBeDisabled();
    expect(deleteButtons[1]).not.toBeDisabled();

    fireEvent.click(deleteButtons[1]);
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete team" }));
    await waitFor(() =>
      expect(within(dialog).getByRole("alert")).toHaveTextContent(
        "Close or delete all open tasks before deleting this team."
      )
    );

    shouldFail = false;
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete team" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    await waitFor(() => expect(screen.queryByText("Empty Team")).not.toBeInTheDocument());
  });

  it("hides Delete team and Reassign user buttons for Admin role", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          { id: "t-1", name: "Alpha", adminId: "a1", adminEmail: "admin@example.com", leadUserId: null, leadEmail: null, memberCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams/t-1/members`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          { id: "u1", email: "member@example.com", role: "Standard", adminId: "a1", adminEmail: "admin@example.com", isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" }
        ])
      )
    );

    renderAsAdmin();
    await waitFor(() => expect(screen.getByText("Alpha")).toBeInTheDocument());
    expect(screen.queryByRole("button", { name: "Delete" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("member@example.com")).toBeInTheDocument());
    expect(screen.queryByRole("button", { name: "Reassign" })).not.toBeInTheDocument();
  });

  it("shows Reassign button for SuperAdmin on Users tab, disables for inactive user, and completes reassignment", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a1", email: "admin1@example.com", isActive: true, teamCount: 0, activeUserCount: 1, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a2", email: "admin2@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          { id: "u-active", email: "active@example.com", role: "Standard", adminId: "a1", adminEmail: "admin1@example.com", adminIsActive: true, isActive: true, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" },
          { id: "u-inactive", email: "inactive@example.com", role: "Standard", adminId: "a1", adminEmail: "admin1@example.com", adminIsActive: true, isActive: false, mustChangePassword: false, isTeamLead: false, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.post(`${API_URL}/api/super-admin/users/u-active/reassign`, () =>
        HttpResponse.json({ userId: "u-active", oldAdminId: "a1", newAdminId: "a2", tasksUnassigned: 2 })
      )
    );

    renderAsRole("SuperAdmin");
    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("active@example.com")).toBeInTheDocument());

    const reassignButtons = screen.getAllByRole("button", { name: "Reassign" });
    expect(reassignButtons[0]).not.toBeDisabled();
    expect(reassignButtons[1]).toBeDisabled();

    fireEvent.click(reassignButtons[0]);
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("combobox", { name: "Target Admin" }));
    fireEvent.click(await screen.findByRole("option", { name: "admin2@example.com" }));
    fireEvent.click(within(dialog).getByRole("button", { name: "Reassign user" }));

    await waitFor(() =>
      expect(screen.getByRole("status")).toHaveTextContent("User reassigned (2 open task(s) unassigned).")
    );
  });

  it("reactivates an inactive user via ConfirmDialog and keeps dialog open on 409", async () => {
    let shouldFail = true;
    let isActive = false;
    let receivedBody = "unset";
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          {
            id: "u1",
            email: "member@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "admin@example.com",
            adminIsActive: true,
            isActive,
            mustChangePassword: false,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.patch(`${API_URL}/api/users/u1/reactivate`, async ({ request }) => {
        receivedBody = await request.text();
        if (shouldFail) {
          return HttpResponse.json(
            { status: 409, title: "Select an active target Admin to reactivate this user." },
            { status: 409 }
          );
        }
        isActive = true;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderAsAdmin();
    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("member@example.com")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Reactivate" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Reactivate" }));
    await waitFor(() =>
      expect(within(dialog).getByRole("alert")).toHaveTextContent(
        "Select an active target Admin to reactivate this user."
      )
    );
    expect(receivedBody).toBe("");

    shouldFail = false;
    fireEvent.click(within(dialog).getByRole("button", { name: "Reactivate" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole("button", { name: "Deactivate" })).toBeInTheDocument());
  });

  it("disables Reactivate with tooltip for Admin when owner is inactive and opens modal for SuperAdmin", async () => {
    server.use(
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a2", email: "active@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          {
            id: "u-orphan",
            email: "orphan@example.com",
            role: "Standard",
            adminId: "a1",
            adminEmail: "inactive@example.com",
            adminIsActive: false,
            isActive: false,
            mustChangePassword: false,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      )
    );

    const { unmount } = render(
      <QueryClientProvider
        client={(() => {
          const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
          qc.setQueryData(CURRENT_USER_QUERY_KEY, {
            id: "a1",
            email: "admin@example.com",
            role: "Admin",
            adminId: "a1",
            mustChangePassword: false,
            isTeamLead: false,
            defaultRoute: "/admin"
          });
          return qc;
        })()}
      >
        <MemoryRouter initialEntries={["/teams"]}>
          <TeamManagementPage />
        </MemoryRouter>
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("orphan@example.com")).toBeInTheDocument());
    const adminReactivate = screen.getByRole("button", { name: "Reactivate" });
    expect(adminReactivate).toBeDisabled();
    expect(adminReactivate.parentElement).toHaveAttribute("title", "Owner Admin is inactive");
    unmount();

    renderAsRole("SuperAdmin");
    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("orphan@example.com")).toBeInTheDocument());
    const superReactivate = screen.getByRole("button", { name: "Reactivate" });
    expect(superReactivate).not.toBeDisabled();
    fireEvent.click(superReactivate);
    await waitFor(() => expect(screen.getByText("Reactivate user to active Admin")).toBeInTheDocument());
  });

  it("resets open Reactivate dialogs when selectedAdminId changes", async () => {
    const admin1Id = "00000000-0000-4000-8000-0000000000a1";
    const admin2Id = "00000000-0000-4000-8000-0000000000a2";

    server.use(
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: admin1Id, email: "admin1@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: admin2Id, email: "admin2@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/users`, () =>
        HttpResponse.json([
          {
            id: "u1",
            email: "inactive@example.com",
            role: "Standard",
            adminId: admin1Id,
            adminEmail: "admin1@example.com",
            adminIsActive: true,
            isActive: false,
            mustChangePassword: false,
            isTeamLead: false,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      )
    );

    function NavButton() {
      const navigate = useNavigate();
      return (
        <button type="button" onClick={() => navigate(`/teams?adminId=${admin2Id}`)}>
          Switch Admin
        </button>
      );
    }

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, {
      id: "sa1",
      email: "super@example.com",
      role: "SuperAdmin",
      adminId: null,
      mustChangePassword: false,
      isTeamLead: false,
      defaultRoute: "/super-admin"
    });

    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={[`/teams?adminId=${admin1Id}`]}>
          <NavButton />
          <TeamManagementPage />
        </MemoryRouter>
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("tab", { name: "Users" }));
    await waitFor(() => expect(screen.getByText("inactive@example.com")).toBeInTheDocument());
    fireEvent.click(screen.getByRole("button", { name: "Reactivate" }));
    expect(await screen.findByRole("dialog")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Switch Admin", hidden: true }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
  });
});
