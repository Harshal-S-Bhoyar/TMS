import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiRequest, type ApiError } from "../../lib/apiClient";
import type {
  CreateTeamRequest,
  DeletedTeamDto,
  RestoreTeamRequest,
  TeamDto,
  TeamMemberDto,
  UpsertTeamMemberRequest
} from "../../types/api";
import { ADMINS_QUERY_KEY } from "../super-admin/useAdmins";

export function useTeams(adminId?: string, enabled = true) {
  const scopeKey = adminId ?? "all";
  const queryString = adminId ? `?adminId=${encodeURIComponent(adminId)}` : "";

  return useQuery<TeamDto[]>({
    queryKey: ["teams", scopeKey],
    queryFn: () => apiRequest<TeamDto[]>(`/api/teams${queryString}`),
    enabled
  });
}

export function useTeamMembers(teamId: string | null) {
  return useQuery<TeamMemberDto[]>({
    queryKey: ["team-members", teamId ?? ""],
    queryFn: () => apiRequest<TeamMemberDto[]>(`/api/teams/${teamId}/members`),
    enabled: Boolean(teamId)
  });
}

export function useCreateTeam() {
  const queryClient = useQueryClient();
  return useMutation<TeamDto, Error, CreateTeamRequest>({
    mutationFn: (payload) =>
      apiRequest<TeamDto>("/api/teams", {
        method: "POST",
        body: payload
      }),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["teams"] }),
        queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY })
      ]);
    }
  });
}

export function useUpsertTeamMember(teamId: string) {
  const queryClient = useQueryClient();
  return useMutation<TeamMemberDto, Error, { userId: string; payload: UpsertTeamMemberRequest }>({
    mutationFn: ({ userId, payload }) =>
      apiRequest<TeamMemberDto>(`/api/teams/${teamId}/members/${userId}`, {
        method: "PUT",
        body: payload
      }),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["team-members", teamId] }),
        queryClient.invalidateQueries({ queryKey: ["teams"] }),
        queryClient.invalidateQueries({ queryKey: ["users"] })
      ]);
    }
  });
}

export function useRemoveTeamMember(teamId: string) {
  const queryClient = useQueryClient();
  return useMutation<void, Error, string>({
    mutationFn: (userId) =>
      apiRequest<void>(`/api/teams/${teamId}/members/${userId}`, {
        method: "DELETE"
      }),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["team-members", teamId] }),
        queryClient.invalidateQueries({ queryKey: ["teams"] }),
        queryClient.invalidateQueries({ queryKey: ["users"] })
      ]);
    }
  });
}

export function useTeamTrash(adminId?: string, enabled = true) {
  const scopeKey = adminId ?? "all";
  const queryString = adminId ? `?adminId=${encodeURIComponent(adminId)}` : "";

  return useQuery<DeletedTeamDto[], ApiError>({
    queryKey: ["team-trash", scopeKey],
    queryFn: () => apiRequest<DeletedTeamDto[]>(`/api/teams/trash${queryString}`),
    enabled
  });
}

async function invalidateTeamQueries(queryClient: ReturnType<typeof useQueryClient>) {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: ["teams"] }),
    queryClient.invalidateQueries({ queryKey: ["team-trash"] }),
    queryClient.invalidateQueries({ queryKey: ["team-members"] }),
    queryClient.invalidateQueries({ queryKey: ["team-tasks"] }),
    queryClient.invalidateQueries({ queryKey: ["task-trash"] }),
    queryClient.invalidateQueries({ queryKey: ["team-assignees"] }),
    queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY })
  ]);
}

export function useDeleteTeam() {
  const queryClient = useQueryClient();
  return useMutation<void, ApiError, string>({
    mutationFn: (teamId) =>
      apiRequest<void>(`/api/teams/${encodeURIComponent(teamId)}`, {
        method: "DELETE"
      }),
    onSuccess: async () => {
      await invalidateTeamQueries(queryClient);
    },
    onError: async (error) => {
      if (error.status === 404 || error.status === 409) {
        await Promise.all([
          invalidateTeamQueries(queryClient),
          queryClient.invalidateQueries({ queryKey: ["users"] })
        ]);
      }
    }
  });
}

export function useRestoreTeam() {
  const queryClient = useQueryClient();
  return useMutation<TeamDto, ApiError, { teamId: string; payload?: RestoreTeamRequest }>({
    mutationFn: ({ teamId, payload }) =>
      apiRequest<TeamDto>(`/api/teams/${encodeURIComponent(teamId)}/restore`, {
        method: "POST",
        body: payload ?? {}
      }),
    onSuccess: async () => {
      await invalidateTeamQueries(queryClient);
    },
    onError: async (error) => {
      if (error.status === 404 || error.status === 409) {
        await invalidateTeamQueries(queryClient);
      } else if (error.status === 422) {
        await queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY });
      }
    }
  });
}
