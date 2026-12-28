import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiRequest, type ApiError } from "../../lib/apiClient";
import type {
  AdminDto,
  CreateAdminRequest,
  ReassignTeamRequest,
  ReassignTeamResultDto,
  ReassignUserRequest,
  ReassignUserResultDto
} from "../../types/api";

export const ADMINS_QUERY_KEY = ["admins"] as const;

export function useAdmins(enabled = true) {
  return useQuery<AdminDto[], ApiError>({
    queryKey: ADMINS_QUERY_KEY,
    queryFn: () => apiRequest<AdminDto[]>("/api/super-admin/admins"),
    enabled
  });
}

export function useCreateAdmin() {
  const queryClient = useQueryClient();
  return useMutation<AdminDto, ApiError, CreateAdminRequest>({
    mutationFn: (payload) =>
      apiRequest<AdminDto>("/api/super-admin/admins", {
        method: "POST",
        body: payload
      }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY });
    }
  });
}

export function useReassignTeam() {
  const queryClient = useQueryClient();
  return useMutation<ReassignTeamResultDto, ApiError, { teamId: string; payload: ReassignTeamRequest }>({
    mutationFn: ({ teamId, payload }) =>
      apiRequest<ReassignTeamResultDto>(`/api/super-admin/teams/${encodeURIComponent(teamId)}/reassign`, {
        method: "POST",
        body: payload
      }),
    onSuccess: async (_data, variables) => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["teams"] }),
        queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY }),
        queryClient.invalidateQueries({ queryKey: ["team-members", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["team-tasks", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["task-trash", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["team-assignees", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["users"] })
      ]);
    },
    onError: async (error, variables) => {
      if (error.status === 404 || error.status === 409) {
        await Promise.all([
          queryClient.invalidateQueries({ queryKey: ["teams"] }),
          queryClient.invalidateQueries({ queryKey: ["team-trash"] }),
          queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY }),
          queryClient.invalidateQueries({ queryKey: ["team-members", variables.teamId] }),
          queryClient.invalidateQueries({ queryKey: ["team-tasks", variables.teamId] }),
          queryClient.invalidateQueries({ queryKey: ["task-trash", variables.teamId] }),
          queryClient.invalidateQueries({ queryKey: ["team-assignees", variables.teamId] }),
          queryClient.invalidateQueries({ queryKey: ["users"] })
        ]);
      } else if (error.status === 422) {
        await queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY });
      }
    }
  });
}

export function useDeactivateAdmin() {
  const queryClient = useQueryClient();
  return useMutation<void, ApiError, string>({
    mutationFn: (adminId) =>
      apiRequest<void>(`/api/super-admin/admins/${encodeURIComponent(adminId)}/deactivate`, {
        method: "PATCH"
      }),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY }),
        queryClient.invalidateQueries({ queryKey: ["users"] })
      ]);
    },
    onError: async (error) => {
      if (error.status === 404 || error.status === 409) {
        await Promise.all([
          queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY }),
          queryClient.invalidateQueries({ queryKey: ["users"] })
        ]);
      }
    }
  });
}

async function invalidateReassignUserQueries(queryClient: ReturnType<typeof useQueryClient>) {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: ["users"] }),
    queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY }),
    queryClient.invalidateQueries({ queryKey: ["teams"] }),
    queryClient.invalidateQueries({ queryKey: ["team-members"] }),
    queryClient.invalidateQueries({ queryKey: ["team-tasks"] }),
    queryClient.invalidateQueries({ queryKey: ["task-trash"] }),
    queryClient.invalidateQueries({ queryKey: ["team-assignees"] })
  ]);
}

export function useReassignUser() {
  const queryClient = useQueryClient();
  return useMutation<ReassignUserResultDto, ApiError, { userId: string; payload: ReassignUserRequest }>({
    mutationFn: ({ userId, payload }) =>
      apiRequest<ReassignUserResultDto>(`/api/super-admin/users/${encodeURIComponent(userId)}/reassign`, {
        method: "POST",
        body: payload
      }),
    onSuccess: async () => {
      await invalidateReassignUserQueries(queryClient);
    },
    onError: async (error) => {
      if (error.status === 404 || error.status === 409) {
        await invalidateReassignUserQueries(queryClient);
      } else if (error.status === 422) {
        await queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY });
      }
    }
  });
}
