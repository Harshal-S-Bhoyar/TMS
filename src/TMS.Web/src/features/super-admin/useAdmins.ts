import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiRequest } from "../../lib/apiClient";
import type {
  AdminDto,
  CreateAdminRequest,
  ReassignTeamRequest,
  ReassignTeamResultDto
} from "../../types/api";

export const ADMINS_QUERY_KEY = ["admins"] as const;

export function useAdmins(enabled = true) {
  return useQuery<AdminDto[]>({
    queryKey: ADMINS_QUERY_KEY,
    queryFn: () => apiRequest<AdminDto[]>("/api/super-admin/admins"),
    enabled
  });
}

export function useCreateAdmin() {
  const queryClient = useQueryClient();
  return useMutation<AdminDto, Error, CreateAdminRequest>({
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
  return useMutation<ReassignTeamResultDto, Error, { teamId: string; payload: ReassignTeamRequest }>({
    mutationFn: ({ teamId, payload }) =>
      apiRequest<ReassignTeamResultDto>(`/api/super-admin/teams/${teamId}/reassign`, {
        method: "POST",
        body: payload
      }),
    onSuccess: async (_data, variables) => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["teams"] }),
        queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY }),
        queryClient.invalidateQueries({ queryKey: ["team-members", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["team-tasks", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["team-assignees", variables.teamId] }),
        queryClient.invalidateQueries({ queryKey: ["users"] })
      ]);
    }
  });
}
