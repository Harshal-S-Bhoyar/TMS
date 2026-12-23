import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter } from "react-router-dom";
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
});
