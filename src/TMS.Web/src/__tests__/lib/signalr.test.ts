import { QueryClient } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { CURRENT_USER_QUERY_KEY } from "../../features/auth/useCurrentUser";
import {
  compareRowVersions,
  patchTaskInPagedData,
  removeTaskFromPagedData
} from "../../features/tasks/taskCache";
import type { PagedTasksDto, TaskDto } from "../../types/api";

type Handler = (...args: unknown[]) => void;

const handlers = new Map<string, Handler>();
let reconnectingCb: (() => void) | undefined;
let reconnectedCb: (() => void) | undefined;
let closeCb: (() => void) | undefined;

vi.mock("@microsoft/signalr", () => {
  return {
    LogLevel: { Warning: 3 },
    HubConnectionBuilder: class {
      withUrl() {
        return this;
      }
      withAutomaticReconnect() {
        return this;
      }
      configureLogging() {
        return this;
      }
      build() {
        return {
          on(event: string, cb: Handler) {
            handlers.set(event, cb);
          },
          onreconnecting(cb: () => void) {
            reconnectingCb = cb;
          },
          onreconnected(cb: () => void) {
            reconnectedCb = cb;
          },
          onclose(cb: () => void) {
            closeCb = cb;
          },
          start: vi.fn().mockResolvedValue(undefined),
          stop: vi.fn().mockResolvedValue(undefined)
        };
      }
    }
  };
});

import { createTaskHubConnection } from "../../lib/signalr";

function makeTask(overrides: Partial<TaskDto> = {}): TaskDto {
  return {
    id: "task-1",
    teamId: "t1",
    title: "Initial",
    description: "Details",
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
    rowVersion: "AQAAAAAAAAA=",
    ...overrides
  };
}

function makePaged(items: TaskDto[]): PagedTasksDto {
  return {
    items,
    totalCount: items.length,
    page: 1,
    pageSize: 20,
    statusCounts: {
      toDo: items.filter((i) => i.status === "ToDo").length,
      inProgress: items.filter((i) => i.status === "InProgress").length,
      done: items.filter((i) => i.status === "Done").length
    }
  };
}

describe("taskCache helpers", () => {
  it("compares 8-byte Base64 rowVersions and returns null on malformed inputs", () => {
    expect(compareRowVersions("AQAAAAAAAAA=", "AgAAAAAAAAA=")).toBe(-1);
    expect(compareRowVersions("AgAAAAAAAAA=", "AQAAAAAAAAA=")).toBe(1);
    expect(compareRowVersions("AQAAAAAAAAA=", "AQAAAAAAAAA=")).toBe(0);
    expect(compareRowVersions("", "AQAAAAAAAAA=")).toBeNull();
    expect(compareRowVersions("not-base64!", "AQAAAAAAAAA=")).toBeNull();
    expect(compareRowVersions("AQAA", "AgAA")).toBeNull();
  });

  it("ignores stale TaskUpdated payloads when onlyIfNewer is true", () => {
    const data = makePaged([makeTask({ rowVersion: "AgAAAAAAAAA=", status: "InProgress" })]);
    const stale = makeTask({ rowVersion: "AQAAAAAAAAA=", status: "ToDo" });

    const res = patchTaskInPagedData(data, stale, { onlyIfNewer: true });
    expect(res.found).toBe(true);
    expect(res.invalidRowVersion).toBe(false);
    expect(res.nextData).toBe(data);
  });

  it("flags invalidRowVersion when either Base64 rowVersion is malformed", () => {
    const data = makePaged([makeTask({ rowVersion: "AgAAAAAAAAA=", status: "InProgress" })]);
    const malformed = makeTask({ rowVersion: "bad!", status: "Done" });

    const res = patchTaskInPagedData(data, malformed, { onlyIfNewer: true });
    expect(res.found).toBe(true);
    expect(res.invalidRowVersion).toBe(true);
    expect(res.nextData).toBe(data);
  });

  it("removes task and clamps statusCounts on removeTaskFromPagedData", () => {
    const data = makePaged([makeTask({ id: "task-1", status: "ToDo" })]);
    const res = removeTaskFromPagedData(data, "task-1");

    expect(res.found).toBe(true);
    expect(res.nextData.items).toHaveLength(0);
    expect(res.nextData.totalCount).toBe(0);
    expect(res.nextData.statusCounts.toDo).toBe(0);
  });
});

describe("createTaskHubConnection", () => {
  beforeEach(() => {
    handlers.clear();
    reconnectingCb = undefined;
    reconnectedCb = undefined;
    closeCb = undefined;
  });

  it("patches TaskUpdated in-place, adjusts statusCounts, and reconciles when filter/sort field changes", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, { id: "u1" });
    queryClient.setQueryData(["team-tasks", "t1", { page: 1 }], makePaged([makeTask()]));
    const invalidateSpy = vi.spyOn(queryClient, "invalidateQueries");
    const onStateChange = vi.fn();

    createTaskHubConnection({ queryClient, onStateChange, isActive: () => true });

    handlers.get("TaskUpdated")?.(
      makeTask({
        status: "InProgress",
        rowVersion: "AgAAAAAAAAA="
      })
    );

    const updated = queryClient.getQueryData<PagedTasksDto>(["team-tasks", "t1", { page: 1 }]);
    expect(updated?.items[0].status).toBe("InProgress");
    expect(updated?.items[0].rowVersion).toBe("AgAAAAAAAAA=");
    expect(updated?.statusCounts).toEqual({ toDo: 0, inProgress: 1, done: 0 });
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-tasks", "t1"] });
  });

  it("patches non-filter TaskUpdated fields without invalidating", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, { id: "u1" });
    queryClient.setQueryData(["team-tasks", "t1", { page: 1 }], makePaged([makeTask()]));
    const invalidateSpy = vi.spyOn(queryClient, "invalidateQueries");

    createTaskHubConnection({ queryClient, onStateChange: vi.fn(), isActive: () => true });

    handlers.get("TaskUpdated")?.(
      makeTask({
        description: "Updated description only",
        rowVersion: "AgAAAAAAAAA="
      })
    );

    const updated = queryClient.getQueryData<PagedTasksDto>(["team-tasks", "t1", { page: 1 }]);
    expect(updated?.items[0].description).toBe("Updated description only");
    expect(invalidateSpy).not.toHaveBeenCalled();
  });

  it("handles TaskCreated, TaskDeleted, lifecycle callbacks, and isActive guard", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, { id: "u1" });
    queryClient.setQueryData(["team-tasks", "t1", { page: 1 }], makePaged([makeTask()]));
    const invalidateSpy = vi.spyOn(queryClient, "invalidateQueries");
    const onStateChange = vi.fn();
    let active = true;

    createTaskHubConnection({ queryClient, onStateChange, isActive: () => active });

    handlers.get("TaskCreated")?.(makeTask({ id: "task-2" }));
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-tasks", "t1"] });

    handlers.get("TaskDeleted")?.({ taskId: "task-1", teamId: "t1" });
    const afterDelete = queryClient.getQueryData<PagedTasksDto>(["team-tasks", "t1", { page: 1 }]);
    expect(afterDelete?.items).toHaveLength(0);
    expect(afterDelete?.totalCount).toBe(0);

    reconnectingCb?.();
    expect(onStateChange).toHaveBeenCalledWith("reconnecting");

    invalidateSpy.mockClear();
    reconnectedCb?.();
    expect(onStateChange).toHaveBeenCalledWith("live");
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["teams"] });
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-tasks"] });
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: ["team-assignees"] });

    invalidateSpy.mockClear();
    closeCb?.();
    expect(onStateChange).toHaveBeenCalledWith("offline");
    expect(invalidateSpy).toHaveBeenCalledWith({ queryKey: CURRENT_USER_QUERY_KEY });

    // Once inactive, callbacks must do nothing
    active = false;
    invalidateSpy.mockClear();
    onStateChange.mockClear();
    handlers.get("TaskCreated")?.(makeTask({ id: "task-3" }));
    closeCb?.();
    expect(invalidateSpy).not.toHaveBeenCalled();
    expect(onStateChange).not.toHaveBeenCalled();
  });
});
