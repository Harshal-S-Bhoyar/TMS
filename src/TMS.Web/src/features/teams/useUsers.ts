import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { apiRequest, type ApiError } from "../../lib/apiClient";
import type { CreateUserRequest, ManagedUserDto, ReactivateUserRequest } from "../../types/api";
import { ADMINS_QUERY_KEY } from "../super-admin/useAdmins";

async function invalidateAfterUserDeactivation(queryClient: QueryClient) {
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

export function useUsers(adminId?: string, enabled = true) {
  const scopeKey = adminId ?? "all";
  const queryString = adminId ? `?adminId=${encodeURIComponent(adminId)}` : "";

  return useQuery<ManagedUserDto[], ApiError>({
    queryKey: ["users", scopeKey],
    queryFn: () => apiRequest<ManagedUserDto[]>(`/api/users${queryString}`),
    enabled
  });
}

export function useCreateUser() {
  const queryClient = useQueryClient();
  return useMutation<ManagedUserDto, ApiError, CreateUserRequest>({
    mutationFn: (payload) =>
      apiRequest<ManagedUserDto>("/api/users", {
        method: "POST",
        body: payload
      }),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["users"] }),
        queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY })
      ]);
    }
  });
}

export function useDeactivateUser() {
  const queryClient = useQueryClient();
  return useMutation<void, ApiError, string>({
    mutationFn: (userId) =>
      apiRequest<void>(`/api/users/${encodeURIComponent(userId)}/deactivate`, {
        method: "PATCH"
      }),
    onSuccess: async () => {
      await invalidateAfterUserDeactivation(queryClient);
    },
    onError: async (error) => {
      if (error.status === 404 || error.status === 409) {
        await invalidateAfterUserDeactivation(queryClient);
      }
    }
  });
}

async function invalidateAfterUserReactivation(queryClient: QueryClient) {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: ["users"] }),
    queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY })
  ]);
}

export function useReactivateUser() {
  const queryClient = useQueryClient();
  return useMutation<void, ApiError, { userId: string; payload?: ReactivateUserRequest }>({
    mutationFn: ({ userId, payload }) => {
      const targetAdminId = payload?.targetAdminId;
      const hasTargetAdminId = typeof targetAdminId === "string" && targetAdminId.length > 0;
      return apiRequest<void>(`/api/users/${encodeURIComponent(userId)}/reactivate`, {
        method: "PATCH",
        body: hasTargetAdminId ? { targetAdminId } : undefined
      });
    },
    onSuccess: async () => {
      await invalidateAfterUserReactivation(queryClient);
    },
    onError: async (error) => {
      if (
        error.status === 400 ||
        error.status === 404 ||
        error.status === 409 ||
        error.status === 422
      ) {
        await invalidateAfterUserReactivation(queryClient);
      }
    }
  });
}
