import { HubConnectionBuilder, LogLevel, type HubConnection } from "@microsoft/signalr";
import type { QueryClient } from "@tanstack/react-query";
import { CURRENT_USER_QUERY_KEY } from "../features/auth/useCurrentUser";
import { patchTaskInPagedData, removeTaskFromPagedData } from "../features/tasks/taskCache";
import type { PagedTasksDto, TaskDto } from "../types/api";
import { getApiBaseUrl } from "./apiClient";

export type SignalRConnectionState = "live" | "reconnecting" | "offline";

interface TaskDeletedEvent {
  taskId: string;
  teamId: string;
}

interface CreateTaskHubConnectionOptions {
  queryClient: QueryClient;
  onStateChange: (state: SignalRConnectionState) => void;
  isActive: () => boolean;
  csrfToken?: string;
}

export function createTaskHubConnection({
  queryClient,
  onStateChange,
  isActive,
  csrfToken
}: CreateTaskHubConnectionOptions): HubConnection {
  const connection = new HubConnectionBuilder()
    .withUrl(`${getApiBaseUrl()}/hubs/tasks`, {
      withCredentials: true,
      headers: csrfToken ? { "X-CSRF-TOKEN": csrfToken } : undefined
    })
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build();

  function canHandleEvent(): boolean {
    return isActive() && Boolean(queryClient.getQueryData(CURRENT_USER_QUERY_KEY));
  }

  connection.on("TaskCreated", (task: TaskDto) => {
    if (!canHandleEvent() || !task?.teamId) {
      return;
    }

    void queryClient.invalidateQueries({ queryKey: ["team-tasks", task.teamId] });
    void queryClient.invalidateQueries({ queryKey: ["task-trash", task.teamId] });
  });

  connection.on("TaskUpdated", (task: TaskDto) => {
    if (!canHandleEvent() || !task?.teamId || !task?.id) {
      return;
    }

    const queries = queryClient.getQueriesData<PagedTasksDto>({
      queryKey: ["team-tasks", task.teamId]
    });

    let foundInAnyCache = false;
    let shouldReconcile = false;

    for (const [queryKey, data] of queries) {
      if (!data) {
        continue;
      }

      const result = patchTaskInPagedData(data, task, {
        onlyIfNewer: true
      });

      if (result.found) {
        foundInAnyCache = true;
      }

      if (result.invalidRowVersion) {
        console.error("Invalid rowVersion on TaskUpdated event; reconciling team tasks.", {
          taskId: task.id,
          teamId: task.teamId
        });
        shouldReconcile = true;
      }

      if (result.nextData !== data) {
        queryClient.setQueryData<PagedTasksDto>(queryKey, result.nextData);
      }

      if (result.changedFilterOrSortField) {
        shouldReconcile = true;
      }
    }

    if (!foundInAnyCache || shouldReconcile) {
      void queryClient.invalidateQueries({ queryKey: ["team-tasks", task.teamId] });
    }
  });

  connection.on("TaskDeleted", (payload: TaskDeletedEvent) => {
    if (!canHandleEvent() || !payload?.teamId || !payload?.taskId) {
      return;
    }

    const queries = queryClient.getQueriesData<PagedTasksDto>({
      queryKey: ["team-tasks", payload.teamId]
    });

    for (const [queryKey, data] of queries) {
      if (!data) {
        continue;
      }

      const result = removeTaskFromPagedData(data, payload.taskId);
      if (result.found) {
        queryClient.setQueryData<PagedTasksDto>(queryKey, result.nextData);
      }
    }

    void queryClient.invalidateQueries({ queryKey: ["team-tasks", payload.teamId] });
    void queryClient.invalidateQueries({ queryKey: ["task-trash", payload.teamId] });
  });

  connection.onreconnecting((error) => {
    if (error) {
      console.error("SignalR reconnecting after error", error);
    }
    if (!isActive()) {
      return;
    }
    onStateChange("reconnecting");
  });

  connection.onreconnected(() => {
    if (!isActive()) {
      return;
    }
    onStateChange("live");
    void queryClient.invalidateQueries({ queryKey: ["teams"] });
    void queryClient.invalidateQueries({ queryKey: ["team-tasks"] });
    void queryClient.invalidateQueries({ queryKey: ["task-trash"] });
    void queryClient.invalidateQueries({ queryKey: ["team-assignees"] });
    void queryClient.invalidateQueries({ queryKey: CURRENT_USER_QUERY_KEY });
  });

  connection.onclose((error) => {
    if (error) {
      console.error("SignalR connection closed with error", error);
    }
    if (!isActive()) {
      return;
    }
    onStateChange("offline");
    void queryClient.invalidateQueries({ queryKey: CURRENT_USER_QUERY_KEY });
  });

  return connection;
}
