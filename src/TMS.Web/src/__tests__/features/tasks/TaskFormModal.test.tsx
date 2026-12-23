import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { TaskFormModal } from "../../../features/tasks/TaskFormModal";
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

const ASSIGNEES = [
  { userId: "u1", email: "lead@example.com", roleLabel: "TeamLead" },
  { userId: "u2", email: "member@example.com", roleLabel: "Member" }
];

describe("TaskFormModal", () => {
  it("omits Status dropdown, defaults Priority to Medium, validates title, and posts null for Unassigned", async () => {
    let sentBody: Record<string, unknown> | null = null;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/teams/t1/tasks`, async ({ request }) => {
        sentBody = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json(
          {
            id: "task-1",
            teamId: "t1",
            title: "New Task",
            description: null,
            status: "ToDo",
            priority: "Medium",
            assigneeId: null,
            assigneeEmail: null,
            createdById: "u1",
            createdByEmail: "lead@example.com",
            dueDate: null,
            createdAt: "2026-01-01T00:00:00Z",
            updatedAt: "2026-01-01T00:00:00Z",
            lastStatusChangedById: null,
            lastStatusChangedByEmail: null,
            lastStatusChangedFrom: null,
            lastStatusChangedAt: null,
            rowVersion: "AQAAAAAAAAA="
          },
          { status: 201 }
        );
      })
    );

    const onOpenChange = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={onOpenChange}
          teamId="t1"
          task={null}
          assignees={ASSIGNEES}
        />
      </QueryClientProvider>
    );

    expect(screen.queryByLabelText("Status")).not.toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "Priority" })).toHaveTextContent("Medium");

    fireEvent.click(screen.getByRole("button", { name: "Create task" }));
    expect(await screen.findByText("Title is required.")).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "New Task" } });
    fireEvent.change(screen.getByLabelText("Due Date"), { target: { value: "2026-12-31" } });
    fireEvent.click(screen.getByRole("button", { name: "Create task" }));

    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(sentBody).toMatchObject({
      title: "New Task",
      priority: "Medium",
      assigneeId: null,
      dueDate: "2026-12-31T00:00:00Z"
    });
  });

  it("surfaces 409 conflict ApiError during edit", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.put(`${API_URL}/api/teams/t1/tasks/task-1`, () =>
        HttpResponse.json(
          { status: 409, title: "The record was modified by another request. Reload and retry." },
          { status: 409 }
        )
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={{
            id: "task-1",
            teamId: "t1",
            title: "Existing",
            description: null,
            status: "InProgress",
            priority: "High",
            assigneeId: "u2",
            assigneeEmail: "member@example.com",
            createdById: "u1",
            createdByEmail: "lead@example.com",
            dueDate: null,
            createdAt: "2026-01-01T00:00:00Z",
            updatedAt: "2026-01-01T00:00:00Z",
            lastStatusChangedById: null,
            lastStatusChangedByEmail: null,
            lastStatusChangedFrom: null,
            lastStatusChangedAt: null,
            rowVersion: "AQAAAAAAAAA="
          }}
          assignees={ASSIGNEES}
        />
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("button", { name: "Save changes" }));
    expect(
      await screen.findByText("The record was modified by another request. Reload and retry.")
    ).toBeInTheDocument();
  });

  it("surfaces 422 error when reassigning to an invalid assignee and allows clearing to Unassigned", async () => {
    let return422 = true;
    let sentAssigneeId: string | null | undefined = "sentinel";
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.put(`${API_URL}/api/teams/t1/tasks/task-1`, async ({ request }) => {
        const body = (await request.json()) as { assigneeId: string | null };
        sentAssigneeId = body.assigneeId;
        if (return422) {
          return HttpResponse.json(
            { status: 422, title: "Selected assignee is not eligible for this team." },
            { status: 422 }
          );
        }
        return HttpResponse.json({
          id: "task-1",
          teamId: "t1",
          title: "Existing",
          description: null,
          status: "ToDo",
          priority: "High",
          assigneeId: null,
          assigneeEmail: null,
          createdById: "u1",
          createdByEmail: "lead@example.com",
          dueDate: null,
          createdAt: "2026-01-01T00:00:00Z",
          updatedAt: "2026-01-01T00:00:00Z",
          lastStatusChangedById: null,
          lastStatusChangedByEmail: null,
          lastStatusChangedFrom: null,
          lastStatusChangedAt: null,
          rowVersion: "AgAAAAAAAAA="
        });
      })
    );

    const onOpenChange = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={onOpenChange}
          teamId="t1"
          task={{
            id: "task-1",
            teamId: "t1",
            title: "Existing",
            description: null,
            status: "ToDo",
            priority: "High",
            assigneeId: "u2",
            assigneeEmail: "member@example.com",
            createdById: "u1",
            createdByEmail: "lead@example.com",
            dueDate: null,
            createdAt: "2026-01-01T00:00:00Z",
            updatedAt: "2026-01-01T00:00:00Z",
            lastStatusChangedById: null,
            lastStatusChangedByEmail: null,
            lastStatusChangedFrom: null,
            lastStatusChangedAt: null,
            rowVersion: "AQAAAAAAAAA="
          }}
          assignees={ASSIGNEES}
        />
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("button", { name: "Save changes" }));
    expect(
      await screen.findByText("Selected assignee is not eligible for this team.")
    ).toBeInTheDocument();

    return422 = false;
    fireEvent.click(screen.getByRole("combobox", { name: "Assignee" }));
    fireEvent.click(await screen.findByRole("option", { name: "Unassigned" }));
    fireEvent.click(screen.getByRole("button", { name: "Save changes" }));

    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(sentAssigneeId).toBeNull();
  });

  it("pins draftRowVersion on 409 refresh, requires Load latest, and shows missing-task notice", async () => {
    const sentPayloads: Array<{ title: string; rowVersion: string }> = [];
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.put(`${API_URL}/api/teams/t1/tasks/task-1`, async ({ request }) => {
        const body = (await request.json()) as { title: string; rowVersion: string };
        sentPayloads.push(body);
        if (body.title === "Bad Title") {
          return HttpResponse.json(
            { status: 400, title: "Validation failed.", detail: "Title cannot be empty." },
            { status: 400 }
          );
        }
        if (body.rowVersion === "AQAAAAAAAAA=") {
          return HttpResponse.json(
            { status: 409, title: "Conflict occurred." },
            { status: 409 }
          );
        }
        return HttpResponse.json({
          id: "task-1",
          teamId: "t1",
          title: body.title,
          description: null,
          status: "ToDo",
          priority: "High",
          assigneeId: "u2",
          assigneeEmail: "member@example.com",
          createdById: "u1",
          createdByEmail: "lead@example.com",
          dueDate: null,
          createdAt: "2026-01-01T00:00:00Z",
          updatedAt: "2026-01-01T00:00:00Z",
          lastStatusChangedById: null,
          lastStatusChangedByEmail: null,
          lastStatusChangedFrom: null,
          lastStatusChangedAt: null,
          rowVersion: "AwAAAAAAAAA="
        });
      })
    );

    const baseTask = {
      id: "task-1",
      teamId: "t1",
      title: "Original",
      description: null,
      status: "ToDo" as const,
      priority: "High" as const,
      assigneeId: "u2",
      assigneeEmail: "member@example.com",
      createdById: "u1",
      createdByEmail: "lead@example.com",
      dueDate: null,
      createdAt: "2026-01-01T00:00:00Z",
      updatedAt: "2026-01-01T00:00:00Z",
      lastStatusChangedById: null,
      lastStatusChangedByEmail: null,
      lastStatusChangedFrom: null,
      lastStatusChangedAt: null,
      rowVersion: "AQAAAAAAAAA="
    };

    const onOpenChange = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={onOpenChange}
          teamId="t1"
          task={baseTask}
          assignees={ASSIGNEES}
        />
      </QueryClientProvider>
    );

    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Bad Title" } });
    fireEvent.click(screen.getByRole("button", { name: "Save changes" }));
    expect(await screen.findByText("Title cannot be empty.")).toBeInTheDocument();
    expect(sentPayloads[0].rowVersion).toBe("AQAAAAAAAAA=");

    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "My Draft" } });
    fireEvent.click(screen.getByRole("button", { name: "Save changes" }));
    expect(await screen.findByText("Conflict occurred.")).toBeInTheDocument();

    // Simulate refetched task returning a newer version from another user
    rerender(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={onOpenChange}
          teamId="t1"
          task={{ ...baseTask, title: "Server Updated", rowVersion: "AgAAAAAAAAA=" }}
          assignees={ASSIGNEES}
        />
      </QueryClientProvider>
    );

    // Draft stays visible while Save is blocked until user explicitly loads latest
    expect(screen.getByLabelText("Title")).toHaveValue("My Draft");
    expect(screen.getByText(/This task was updated on the server/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save changes" })).toBeDisabled();

    fireEvent.click(screen.getByRole("button", { name: "Load latest" }));
    expect(screen.getByLabelText("Title")).toHaveValue("Server Updated");
    expect(screen.getByRole("button", { name: "Save changes" })).not.toBeDisabled();

    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Merged Title" } });
    fireEvent.click(screen.getByRole("button", { name: "Save changes" }));
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(sentPayloads[2]).toMatchObject({ title: "Merged Title", rowVersion: "AgAAAAAAAAA=" });

    rerender(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={onOpenChange}
          teamId="t1"
          task={baseTask}
          assignees={ASSIGNEES}
          taskMissingFromList={true}
        />
      </QueryClientProvider>
    );
    expect(screen.getByText(/no longer in the current list/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save changes" })).toBeDisabled();
  });

  it("hides (Not in team) label until assignees have loaded and surfaces assignee errors", () => {
    const onRetryAssignees = vi.fn();
    const taskWithMissingAssignee = {
      id: "task-2",
      teamId: "t1",
      title: "Historical",
      description: null,
      status: "Done" as const,
      priority: "Low" as const,
      assigneeId: "u-removed",
      assigneeEmail: "removed@example.com",
      createdById: "u1",
      createdByEmail: "lead@example.com",
      dueDate: null,
      createdAt: "2026-01-01T00:00:00Z",
      updatedAt: "2026-01-01T00:00:00Z",
      lastStatusChangedById: null,
      lastStatusChangedByEmail: null,
      lastStatusChangedFrom: null,
      lastStatusChangedAt: null,
      rowVersion: "AQAAAAAAAAA="
    };

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={taskWithMissingAssignee}
          assignees={[]}
          assigneesLoading={true}
          assigneesLoaded={false}
        />
      </QueryClientProvider>
    );

    expect(screen.getByRole("combobox", { name: "Assignee" })).toBeDisabled();
    expect(screen.getByRole("combobox", { name: "Assignee" })).toHaveTextContent(
      "removed@example.com"
    );
    expect(screen.queryByText(/Not in team/)).not.toBeInTheDocument();

    rerender(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={taskWithMissingAssignee}
          assignees={[]}
          assigneesError={true}
          assigneesLoaded={false}
          onRetryAssignees={onRetryAssignees}
        />
      </QueryClientProvider>
    );

    expect(screen.getByText("Could not load assignees.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    expect(onRetryAssignees).toHaveBeenCalledTimes(1);

    rerender(
      <QueryClientProvider client={queryClient}>
        <TaskFormModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={taskWithMissingAssignee}
          assignees={ASSIGNEES}
          assigneesLoaded={true}
        />
      </QueryClientProvider>
    );

    expect(screen.getByRole("combobox", { name: "Assignee" })).toHaveTextContent(
      "removed@example.com (Not in team)"
    );
  });
});
