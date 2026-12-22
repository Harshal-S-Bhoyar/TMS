import { useQuery } from "@tanstack/react-query";
import { apiRequest, type ApiError } from "../../lib/apiClient";
import type { UserDto } from "../../types/api";

export const CURRENT_USER_QUERY_KEY = ["currentUser"] as const;

async function fetchCurrentUser(): Promise<UserDto | null> {
  try {
    return await apiRequest<UserDto>("/api/auth/me", {
      method: "GET",
      skipAuthRedirect: true
    });
  } catch (error) {
    const apiError = error as ApiError;
    if (apiError.status === 401) {
      return null;
    }

    throw error;
  }
}

export function useCurrentUser() {
  return useQuery<UserDto | null, ApiError>({
    queryKey: CURRENT_USER_QUERY_KEY,
    queryFn: fetchCurrentUser,
    retry: false,
    staleTime: 60_000
  });
}
