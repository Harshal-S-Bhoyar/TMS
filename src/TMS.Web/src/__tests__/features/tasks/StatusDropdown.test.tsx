import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { StatusDropdown } from "../../../features/tasks/StatusDropdown";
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

function makeTask(assigneeId: string | null): TaskDto {
  return {
    id: "task-1",
    teamId: "t1",
    title: "Write docs",
    description: null,
    status: "ToDo",
    priority: "Medium",
    assigneeId,
    assigneeEmail: assigneeId ? "me@example.com" : null,
    createdById: "a1",
    createdByEmail: "a1@example.com",
    dueDate: null,
    createdAt: "2026-01-01T00:00:00Z",
    updatedAt: "2026-01-01T00:00:00Z",
    lastStatusChangedById: null,
    lastStatusChangedByEmail: null,
    lastStatusChangedFrom: null,
    lastStatusChangedAt: null,
    rowVersion: "AQAAAAAAAAA="
  };
}

describe("StatusDropdown", () => {
  it("disables dropdown when caller is not the assignee", () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask("other-user")}
          currentUserId="me"
          onError={vi.fn()}
        />
      </QueryClientProvider>
    );

    expect(screen.getByRole("combobox", { name: "Status for Write docs" })).toBeDisabled();
  });

  it("shows UI labels and reports 409/403 messages via onError", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, () =>
        HttpResponse.json(
          { status: 409, title: "The record was modified by another request. Reload and retry." },
          { status: 409 }
        )
      )
    );

    const onError = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask("me")}
          currentUserId="me"
          onError={onError}
        />
      </QueryClientProvider>
    );

    const trigger = screen.getByRole("combobox", { name: "Status for Write docs" });
    expect(trigger).not.toBeDisabled();
    fireEvent.click(trigger);
    expect(await screen.findByRole("option", { name: "To Do" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "In Progress" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Done" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("option", { name: "In Progress" }));

    await waitFor(() =>
      expect(onError).toHaveBeenCalledWith(
        "The record was modified by another request. Reload and retry."
      )
    );
  });

  it("reports 403 message via onError callback", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, () =>
        HttpResponse.json(
          { status: 403, title: "Only the task assignee can update task status." },
          { status: 403 }
        )
      )
    );

    const onError = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask("me")}
          currentUserId="me"
          onError={onError}
        />
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("combobox", { name: "Status for Write docs" }));
    fireEvent.click(await screen.findByRole("option", { name: "Done" }));

    await waitFor(() =>
      expect(onError).toHaveBeenCalledWith("Only the task assignee can update task status.")
    );
  });

  it("disables dropdown when task is unassigned", () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask(null)}
          currentUserId="me"
          onError={vi.fn()}
        />
      </QueryClientProvider>
    );

    expect(screen.getByRole("combobox", { name: "Status for Write docs" })).toBeDisabled();
  });

  it("disables dropdown while PATCH request is pending", async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => {
      release = resolve;
    });
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, async () => {
        await gate;
        return HttpResponse.json({ ...makeTask("me"), status: "InProgress", rowVersion: "AgAAAAAAAAA=" });
      })
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask("me")}
          currentUserId="me"
          onError={vi.fn()}
        />
      </QueryClientProvider>
    );

    const trigger = screen.getByRole("combobox", { name: "Status for Write docs" });
    fireEvent.click(trigger);
    fireEvent.click(await screen.findByRole("option", { name: "In Progress" }));

    await waitFor(() => expect(trigger).toBeDisabled());
    release();
    await waitFor(() => expect(trigger).not.toBeDisabled());
  });

  it("does not send PATCH when selecting the current status", async () => {
    let patchCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, () => {
        patchCalls += 1;
        return HttpResponse.json(makeTask("me"));
      })
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask("me")}
          currentUserId="me"
          onError={vi.fn()}
        />
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("combobox", { name: "Status for Write docs" }));
    fireEvent.click(await screen.findByRole("option", { name: "To Do" }));
    await new Promise((resolve) => setTimeout(resolve, 25));
    expect(patchCalls).toBe(0);
  });

  it("invokes onSuccess with updated task and respects disabled prop", async () => {
    const updatedTask = { ...makeTask("me"), status: "Done" as const, rowVersion: "AgAAAAAAAAA=" };
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, () => HttpResponse.json(updatedTask))
    );

    const onSuccess = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask("me")}
          currentUserId="me"
          onError={vi.fn()}
          onSuccess={onSuccess}
        />
      </QueryClientProvider>
    );

    fireEvent.click(screen.getByRole("combobox", { name: "Status for Write docs" }));
    fireEvent.click(await screen.findByRole("option", { name: "Done" }));
    await waitFor(() => expect(onSuccess).toHaveBeenCalledWith(updatedTask));

    rerender(
      <QueryClientProvider client={queryClient}>
        <StatusDropdown
          teamId="t1"
          task={makeTask("me")}
          currentUserId="me"
          disabled={true}
          onError={vi.fn()}
        />
      </QueryClientProvider>
    );
    expect(screen.getByRole("combobox", { name: "Status for Write docs" })).toBeDisabled();
  });
});
