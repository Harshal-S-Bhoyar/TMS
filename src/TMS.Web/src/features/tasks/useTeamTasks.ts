import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { apiRequest, type ApiError } from "../../lib/apiClient";
import type {
  AssigneeOptionDto,
  CreateTaskRequest,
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

export function useUpdateTaskStatus(teamId?: string) {
  const queryClient = useQueryClient();
  return useMutation<TaskDto, ApiError, { taskId: string; payload: UpdateTaskStatusRequest }>({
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
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["team-tasks", teamId ?? ""] });
    },
    onError: async (error) => {
      await invalidateOnMutationError(queryClient, teamId, error);
    }
  });
}
