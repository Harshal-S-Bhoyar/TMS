import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { Link, MemoryRouter, Route, Routes } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { CURRENT_USER_QUERY_KEY } from "../../../features/auth/useCurrentUser";
import { TrashPage } from "../../../features/tasks/TrashPage";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";
import type { UserDto } from "../../../types/api";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

function renderTrashPage(user: UserDto, initialPath = "/trash") {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  queryClient.setQueryData(CURRENT_USER_QUERY_KEY, user);
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[initialPath]}>
        <Routes>
          <Route path="/trash" element={<TrashPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  );
}

const adminUser: UserDto = {
  id: "a1",
  email: "admin@example.com",
  role: "Admin",
  adminId: "a1",
  mustChangePassword: false,
  isTeamLead: false,
  defaultRoute: "/admin"
};

describe("TrashPage", () => {
  it("blocks non-Admin users from viewing Trash", () => {
    renderTrashPage({
      id: "m1",
      email: "member@example.com",
      role: "Standard",
      adminId: "a1",
      mustChangePassword: false,
      isTeamLead: false,
      defaultRoute: "/member"
    });

    expect(screen.getByText("Access denied")).toBeInTheDocument();
  });

  it("shows empty state when no teams exist", async () => {
    server.use(http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])));

    renderTrashPage(adminUser);
    await waitFor(() => expect(screen.getByText("No teams found.")).toBeInTheDocument());
  });

  it("lists deleted tasks, shows Inactive! badge, restores, and surfaces Unassigned notice", async () => {
    let restored = false;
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
      http.get(`${API_URL}/api/teams/t1/tasks/trash`, () =>
        HttpResponse.json(
          restored
            ? []
            : [
                {
                  id: "task-del-1",
                  teamId: "t1",
                  title: "Old Billing Task",
                  status: "InProgress",
                  priority: "High",
                  assigneeId: "u-old",
                  assigneeEmail: "former@example.com",
                  assigneeIsActive: false,
                  deletedById: "a1",
                  deletedByEmail: "admin@example.com",
                  deletedAt: "2026-12-22T12:00:00Z"
                }
              ]
        )
      ),
      http.post(`${API_URL}/api/teams/t1/tasks/task-del-1/restore`, () => {
        restored = true;
        return HttpResponse.json({
          id: "task-del-1",
          teamId: "t1",
          title: "Old Billing Task",
          description: null,
          status: "InProgress",
          priority: "High",
          assigneeId: null,
          assigneeEmail: null,
          createdById: "a1",
          createdByEmail: "admin@example.com",
          dueDate: null,
          createdAt: "2026-12-01T00:00:00Z",
          updatedAt: "2026-12-23T00:00:00Z",
          lastStatusChangedById: null,
          lastStatusChangedByEmail: null,
          lastStatusChangedFrom: null,
          lastStatusChangedAt: null,
          rowVersion: "AQAAAAAAAAA="
        });
      })
    );

    renderTrashPage(adminUser);
    await waitFor(() => expect(screen.getByText("Old Billing Task")).toBeInTheDocument());
    expect(screen.getByText("Inactive!")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Restore" }));

    await waitFor(() =>
      expect(screen.getByRole("status")).toHaveTextContent(
        "Task restored as Unassigned because the former assignee is no longer active in this team."
      )
    );
    await waitFor(() =>
      expect(screen.getByText("Trash is empty for this team.")).toBeInTheDocument()
    );
  });

  it("shows role=alert error when restore returns 404 and refetches Trash", async () => {
    let trashFetchCount = 0;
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
      http.get(`${API_URL}/api/teams/t1/tasks/trash`, () => {
        trashFetchCount += 1;
        return HttpResponse.json([
          {
            id: "task-gone",
            teamId: "t1",
            title: "Already Restored",
            status: "ToDo",
            priority: "Low",
            assigneeId: null,
            assigneeEmail: null,
            assigneeIsActive: false,
            deletedById: "a1",
            deletedByEmail: "admin@example.com",
            deletedAt: "2026-12-22T12:00:00Z"
          }
        ]);
      }),
      http.post(`${API_URL}/api/teams/t1/tasks/task-gone/restore`, () =>
        HttpResponse.json({ status: 404, title: "Deleted task not found." }, { status: 404 })
      )
    );

    renderTrashPage(adminUser);
    await waitFor(() => expect(screen.getByText("Already Restored")).toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Deleted task not found."));
    await waitFor(() => expect(trashFetchCount).toBeGreaterThanOrEqual(2));
  });

  it("shows error alerts with Retry when teams or trash fail to load", async () => {
    let failTeams = true;
    let failTrash = true;
    server.use(
      http.get(`${API_URL}/api/teams`, () => {
        if (failTeams) {
          return HttpResponse.json({ status: 500, title: "Teams down" }, { status: 500 });
        }
        return HttpResponse.json([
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
        ]);
      }),
      http.get(`${API_URL}/api/teams/t1/tasks/trash`, () => {
        if (failTrash) {
          return HttpResponse.json({ status: 500, title: "Trash down" }, { status: 500 });
        }
        return HttpResponse.json([]);
      })
    );

    renderTrashPage(adminUser);
    await waitFor(() => expect(screen.getByText("Could not load teams.")).toBeInTheDocument());

    failTeams = false;
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(screen.getByText("Could not load deleted tasks.")).toBeInTheDocument());

    failTrash = false;
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(screen.getByText("Trash is empty for this team.")).toBeInTheDocument());
  });

  it("switches teams and resets state on SuperAdmin adminId change, handling active and unassigned tasks", async () => {
    const adminAId = "11111111-1111-4111-8111-111111111111";
    const adminBId = "22222222-2222-4222-8222-222222222222";
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, {
      id: "sa1",
      email: "super@example.com",
      role: "SuperAdmin",
      adminId: null,
      mustChangePassword: false,
      isTeamLead: false,
      defaultRoute: "/super-admin"
    } satisfies UserDto);

    let restoredActiveTask = false;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, ({ request }) => {
        const adminId = new URL(request.url).searchParams.get("adminId");
        if (adminId === adminBId) {
          return HttpResponse.json([
            {
              id: "t-b",
              name: "Beta Team",
              adminId: adminBId,
              adminEmail: "b@example.com",
              leadUserId: null,
              leadEmail: null,
              memberCount: 1,
              createdAt: "2026-01-01T00:00:00Z"
            }
          ]);
        }
        return HttpResponse.json([
          {
            id: "t1",
            name: "Alpha Team",
            adminId: adminAId,
            adminEmail: "a@example.com",
            leadUserId: null,
            leadEmail: null,
            memberCount: 1,
            createdAt: "2026-01-01T00:00:00Z"
          },
          {
            id: "t2",
            name: "Alpha Two",
            adminId: adminAId,
            adminEmail: "a@example.com",
            leadUserId: null,
            leadEmail: null,
            memberCount: 1,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ]);
      }),
      http.get(`${API_URL}/api/teams/t1/tasks/trash`, () => {
        if (restoredActiveTask) {
          return HttpResponse.json([]);
        }
        return HttpResponse.json([
          {
            id: "task-active-assignee",
            teamId: "t1",
            title: "Active Assignee Task",
            status: "ToDo",
            priority: "Medium",
            assigneeId: "u1",
            assigneeEmail: "active@example.com",
            assigneeIsActive: true,
            deletedById: adminAId,
            deletedByEmail: "a@example.com",
            deletedAt: "2026-12-22T12:00:00Z"
          }
        ]);
      }),
      http.get(`${API_URL}/api/teams/t2/tasks/trash`, () =>
        HttpResponse.json([
          {
            id: "task-unassigned",
            teamId: "t2",
            title: "Unassigned Deleted Task",
            status: "ToDo",
            priority: "Low",
            assigneeId: null,
            assigneeEmail: null,
            assigneeIsActive: false,
            deletedById: adminAId,
            deletedByEmail: "a@example.com",
            deletedAt: "2026-12-22T12:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t-b/tasks/trash`, () =>
        HttpResponse.json([
          {
            id: "task-beta",
            teamId: "t-b",
            title: "Beta Deleted Task",
            status: "InProgress",
            priority: "High",
            assigneeId: null,
            assigneeEmail: null,
            assigneeIsActive: false,
            deletedById: adminBId,
            deletedByEmail: "b@example.com",
            deletedAt: "2026-12-22T12:00:00Z"
          }
        ])
      ),
      http.post(`${API_URL}/api/teams/t1/tasks/task-active-assignee/restore`, () => {
        restoredActiveTask = true;
        return HttpResponse.json({
          id: "task-active-assignee",
          teamId: "t1",
          title: "Active Assignee Task",
          description: null,
          status: "ToDo",
          priority: "Medium",
          assigneeId: "u1",
          assigneeEmail: "active@example.com",
          createdById: adminAId,
          createdByEmail: "a@example.com",
          dueDate: null,
          createdAt: "2026-12-01T00:00:00Z",
          updatedAt: "2026-12-23T00:00:00Z",
          lastStatusChangedById: null,
          lastStatusChangedByEmail: null,
          lastStatusChangedFrom: null,
          lastStatusChangedAt: null,
          rowVersion: "AQAAAAAAAAA="
        });
      })
    );

    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={[`/trash?adminId=${adminAId}`]}>
          <Link to={`/trash?adminId=${adminBId}`}>Switch Admin</Link>
          <Routes>
            <Route path="/trash" element={<TrashPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>
    );

    await waitFor(() => expect(screen.getByText("Active Assignee Task")).toBeInTheDocument());
    expect(screen.queryByText("Inactive!")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    await waitFor(() => expect(screen.getByText("Trash is empty for this team.")).toBeInTheDocument());
    expect(screen.queryByRole("status")).not.toBeInTheDocument();

    fireEvent.click(screen.getByLabelText("Select team"));
    fireEvent.click(await screen.findByRole("option", { name: "Alpha Two" }));
    await waitFor(() => expect(screen.getByText("Unassigned Deleted Task")).toBeInTheDocument());
    expect(screen.getByText("Unassigned")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("link", { name: "Switch Admin" }));

    await waitFor(() => expect(screen.getByText("Beta Deleted Task")).toBeInTheDocument());
  });

  it("shows Teams tab for SuperAdmin even with 0 active teams, Inactive! badge, and RestoreTeamModal", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, {
      id: "sa1",
      email: "super@example.com",
      role: "SuperAdmin",
      adminId: null,
      mustChangePassword: false,
      isTeamLead: false,
      defaultRoute: "/super-admin"
    } satisfies UserDto);

    let restored = false;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/super-admin/admins`, () =>
        HttpResponse.json([
          { id: "a-active", email: "active-admin@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a-old", email: "old-admin@example.com", isActive: false, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ])
      ),
      http.get(`${API_URL}/api/teams/trash`, () =>
        HttpResponse.json(
          restored
            ? []
            : [
                {
                  id: "t-del-1",
                  name: "Archived Ops",
                  adminId: "a-old",
                  adminEmail: "old-admin@example.com",
                  adminIsActive: false,
                  deletedById: "sa1",
                  deletedByEmail: "super@example.com",
                  deletedAt: "2026-12-23T12:00:00Z",
                  taskCount: 2
                }
              ]
        )
      ),
      http.post(`${API_URL}/api/teams/t-del-1/restore`, async ({ request }) => {
        const body = (await request.json()) as { targetAdminId?: string };
        expect(body.targetAdminId).toBe("a-active");
        restored = true;
        return HttpResponse.json({
          id: "t-del-1",
          name: "Archived Ops",
          adminId: "a-active",
          adminEmail: "active-admin@example.com",
          leadUserId: null,
          leadEmail: null,
          memberCount: 0,
          createdAt: "2026-01-01T00:00:00Z"
        });
      })
    );

    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={["/trash"]}>
          <Routes>
            <Route path="/trash" element={<TrashPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>
    );

    await waitFor(() => expect(screen.getByText("No teams found.")).toBeInTheDocument());
    fireEvent.click(screen.getByRole("tab", { name: "Teams" }));

    await waitFor(() => expect(screen.getByText("Archived Ops")).toBeInTheDocument());
    expect(screen.getByText("Inactive!")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    fireEvent.click(await screen.findByRole("combobox", { name: "Target Admin" }));
    fireEvent.click(await screen.findByRole("option", { name: "active-admin@example.com" }));
    fireEvent.click(screen.getByRole("button", { name: "Restore team" }));

    await waitFor(() =>
      expect(screen.getByRole("status")).toHaveTextContent(
        'Team "Archived Ops" restored under active-admin@example.com.'
      )
    );
    await waitFor(() => expect(screen.queryByText("Archived Ops")).not.toBeInTheDocument());
  });

  it("supports active-owner 1-click team restore, surfaces 409 inline, and removes restored team", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, {
      id: "sa1",
      email: "super@example.com",
      role: "SuperAdmin",
      adminId: null,
      mustChangePassword: false,
      isTeamLead: false,
      defaultRoute: "/super-admin"
    } satisfies UserDto);

    let failRestore = true;
    let restored = false;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/trash`, () =>
        HttpResponse.json(
          restored
            ? []
            : [
                {
                  id: "t-act-1",
                  name: "Active Owner Team",
                  adminId: "a-active",
                  adminEmail: "active-admin@example.com",
                  adminIsActive: true,
                  deletedById: "sa1",
                  deletedByEmail: "super@example.com",
                  deletedAt: "2026-12-23T12:00:00Z",
                  taskCount: 1
                }
              ]
        )
      ),
      http.post(`${API_URL}/api/teams/t-act-1/restore`, async ({ request }) => {
        const body = (await request.json()) as Record<string, unknown>;
        expect(body).toEqual({});
        if (failRestore) {
          return HttpResponse.json({ status: 409, title: "Team name already exists." }, { status: 409 });
        }
        restored = true;
        return HttpResponse.json({
          id: "t-act-1",
          name: "Active Owner Team",
          adminId: "a-active",
          adminEmail: "active-admin@example.com",
          leadUserId: null,
          leadEmail: null,
          memberCount: 0,
          createdAt: "2026-01-01T00:00:00Z"
        });
      })
    );

    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={["/trash"]}>
          <Routes>
            <Route path="/trash" element={<TrashPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>
    );

    fireEvent.click(await screen.findByRole("tab", { name: "Teams" }));
    await waitFor(() => expect(screen.getByText("Active Owner Team")).toBeInTheDocument());
    expect(screen.queryByText("Inactive!")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Team name already exists."));

    failRestore = false;
    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    await waitFor(() =>
      expect(screen.getByRole("status")).toHaveTextContent(
        'Team "Active Owner Team" restored under active-admin@example.com.'
      )
    );
    await waitFor(() => expect(screen.getByText("No deleted teams found.")).toBeInTheDocument());
  });

  it("handles DeletedTeamsTable error retry and RestoreTeamModal admin load error and validation", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, {
      id: "sa1",
      email: "super@example.com",
      role: "SuperAdmin",
      adminId: null,
      mustChangePassword: false,
      isTeamLead: false,
      defaultRoute: "/super-admin"
    } satisfies UserDto);

    let failTrash = true;
    let failAdmins = true;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/trash`, () => {
        if (failTrash) {
          return HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 });
        }
        return HttpResponse.json([
          {
            id: "t-del-2",
            name: "Orphaned Ops",
            adminId: "a-old",
            adminEmail: "old-admin@example.com",
            adminIsActive: false,
            deletedById: "sa1",
            deletedByEmail: null,
            deletedAt: "2026-12-23T12:00:00Z",
            taskCount: 0
          }
        ]);
      }),
      http.get(`${API_URL}/api/super-admin/admins`, () => {
        if (failAdmins) {
          return HttpResponse.json({ status: 500, title: "Server error" }, { status: 500 });
        }
        return HttpResponse.json([
          { id: "a-old", email: "old-admin@example.com", isActive: false, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" },
          { id: "a-active", email: "active-admin@example.com", isActive: true, teamCount: 0, activeUserCount: 0, createdAt: "2026-01-01T00:00:00Z" }
        ]);
      })
    );

    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={["/trash"]}>
          <Routes>
            <Route path="/trash" element={<TrashPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>
    );

    fireEvent.click(await screen.findByRole("tab", { name: "Teams" }));
    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Could not load deleted teams."));

    failTrash = false;
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(screen.getByText("Orphaned Ops")).toBeInTheDocument());
    expect(screen.getByText("—")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Could not load active Admins."));

    failAdmins = false;
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    fireEvent.click(await screen.findByRole("button", { name: "Restore team" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Please select an active target Admin.");

    fireEvent.click(await screen.findByRole("combobox", { name: "Target Admin" }));
    expect(await screen.findByRole("option", { name: "active-admin@example.com" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "old-admin@example.com" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("option", { name: "active-admin@example.com" }));
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
  });

  it("hides Teams tab from Admin users", async () => {
    server.use(http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])));
    renderTrashPage(adminUser);
    await waitFor(() => expect(screen.getByText("No teams found.")).toBeInTheDocument());
    expect(screen.queryByRole("tab", { name: "Teams" })).not.toBeInTheDocument();
  });
});
