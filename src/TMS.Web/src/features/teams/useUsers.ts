import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiRequest } from "../../lib/apiClient";
import type { CreateUserRequest, ManagedUserDto } from "../../types/api";
import { ADMINS_QUERY_KEY } from "../super-admin/useAdmins";

export function useUsers(adminId?: string, enabled = true) {
  const scopeKey = adminId ?? "all";
  const queryString = adminId ? `?adminId=${encodeURIComponent(adminId)}` : "";

  return useQuery<ManagedUserDto[]>({
    queryKey: ["users", scopeKey],
    queryFn: () => apiRequest<ManagedUserDto[]>(`/api/users${queryString}`),
    enabled
  });
}

export function useCreateUser() {
  const queryClient = useQueryClient();
  return useMutation<ManagedUserDto, Error, CreateUserRequest>({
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
