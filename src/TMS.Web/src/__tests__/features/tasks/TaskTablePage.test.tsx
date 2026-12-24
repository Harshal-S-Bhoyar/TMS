import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import { CURRENT_USER_QUERY_KEY } from "../../../features/auth/useCurrentUser";
import { TaskTablePage } from "../../../features/tasks/TaskTablePage";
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

function renderPage(user: UserDto, initialPath: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  queryClient.setQueryData(CURRENT_USER_QUERY_KEY, user);
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[initialPath]}>
        <Routes>
          <Route path="/teams/:teamId/tasks" element={<TaskTablePage />} />
          <Route path="/member" element={<TaskTablePage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  );
}

describe("TaskTablePage", () => {
  it("renders statusCounts, attribution string, and hides New Task / Edit for Member", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () =>
        HttpResponse.json([
          { userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" },
          { userId: "mem-1", email: "member@example.com", roleLabel: "Member" }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/tasks`, ({ request }) => {
        const assigneeId = new URL(request.url).searchParams.get("assigneeId");
        if (assigneeId === "mem-1") {
          return HttpResponse.json({
            items: [],
            totalCount: 0,
            page: 1,
            pageSize: 20,
            statusCounts: { toDo: 2, inProgress: 1, done: 3 }
          });
        }
        return HttpResponse.json({
          items: [
            {
              id: "task-1",
              teamId: "t1",
              title: "Verify billing",
              description: "Check invoices",
              status: "InProgress",
              priority: "High",
              assigneeId: "lead-1",
              assigneeEmail: "lead@example.com",
              createdById: "lead-1",
              createdByEmail: "lead@example.com",
              dueDate: "2026-12-31T00:00:00Z",
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-02T00:00:00Z",
              lastStatusChangedById: "lead-1",
              lastStatusChangedByEmail: "lead@example.com",
              lastStatusChangedFrom: "ToDo",
              lastStatusChangedAt: "2026-12-22T10:30:00Z",
              rowVersion: "AQAAAAAAAAA="
            }
          ],
          totalCount: 1,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 2, inProgress: 1, done: 3 }
        });
      })
    );

    renderPage(
      {
        id: "mem-1",
        email: "member@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/member"
      },
      "/teams/t1/tasks"
    );

    await waitFor(() => expect(screen.getByText("Verify billing")).toBeInTheDocument());
    expect(screen.getByText("To Do: 2")).toBeInTheDocument();
    expect(screen.getByText("In Progress: 1")).toBeInTheDocument();
    expect(screen.getByText("Done: 3")).toBeInTheDocument();
    expect(screen.getByText(/lead@example\.com changed To Do → In Progress at/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "+ New Task" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Edit" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Delete" })).not.toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "Status for Verify billing" })).toBeDisabled();

    fireEvent.click(screen.getByRole("button", { name: "My Tasks" }));
    await waitFor(() => expect(screen.getByText("No tasks match your filters.")).toBeInTheDocument());
  });

  it("shows empty state when user has no teams and shows error retry when /api/teams fails", async () => {
    let fail = true;
    server.use(
      http.get(`${API_URL}/api/teams`, () => {
        if (fail) {
          return HttpResponse.json({ status: 500, title: "Error" }, { status: 500 });
        }
        return HttpResponse.json([]);
      })
    );

    renderPage(
      {
        id: "mem-1",
        email: "member@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/member"
      },
      "/member"
    );

    await waitFor(() => expect(screen.getByText("Could not load your teams.")).toBeInTheDocument());
    fail = false;
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await waitFor(() =>
      expect(screen.getByText("You have not been assigned to any team yet.")).toBeInTheDocument()
    );
  });

  it("shows New Task and Edit for TeamLead and clears assigneeId when toggling My Tasks off", async () => {
    const requestedUrls: string[] = [];
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () =>
        HttpResponse.json([
          { userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" },
          { userId: "mem-1", email: "member@example.com", roleLabel: "Member" }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/tasks`, ({ request }) => {
        requestedUrls.push(request.url);
        return HttpResponse.json({
          items: [
            {
              id: "task-1",
              teamId: "t1",
              title: "Verify billing",
              description: null,
              status: "ToDo",
              priority: "High",
              assigneeId: "mem-1",
              assigneeEmail: "member@example.com",
              createdById: "lead-1",
              createdByEmail: "lead@example.com",
              dueDate: null,
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-01T00:00:00Z",
              lastStatusChangedById: null,
              lastStatusChangedByEmail: null,
              lastStatusChangedFrom: null,
              lastStatusChangedAt: null,
              rowVersion: "AQAAAAAAAAA="
            }
          ],
          totalCount: 1,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 1, inProgress: 0, done: 0 }
        });
      })
    );

    renderPage(
      {
        id: "lead-1",
        email: "lead@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: true,
        defaultRoute: "/team-lead"
      },
      "/teams/t1/tasks"
    );

    await waitFor(() => expect(screen.getByText("Verify billing")).toBeInTheDocument());
    expect(screen.getByRole("button", { name: "+ New Task" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Edit" })).toBeInTheDocument();

    fireEvent.click(screen.getByRole("combobox", { name: "Filter by assignee" }));
    fireEvent.click(await screen.findByRole("option", { name: "member@example.com (Member)" }));
    await waitFor(() =>
      expect(requestedUrls.some((url) => url.includes("assigneeId=mem-1"))).toBe(true)
    );

    fireEvent.click(screen.getByRole("button", { name: "My Tasks" }));
    await waitFor(() =>
      expect(requestedUrls.some((url) => url.includes("assigneeId=lead-1"))).toBe(true)
    );

    const beforeToggleOff = requestedUrls.length;
    fireEvent.click(screen.getByRole("button", { name: "My Tasks" }));
    await waitFor(() => expect(requestedUrls.length).toBeGreaterThan(beforeToggleOff));
    const latestUrl = requestedUrls[requestedUrls.length - 1];
    expect(latestUrl).not.toContain("assigneeId=");
  });

  it("renders inline 403 alert when /tasks returns 403", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t-denied/assignees`, () =>
        HttpResponse.json(
          { status: 403, title: "You are not a member of this team." },
          { status: 403 }
        )
      ),
      http.get(`${API_URL}/api/teams/t-denied/tasks`, () =>
        HttpResponse.json(
          { status: 403, title: "You are not a member of this team." },
          { status: 403 }
        )
      )
    );

    renderPage(
      {
        id: "mem-1",
        email: "member@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/member"
      },
      "/teams/t-denied/tasks"
    );

    await waitFor(() =>
      expect(screen.getByText("You are not a member of this team.")).toBeInTheDocument()
    );
  });

  it("supports search/status/priority filters, Clear filters, and pagination", async () => {
    const requestedUrls: string[] = [];
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () =>
        HttpResponse.json([{ userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" }])
      ),
      http.get(`${API_URL}/api/teams/t1/tasks`, ({ request }) => {
        requestedUrls.push(request.url);
        const url = new URL(request.url);
        const page = Number(url.searchParams.get("page") ?? "1");
        return HttpResponse.json({
          items: [
            {
              id: `task-${page}`,
              teamId: "t1",
              title: `Page ${page} Task`,
              description: null,
              status: "ToDo",
              priority: "High",
              assigneeId: "lead-1",
              assigneeEmail: "lead@example.com",
              createdById: "lead-1",
              createdByEmail: "lead@example.com",
              dueDate: null,
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-01T00:00:00Z",
              lastStatusChangedById: null,
              lastStatusChangedByEmail: null,
              lastStatusChangedFrom: null,
              lastStatusChangedAt: null,
              rowVersion: "AQAAAAAAAAA="
            }
          ],
          totalCount: 25,
          page,
          pageSize: 20,
          statusCounts: { toDo: 25, inProgress: 0, done: 0 }
        });
      })
    );

    renderPage(
      {
        id: "lead-1",
        email: "lead@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: true,
        defaultRoute: "/team-lead"
      },
      "/teams/t1/tasks"
    );

    await waitFor(() => expect(screen.getByText("Page 1 Task")).toBeInTheDocument());
    expect(screen.getByText("Page 1 of 2 (25 total)")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Next" }));
    await waitFor(() => expect(screen.getByText("Page 2 Task")).toBeInTheDocument());
    expect(screen.getByText("Page 2 of 2 (25 total)")).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Search tasks"), { target: { value: "Billing" } });
    await waitFor(() =>
      expect(requestedUrls.some((url) => url.includes("search=Billing") && url.includes("page=1"))).toBe(true)
    );

    fireEvent.click(screen.getByRole("combobox", { name: "Filter by status" }));
    fireEvent.click(await screen.findByRole("option", { name: "Done" }));
    await waitFor(() =>
      expect(requestedUrls.some((url) => url.includes("status=Done"))).toBe(true)
    );

    fireEvent.click(screen.getByRole("combobox", { name: "Filter by priority" }));
    fireEvent.click(await screen.findByRole("option", { name: "Low" }));
    await waitFor(() =>
      expect(requestedUrls.some((url) => url.includes("priority=Low"))).toBe(true)
    );

    const beforeClear = requestedUrls.length;
    fireEvent.click(screen.getByRole("button", { name: "Clear filters" }));
    await waitFor(() => expect(requestedUrls.length).toBeGreaterThan(beforeClear));
    const clearedUrl = requestedUrls[requestedUrls.length - 1];
    expect(clearedUrl).not.toContain("search=");
    expect(clearedUrl).not.toContain("status=");
    expect(clearedUrl).not.toContain("priority=");
  });

  it("renders inline 404 alert when /tasks returns 404", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t-missing/assignees`, () =>
        HttpResponse.json({ status: 404, title: "Team not found." }, { status: 404 })
      ),
      http.get(`${API_URL}/api/teams/t-missing/tasks`, () =>
        HttpResponse.json({ status: 404, title: "Team not found." }, { status: 404 })
      )
    );

    renderPage(
      {
        id: "mem-1",
        email: "member@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/member"
      },
      "/teams/t-missing/tasks"
    );

    await waitFor(() => expect(screen.getByText("Team not found.")).toBeInTheDocument());
  });

  it("surfaces StatusDropdown error in banner and allows dismissing it", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () =>
        HttpResponse.json([{ userId: "mem-1", email: "member@example.com", roleLabel: "Member" }])
      ),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [
            {
              id: "task-1",
              teamId: "t1",
              title: "Verify billing",
              description: null,
              status: "ToDo",
              priority: "High",
              assigneeId: "mem-1",
              assigneeEmail: "member@example.com",
              createdById: "lead-1",
              createdByEmail: "lead@example.com",
              dueDate: null,
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-01T00:00:00Z",
              lastStatusChangedById: null,
              lastStatusChangedByEmail: null,
              lastStatusChangedFrom: null,
              lastStatusChangedAt: null,
              rowVersion: "AQAAAAAAAAA="
            }
          ],
          totalCount: 1,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 1, inProgress: 0, done: 0 }
        })
      ),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, () =>
        HttpResponse.json(
          { status: 409, title: "Task was modified concurrently." },
          { status: 409 }
        )
      )
    );

    renderPage(
      {
        id: "mem-1",
        email: "member@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/member"
      },
      "/teams/t1/tasks"
    );

    await waitFor(() => expect(screen.getByText("Verify billing")).toBeInTheDocument());
    fireEvent.click(screen.getByRole("combobox", { name: "Status for Verify billing" }));
    fireEvent.click(await screen.findByRole("option", { name: "In Progress" }));

    expect(await screen.findByText("Task was modified concurrently.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Dismiss" }));
    expect(screen.queryByText("Task was modified concurrently.")).not.toBeInTheDocument();
  });

  it("shows teams permission error and assignees error alerts with Retry on team tasks route", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json({ status: 500, title: "Teams down" }, { status: 500 })
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () =>
        HttpResponse.json({ status: 500, title: "Assignees down" }, { status: 500 })
      ),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [],
          totalCount: 0,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 0, inProgress: 0, done: 0 }
        })
      )
    );

    renderPage(
      {
        id: "lead-1",
        email: "lead@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: true,
        defaultRoute: "/team-lead"
      },
      "/teams/t1/tasks"
    );

    expect(await screen.findByText("Could not load team details.")).toBeInTheDocument();
    expect(await screen.findByText("Could not load assignees.")).toBeInTheDocument();
  });

  it("hides My Tasks button for SuperAdmin while keeping New Task visible", async () => {
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [],
          totalCount: 0,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 0, inProgress: 0, done: 0 }
        })
      )
    );

    renderPage(
      {
        id: "sa-1",
        email: "super@example.com",
        role: "SuperAdmin",
        adminId: null,
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/super-admin"
      },
      "/teams/t1/tasks"
    );

    await waitFor(() => expect(screen.getByRole("button", { name: "+ New Task" })).toBeInTheDocument());
    expect(screen.queryByRole("button", { name: "My Tasks" })).not.toBeInTheDocument();
  });

  it("gates forFilter assignee calls for TeamLead with lazy modal fetch", async () => {
    const assigneeCalls: (string | null)[] = [];
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, ({ request }) => {
        assigneeCalls.push(new URL(request.url).searchParams.get("forFilter"));
        return HttpResponse.json([{ userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" }]);
      }),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [],
          totalCount: 0,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 0, inProgress: 0, done: 0 }
        })
      )
    );

    renderPage(
      {
        id: "lead-1",
        email: "lead@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: true,
        defaultRoute: "/team-lead"
      },
      "/teams/t1/tasks"
    );
    await waitFor(() => expect(assigneeCalls).toEqual(["true"]));
    fireEvent.click(screen.getByRole("button", { name: "+ New Task" }));
    await screen.findByRole("dialog");
    await waitFor(() => expect(assigneeCalls).toEqual(["true", null]));
  });

  it("gates forFilter assignee calls for Member to a single filter fetch", async () => {
    const assigneeCalls: (string | null)[] = [];
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, ({ request }) => {
        assigneeCalls.push(new URL(request.url).searchParams.get("forFilter"));
        return HttpResponse.json([{ userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" }]);
      }),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [],
          totalCount: 0,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 0, inProgress: 0, done: 0 }
        })
      )
    );

    renderPage(
      {
        id: "mem-1",
        email: "member@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/member"
      },
      "/teams/t1/tasks"
    );
    await waitFor(() => expect(assigneeCalls).toEqual(["true"]));
    await screen.findByText("No tasks match your filters.");
    expect(assigneeCalls).toEqual(["true"]);
  });

  it("gates forFilter assignee calls for Admin and SuperAdmin to one reused assign fetch", async () => {
    const assigneeCalls: (string | null)[] = [];
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, ({ request }) => {
        assigneeCalls.push(new URL(request.url).searchParams.get("forFilter"));
        return HttpResponse.json([{ userId: "a1", email: "admin@example.com", roleLabel: "Admin" }]);
      }),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [],
          totalCount: 0,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 0, inProgress: 0, done: 0 }
        })
      )
    );

    // Admin: open modal and confirm assignQuery is reused without a second request
    renderPage(
      {
        id: "a1",
        email: "admin@example.com",
        role: "Admin",
        adminId: null,
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/admin"
      },
      "/teams/t1/tasks"
    );
    await waitFor(() => expect(assigneeCalls).toEqual([null]));
    fireEvent.click(screen.getByRole("button", { name: "+ New Task" }));
    await screen.findByRole("dialog");
    expect(assigneeCalls).toEqual([null]);

    cleanup();
    assigneeCalls.length = 0;

    // SuperAdmin: open modal and confirm assignQuery is reused without a second request
    renderPage(
      {
        id: "sa-1",
        email: "super@example.com",
        role: "SuperAdmin",
        adminId: null,
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/super-admin"
      },
      "/teams/t1/tasks"
    );
    await waitFor(() => expect(assigneeCalls).toEqual([null]));
    fireEvent.click(screen.getByRole("button", { name: "+ New Task" }));
    await screen.findByRole("dialog");
    expect(assigneeCalls).toEqual([null]);
  });

  it("preserves owning Admin assigneeId when TeamLead edits title of an Admin-assigned task", async () => {
    let capturedBody: Record<string, unknown> | null = null;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, ({ request }) => {
        const forFilter = new URL(request.url).searchParams.get("forFilter");
        if (forFilter === "true") {
          return HttpResponse.json([
            { userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" },
            { userId: "mem-1", email: "member@example.com", roleLabel: "Member" },
            { userId: "a1", email: "admin@example.com", roleLabel: "Admin" }
          ]);
        }
        return HttpResponse.json([
          { userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" },
          { userId: "mem-1", email: "member@example.com", roleLabel: "Member" }
        ]);
      }),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [
            {
              id: "task-admin",
              teamId: "t1",
              title: "Admin Owned Task",
              description: "Original description",
              status: "ToDo",
              priority: "Medium",
              assigneeId: "a1",
              assigneeEmail: "admin@example.com",
              createdById: "a1",
              createdByEmail: "admin@example.com",
              dueDate: null,
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-02T00:00:00Z",
              lastStatusChangedById: null,
              lastStatusChangedByEmail: null,
              lastStatusChangedFrom: null,
              lastStatusChangedAt: null,
              rowVersion: "AQAAAAAAAAA="
            }
          ],
          totalCount: 1,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 1, inProgress: 0, done: 0 }
        })
      ),
      http.put(`${API_URL}/api/teams/t1/tasks/task-admin`, async ({ request }) => {
        capturedBody = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({
          id: "task-admin",
          teamId: "t1",
          title: capturedBody.title,
          description: capturedBody.description ?? null,
          status: "ToDo",
          priority: capturedBody.priority,
          assigneeId: capturedBody.assigneeId ?? null,
          assigneeEmail: "admin@example.com",
          createdById: "a1",
          createdByEmail: "admin@example.com",
          dueDate: null,
          createdAt: "2026-01-01T00:00:00Z",
          updatedAt: "2026-01-03T00:00:00Z",
          lastStatusChangedById: null,
          lastStatusChangedByEmail: null,
          lastStatusChangedFrom: null,
          lastStatusChangedAt: null,
          rowVersion: "AgAAAAAAAAA="
        });
      })
    );

    renderPage(
      {
        id: "lead-1",
        email: "lead@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: true,
        defaultRoute: "/team-lead"
      },
      "/teams/t1/tasks"
    );

    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    await screen.findByRole("dialog");
    await waitFor(() =>
      expect(screen.getByRole("combobox", { name: "Assignee" })).toHaveTextContent(
        "admin@example.com (Not in team)"
      )
    );

    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Admin Owned Task Updated" } });
    fireEvent.click(screen.getByRole("button", { name: "Save changes" }));

    await waitFor(() =>
      expect(capturedBody).toMatchObject({
        title: "Admin Owned Task Updated",
        assigneeId: "a1",
        rowVersion: "AQAAAAAAAAA="
      })
    );
  });

  it("opens TaskDetailModal on row click and Title button while keeping assignQuery lazy", async () => {
    const assigneeCalls: (string | null)[] = [];
    server.use(
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, ({ request }) => {
        assigneeCalls.push(new URL(request.url).searchParams.get("forFilter"));
        return HttpResponse.json([{ userId: "lead-1", email: "lead@example.com", roleLabel: "TeamLead" }]);
      }),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [
            {
              id: "task-99",
              teamId: "t1",
              title: "Inspect Me",
              description: "Full task details text",
              status: "ToDo",
              priority: "High",
              assigneeId: "lead-1",
              assigneeEmail: "lead@example.com",
              createdById: "a1",
              createdByEmail: "admin@example.com",
              dueDate: null,
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-02T00:00:00Z",
              lastStatusChangedById: null,
              lastStatusChangedByEmail: null,
              lastStatusChangedFrom: null,
              lastStatusChangedAt: null,
              rowVersion: "AQAAAAAAAAA="
            }
          ],
          totalCount: 1,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 1, inProgress: 0, done: 0 }
        })
      )
    );

    renderPage(
      {
        id: "lead-1",
        email: "lead@example.com",
        role: "Standard",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: true,
        defaultRoute: "/team-lead"
      },
      "/teams/t1/tasks"
    );

    const titleBtn = await screen.findByRole("button", { name: "Inspect Me" });
    await waitFor(() => expect(assigneeCalls).toEqual(["true"]));

    // Clicking the table row itself (not just the Title button) opens TaskDetailModal
    const row = titleBtn.closest("tr");
    expect(row).not.toBeNull();
    fireEvent.click(row!);
    const rowDialog = await screen.findByRole("dialog");
    expect(within(rowDialog).getByText("Full task details text")).toBeInTheDocument();
    expect(assigneeCalls).toEqual(["true"]);

    // Closing and clicking Edit directly opens TaskFormModal without passing through TaskDetailModal
    fireEvent.click(within(rowDialog).getByRole("button", { name: "Close" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    await waitFor(() => expect(assigneeCalls).toEqual(["true", null]));
    expect(screen.getByRole("button", { name: "Save changes" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());

    // Clicking the Title button also opens TaskDetailModal, and Edit Task switches atomically to TaskFormModal
    fireEvent.click(titleBtn);
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText("Full task details text")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Edit Task" }));
    expect(await screen.findByRole("button", { name: "Save changes" })).toBeInTheDocument();
  });

  it("disables Delete on Done tasks and confirms soft-delete via ConfirmDialog", async () => {
    let deleted = false;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [
            ...(deleted
              ? []
              : [
                  {
                    id: "task-open",
                    teamId: "t1",
                    title: "Open Task",
                    description: null,
                    status: "ToDo",
                    priority: "Medium",
                    assigneeId: null,
                    assigneeEmail: null,
                    createdById: "a1",
                    createdByEmail: "admin@example.com",
                    dueDate: null,
                    createdAt: "2026-01-01T00:00:00Z",
                    updatedAt: "2026-01-02T00:00:00Z",
                    lastStatusChangedById: null,
                    lastStatusChangedByEmail: null,
                    lastStatusChangedFrom: null,
                    lastStatusChangedAt: null,
                    rowVersion: "AQAAAAAAAAA="
                  }
                ]),
            {
              id: "task-done",
              teamId: "t1",
              title: "Finished Task",
              description: null,
              status: "Done",
              priority: "Low",
              assigneeId: null,
              assigneeEmail: null,
              createdById: "a1",
              createdByEmail: "admin@example.com",
              dueDate: null,
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-02T00:00:00Z",
              lastStatusChangedById: null,
              lastStatusChangedByEmail: null,
              lastStatusChangedFrom: null,
              lastStatusChangedAt: null,
              rowVersion: "AgAAAAAAAAA="
            }
          ],
          totalCount: deleted ? 1 : 2,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: deleted ? 0 : 1, inProgress: 0, done: 1 }
        })
      ),
      http.delete(`${API_URL}/api/teams/t1/tasks/task-open`, () => {
        deleted = true;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderPage(
      {
        id: "a1",
        email: "admin@example.com",
        role: "Admin",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/admin"
      },
      "/teams/t1/tasks"
    );

    await waitFor(() => expect(screen.getByText("Open Task")).toBeInTheDocument());
    const deleteButtons = screen.getAllByRole("button", { name: "Delete" });
    expect(deleteButtons[0]).not.toBeDisabled();
    expect(deleteButtons[1]).toBeDisabled();
    expect(deleteButtons[1].parentElement).toHaveAttribute(
      "title",
      "Completed tasks cannot be deleted."
    );

    fireEvent.click(deleteButtons[0]);
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(/Move "Open Task" to Trash/)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete" }));

    await waitFor(() => expect(screen.queryByText("Open Task")).not.toBeInTheDocument());
  });

  it("shows DELETE error inline inside ConfirmDialog, clears on Cancel, and supports delete from TaskDetailModal", async () => {
    let failDelete = true;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams`, () =>
        HttpResponse.json([
          {
            id: "t1",
            name: "Core Team",
            adminId: "a1",
            adminEmail: "admin@example.com",
            leadUserId: "lead-1",
            leadEmail: "lead@example.com",
            memberCount: 2,
            createdAt: "2026-01-01T00:00:00Z"
          }
        ])
      ),
      http.get(`${API_URL}/api/teams/t1/assignees`, () => HttpResponse.json([])),
      http.get(`${API_URL}/api/teams/t1/tasks`, () =>
        HttpResponse.json({
          items: [
            {
              id: "task-open",
              teamId: "t1",
              title: "Open Task",
              description: "Details text",
              status: "ToDo",
              priority: "Medium",
              assigneeId: null,
              assigneeEmail: null,
              createdById: "a1",
              createdByEmail: "admin@example.com",
              dueDate: null,
              createdAt: "2026-01-01T00:00:00Z",
              updatedAt: "2026-01-02T00:00:00Z",
              lastStatusChangedById: null,
              lastStatusChangedByEmail: null,
              lastStatusChangedFrom: null,
              lastStatusChangedAt: null,
              rowVersion: "AQAAAAAAAAA="
            }
          ],
          totalCount: 1,
          page: 1,
          pageSize: 20,
          statusCounts: { toDo: 1, inProgress: 0, done: 0 }
        })
      ),
      http.delete(`${API_URL}/api/teams/t1/tasks/task-open`, () => {
        if (failDelete) {
          return HttpResponse.json(
            { status: 409, title: "Completed tasks cannot be deleted." },
            { status: 409 }
          );
        }
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderPage(
      {
        id: "a1",
        email: "admin@example.com",
        role: "Admin",
        adminId: "a1",
        mustChangePassword: false,
        isTeamLead: false,
        defaultRoute: "/admin"
      },
      "/teams/t1/tasks"
    );

    await waitFor(() => expect(screen.getByText("Open Task")).toBeInTheDocument());

    // Open TaskDetailModal and trigger Delete Task -> closes detail modal and opens ConfirmDialog
    fireEvent.click(screen.getByRole("button", { name: "Open Task" }));
    const detailDialog = await screen.findByRole("dialog");
    fireEvent.click(within(detailDialog).getByRole("button", { name: "Delete Task" }));

    const confirmDialog = await screen.findByRole("dialog");
    expect(within(confirmDialog).getByText(/Move "Open Task" to Trash/)).toBeInTheDocument();

    // Error keeps ConfirmDialog open with inline role=alert
    fireEvent.click(within(confirmDialog).getByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(within(confirmDialog).getByRole("alert")).toHaveTextContent(
        "Completed tasks cannot be deleted."
      )
    );

    // Cancel clears error and closes ConfirmDialog
    fireEvent.click(within(confirmDialog).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());

    // Reopen ConfirmDialog -> error is cleared and retry succeeds
    failDelete = false;
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    const retryDialog = await screen.findByRole("dialog");
    expect(within(retryDialog).queryByRole("alert")).not.toBeInTheDocument();
    fireEvent.click(within(retryDialog).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
  });
});
