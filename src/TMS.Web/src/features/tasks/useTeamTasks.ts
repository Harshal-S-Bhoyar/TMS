import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { apiRequest, type ApiError } from "../../lib/apiClient";
import { applyStatusDelta, patchTaskInPagedData } from "./taskCache";
import type {
  AssigneeOptionDto,
  CreateTaskRequest,
  DeletedTaskDto,
  PagedTasksDto,
  TaskDto,
  TaskPriority,
  UpdateTaskRequest,
  UpdateTaskStatusRequest,
  WorkStatus
} from "../../types/api";

export interface TaskListFilters {
  status?: WorkStatus;
  priority?: TaskPriority;
  assigneeId?: string;
  search?: string;
  sortBy?: string;
  sortDir?: string;
  page?: number;
  pageSize?: number;
}

function buildTasksQueryString(filters: TaskListFilters): string {
  const params = new URLSearchParams();
  if (filters.status) {
    params.set("status", filters.status);
  }
  if (filters.priority) {
    params.set("priority", filters.priority);
  }
  if (filters.assigneeId) {
    params.set("assigneeId", filters.assigneeId);
  }
  if (filters.search && filters.search.trim().length > 0) {
    params.set("search", filters.search.trim());
  }
  if (filters.sortBy) {
    params.set("sortBy", filters.sortBy);
  }
  if (filters.sortDir) {
    params.set("sortDir", filters.sortDir);
  }
  if (filters.page) {
    params.set("page", String(filters.page));
  }
  if (filters.pageSize) {
    params.set("pageSize", String(filters.pageSize));
  }

  const text = params.toString();
  return text.length > 0 ? `?${text}` : "";
}

function missingTeamIdError(): ApiError {
  return { status: 400, title: "Team ID is required." };
}

async function invalidateOnMutationError(
  queryClient: QueryClient,
  teamId: string | undefined,
  error: ApiError
) {
  if (!teamId) {
    return;
  }
  if (error.status === 409) {
    await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId] });
    return;
  }
  if (error.status === 404) {
    await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId] });
    await queryClient.invalidateQueries({ queryKey: ["teams"] });
    await queryClient.invalidateQueries({ queryKey: ["team-assignees", teamId] });
    return;
  }
  if (error.status === 403) {
    await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId] });
    await queryClient.invalidateQueries({ queryKey: ["teams"] });
    return;
  }
  if (error.status === 422) {
    await queryClient.invalidateQueries({ queryKey: ["team-assignees", teamId] });
  }
}

export function useTeamAssignees(teamId?: string, forFilter = false, enabled = true) {
  const encodedTeamId = teamId ? encodeURIComponent(teamId) : "";
  const queryString = forFilter ? "?forFilter=true" : "";
  return useQuery<AssigneeOptionDto[], ApiError>({
    queryKey: ["team-assignees", teamId ?? "", forFilter ? "filter" : "assign"],
    queryFn: () =>
      apiRequest<AssigneeOptionDto[]>(`/api/teams/${encodedTeamId}/assignees${queryString}`),
    enabled: Boolean(teamId) && enabled
  });
}

export function useTeamTasks(teamId: string | undefined, filters: TaskListFilters) {
  const encodedTeamId = teamId ? encodeURIComponent(teamId) : "";
  const queryString = buildTasksQueryString(filters);
  return useQuery<PagedTasksDto, ApiError>({
    queryKey: ["team-tasks", teamId ?? "", filters],
    queryFn: () => apiRequest<PagedTasksDto>(`/api/teams/${encodedTeamId}/tasks${queryString}`),
    enabled: Boolean(teamId),
    // Keep previous rows only when staying on the same teamId
    placeholderData: (previousData, previousQuery) => {
      if (previousQuery?.queryKey[1] === teamId) {
        return previousData;
      }
      return undefined;
    }
  });
}

export function useCreateTask(teamId?: string) {
  const queryClient = useQueryClient();
  return useMutation<TaskDto, ApiError, CreateTaskRequest>({
    mutationFn: (payload) => {
      if (!teamId) {
        return Promise.reject(missingTeamIdError());
      }
      return apiRequest<TaskDto>(`/api/teams/${encodeURIComponent(teamId)}/tasks`, {
        method: "POST",
        body: payload
      });
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId ?? ""] });
    },
    onError: async (error) => {
      await invalidateOnMutationError(queryClient, teamId, error);
    }
  });
}

export function useUpdateTask(teamId?: string) {
  const queryClient = useQueryClient();
  return useMutation<TaskDto, ApiError, { taskId: string; payload: UpdateTaskRequest }>({
    mutationFn: ({ taskId, payload }) => {
      if (!teamId) {
        return Promise.reject(missingTeamIdError());
      }
      const path = `/api/teams/${encodeURIComponent(teamId)}/tasks/${encodeURIComponent(taskId)}`;
      return apiRequest<TaskDto>(path, {
        method: "PUT",
        body: payload
      });
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId ?? ""] });
    },
    onError: async (error) => {
      await invalidateOnMutationError(queryClient, teamId, error);
    }
  });
}

interface QueryStatusSnapshot {
  queryKey: readonly unknown[];
  previousStatus: WorkStatus;
  rowVersion: string;
}

interface UpdateTaskStatusContext {
  snapshots: QueryStatusSnapshot[];
  targetStatus: WorkStatus;
}

export function useUpdateTaskStatus(teamId?: string) {
  const queryClient = useQueryClient();
  return useMutation<
    TaskDto,
    ApiError,
    { taskId: string; payload: UpdateTaskStatusRequest },
    UpdateTaskStatusContext
  >({
    mutationFn: ({ taskId, payload }) => {
      if (!teamId) {
        return Promise.reject(missingTeamIdError());
      }
      const path = `/api/teams/${encodeURIComponent(teamId)}/tasks/${encodeURIComponent(taskId)}/status`;
      return apiRequest<TaskDto>(path, {
        method: "PATCH",
        body: payload
      });
    },
    onMutate: async ({ taskId, payload }) => {
      if (!teamId) {
        return { snapshots: [], targetStatus: payload.status };
      }

      await queryClient.cancelQueries({ queryKey: ["team-tasks", teamId] });

      const queries = queryClient.getQueriesData<PagedTasksDto>({
        queryKey: ["team-tasks", teamId]
      });

      const snapshots: QueryStatusSnapshot[] = [];
      for (const [queryKey, data] of queries) {
        if (!data) {
          continue;
        }

        const existingRow = data.items.find((row) => row.id === taskId);
        if (!existingRow) {
          continue;
        }

        snapshots.push({
          queryKey,
          previousStatus: existingRow.status,
          rowVersion: existingRow.rowVersion
        });

        const optimisticTask: TaskDto = {
          ...existingRow,
          status: payload.status
        };

        const patched = patchTaskInPagedData(data, optimisticTask, {
          onlyIfNewer: false
        });
        queryClient.setQueryData<PagedTasksDto>(queryKey, patched.nextData);
      }

      return { snapshots, targetStatus: payload.status };
    },
    onSuccess: async (updatedTask) => {
      if (!teamId) {
        return;
      }

      const queries = queryClient.getQueriesData<PagedTasksDto>({
        queryKey: ["team-tasks", teamId]
      });

      let needsReconcile = false;
      for (const [queryKey, data] of queries) {
        if (data) {
          const patched = patchTaskInPagedData(data, updatedTask, {
            onlyIfNewer: true
          });
          if (patched.invalidRowVersion) {
            console.error("Invalid rowVersion on status update response; reconciling team tasks.", {
              taskId: updatedTask.id,
              teamId
            });
            needsReconcile = true;
          }
          if (patched.nextData !== data) {
            queryClient.setQueryData<PagedTasksDto>(queryKey, patched.nextData);
          }
        }

        const filters = queryKey[2] as TaskListFilters | undefined;
        if (
          filters?.status !== undefined ||
          filters?.sortBy === "status" ||
          filters?.sortBy === "updatedAt"
        ) {
          needsReconcile = true;
        }
      }

      if (needsReconcile) {
        await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId] });
      }
    },
    onError: async (error, variables, context) => {
      if (!teamId) {
        return;
      }

      if (context && context.snapshots.length > 0) {
        for (const snapshot of context.snapshots) {
          const data = queryClient.getQueryData<PagedTasksDto>(snapshot.queryKey);
          if (!data) {
            continue;
          }

          let reverted = false;
          const nextItems = data.items.map((row) => {
            // Only revert when rowVersion still matches the pre-mutation row so newer SignalR updates are kept
            if (
              row.id !== variables.taskId ||
              row.status !== context.targetStatus ||
              row.rowVersion !== snapshot.rowVersion
            ) {
              return row;
            }
            reverted = true;
            return { ...row, status: snapshot.previousStatus };
          });

          if (reverted) {
            queryClient.setQueryData<PagedTasksDto>(snapshot.queryKey, {
              ...data,
              items: nextItems,
              statusCounts: applyStatusDelta(
                data.statusCounts,
                context.targetStatus,
                snapshot.previousStatus
              )
            });
          }
        }
      }

      if (error.status !== 403 && error.status !== 404 && error.status !== 409) {
        await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId] });
      }
      await invalidateOnMutationError(queryClient, teamId, error);
    }
  });
}

export function useDeleteTask(teamId?: string) {
  const queryClient = useQueryClient();
  return useMutation<void, ApiError, string>({
    mutationFn: (taskId) => {
      if (!teamId) {
        return Promise.reject(missingTeamIdError());
      }
      const path = `/api/teams/${encodeURIComponent(teamId)}/tasks/${encodeURIComponent(taskId)}`;
      return apiRequest<void>(path, { method: "DELETE" });
    },
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId ?? ""] }),
        queryClient.invalidateQueries({ queryKey: ["task-trash", teamId ?? ""] })
      ]);
    },
    onError: async (error) => {
      if (error.status === 404 && teamId) {
        await queryClient.invalidateQueries({ queryKey: ["task-trash", teamId] });
      }
      await invalidateOnMutationError(queryClient, teamId, error);
    }
  });
}

export function useTaskTrash(teamId?: string, enabled = true) {
  const encodedTeamId = teamId ? encodeURIComponent(teamId) : "";
  return useQuery<DeletedTaskDto[], ApiError>({
    queryKey: ["task-trash", teamId ?? ""],
    queryFn: () => apiRequest<DeletedTaskDto[]>(`/api/teams/${encodedTeamId}/tasks/trash`),
    enabled: Boolean(teamId) && enabled
  });
}

export interface RestoreTaskVariables {
  teamId: string;
  taskId: string;
}

export function useRestoreTask() {
  const queryClient = useQueryClient();
  return useMutation<TaskDto, ApiError, RestoreTaskVariables>({
    mutationFn: ({ teamId, taskId }) => {
      const path = `/api/teams/${encodeURIComponent(teamId)}/tasks/${encodeURIComponent(taskId)}/restore`;
      return apiRequest<TaskDto>(path, { method: "POST" });
    },
    onSuccess: async (_data, variables) => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["task-trash", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["team-tasks", variables.teamId] })
      ]);
    },
    onError: async (error, variables) => {
      if (error.status === 403 || error.status === 404) {
        await queryClient.invalidateQueries({ queryKey: ["task-trash", variables.teamId] });
      }
      await invalidateOnMutationError(queryClient, variables.teamId, error);
    }
  });
}
