import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, renderHook, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { createElement, type ReactNode } from "react";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import {
  useTeamAssignees,
  useTeamTasks,
  useUpdateTask,
  useUpdateTaskStatus
} from "../../../features/tasks/useTeamTasks";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";
import type { PagedTasksDto } from "../../../types/api";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

function makeWrapper(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return createElement(QueryClientProvider, { client: queryClient }, children);
  };
}

function makePaged(title: string): PagedTasksDto {
  return {
    items: [
      {
        id: "task-1",
        teamId: "t1",
        title,
        description: null,
        status: "ToDo",
        priority: "Medium",
        assigneeId: "u1",
        assigneeEmail: "u1@example.com",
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
      }
    ],
    totalCount: 1,
    page: 1,
    pageSize: 20,
    statusCounts: { toDo: 1, inProgress: 0, done: 0 }
  };
}

describe("useTeamTasks hooks", () => {
  it("disables task and assignee queries when teamId is missing", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const tasksHook = renderHook(() => useTeamTasks(undefined, { page: 1 }), {
      wrapper: makeWrapper(queryClient)
    });
    const assigneesHook = renderHook(() => useTeamAssignees(undefined), {
      wrapper: makeWrapper(queryClient)
    });

    expect(tasksHook.result.current.fetchStatus).toBe("idle");
    expect(assigneesHook.result.current.fetchStatus).toBe("idle");
  });

  it("scopes placeholderData strictly to the same teamId", async () => {
    server.use(
      http.get(`${API_URL}/api/teams/t1/tasks`, ({ request }) => {
        const page = new URL(request.url).searchParams.get("page");
        return HttpResponse.json(makePaged(page === "2" ? "Team1 Page2" : "Team1 Page1"));
      }),
      http.get(`${API_URL}/api/teams/t2/tasks`, async () => {
        await new Promise((resolve) => setTimeout(resolve, 60));
        return HttpResponse.json(makePaged("Team2 Page1"));
      })
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { result, rerender } = renderHook(
      ({ teamId, page }: { teamId: string; page: number }) => useTeamTasks(teamId, { page }),
      {
        wrapper: makeWrapper(queryClient),
        initialProps: { teamId: "t1", page: 1 }
      }
    );

    await waitFor(() => expect(result.current.data?.items[0].title).toBe("Team1 Page1"));

    rerender({ teamId: "t1", page: 2 });
    expect(result.current.data?.items[0].title).toBe("Team1 Page1");
    await waitFor(() => expect(result.current.data?.items[0].title).toBe("Team1 Page2"));

    rerender({ teamId: "t2", page: 1 });
    expect(result.current.data).toBeUndefined();
    await waitFor(() => expect(result.current.data?.items[0].title).toBe("Team2 Page1"));
  });

  it("invalidates team-tasks cache when PATCH /status returns 409", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, () =>
        HttpResponse.json({ status: 409, title: "Conflict" }, { status: 409 })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const invalidateSpy = vi.spyOn(queryClient, "invalidateQueries");
    const { result } = renderHook(() => useUpdateTaskStatus("t1"), {
      wrapper: makeWrapper(queryClient)
    });

    await act(async () => {
      await expect(
        result.current.mutateAsync({
          taskId: "task-1",
          payload: { status: "Done", rowVersion: "AQAAAAAAAAA=" }
        })
      ).rejects.toMatchObject({ status: 409 });
    });

    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-tasks", "t1"] });
  });

  it("loads assignees and invalidates team-tasks when PUT returns 409", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.get(`${API_URL}/api/teams/t1/assignees`, () =>
        HttpResponse.json([{ userId: "u1", email: "u1@example.com", roleLabel: "TeamLead" }])
      ),
      http.put(`${API_URL}/api/teams/t1/tasks/task-1`, () =>
        HttpResponse.json({ status: 409, title: "Conflict" }, { status: 409 })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const invalidateSpy = vi.spyOn(queryClient, "invalidateQueries");
    const assigneesHook = renderHook(() => useTeamAssignees("t1"), {
      wrapper: makeWrapper(queryClient)
    });
    await waitFor(() => expect(assigneesHook.result.current.data?.[0].email).toBe("u1@example.com"));

    const updateHook = renderHook(() => useUpdateTask("t1"), {
      wrapper: makeWrapper(queryClient)
    });
    await act(async () => {
      await expect(
        updateHook.result.current.mutateAsync({
          taskId: "task-1",
          payload: { title: "X", priority: "Low", rowVersion: "AQAAAAAAAAA=" }
        })
      ).rejects.toMatchObject({ status: 409 });
    });

    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-tasks", "t1"] });
  });

  it("invalidates team-tasks, teams, and team-assignees when mutation returns 404", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.put(`${API_URL}/api/teams/t1/tasks/task-1`, () =>
        HttpResponse.json({ status: 404, title: "Not found" }, { status: 404 })
      )
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const invalidateSpy = vi.spyOn(queryClient, "invalidateQueries");
    const updateHook = renderHook(() => useUpdateTask("t1"), {
      wrapper: makeWrapper(queryClient)
    });

    await act(async () => {
      await expect(
        updateHook.result.current.mutateAsync({
          taskId: "task-1",
          payload: { title: "X", priority: "Low", rowVersion: "AQAAAAAAAAA=" }
        })
      ).rejects.toMatchObject({ status: 404 });
    });

    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-tasks", "t1"] });
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["teams"] });
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-assignees", "t1"] });
  });

  it("appends forFilter=true only when requested and respects enabled flag", async () => {
    const requestedParams: (string | null)[] = [];
    server.use(
      http.get(`${API_URL}/api/teams/t1/assignees`, ({ request }) => {
        requestedParams.push(new URL(request.url).searchParams.get("forFilter"));
        return HttpResponse.json([{ userId: "u1", email: "u1@example.com", roleLabel: "Member" }]);
      })
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const disabledHook = renderHook(() => useTeamAssignees("t1", false, false), {
      wrapper: makeWrapper(queryClient)
    });
    expect(disabledHook.result.current.fetchStatus).toBe("idle");
    expect(requestedParams).toHaveLength(0);

    const assignHook = renderHook(() => useTeamAssignees("t1", false, true), {
      wrapper: makeWrapper(queryClient)
    });
    await waitFor(() => expect(assignHook.result.current.isSuccess).toBe(true));

    const filterHook = renderHook(() => useTeamAssignees("t1", true, true), {
      wrapper: makeWrapper(queryClient)
    });
    await waitFor(() => expect(filterHook.result.current.isSuccess).toBe(true));

    expect(requestedParams).toEqual([null, "true"]);

    await act(async () => {
      await queryClient.invalidateQueries({ queryKey: ["team-assignees", "t1"] });
    });
    await waitFor(() => expect(requestedParams).toHaveLength(4));
    expect(requestedParams.filter((value) => value === null)).toHaveLength(2);
    expect(requestedParams.filter((value) => value === "true")).toHaveLength(2);
  });

  it("optimistically updates status onMutate and rolls back only failing row on error", async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => {
      release = resolve;
    });
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.patch(`${API_URL}/api/teams/t1/tasks/task-1/status`, async () => {
        await gate;
        return HttpResponse.json({ status: 409, title: "Conflict" }, { status: 409 });
      })
    );

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const initial = makePaged("Row 1");
    initial.items.push({ ...initial.items[0], id: "task-2", title: "Row 2", status: "ToDo" });
    initial.totalCount = 2;
    initial.statusCounts = { toDo: 2, inProgress: 0, done: 0 };
    queryClient.setQueryData(["team-tasks", "t1", { page: 1 }], initial);

    const { result } = renderHook(() => useUpdateTaskStatus("t1"), {
      wrapper: makeWrapper(queryClient)
    });

    let promise!: Promise<unknown>;
    act(() => {
      promise = result.current
        .mutateAsync({
          taskId: "task-1",
          payload: { status: "InProgress", rowVersion: "AQAAAAAAAAA=" }
        })
        .catch(() => undefined);
    });

    await waitFor(() => {
      const mid = queryClient.getQueryData<PagedTasksDto>(["team-tasks", "t1", { page: 1 }]);
      expect(mid?.items[0].status).toBe("InProgress");
      expect(mid?.statusCounts).toEqual({ toDo: 1, inProgress: 1, done: 0 });
    });

    // Simulate concurrent edit on row 2 while task-1 PATCH is in flight
    act(() => {
      const current = queryClient.getQueryData<PagedTasksDto>(["team-tasks", "t1", { page: 1 }])!;
      queryClient.setQueryData<PagedTasksDto>(["team-tasks", "t1", { page: 1 }], {
        ...current,
        items: [current.items[0], { ...current.items[1], status: "Done" }],
        statusCounts: { toDo: 0, inProgress: 1, done: 1 }
      });
    });

    release();
    await act(async () => {
      await promise;
    });

    const rolledBack = queryClient.getQueryData<PagedTasksDto>(["team-tasks", "t1", { page: 1 }]);
    expect(rolledBack?.items[0].status).toBe("ToDo");
    expect(rolledBack?.items[1].status).toBe("Done");
    expect(rolledBack?.statusCounts).toEqual({ toDo: 1, inProgress: 0, done: 1 });
  });
});
