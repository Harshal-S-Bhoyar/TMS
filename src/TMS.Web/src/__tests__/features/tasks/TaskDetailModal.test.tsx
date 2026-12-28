import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { TaskDetailModal } from "../../../features/tasks/TaskDetailModal";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";
import type { TaskDto } from "../../../types/api";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

function makeTask(overrides: Partial<TaskDto> = {}): TaskDto {
  return {
    id: "task-1",
    teamId: "t1",
    title: "Long Task Title",
    description: "Line 1\nLine 2 full description",
    status: "InProgress",
    priority: "High",
    assigneeId: "u1",
    assigneeEmail: "assignee@example.com",
    createdById: "a1",
    createdByEmail: "creator@example.com",
    dueDate: "2026-06-15T00:00:00Z",
    createdAt: "2026-01-01T10:00:00Z",
    updatedAt: "2026-01-02T12:30:00Z",
    lastStatusChangedById: "u1",
    lastStatusChangedByEmail: "assignee@example.com",
    lastStatusChangedFrom: "ToDo",
    lastStatusChangedAt: "2026-01-02T12:30:00Z",
    rowVersion: "AQAAAAAAAAA=",
    ...overrides
  };
}

describe("TaskDetailModal", () => {
  it("renders all user-facing TaskDto fields and scrollable description", () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask()}
          currentUserId="other"
          canManageTasks={false}
          taskMissingFromList={false}
          onEdit={vi.fn()}
          onDelete={vi.fn()}
        />
      </QueryClientProvider>
    );

    expect(screen.getByRole("heading", { name: "Long Task Title" })).toBeInTheDocument();
    expect(screen.getByText(/Line 1/)).toHaveClass("whitespace-pre-wrap");
    expect(screen.getByText("In Progress")).toBeInTheDocument();
    expect(screen.getByText("High")).toBeInTheDocument();
    expect(screen.getByText("assignee@example.com")).toBeInTheDocument();
    expect(screen.getByText("creator@example.com")).toBeInTheDocument();
    expect(screen.getByText(/assignee@example.com changed To Do → In Progress/)).toBeInTheDocument();
    expect(screen.queryByRole("combobox")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Edit Task" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Delete Task" })).not.toBeInTheDocument();
  });

  it("shows editable StatusDropdown for assignee, surfaces dialog-local error, and resets error on task change", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, () =>
        HttpResponse.json({ status: 409, title: "Stale row conflict." }, { status: 409 })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask()}
          currentUserId="u1"
          canManageTasks={true}
          taskMissingFromList={false}
          onEdit={vi.fn()}
        />
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("combobox", { name: "Status for Long Task Title" }));
    fireEvent.click(await screen.findByRole("option", { name: "Done" }));

    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Stale row conflict."));

    rerender(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask({ id: "task-2", title: "Second Task" })}
          currentUserId="u1"
          canManageTasks={true}
          taskMissingFromList={false}
          onEdit={vi.fn()}
        />
      </QueryClientProvider>
    );

    await waitFor(() => expect(screen.queryByText("Stale row conflict.")).not.toBeInTheDocument());
  });

  it("warns and disables StatusDropdown and Edit Task when taskMissingFromList is true", () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask()}
          currentUserId="u1"
          canManageTasks={true}
          taskMissingFromList={true}
          onEdit={vi.fn()}
          onDelete={vi.fn()}
        />
      </QueryClientProvider>
    );

    expect(screen.getByRole("alert")).toHaveTextContent(/no longer visible/i);
    expect(screen.getByRole("combobox", { name: "Status for Long Task Title" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Edit Task" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Delete Task" })).toBeDisabled();
  });

  it("calls onEdit for managers when task is present and updates live when prop changes", () => {
    const onEdit = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask()}
          currentUserId="u1"
          canManageTasks={true}
          taskMissingFromList={false}
          onEdit={onEdit}
        />
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("button", { name: "Edit Task" }));
    expect(onEdit).toHaveBeenCalledTimes(1);

    rerender(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask({ title: "Live Renamed Task" })}
          currentUserId="u1"
          canManageTasks={true}
          taskMissingFromList={false}
          onEdit={onEdit}
        />
      </QueryClientProvider>
    );

    expect(screen.getByRole("heading", { name: "Live Renamed Task" })).toBeInTheDocument();
  });

  it("shows Delete Task when canManageTasks and disables it on Done tasks", () => {
    const onDelete = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask({ status: "InProgress" })}
          currentUserId="u1"
          canManageTasks={true}
          taskMissingFromList={false}
          onEdit={vi.fn()}
          onDelete={onDelete}
        />
      </QueryClientProvider>
    );

    const activeDeleteBtn = screen.getByRole("button", { name: "Delete Task" });
    expect(activeDeleteBtn).not.toBeDisabled();
    fireEvent.click(activeDeleteBtn);
    expect(onDelete).toHaveBeenCalledTimes(1);

    rerender(
      <QueryClientProvider client={queryClient}>
        <TaskDetailModal
          open={true}
          onOpenChange={vi.fn()}
          teamId="t1"
          task={makeTask({ status: "Done" })}
          currentUserId="u1"
          canManageTasks={true}
          taskMissingFromList={false}
          onEdit={vi.fn()}
          onDelete={onDelete}
        />
      </QueryClientProvider>
    );

    const doneDeleteBtn = screen.getByRole("button", { name: "Delete Task" });
    expect(doneDeleteBtn).toBeDisabled();
    expect(doneDeleteBtn.parentElement).toHaveAttribute("title", "Completed tasks cannot be deleted.");
  });
});
